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
        /// Reband.exe /export-icon F  developer: write the application icon
        /// Reband.exe /export-frames D  developer: write PNGs of all tray frames
        /// Reband.exe /export-setup F   developer: write a picture of the setup window
        /// </summary>
        [STAThread]
        static int Main(string[] args)
        {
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
