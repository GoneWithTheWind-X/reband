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
    enum Activity { Idle, Drop, Retrying, Success, GaveUp }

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
        const int PauseMs = 3000;                 // between disconnect and connect; the value the fix was measured with
        const int SettleMs = 2000;                // stay on the fallback link this long before the first disconnect (see RunSession)
        const int FailSessionsBeforePause = 3;    // sessions in a row without success on one network ...
        const int PauseHours = 12;                // ... pause automatic retries there for this long
        const int MaxSessionsPer10Min = 6;

        public event Action<Status> Changed;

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
        Status current = new Status();

        public Status Current { get { lock (gate) return current.Clone(); } }
        public bool Busy { get { return busy; } }

        public void Start()
        {
            worker = new Thread(Work);
            worker.IsBackground = true;
            worker.Name = "Reband engine";
            worker.Start();
            ConnEvent init = new ConnEvent();
            init.Id = ConnEvent.Startup;
            queue.Add(init);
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
                if (c.Id == ConnEvent.Connected) { signalled = c; signal.Set(); }
                else if (c.Id == ConnEvent.ConnectFailed) { connectFailed = true; signal.Set(); }
                return;
            }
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
            if (c.Time <= ignoreUntil) return;
            if (c.Id == ConnEvent.Disconnected) { Publish(Link.Disconnected, Activity.Idle, "", "", 0, ""); return; }
            if (c.Id == ConnEvent.Connected) Evaluate(c);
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
            if (ad.OperationalStatus != OperationalStatus.Up) { Publish(Link.Disconnected, Activity.Idle, "", "", 0, ""); return; }
            ConnEvent c = WlanLog.Latest();
            if (c == null || c.Id != ConnEvent.Connected) { Publish(Link.Unknown, Activity.Idle, "", "", 0, ""); return; }
            // A connect that happened just before we started (boot, sign-in) is still ours to fix; an old one is not.
            c.AllowRetry = (DateTime.Now - c.Time).TotalSeconds < 120;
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
            lastConn = c;
            Thread.Sleep(400);   // let the driver finish writing its events

            byte[] ssid = Encoding.UTF8.GetBytes(c.Ssid);
            List<RadioEvent> events = DriverLog.Read(c.Time.AddSeconds(-12), ssid);
            RadioEvent last = events.LastOrDefault(x => x.IsJoin);
            if (last == null) { Publish(Link.Unknown, Activity.Idle, c.Ssid, "", 0, "Connected; the driver log shows no band"); return; }
            if (last.HighBand) { Publish(Link.High, Activity.Idle, c.Ssid, BandName(last), 0, ""); return; }

            RadioEvent dropped = FindDroppedJoin(events, last);
            if (dropped == null) { Publish(Link.Low, Activity.Idle, c.Ssid, BandName(last), 0, ""); return; }

            string key = Hex(ssid);
            string band = BandName(dropped);
            if (!c.AllowRetry) { Publish(Link.Low, Activity.Idle, c.Ssid, BandName(last), 0, "The " + band + " handshake was dropped earlier"); return; }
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
            RunSession(c, ssid, key, band, true);
        }

        /// <summary>The high-band join whose handshake the driver dropped, if the sequence then ended on 2.4 GHz.</summary>
        static RadioEvent FindDroppedJoin(List<RadioEvent> events, RadioEvent last)
        {
            foreach (RadioEvent j in events)
            {
                if (!j.IsJoin || !j.HighBand || j.Time > last.Time) continue;
                foreach (RadioEvent e in events)
                    if (!e.IsJoin && e.Time >= j.Time && e.Time <= last.Time && DriverLog.IsHandshakeDrop(e, j.Bssid)) return j;
            }
            return null;
        }

        void Manual()
        {
            ConnEvent c = lastConn ?? WlanLog.Latest();
            NetworkInterface ad = Wlan.FindAdapter(c == null ? null : c.AdapterDescription);
            if (c == null || c.Id != ConnEvent.Connected || ad == null || ad.OperationalStatus != OperationalStatus.Up || string.IsNullOrEmpty(c.Profile)) return;
            if (c.Adapter == Guid.Empty) c.Adapter = Wlan.GuidOf(ad);
            byte[] ssid = Encoding.UTF8.GetBytes(c.Ssid);
            RunSession(c, ssid, Hex(ssid), "5 GHz", false);
        }

        void RunSession(ConnEvent c, byte[] ssid, string key, string band, bool automatic)
        {
            busy = true;
            lock (sessions) sessions.Add(DateTime.Now);
            Stopwatch sw = Stopwatch.StartNew();
            bool ok = false, connected = true;
            int tries = 0;
            string endBand = band;
            Log.Write(c.Ssid + ": " + (automatic ? band + " handshake was dropped by the driver, fell back to 2.4 GHz" : "manual retry") + " - reconnecting");
            try
            {
                for (int i = 1; i <= MaxTries && !stopping; i++)
                {
                    tries = i;
                    if (i == 1 && automatic)
                    {
                        // Measured: when the first disconnect follows the fallback connect within half a second, the next
                        // 5 GHz attempt fails almost every time. Two seconds on the 2.4 GHz link first avoids that.
                        Publish(Link.Low, Activity.Drop, c.Ssid, "2.4 GHz", i, "");
                        Thread.Sleep(SettleMs);
                    }
                    // The explicit disconnect matters: without it Windows skips the BSS that just failed.
                    Wlan.Disconnect(c.Adapter);
                    connected = false;
                    Publish(Link.Low, Activity.Retrying, c.Ssid, "2.4 GHz", i, "");
                    Thread.Sleep(PauseMs);

                    DateTime t0 = DateTime.Now;
                    signalled = null; connectFailed = false; signal.Reset();
                    if (Wlan.Connect(c.Adapter, c.Profile) != 0) { Thread.Sleep(2000); Wlan.Connect(c.Adapter, c.Profile); }
                    connected = WaitConnected(t0, 20000);
                    if (!connected) break;

                    Thread.Sleep(1500);
                    RadioEvent last = DriverLog.Read(t0.AddSeconds(-1), ssid).LastOrDefault(x => x.IsJoin);
                    if (last != null && last.HighBand) { ok = true; endBand = BandName(last); break; }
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
                ignoreUntil = DateTime.Now.AddMilliseconds(500);
                busy = false;
            }

            string secs = sw.Elapsed.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s";
            string n = tries + (tries == 1 ? " reconnect" : " reconnects");
            if (ok)
            {
                if (automatic) Settings.Recovered = Settings.Recovered + 1;
                Settings.SetFailStreak(key, 0);
                Log.Write(c.Ssid + ": on " + endBand + " after " + n + ", " + secs);
                Publish(Link.High, Activity.Success, c.Ssid, endBand, tries, "Back on " + endBand + " after " + n + " (" + secs + ")");
            }
            else
            {
                Log.Write(c.Ssid + ": still not on " + band + " after " + n + ", " + secs + " (connected: " + connected + ") - leaving it");
                string note = "Still on 2.4 GHz after " + n;
                if (automatic)
                {
                    int streak = Settings.GetFailStreak(key) + 1;
                    if (streak >= FailSessionsBeforePause)
                    {
                        Settings.SetPausedUntil(key, DateTime.Now.AddHours(PauseHours));
                        streak = 0;
                        Log.Write(c.Ssid + ": " + FailSessionsBeforePause + " sessions in a row without success, pausing retries for this network for " + PauseHours + " h");
                        note += "; retries paused here for " + PauseHours + " h";
                    }
                    Settings.SetFailStreak(key, streak);
                }
                Publish(connected ? Link.Low : Link.Disconnected, Activity.GaveUp, c.Ssid, connected ? "2.4 GHz" : "", tries, note);
            }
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
            try { if (watcher != null) { watcher.Enabled = false; watcher.Dispose(); } } catch { }
            // If a session is between disconnect and connect, let it finish so the laptop is not left offline.
            Stopwatch sw = Stopwatch.StartNew();
            while (busy && sw.ElapsedMilliseconds < 40000) Thread.Sleep(100);
            try { queue.CompleteAdding(); } catch { }
        }
    }
}
