using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading;

namespace Reband
{
    enum Link { Unsupported, Disconnected, Unknown, Low, High }
    enum Activity { Idle, Drop, Retrying, Success, GaveUp, Busy }     // Busy: something is going on, the note says what
    enum SessionKind { Drop, Manual, Return }

    /// <summary>What the tray shows.</summary>
    class Status
    {
        public Link Link = Link.Unknown;
        public Activity Activity = Activity.Idle;
        public string Ssid = "";
        public string Band = "";
        public int Try;
        public string Note = "";
        public Status Clone() { return (Status)MemberwiseClone(); }
    }

    /// <summary>
    /// Watches Wi-Fi connects. When the driver log shows that a 5/6 GHz join was dropped during the WPA handshake
    /// and Windows then fell back to the same network's 2.4 GHz, it reconnects (disconnect, pause, connect) up to
    /// MaxTries times until the link is on the high band. In every other case it only reports the state.
    /// </summary>
    sealed class Engine : IDisposable
    {
        public const int MaxTries = 4;
        const int VerifyMs = 400;                 // after the link is up, before reading which band the driver joined
        const int FailSessionsBeforePause = 3;    // sessions in a row without success on one network ...
        const int PauseHours = 12;                // ... pause automatic retries there for this long
        const int MaxSessionsPer10Min = 6;
        static readonly int[] ReturnBackoffMinutes = { 2, 5, 15, 30 };   // waits after tries that did not reach the high band
        const double HeavyTrafficKbps = 600;      // do not interrupt a call, stream or download ...
        const int HeavyTrafficMaxWaitMinutes = 5; // ... for longer than this

        public event Action<Status> Changed;
        public event Action<double> SpeedChanged;     // link speed in Mbit/s, 0 = no link

        readonly BlockingCollection<ConnEvent> queue = new BlockingCollection<ConnEvent>();
        readonly AutoResetEvent signal = new AutoResetEvent(false);
        readonly List<DateTime> sessions = new List<DateTime>();
        readonly object gate = new object();
        EventLogWatcher watcher;
        Thread worker;
        volatile bool busy, stopping, connectFailed;
        volatile ConnEvent signalled;
        DateTime ignoreUntil = DateTime.MinValue;   // connect events up to here were caused by our own session
        ConnEvent lastConn;
        DateTime lastEvaluated = DateTime.MinValue;
        int lastEvaluatedId;
        DateTime lastJoinHandled = DateTime.MinValue;   // the driver join our current picture is based on
        Timer watchdog;
        int ticks;
        double speed = -1;
        string lowSsid = "";                         // the network we sit on at 2.4 GHz, for the return-to-5-GHz logic
        int returnTries;
        bool notInReach;                             // the last try found the faster band out of reach
        DateTime nextReturn = DateTime.MaxValue;
        long lastBytes = -1;
        DateTime lastBytesAt;
        double trafficKbps;
        BandState band = new BandState();            // the driver's band setting; replaced as a whole, never changed in place
        int nudges;                                  // connect requests made because Windows had given up (one band only)
        DateTime nextNudge = DateTime.MinValue;
        static readonly int[] NudgeWaitSeconds = { 30, 60, 120, 300, 900, 1800 };
        readonly Dictionary<string, string> highBandKnown = new Dictionary<string, string>();
        readonly Dictionary<string, string> profiles = new Dictionary<string, string>();
        Status current = new Status();

        public Status Current { get { lock (gate) return current.Clone(); } }
        public bool Busy { get { return busy; } }
        public BandState Band { get { lock (gate) return band; } }

        public void Start()
        {
            worker = new Thread(Work);
            worker.IsBackground = true;
            worker.Name = "Reband engine";
            worker.Start();
            ConnEvent init = new ConnEvent();
            init.Id = ConnEvent.Startup;
            queue.Add(init);
            // Every few seconds: refresh the link speed and make sure no link change was missed.
            watchdog = new Timer(delegate
            {
                if (busy || stopping || queue.Count > 0) return;
                ConnEvent t = new ConnEvent();
                t.Id = ConnEvent.Tick;
                try { queue.Add(t); } catch { }
            }, null, 2500, 5000);
            try
            {
                watcher = new EventLogWatcher(new EventLogQuery(WlanLog.Channel, PathType.LogName, WlanLog.Query));
                watcher.EventRecordWritten += OnEvent;
                watcher.Enabled = true;
            }
            catch (Exception ex)
            {
                Log.Write("Cannot watch the WLAN event log: " + ex.Message);
                Publish(Link.Unsupported, Activity.Idle, "", "", 0, "Cannot read the Windows WLAN event log");
            }
        }

        /// <summary>Menu command: one retry session now, whatever the driver log says.</summary>
        public void RetryNow()
        {
            if (busy) return;
            ConnEvent c = new ConnEvent();
            c.Id = ConnEvent.ManualRetry;
            queue.Add(c);
        }

        /// <summary>Menu command: limit the Wi-Fi card to one band, or allow all bands again.</summary>
        public void ChooseBand(BandOption o)
        {
            if (busy) return;
            ConnEvent c = new ConnEvent();
            c.Id = ConnEvent.BandChange;
            c.Arg = o.Value;
            queue.Add(c);
        }

        /// <summary>Re-reads the current state (after the user switched retries on or off).</summary>
        public void Refresh()
        {
            Status s = Current;
            Raise(s);
        }

        void OnEvent(object sender, EventRecordWrittenEventArgs e)
        {
            if (e.EventRecord == null) return;
            ConnEvent c;
            try { c = WlanLog.Parse(e.EventRecord); }
            catch { return; }
            finally { e.EventRecord.Dispose(); }

            if (busy)
            {
                // A session is running on the worker thread: connects are its own, hand them over.
                if (c.Id == ConnEvent.Connected || c.Id == ConnEvent.LinkUp) { signalled = c; signal.Set(); }
                else if (c.Id == ConnEvent.ConnectFailed) { connectFailed = true; signal.Set(); }
                return;
            }
            if (Settings.TestIgnoreEvents) return;
            queue.Add(c);
        }

        void Work()
        {
            foreach (ConnEvent c in queue.GetConsumingEnumerable())
            {
                if (stopping) break;
                try { Process(c); }
                catch (Exception ex) { Log.Write("Error: " + ex.Message); busy = false; }
            }
        }

        void Process(ConnEvent c)
        {
            if (c.Id == ConnEvent.Startup) { Startup(); return; }
            if (c.Id == ConnEvent.ManualRetry) { Manual(); return; }
            if (c.Id == ConnEvent.Tick) { Tick(); return; }
            if (c.Id == ConnEvent.BandChange) { ChangeBand(c.Arg); return; }
            if (c.Time <= ignoreUntil) return;
            if (c.Id == ConnEvent.Disconnected) { Publish(Link.Disconnected, Activity.Idle, "", "", 0, ""); return; }
            if (c.Id == ConnEvent.Connected && c.Profile.Length > 0) lock (profiles) profiles[c.Ssid] = c.Profile;
            if (c.Id != ConnEvent.Connected && c.Id != ConnEvent.LinkUp) return;
            // A new connection logs 11005 and, a moment later, 8001 for the same link: look at that pair once.
            // Every 11005 is a link of its own (a roam can follow a connect within a second) and is always looked at.
            if (c.Id == ConnEvent.Connected && lastEvaluatedId == ConnEvent.LinkUp && Math.Abs((c.Time - lastEvaluated).TotalSeconds) < 3) return;
            lastEvaluated = c.Time;
            lastEvaluatedId = c.Id;
            Evaluate(c);
        }

        /// <summary>
        /// Safety net and speed display. The picture normally changes on Windows' link events; this notices a link
        /// that changed without one (the driver logged a newer join than the one we looked at) and reads the speed.
        /// </summary>
        void Tick()
        {
            Status cur = Current;
            if (cur.Link == Link.Unsupported) return;
            NetworkInterface ad = Wlan.FindAdapter(lastConn == null ? null : lastConn.AdapterDescription);
            bool up = ad != null && ad.OperationalStatus == OperationalStatus.Up;
            double now = Wlan.SpeedMbps(ad);
            if (++ticks % 12 == 0 && ad != null) ReadBand(ad);      // someone may have changed it in Device Manager
            if (!up)
            {
                SetSpeed(0);
                if (ad != null && Band.FixedBand > 1) WatchConnect(cur, ad);
                else if (cur.Link != Link.Disconnected || cur.Activity != Activity.Idle) Publish(Link.Disconnected, Activity.Idle, "", "", 0, "");
                return;
            }

            // A 2.4 GHz link of this card cannot be faster than about 574 Mbit/s: a higher speed means the band we show is stale.
            bool suspicious = cur.Link == Link.Disconnected || cur.Link == Link.Unknown || (cur.Link == Link.Low && now > 650);
            if (suspicious || ticks % 3 == 0)
            {
                string ssid = cur.Ssid.Length > 0 ? cur.Ssid : lastConn != null ? lastConn.Ssid : "";
                if (ssid.Length == 0)
                {
                    ConnEvent latest = WlanLog.Latest();
                    if (latest != null && latest.Id != ConnEvent.Disconnected) ssid = latest.Ssid;
                }
                RadioEvent join = ssid.Length > 0 ? DriverLog.LastJoin(Encoding.UTF8.GetBytes(ssid)) : null;
                if (join != null && join.Time > lastJoinHandled.AddSeconds(1) && (DateTime.Now - join.Time).TotalSeconds > 4)
                {
                    ConnEvent c = new ConnEvent();
                    c.Id = ConnEvent.LinkUp;
                    c.Time = join.Time;
                    c.Ssid = ssid;
                    c.AdapterDescription = ad.Description;
                    c.Adapter = Wlan.GuidOf(ad);
                    Evaluate(c);
                    return;
                }
            }
            SetSpeed(now);
            MeasureTraffic(ad);
            if (cur.Link == Link.Low && (cur.Activity == Activity.Idle || cur.Activity == Activity.GaveUp)) MaybeReturn(cur, ad);
        }

        // ---- the band choice: the card limited to one band ------------------------------------------------------

        void ReadBand(NetworkInterface ad)
        {
            BandState now = BandControl.Read(ad);
            if (now.Options.Count == 0) return;          // not readable at the moment (the card is restarting)
            BandState before = Band;
            lock (gate) band = now;
            if (now.Current == before.Current) return;
            BandOption o = now.Selected;
            if (before.Options.Count > 0) Log.Write("Band setting of the Wi-Fi card is now: " + (o == null ? now.Current : o.Text));
            else if (now.FixedBand != 0) Log.Write("The Wi-Fi card is limited to " + o.Text + " (Band menu)");
            lowSsid = ""; returnTries = 0; notInReach = false; nextReturn = DateTime.MaxValue;
            nudges = 0; nextNudge = DateTime.MinValue;
        }

        void ChangeBand(string value)
        {
            NetworkInterface ad = Wlan.FindAdapter(lastConn == null ? null : lastConn.AdapterDescription);
            BandState s = BandControl.Read(ad);
            BandOption o = s.Options.Find(x => x.Value == value);
            if (ad == null || o == null || s.Current == value) return;
            DateTime start = DateTime.Now;
            bool done = false;
            busy = true;
            try
            {
                Log.Write("Band: switching the Wi-Fi card to " + o.Text);
                Publish(Link.Disconnected, Activity.Busy, "", "", 0, "switching to " + o.Text);
                if (BandControl.Start(o))
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    while (!done && sw.ElapsedMilliseconds < 30000 && !stopping)
                    {
                        Thread.Sleep(500);
                        done = BandControl.Read(Wlan.FindAdapter(ad.Description)).Current == value;   // the card is gone while it restarts
                    }
                    // The value is written just before the card is switched off and on: wait until it is back.
                    for (int i = 0; done && i < 30 && !stopping; i++)
                    {
                        Thread.Sleep(500);
                        if (i >= 6 && Wlan.FindAdapter(ad.Description) != null) break;
                    }
                }
            }
            finally
            {
                lastJoinHandled = start;          // a link that came up meanwhile is picked up by the next check
                busy = false;
            }
            NetworkInterface after = Wlan.FindAdapter(ad.Description);
            if (after != null) ReadBand(after);
            if (!done) Log.Write("Band: the setting did not change (is the one-time setup still in place?)");
            Publish(Link.Disconnected, Activity.Idle, "", "", 0, done ? "" : "The band could not be changed");
        }

        /// <summary>
        /// One band only, no link. There is no 2.4 GHz to fall back to, so Windows repeats the handshake until it gets
        /// through. Measured on 6 GHz: restarting the attempt made it slower (median 48 s against 19 s), so this only
        /// shows what is going on, and asks Windows to connect again once it has given up.
        /// </summary>
        void WatchConnect(Status cur, NetworkInterface ad)
        {
            string ssid = lastConn != null ? lastConn.Ssid : "";
            BandOption chosen = Band.Selected;
            if (ssid.Length == 0 || chosen == null)
            {
                if (cur.Link != Link.Disconnected || cur.Activity != Activity.Idle) Publish(Link.Disconnected, Activity.Idle, "", "", 0, "");
                return;
            }
            List<RadioEvent> seen = DriverLog.Read(DateTime.Now.AddSeconds(-90), Encoding.UTF8.GetBytes(ssid));
            RadioEvent lastJoin = seen.LastOrDefault(x => x.IsJoin);
            if (lastJoin != null && (DateTime.Now - lastJoin.Time).TotalSeconds < 12)
            {
                int drops = CountDrops(seen, DateTime.MaxValue);
                string note = "connecting, " + chosen.Text + (drops > 0 ? " (" + drops + " dropped handshake" + (drops == 1 ? ")" : "s)") : "");
                if (cur.Activity != Activity.Busy || cur.Note != note) Publish(Link.Disconnected, Activity.Busy, ssid, "", 0, note);
                return;
            }
            if (cur.Link != Link.Disconnected || cur.Activity != Activity.Idle) Publish(Link.Disconnected, Activity.Idle, "", "", 0, "");

            // Windows is not trying. If its last word on this network was that it gave up (not an attempt somebody
            // cancelled, not a disconnect), and handshakes were dropped before that, ask it to connect again; with
            // growing pauses.
            if (!Settings.Enabled || DateTime.Now < nextNudge) return;
            ConnEvent latest = WlanLog.Latest(true);
            if (latest == null || latest.Id != ConnEvent.ConnectFailed || latest.Reason != ConnEvent.ReasonGaveUp || latest.Ssid != ssid) return;
            if ((DateTime.Now - latest.Time).TotalSeconds < 15) return;
            if (CountDrops(DriverLog.Read(latest.Time.AddSeconds(-90), Encoding.UTF8.GetBytes(ssid)), latest.Time.AddSeconds(2)) == 0) return;
            string profile = ProfileOf(ssid);
            if (profile.Length == 0) return;
            nextNudge = DateTime.Now.AddSeconds(NudgeWaitSeconds[Math.Min(nudges, NudgeWaitSeconds.Length - 1)]);
            nudges++;
            Log.Write(ssid + ": Windows gave up connecting (" + chosen.Text + ") - asking it to connect again");
            Wlan.Connect(Wlan.GuidOf(ad), profile);
        }

        /// <summary>How many of these driver events are dropped handshakes (up to the given time).</summary>
        static int CountDrops(List<RadioEvent> seen, DateTime until)
        {
            List<RadioEvent> joins = seen.Where(x => x.IsJoin).ToList();
            return seen.Count(e => !e.IsJoin && e.Time <= until && joins.Any(j => j.Time <= e.Time && DriverLog.IsHandshakeDrop(e, j.Bssid)));
        }

        // ---- going back to the high band after a roam (not a dropped handshake) ---------------------------------

        void RememberHighBand(string ssid, string key, string band)
        {
            lock (highBandKnown) highBandKnown[ssid] = band;
            Settings.SetHighBandSeen(key, band);
            lowSsid = "";
            returnTries = 0;
            notInReach = false;
            nextReturn = DateTime.MaxValue;
        }

        /// <summary>Called for every 2.4 GHz link we look at. A fresh stay on 2.4 GHz starts the clock for the first try.</summary>
        void NoteLowBand(string ssid, DateTime since)
        {
            if (lowSsid == ssid) return;          // still the same stay (also after our own unsuccessful tries)
            lowSsid = ssid;
            returnTries = 0;
            notInReach = false;
            // On 2.4 GHz this long (and not after a dropped handshake) before the first try to go back.
            nextReturn = since.AddMilliseconds(Settings.Tuning("ReturnDelayMs", 30000));
        }

        /// <summary>"5 GHz" or "6 GHz" when this card has joined the network on that band before, else the fallback text.</summary>
        string HighBandOf(string ssid, string key, string fallback)
        {
            lock (highBandKnown)
            {
                string band;
                if (highBandKnown.TryGetValue(ssid, out band)) return band.Length > 0 ? band : fallback;
                DateTime seen = Settings.GetHighBandSeen(key, out band);
                if (band.Length == 0 || (DateTime.Now - seen).TotalDays > 30)
                    band = DriverLog.HighBandJoinSince(Encoding.UTF8.GetBytes(ssid), DateTime.Now.AddDays(-7));   // first run: ask the driver log
                highBandKnown[ssid] = band;
                return band.Length > 0 ? band : fallback;
            }
        }

        void MeasureTraffic(NetworkInterface ad)
        {
            try
            {
                IPv4InterfaceStatistics st = ad.GetIPv4Statistics();
                long bytes = st.BytesReceived + st.BytesSent;
                DateTime at = DateTime.Now;
                double seconds = (at - lastBytesAt).TotalSeconds;
                trafficKbps = lastBytes >= 0 && seconds > 0.5 && bytes >= lastBytes ? (bytes - lastBytes) * 8 / 1000.0 / seconds : 0;
                lastBytes = bytes;
                lastBytesAt = at;
            }
            catch { trafficKbps = 0; }
        }

        void MaybeReturn(Status cur, NetworkInterface ad)
        {
            if (!Settings.Enabled || !Settings.ReturnToHighBand || DateTime.Now < nextReturn || cur.Ssid.Length == 0 || cur.Ssid != lowSsid) return;
            if (Band.FixedBand != 0) return;
            byte[] ssid = Encoding.UTF8.GetBytes(cur.Ssid);
            string key = Hex(ssid);
            string band = HighBandOf(cur.Ssid, key, "");
            if (band.Length == 0) { nextReturn = DateTime.MaxValue; return; }                   // no faster band known for this network
            DateTime paused = Settings.GetPausedUntil(key);
            if (DateTime.Now < paused) { nextReturn = paused; return; }
            // Wait for a quiet moment, but not for ever; unless the faster band was out of reach at the last try:
            // then a reconnect is likely to gain nothing, and it never interrupts a call, stream or download.
            if (trafficKbps > HeavyTrafficKbps && (notInReach || (DateTime.Now - nextReturn).TotalMinutes < HeavyTrafficMaxWaitMinutes)) return;
            lock (sessions)
            {
                sessions.RemoveAll(t => (DateTime.Now - t).TotalMinutes > 10);
                if (sessions.Count >= MaxSessionsPer10Min) { nextReturn = sessions.Min().AddMinutes(10).AddSeconds(5); return; }
            }
            ConnEvent c = new ConnEvent();
            c.Id = ConnEvent.LinkUp;
            c.Time = DateTime.Now;
            c.Ssid = cur.Ssid;
            c.AdapterDescription = ad.Description;
            c.Adapter = Wlan.GuidOf(ad);
            c.Profile = ProfileOf(cur.Ssid);
            RunSession(c, ssid, key, band, SessionKind.Return);
        }

        void SetSpeed(double mbps)
        {
            if (Math.Abs(mbps - speed) < 0.05) return;
            speed = mbps;
            Action<double> h = SpeedChanged;
            if (h != null) { try { h(mbps); } catch { } }
        }

        void ReadSpeed()
        {
            SetSpeed(Wlan.SpeedMbps(Wlan.FindAdapter(lastConn == null ? null : lastConn.AdapterDescription)));
        }

        string ProfileOf(string ssid)
        {
            lock (profiles)
            {
                string p;
                if (!profiles.TryGetValue(ssid, out p)) { p = WlanLog.FindProfile(ssid); profiles[ssid] = p; }
                return p;
            }
        }

        void Startup()
        {
            NetworkInterface ad = Wlan.FindAdapter(null);
            if (!Wlan.IsSupported(ad))
            {
                string why = ad == null ? "No Wi-Fi adapter found" : "Not a MediaTek adapter: " + ad.Description;
                Log.Write("Idle: " + why);
                Publish(Link.Unsupported, Activity.Idle, "", "", 0, why);
                return;
            }
            CardInfo card = Wlan.Card();
            Log.Write("Started " + AppInfo.Version + " on " + ad.Description + (card.ChipLine.Length > 0 ? " (" + card.ChipLine + ")" : ""));
            ReadBand(ad);
            if (ad.OperationalStatus != OperationalStatus.Up) { Publish(Link.Disconnected, Activity.Idle, "", "", 0, ""); return; }
            // Whatever brought the current link up may have happened before we were started (boot, sign-in). If the
            // driver log shows that this link is a fallback after a dropped handshake, it is still ours to repair.
            ConnEvent c = WlanLog.Latest();
            if (c == null || c.Id == ConnEvent.Disconnected) { Publish(Link.Unknown, Activity.Idle, "", "", 0, ""); return; }
            lastEvaluated = c.Time;
            Evaluate(c);
        }

        void Evaluate(ConnEvent c)
        {
            NetworkInterface ad = Wlan.FindAdapter(c.AdapterDescription);
            if (!Wlan.IsSupported(ad))
            {
                Publish(Link.Unsupported, Activity.Idle, c.Ssid, "", 0, ad == null ? "No Wi-Fi adapter found" : "Not a MediaTek adapter: " + ad.Description);
                return;
            }
            if (c.Adapter == Guid.Empty) c.Adapter = Wlan.GuidOf(ad);
            if (c.Profile.Length == 0) c.Profile = ProfileOf(c.Ssid);
            lastConn = c;
            Thread.Sleep(300);   // let the driver finish writing its events

            byte[] ssid = Encoding.UTF8.GetBytes(c.Ssid);
            List<RadioEvent> events = DriverLog.Read(c.Time.AddSeconds(-25), ssid);
            RadioEvent last = events.LastOrDefault(x => x.IsJoin);
            if (last == null) { Publish(Link.Unknown, Activity.Idle, c.Ssid, "", 0, "Connected; the driver log shows no band"); ReadSpeed(); return; }
            lastJoinHandled = last.Time;
            string key = Hex(ssid);
            nudges = 0; nextNudge = DateTime.MinValue;
            if (Band.FixedBand != 0)
            {
                // The card is limited to one band on the user's word: show where it is, never move it.
                if (last.HighBand) RememberHighBand(c.Ssid, key, BandName(last));
                Publish(last.HighBand ? Link.High : Link.Low, Activity.Idle, c.Ssid, BandName(last), 0, "");
                ReadSpeed();
                return;
            }
            if (last.HighBand)
            {
                RememberHighBand(c.Ssid, key, BandName(last));
                Publish(Link.High, Activity.Idle, c.Ssid, BandName(last), 0, "");
                ReadSpeed();
                return;
            }
            NoteLowBand(c.Ssid, last.Time);

            RadioEvent dropped = Settings.TestSkipDropRepair ? null : FindDroppedJoin(events, last);
            if (dropped == null) { Publish(Link.Low, Activity.Idle, c.Ssid, BandName(last), 0, ""); ReadSpeed(); return; }

            string band = BandName(dropped);
            if (!Settings.Enabled)
            {
                Log.Write(c.Ssid + ": " + band + " handshake was dropped, automatic retries are switched off");
                Publish(Link.Low, Activity.Idle, c.Ssid, BandName(last), 0, "The " + band + " handshake was dropped; retries are off");
                return;
            }
            DateTime until = Settings.GetPausedUntil(key);
            if (DateTime.Now < until)
            {
                Log.Write(c.Ssid + ": " + band + " handshake was dropped again, retries for this network are paused until " + until.ToString("yyyy-MM-dd HH:mm"));
                Publish(Link.Low, Activity.Idle, c.Ssid, BandName(last), 0, "Retries paused here until " + until.ToString("HH:mm"));
                return;
            }
            lock (sessions)
            {
                sessions.RemoveAll(t => (DateTime.Now - t).TotalMinutes > 10);
                if (sessions.Count >= MaxSessionsPer10Min)
                {
                    Log.Write(c.Ssid + ": too many retry sessions in 10 minutes, leaving it");
                    Publish(Link.Low, Activity.Idle, c.Ssid, BandName(last), 0, "Too many retries in 10 minutes; waiting");
                    return;
                }
            }
            Settings.Drops = Settings.Drops + 1;
            RunSession(c, ssid, key, band, SessionKind.Drop);
        }

        /// <summary>The high-band join whose handshake the driver dropped, if the sequence then ended on 2.4 GHz.</summary>
        static RadioEvent FindDroppedJoin(List<RadioEvent> events, RadioEvent last)
        {
            foreach (RadioEvent j in events)
            {
                if (!j.IsJoin || !j.HighBand || j.Time > last.Time || (last.Time - j.Time).TotalSeconds > 25) continue;   // same connect sequence only
                foreach (RadioEvent e in events)
                    if (!e.IsJoin && e.Time >= j.Time && e.Time <= last.Time && DriverLog.IsHandshakeDrop(e, j.Bssid)) return j;
            }
            return null;
        }

        void Manual()
        {
            ConnEvent c = lastConn ?? WlanLog.Latest();
            NetworkInterface ad = Wlan.FindAdapter(c == null ? null : c.AdapterDescription);
            if (c == null || c.Id == ConnEvent.Disconnected || ad == null || ad.OperationalStatus != OperationalStatus.Up) return;
            if (Band.FixedBand != 0) return;       // one band only: there is nothing to move to
            if (c.Adapter == Guid.Empty) c.Adapter = Wlan.GuidOf(ad);
            if (c.Profile.Length == 0) c.Profile = ProfileOf(c.Ssid);
            byte[] ssid = Encoding.UTF8.GetBytes(c.Ssid);
            RunSession(c, ssid, Hex(ssid), HighBandOf(c.Ssid, Hex(ssid), "5 GHz"), SessionKind.Manual);
        }

        void RunSession(ConnEvent c, byte[] ssid, string key, string band, SessionKind kind)
        {
            busy = true;
            lock (sessions) sessions.Add(DateTime.Now);
            Stopwatch sw = Stopwatch.StartNew();
            bool ok = false, connected = true, offered = true;
            int tries = 0;
            string endBand = band;
            string why = kind == SessionKind.Drop ? band + " handshake was dropped by the driver, fell back to 2.4 GHz"
                       : kind == SessionKind.Return ? "on 2.4 GHz although " + band + " is known here"
                       : "manual retry";
            Log.Write(c.Ssid + ": " + why + " - reconnecting");
            try
            {
                int settleMs = Settings.Tuning("SettleMs", 2000), pauseMs = Settings.Tuning("PauseMs", 3000);
                DateTime linkUp = kind == SessionKind.Drop ? c.Time : DateTime.MinValue;     // when the 2.4 GHz link we are on came up
                for (int i = 1; i <= MaxTries && !stopping; i++)
                {
                    tries = i;
                    Publish(Link.Low, i == 1 && kind == SessionKind.Drop ? Activity.Drop : Activity.Retrying, c.Ssid, "2.4 GHz", i, "");
                    // Measured: when the disconnect follows the fallback connect within half a second, the next 5 GHz
                    // attempt fails almost every time. A couple of seconds on the 2.4 GHz link first avoids that.
                    int wait = settleMs - (int)Math.Min(int.MaxValue, (DateTime.Now - linkUp).TotalMilliseconds);
                    if (wait > 0) Thread.Sleep(wait);

                    // The explicit disconnect matters: without it Windows skips the BSS that just failed.
                    Wlan.Disconnect(c.Adapter);
                    connected = false;
                    Publish(Link.Low, Activity.Retrying, c.Ssid, "2.4 GHz", i, "");
                    Thread.Sleep(pauseMs);

                    DateTime t0 = DateTime.Now;
                    signalled = null; connectFailed = false; signal.Reset();
                    if (Wlan.Connect(c.Adapter, c.Profile) != 0) { Thread.Sleep(2000); Wlan.Connect(c.Adapter, c.Profile); }
                    connected = WaitConnected(t0, 20000);
                    if (!connected) break;
                    // Count the settle time from when the link really came up (the event's own time stamp), not from when
                    // we were told: the next disconnect has to come about two seconds after the link, not later.
                    ConnEvent up = signalled;
                    linkUp = up != null && up.Time >= t0.AddSeconds(-1) ? up.Time : DateTime.Now;

                    Thread.Sleep(VerifyMs);
                    List<RadioEvent> seen = DriverLog.Read(t0.AddSeconds(-1), ssid);
                    List<RadioEvent> joins = seen.Where(x => x.IsJoin).ToList();
                    RadioEvent last = joins.LastOrDefault();
                    if (last != null && last.HighBand) { ok = true; endBand = BandName(last); break; }
                    // A real try at the faster band shows as a join whose handshake was dropped. If there was none, the band
                    // is not in reach now (a join that another mesh node refuses at once does not count): more tries will not help.
                    bool tried = joins.Any(j => j.HighBand && seen.Any(e => !e.IsJoin && e.Time >= j.Time && DriverLog.IsHandshakeDrop(e, j.Bssid)));
                    if (!tried) { offered = false; break; }
                }
            }
            finally
            {
                if (!connected)
                {
                    // Never leave the profile disconnected: after WlanDisconnect Windows will not reconnect by itself.
                    DateTime t0 = DateTime.Now;
                    signalled = null; connectFailed = false; signal.Reset();
                    Wlan.Connect(c.Adapter, c.Profile);
                    connected = WaitConnected(t0, 25000);
                }
                ignoreUntil = DateTime.Now.AddMilliseconds(800);
                lastJoinHandled = DateTime.Now;      // every join up to here was ours
                busy = false;
            }

            string secs = sw.Elapsed.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s";
            string n = tries + (tries == 1 ? " reconnect" : " reconnects");
            if (ok)
            {
                if (kind == SessionKind.Drop) Settings.Recovered = Settings.Recovered + 1;
                Settings.SetFailStreak(key, 0);
                RememberHighBand(c.Ssid, key, endBand);
                Log.Write(c.Ssid + ": on " + endBand + " after " + n + ", " + secs);
                Publish(Link.High, Activity.Success, c.Ssid, endBand, tries, "Back on " + endBand + " after " + n + " (" + secs + ")");
            }
            else
            {
                // Try again later, with growing pauses, for as long as we stay on 2.4 GHz of this network.
                int minutes = ReturnBackoffMinutes[Math.Min(returnTries, ReturnBackoffMinutes.Length - 1)];
                returnTries++;
                notInReach = !offered;
                lowSsid = c.Ssid;
                nextReturn = DateTime.Now.AddMinutes(minutes);
                string next = Settings.ReturnToHighBand ? "; next try at " + nextReturn.ToString("HH:mm") : "";

                string result = offered ? "still not on " + band + " after " + n : band + " was not in reach (Windows did not try it)";
                Log.Write(c.Ssid + ": " + result + ", " + secs + " (connected: " + connected + ")" + next);
                string note = (offered ? "Still on 2.4 GHz after " + n : band + " is not in reach at the moment") + next;
                if (kind == SessionKind.Drop && offered)
                {
                    int streak = Settings.GetFailStreak(key) + 1;
                    if (streak >= FailSessionsBeforePause)
                    {
                        Settings.SetPausedUntil(key, DateTime.Now.AddHours(PauseHours));
                        streak = 0;
                        Log.Write(c.Ssid + ": " + FailSessionsBeforePause + " sessions in a row without success, pausing retries for this network for " + PauseHours + " h");
                        note = "Still on 2.4 GHz after " + n + "; retries paused here for " + PauseHours + " h";
                    }
                    Settings.SetFailStreak(key, streak);
                }
                // Only a failed repair of a dropped handshake, or a failed manual retry, is worth a notification.
                Activity end = kind == SessionKind.Return || !offered ? Activity.Idle : Activity.GaveUp;
                Publish(connected ? Link.Low : Link.Disconnected, end, c.Ssid, connected ? "2.4 GHz" : "", tries, note);
            }
            ReadSpeed();
        }

        bool WaitConnected(DateTime t0, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                signal.WaitOne(Math.Max(1, timeoutMs - (int)sw.ElapsedMilliseconds));
                ConnEvent s = signalled;
                if (s != null && s.Time >= t0.AddSeconds(-1)) return true;
                if (connectFailed) return false;
            }
            return false;
        }

        static string BandName(RadioEvent e)
        {
            if (e == null) return "";
            return e.Band == 3 ? "6 GHz" : e.HighBand ? "5 GHz" : "2.4 GHz";
        }

        static string Hex(byte[] b)
        {
            StringBuilder sb = new StringBuilder(b.Length * 2);
            foreach (byte x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }

        void Publish(Link link, Activity activity, string ssid, string band, int attempt, string note)
        {
            Status s = new Status();
            s.Link = link; s.Activity = activity; s.Ssid = ssid ?? ""; s.Band = band ?? ""; s.Try = attempt; s.Note = note ?? "";
            lock (gate) current = s;
            Raise(s.Clone());
        }

        void Raise(Status s)
        {
            Action<Status> h = Changed;
            if (h != null) { try { h(s); } catch { } }
        }

        public void Dispose()
        {
            stopping = true;
            try { if (watchdog != null) watchdog.Dispose(); } catch { }
            try { if (watcher != null) { watcher.Enabled = false; watcher.Dispose(); } } catch { }
            // If a session is between disconnect and connect, let it finish so the laptop is not left offline.
            Stopwatch sw = Stopwatch.StartNew();
            while (busy && sw.ElapsedMilliseconds < 40000) Thread.Sleep(100);
            try { queue.CompleteAdding(); } catch { }
        }
    }
}
