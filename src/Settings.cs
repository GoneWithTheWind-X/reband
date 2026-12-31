using System;
using System.Globalization;
using Microsoft.Win32;

namespace Reband
{
    /// <summary>Per-user settings and counters in HKCU\Software\Reband.</summary>
    static class Settings
    {
        const string KeyPath = @"Software\Reband";

        static int GetInt(string sub, string name, int def)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(sub))
                {
                    if (k == null) return def;
                    object v = k.GetValue(name);
                    return v is int ? (int)v : def;
                }
            }
            catch { return def; }
        }

        static void SetInt(string sub, string name, int value)
        {
            try { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(sub)) k.SetValue(name, value, RegistryValueKind.DWord); }
            catch { }
        }

        /// <summary>Automatic retries on/off.</summary>
        public static bool Enabled
        {
            get { return GetInt(KeyPath, "Enabled", 1) != 0; }
            set { SetInt(KeyPath, "Enabled", value ? 1 : 0); }
        }

        /// <summary>0 = no notifications, 1 = only when a retry session fails, 2 = also on success.</summary>
        public static int Notify
        {
            get { return GetInt(KeyPath, "Notify", 1); }
            set { SetInt(KeyPath, "Notify", value); }
        }

        /// <summary>Ask Windows 11 to keep the tray icon out of the overflow flyout.</summary>
        public static bool AlwaysShow
        {
            get { return GetInt(KeyPath, "AlwaysShow", 1) != 0; }
            set { SetInt(KeyPath, "AlwaysShow", value ? 1 : 0); }
        }

        /// <summary>Which explanations of the Band menu were shown already (bit 0: applies to every network, bit 1: slow connects).</summary>
        public static int BandNotes
        {
            get { return GetInt(KeyPath, "BandNotes", 0); }
            set { SetInt(KeyPath, "BandNotes", value); }
        }

        /// <summary>The band asked for on the command line ("Reband.exe /setband 5"), handed to the running tray app.</summary>
        public static string BandRequest
        {
            get
            {
                try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath)) return k == null ? "" : k.GetValue("BandRequest") as string ?? ""; }
                catch { return ""; }
            }
            set
            {
                try { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath)) k.SetValue("BandRequest", value ?? ""); }
                catch { }
            }
        }

        /// <summary>Also go back to 5 GHz when the laptop ended on 2.4 GHz for another reason than a dropped handshake.</summary>
        public static bool ReturnToHighBand
        {
            get { return GetInt(KeyPath, "ReturnToHighBand", 1) != 0; }
            set { SetInt(KeyPath, "ReturnToHighBand", value ? 1 : 0); }
        }

        public static int Drops
        {
            get { return GetInt(KeyPath, "Drops", 0); }
            set { SetInt(KeyPath, "Drops", value); }
        }

        public static int Recovered
        {
            get { return GetInt(KeyPath, "Recovered", 0); }
            set { SetInt(KeyPath, "Recovered", value); }
        }

        /// <summary>Timing values can be overridden per user in the registry (milliseconds, 300 to 600000).</summary>
        public static int Tuning(string name, int def)
        {
            int v = GetInt(KeyPath, name, def);
            return v < 300 || v > 600000 ? def : v;
        }

        /// <summary>For testing the periodic re-check: when set to 1 in the registry, Windows' link events are ignored.</summary>
        public static bool TestIgnoreEvents { get { return GetInt(KeyPath, "TestIgnoreEvents", 0) != 0; } }

        /// <summary>For testing the return-to-5-GHz logic: when set to 1, a dropped handshake is treated like an ordinary roam.</summary>
        public static bool TestSkipDropRepair { get { return GetInt(KeyPath, "TestSkipDropRepair", 0) != 0; } }

        /// <summary>Set when "Start with Windows" is done with a sign-in task instead of the Run key.</summary>
        public static bool AutostartTask
        {
            get { return GetInt(KeyPath, "AutostartTask", 0) != 0; }
            set { SetInt(KeyPath, "AutostartTask", value ? 1 : 0); }
        }

        // Per-network back-off state, keyed by the hex of the SSID bytes.
        static string Net(string key) { return KeyPath + @"\Networks\" + key; }

        public static int GetFailStreak(string key) { return GetInt(Net(key), "FailStreak", 0); }
        public static void SetFailStreak(string key, int value) { SetInt(Net(key), "FailStreak", value); }

        public static DateTime GetPausedUntil(string key)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Net(key)))
                {
                    if (k == null) return DateTime.MinValue;
                    string s = k.GetValue("PausedUntil") as string;
                    DateTime d;
                    return s != null && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out d) ? d : DateTime.MinValue;
                }
            }
            catch { return DateTime.MinValue; }
        }

        public static void SetPausedUntil(string key, DateTime until)
        {
            try { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Net(key))) k.SetValue("PausedUntil", until.ToString("o", CultureInfo.InvariantCulture)); }
            catch { }
        }

        /// <summary>When this network was last seen on 5 or 6 GHz, and which of the two ("5 GHz", "6 GHz").</summary>
        public static DateTime GetHighBandSeen(string key, out string band)
        {
            band = "";
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Net(key)))
                {
                    if (k == null) return DateTime.MinValue;
                    band = k.GetValue("HighBand") as string ?? "";
                    string s = k.GetValue("HighBandSeen") as string;
                    DateTime d;
                    return s != null && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out d) ? d : DateTime.MinValue;
                }
            }
            catch { return DateTime.MinValue; }
        }

        public static void SetHighBandSeen(string key, string band)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Net(key)))
                {
                    k.SetValue("HighBand", band);
                    k.SetValue("HighBandSeen", DateTime.Now.ToString("o", CultureInfo.InvariantCulture));
                }
            }
            catch { }
        }

        public static void DeleteAll()
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(KeyPath, false); } catch { }
        }
    }
}
