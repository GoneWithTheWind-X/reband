using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Xml;

namespace Reband
{
    /// <summary>A Wi-Fi connection event from the Windows WLAN AutoConfig log.</summary>
    class ConnEvent
    {
        public const int Connected = 8001, ConnectFailed = 8002, Disconnected = 8003;
        public const int LinkUp = 11005;                        // "wireless security succeeded": also logged on roams and on resume
        public const int Startup = -1, ManualRetry = -2, Tick = -3, BandChange = -4;   // internal work items, not Windows event ids

        public int Id;
        public DateTime Time;
        public string Ssid = "";
        public string Profile = "";
        public string AdapterDescription = "";
        public Guid Adapter = Guid.Empty;
        public string Arg = "";          // internal work items only
        public int Reason;               // 8002 only: Windows' reason code

        /// <summary>Windows gave up on a network it could see ("The specific network is not available"); a cancelled attempt has another code.</summary>
        public const int ReasonGaveUp = 163851;
    }

    /// <summary>Reads Microsoft-Windows-WLAN-AutoConfig/Operational. Readable by a standard user, and it works with
    /// Windows location services off (unlike the WLAN query APIs).</summary>
    static class WlanLog
    {
        public const string Channel = "Microsoft-Windows-WLAN-AutoConfig/Operational";
        // 8001 (connected) is only logged for a new connection. After sleep, hibernate or a fast-startup boot Windows
        // resumes the old one and logs just 11005, and so does a roam between access points: watch both.
        public const string Query = "*[System[(EventID=8001 or EventID=8002 or EventID=8003 or EventID=11005)]]";

        public static ConnEvent Parse(EventRecord record)
        {
            ConnEvent c = new ConnEvent();
            c.Id = record.Id;
            c.Time = record.TimeCreated.HasValue ? record.TimeCreated.Value : DateTime.Now;
            XmlDocument doc = new XmlDocument();
            doc.LoadXml(record.ToXml());
            foreach (XmlNode n in doc.GetElementsByTagName("Data"))
            {
                XmlAttribute a = n.Attributes == null ? null : n.Attributes["Name"];
                if (a == null) continue;
                string v = n.InnerText ?? "";
                Guid g;
                switch (a.Value)
                {
                    case "SSID": c.Ssid = v; break;
                    case "ProfileName": c.Profile = v; break;
                    case "ReasonCode": int.TryParse(v, out c.Reason); break;
                    case "InterfaceDescription": case "Adapter": c.AdapterDescription = v; break;
                    case "InterfaceGuid": case "DeviceGuid": if (Guid.TryParse(v, out g)) c.Adapter = g; break;
                }
            }
            return c;
        }

        /// <summary>The most recent link-up or disconnected event, or null.</summary>
        public static ConnEvent Latest() { return Latest(false); }

        /// <summary>The same, and with <paramref name="withFailures"/> also "could not connect" (8002).</summary>
        public static ConnEvent Latest(bool withFailures)
        {
            try
            {
                EventLogQuery q = new EventLogQuery(Channel, PathType.LogName, withFailures ? Query : "*[System[(EventID=8001 or EventID=8003 or EventID=11005)]]");
                q.ReverseDirection = true;
                using (EventLogReader reader = new EventLogReader(q))
                using (EventRecord r = reader.ReadEvent())
                    return r == null ? null : Parse(r);
            }
            catch { return null; }
        }

        /// <summary>The saved profile Windows last used for this network (11005 does not name it). Usually the SSID itself.</summary>
        public static string FindProfile(string ssid)
        {
            try
            {
                EventLogQuery q = new EventLogQuery(Channel, PathType.LogName, "*[System[(EventID=8001)]]");
                q.ReverseDirection = true;
                using (EventLogReader reader = new EventLogReader(q))
                {
                    for (int i = 0; i < 300; i++)
                    {
                        using (EventRecord r = reader.ReadEvent())
                        {
                            if (r == null) break;
                            ConnEvent c = Parse(r);
                            if (c.Ssid == ssid && c.Profile.Length > 0) return c.Profile;
                        }
                    }
                }
            }
            catch { }
            return ssid;
        }
    }

    /// <summary>One entry of the MediaTek driver's own trail in the System log.</summary>
    class RadioEvent
    {
        public DateTime Time;
        public bool IsJoin;            // event 1030: the driver starts joining a BSS
        public byte[] Bssid;           // joins only
        public int Band;               // joins only: 1 = 2.4 GHz, 2 = 5 GHz, 3 = 6 GHz (as seen in driver 3.4 - 3.7)
        public int Channel;            // joins only
        public byte[] Raw;

        /// <summary>5 GHz or 6 GHz. The band byte decides; the channel is only a cross-check for unknown values.</summary>
        public bool HighBand { get { return Band >= 2 || (Band != 1 && Channel > 14); } }
    }

    /// <summary>
    /// Reads the events the MediaTek Wi-Fi driver ("mtkwlex") writes to the System log:
    ///   1030 = join attempt   ... BSSID(6) band phy channel x ssidLength ssid ...
    ///   1033 = link ended     ... BSSID(6) status(uint32) reason(uint32) ...
    /// Status 13 with reason 104 is what the driver logs when the AP deauthenticates it because the WPA
    /// 4-way handshake never completed - the signature of the bug Reband works around.
    /// The layout is not documented; it was read from drivers 3.4.2.1304, 3.6.0.1441 and 3.7.0.1476.
    /// If a future driver changes it, nothing matches and Reband simply stays idle.
    /// </summary>
    static class DriverLog
    {
        public const string Provider = "mtkwlex";
        const int Join = 1030, LinkEnded = 1033;
        static readonly byte[] HandshakeDrop = { 13, 0, 0, 0, 104, 0, 0, 0 };

        /// <summary>Driver events since the given local time; joins are limited to the given SSID.</summary>
        public static List<RadioEvent> Read(DateTime since, byte[] ssid)
        {
            List<RadioEvent> list = new List<RadioEvent>();
            try
            {
                string xpath = "*[System[Provider[@Name='" + Provider + "'] and (EventID=" + Join + " or EventID=" + LinkEnded + ") and TimeCreated[@SystemTime>='"
                    + since.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ") + "']]]";
                using (EventLogReader reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, xpath)))
                {
                    for (EventRecord r = reader.ReadEvent(); r != null; r = reader.ReadEvent())
                    {
                        using (r)
                        {
                            byte[] raw = Blob(r);
                            if (raw == null) continue;
                            RadioEvent e = new RadioEvent();
                            e.Time = r.TimeCreated.HasValue ? r.TimeCreated.Value : DateTime.Now;
                            e.Raw = raw;
                            if (r.Id == Join)
                            {
                                if (!ParseJoin(raw, ssid, e)) continue;
                                e.IsJoin = true;
                            }
                            list.Add(e);
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        /// <summary>The driver's most recent join for this SSID, however old, or null.</summary>
        public static RadioEvent LastJoin(byte[] ssid)
        {
            try
            {
                EventLogQuery q = new EventLogQuery("System", PathType.LogName, "*[System[Provider[@Name='" + Provider + "'] and (EventID=" + Join + ")]]");
                q.ReverseDirection = true;
                using (EventLogReader reader = new EventLogReader(q))
                {
                    for (int i = 0; i < 40; i++)
                    {
                        using (EventRecord r = reader.ReadEvent())
                        {
                            if (r == null) break;
                            byte[] raw = Blob(r);
                            if (raw == null) continue;
                            RadioEvent e = new RadioEvent();
                            e.Time = r.TimeCreated.HasValue ? r.TimeCreated.Value : DateTime.Now;
                            e.Raw = raw;
                            if (ParseJoin(raw, ssid, e)) { e.IsJoin = true; return e; }
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        /// <summary>The band name of the newest 5/6 GHz join the driver logged for this SSID since the given time, or "".</summary>
        public static string HighBandJoinSince(byte[] ssid, DateTime since)
        {
            try
            {
                string xpath = "*[System[Provider[@Name='" + Provider + "'] and (EventID=" + Join + ") and TimeCreated[@SystemTime>='"
                    + since.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ") + "']]]";
                EventLogQuery q = new EventLogQuery("System", PathType.LogName, xpath);
                q.ReverseDirection = true;
                using (EventLogReader reader = new EventLogReader(q))
                {
                    for (int i = 0; i < 4000; i++)
                    {
                        using (EventRecord r = reader.ReadEvent())
                        {
                            if (r == null) break;
                            byte[] raw = Blob(r);
                            if (raw == null) continue;
                            RadioEvent e = new RadioEvent();
                            if (ParseJoin(raw, ssid, e) && e.HighBand) return e.Band == 3 ? "6 GHz" : "5 GHz";
                        }
                    }
                }
            }
            catch { }
            return "";
        }

        /// <summary>True when the driver logged the dropped-handshake signature for this BSSID.</summary>
        public static bool IsHandshakeDrop(RadioEvent e, byte[] bssid)
        {
            if (e.IsJoin || e.Raw == null || bssid == null) return false;
            byte[] needle = new byte[bssid.Length + HandshakeDrop.Length];
            Buffer.BlockCopy(bssid, 0, needle, 0, bssid.Length);
            Buffer.BlockCopy(HandshakeDrop, 0, needle, bssid.Length, HandshakeDrop.Length);
            return IndexOf(e.Raw, needle) >= 0;
        }

        static byte[] Blob(EventRecord r)
        {
            foreach (EventProperty p in r.Properties)
            {
                byte[] b = p.Value as byte[];
                if (b != null) return b;
            }
            return null;
        }

        static bool ParseJoin(byte[] raw, byte[] ssid, RadioEvent e)
        {
            if (ssid == null || ssid.Length == 0 || ssid.Length > 32) return false;
            // Look for "length byte + SSID bytes"; the fields before it are BSSID(6) band phy channel x.
            byte[] needle = new byte[ssid.Length + 1];
            needle[0] = (byte)ssid.Length;
            Buffer.BlockCopy(ssid, 0, needle, 1, ssid.Length);
            int p = IndexOf(raw, needle);
            if (p < 10) return false;
            int after = p + needle.Length;
            if (ssid.Length < 32 && after < raw.Length && raw[after] != 0) return false;   // a longer SSID that starts the same
            e.Bssid = new byte[6];
            Buffer.BlockCopy(raw, p - 10, e.Bssid, 0, 6);
            e.Band = raw[p - 4];
            e.Channel = raw[p - 2];
            return true;
        }

        static int IndexOf(byte[] haystack, byte[] needle)
        {
            for (int i = 0; i + needle.Length <= haystack.Length; i++)
            {
                int j = 0;
                while (j < needle.Length && haystack[i + j] == needle[j]) j++;
                if (j == needle.Length) return i;
            }
            return -1;
        }
    }
}
