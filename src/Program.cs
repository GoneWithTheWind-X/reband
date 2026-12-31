using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Reband
{
    static class Program
    {
        /// <summary>
        /// Reband.exe                 setup window when started from a download, tray app when started from the install folder
        /// Reband.exe /tray           run the tray app from wherever the .exe is
        /// Reband.exe /install        install for the current user without asking  [/noautostart] [/nolaunch]
        /// Reband.exe /uninstall      remove everything                            [/quiet]
        /// Reband.exe /setband B      ask the running tray app for a band: all, 2.4, 5 or 6 (as in its Band menu)
        /// Reband.exe /bandsetup SID  with administrator rights: one-time setup for the Band menu (helper copy, tasks)
        /// Reband.exe /band VALUE     with administrator rights, started by a task: set the driver's band setting
        /// Reband.exe /bandremove     with administrator rights: all bands again, remove the helper copy and the tasks
        /// Reband.exe /export-icon F  developer: write the application icon
        /// Reband.exe /export-frames D  developer: write PNGs of all tray frames
        /// Reband.exe /export-setup F   developer: write a picture of the setup window
        /// </summary>
        [STAThread]
        static int Main(string[] args)
        {
            string first = args.Length > 0 ? args[0].TrimStart('/', '-').ToLowerInvariant() : "";
            if (first == "band" || first == "bandsetup" || first == "bandremove")
            {
                // These run with full rights: no window, no log file, just an exit code.
                try { return first == "band" ? BandControl.Apply(args) : first == "bandsetup" ? BandControl.Setup(args) : BandControl.Remove(); }
                catch { return 9; }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log.Write("UI error: " + e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Log.Write("Fatal: " + e.ExceptionObject); };

            string command = args.Length > 0 ? args[0].TrimStart('/', '-').ToLowerInvariant() : "";
            try
            {
                switch (command)
                {
                    case "export-icon":
                        IconPainter.WriteAppIcon(args[1]);
                        return 0;
                    case "export-frames":
                        IconPainter.ExportFrames(args[1]);
                        return 0;
                    case "export-setup":
                        SetupForm.ExportPicture(args[1]);
                        return 0;
                    case "install":
                        Installer.Install(!Has(args, "noautostart"), true, !Has(args, "nolaunch"));
                        return 0;
                    case "uninstall":
                        Installer.Uninstall(Has(args, "quiet"));
                        return 0;
                    case "tray":
                        return RunTray();
                    case "setband":
                        return TrayApp.RequestBand(args.Length > 1 ? args[1] : "") ? 0 : 1;
                }

                if (AppInfo.RunningInstalled) return RunTray();

                using (SetupForm setup = new SetupForm())
                {
                    Application.Run(setup);
                    if (setup.Choice == SetupChoice.Install) Installer.Install(setup.StartWithWindows, setup.AlwaysShowIcon, true);
                    else if (setup.Choice == SetupChoice.RunOnce) return RunTray();
                }
                return 0;
            }
            catch (Exception ex)
            {
                Log.Write("Failed (" + command + "): " + ex);
                if (!Has(args, "quiet") && !command.StartsWith("export"))
                    MessageBox.Show(ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        static bool Has(string[] args, string flag)
        {
            return args.Any(a => string.Equals(a.TrimStart('/', '-'), flag, StringComparison.OrdinalIgnoreCase));
        }

        static int RunTray()
        {
            bool first;
            using (Mutex single = new Mutex(true, "Local\\Reband.Tray", out first))
            {
                if (!first) return 0;      // already running for this user
                Application.Run(new TrayApp());
            }
            return 0;
        }
    }
}
