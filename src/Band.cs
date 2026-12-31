using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Net.NetworkInformation;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Reband
{
    /// <summary>One value of the driver's "Band Selection" setting.</summary>
    class BandOption
    {
        public string Value = "";        // what the driver stores, for example "2"
        public string DriverText = "";   // what the driver calls it, for example "3. 5G Only"
        public int Band = -1;            // 0 = all bands, 1 = 2.4 GHz, 2 = 5 GHz, 3 = 6 GHz, -1 = not understood

        public string Text
        {
            get
            {
                switch (Band)
                {
                    case 0: return "Automatic (all bands)";
                    case 1: return "2.4 GHz only";
                    case 2: return "5 GHz only";
                    case 3: return "6 GHz only";
                    default: return DriverText;
                }
            }
        }
    }

    /// <summary>The driver's band setting as it is now, and the values it offers.</summary>
    class BandState
    {
        public string Current = "";
        public List<BandOption> Options = new List<BandOption>();

        public BandOption Selected { get { return Options.Find(o => o.Value == Current); } }

        /// <summary>0 when the card may use every band, else the one band it is limited to (1 = 2.4, 2 = 5, 3 = 6 GHz).</summary>
        public int FixedBand
        {
            get { BandOption o = Selected; return o == null || o.Band < 0 ? 0 : o.Band; }
        }

        /// <summary>The driver has the setting, with an "all bands" value and at least one single band.</summary>
        public bool Supported { get { return Options.Exists(o => o.Band == 0) && Options.Exists(o => o.Band > 0); } }
    }

    /// <summary>
    /// The band choice. Windows offers no way to connect to one band of a network (a request for specific access
    /// points is ignored), so the only handle is the driver's own "Band Selection" setting. It belongs to the Wi-Fi
    /// card, not to a network, and changing it needs administrator rights and restarts the card.
    ///
    /// To change it without a prompt each time, a one-time setup (one administrator confirmation) copies this
    /// program to Program Files, where only administrators can change it, and registers one scheduled task per
    /// value, each running that copy with full rights and a fixed argument. The tray app only starts a task.
    /// The copy does one thing: it writes one of the driver's own values and restarts the card.
    /// </summary>
    static class BandControl
    {
        const string ClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";
        const string Keyword = "BandSelection";
        const string TaskPrefix = "Reband band ";
        const string HelperName = "RebandHelper.exe";

        static string HelperDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), AppInfo.Name); } }
        static string HelperExe { get { return Path.Combine(HelperDir, HelperName); } }

        // ---- reading: works for a standard user ----------------------------------------------------------------

        /// <summary>The name of the adapter's key under the network class key ("0002"), or null.</summary>
        static string FindAdapterKey(Guid adapter)
        {
            try
            {
                using (RegistryKey cls = Registry.LocalMachine.OpenSubKey(ClassKey))
                {
                    if (cls == null) return null;
                    foreach (string name in cls.GetSubKeyNames())
                    {
                        int index;
                        if (name.Length != 4 || !int.TryParse(name, out index)) continue;
                        try
                        {
                            using (RegistryKey k = cls.OpenSubKey(name))
                            {
                                Guid g;
                                string id = k == null ? null : k.GetValue("NetCfgInstanceId") as string;
                                if (id != null && Guid.TryParse(id, out g) && g == adapter) return name;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return null;
        }

        public static BandState Read(NetworkInterface adapter)
        {
            BandState s = new BandState();
            try
            {
                string name = adapter == null ? null : FindAdapterKey(Wlan.GuidOf(adapter));
                if (name == null) return s;
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(ClassKey + "\\" + name))
                using (RegistryKey p = k == null ? null : k.OpenSubKey(@"Ndi\Params\" + Keyword))
                using (RegistryKey e = p == null ? null : p.OpenSubKey("Enum"))
                {
                    if (e == null) return s;
                    foreach (string value in e.GetValueNames())
                    {
                        BandOption o = new BandOption();
                        o.Value = value;
                        o.DriverText = Convert.ToString(e.GetValue(value)) ?? "";
                        o.Band = BandOf(o.DriverText);
                        s.Options.Add(o);
                    }
                    s.Options.Sort((a, b) => string.CompareOrdinal(a.Value, b.Value));
                    s.Current = Convert.ToString(k.GetValue(Keyword) ?? p.GetValue("default") ?? "") ?? "";
                }
            }
            catch { }
            return s;
        }

        /// <summary>"1. All Band", "2. 2.4G Only", "3. 5G Only", "4. 6G Only": read the band from the driver's own text.</summary>
        static int BandOf(string text)
        {
            string t = text.ToUpperInvariant().Replace(" ", "");
            if (t.Contains("ALL")) return 0;
            if (t.Contains("2.4G")) return 1;
            if (t.Contains("6G")) return 3;
            if (t.Contains("5G")) return 2;
            return -1;
        }

        // ---- the tray app's side -------------------------------------------------------------------------------

        /// <summary>The one-time setup was done: the protected copy and a task for every value exist.</summary>
        public static bool HelperReady(BandState s)
        {
            if (!File.Exists(HelperExe)) return false;
            foreach (BandOption o in s.Options)
                if (o.Band >= 0 && Autostart.Schtasks("/Query /TN \"" + TaskPrefix + o.Value + "\"") != 0) return false;
            return true;
        }

        public static bool HelperPresent { get { return Directory.Exists(HelperDir); } }

        /// <summary>Starts the setup with administrator rights (Windows asks for confirmation). False when it was declined or failed.</summary>
        public static bool RunElevated(string command)
        {
            try
            {
                string sid = WindowsIdentity.GetCurrent().User.Value;
                ProcessStartInfo psi = new ProcessStartInfo(AppInfo.ExePath, "/" + command + " " + sid);
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                using (Process p = Process.Start(psi))
                {
                    if (p == null || !p.WaitForExit(90000)) return false;
                    return p.ExitCode == 0;
                }
            }
            catch (Win32Exception) { return false; }      // the prompt was declined
            catch (Exception ex) { Log.Write("Could not start the band setup: " + ex.Message); return false; }
        }

        /// <summary>Asks the task for this value to run. The change itself takes a few seconds: watch <see cref="Read"/>.</summary>
        public static bool Start(BandOption o)
        {
            return Autostart.Schtasks("/Run /TN \"" + TaskPrefix + o.Value + "\"") == 0;
        }

        // ---- the elevated side ---------------------------------------------------------------------------------
        // Nothing here writes into the user's profile (no log lines): a file there could be redirected, and this
        // code runs with full rights. The tray app, which watches the setting, does the logging.

        static bool Elevated
        {
            get { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
        }

        /// <summary>"/bandsetup SID": copy this program to Program Files and register one task per value of the setting.</summary>
        public static int Setup(string[] args)
        {
            if (!Elevated) return 5;
            string sid = WindowsIdentity.GetCurrent().User.Value;
            // The tasks run for the user who signed in. When the confirmation was given with another account's
            // password, that account would own them and they could not be started from the tray.
            if (args.Length < 2 || !string.Equals(args[1], sid, StringComparison.OrdinalIgnoreCase)) return 3;
            NetworkInterface ad = Wlan.FindAdapter(null);
            BandState s = Wlan.IsSupported(ad) ? Read(ad) : new BandState();
            if (!s.Supported) return 2;

            Directory.CreateDirectory(HelperDir);
            File.Copy(AppInfo.ExePath, HelperExe, true);
            int failed = 0;
            foreach (BandOption o in s.Options)
            {
                if (o.Band < 0) continue;
                if (!CreateTask(o, sid)) failed++;
            }
            return failed == 0 ? 0 : 1;
        }

        static bool CreateTask(BandOption o, string sid)
        {
            string file = Path.Combine(Path.GetTempPath(), "reband-task-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                string what = System.Security.SecurityElement.Escape(o.Text);
                string xml =
                    "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                    "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                    "  <RegistrationInfo><Description>Reband: sets the Wi-Fi card's band setting to \"" + what + "\". Reband starts it when you choose that band in its menu.</Description></RegistrationInfo>\r\n" +
                    "  <Principals><Principal id=\"Author\"><UserId>" + sid + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
                    "  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
                    "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><AllowStartOnDemand>true</AllowStartOnDemand><ExecutionTimeLimit>PT2M</ExecutionTimeLimit><Enabled>true</Enabled></Settings>\r\n" +
                    "  <Actions Context=\"Author\"><Exec><Command>" + System.Security.SecurityElement.Escape(HelperExe) + "</Command><Arguments>/band " + System.Security.SecurityElement.Escape(o.Value) + "</Arguments></Exec></Actions>\r\n" +
                    "</Task>\r\n";
                File.WriteAllText(file, xml, Encoding.Unicode);
                return Autostart.Schtasks("/Create /TN \"" + TaskPrefix + o.Value + "\" /XML \"" + file + "\" /F") == 0;
            }
            catch { return false; }
            finally { try { File.Delete(file); } catch { } }
        }

        /// <summary>"/band VALUE", started by a task with full rights: write the value and restart the card.</summary>
        public static int Apply(string[] args)
        {
            if (!Elevated || args.Length < 2) return 5;
            NetworkInterface ad = Wlan.FindAdapter(null);
            if (!Wlan.IsSupported(ad)) return 2;
            BandState s = Read(ad);
            BandOption o = s.Options.Find(x => x.Value == args[1] && x.Band >= 0);    // only values the driver itself lists
            if (o == null) return 3;
            if (s.Current == o.Value) return 0;
            return Write(ad, o.Value);
        }

        static int Write(NetworkInterface ad, string value)
        {
            Guid guid = Wlan.GuidOf(ad);
            string name = FindAdapterKey(guid);
            if (name == null) return 4;
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(ClassKey + "\\" + name, true))
            {
                if (k == null) return 4;
                k.SetValue(Keyword, value, RegistryValueKind.String);
            }
            // The driver reads the value when the card starts: switch the card off and on.
            using (ManagementObjectSearcher search = new ManagementObjectSearcher("SELECT * FROM Win32_NetworkAdapter WHERE GUID='" + guid.ToString("B").ToUpperInvariant() + "'"))
            {
                foreach (ManagementObject card in search.Get())
                {
                    using (card)
                    {
                        card.InvokeMethod("Disable", null);
                        Thread.Sleep(1500);
                        object r = card.InvokeMethod("Enable", null);
                        return Convert.ToInt32(r) == 0 ? 0 : 6;
                    }
                }
            }
            return 7;
        }

        /// <summary>"/bandremove": back to all bands, then remove the tasks and the copy in Program Files.</summary>
        public static int Remove()
        {
            if (!Elevated) return 5;
            try
            {
                NetworkInterface ad = Wlan.FindAdapter(null);
                BandState s = Read(ad);
                BandOption all = s.Options.Find(o => o.Band == 0);
                if (all != null && s.Current != all.Value && Wlan.IsSupported(ad)) Write(ad, all.Value);
                foreach (BandOption o in s.Options) Autostart.Schtasks("/Delete /TN \"" + TaskPrefix + o.Value + "\" /F");
            }
            catch { }
            for (int i = 0; i < 10; i++) Autostart.Schtasks("/Delete /TN \"" + TaskPrefix + i + "\" /F");   // whatever an earlier driver listed
            try { if (Directory.Exists(HelperDir)) Directory.Delete(HelperDir, true); } catch { }
            return Directory.Exists(HelperDir) ? 1 : 0;
        }
    }
}
