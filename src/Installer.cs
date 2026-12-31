using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Reband
{
    /// <summary>
    /// "Start with Windows". Preferred: a per-user task that runs at sign-in, because Windows starts those at once,
    /// while programs in the Run key are held back for many seconds. Where the task cannot be created, the Run key.
    /// </summary>
    static class Autostart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string TaskName = AppInfo.Name;

        public static bool Enabled
        {
            get
            {
                if (Settings.AutostartTask) return true;
                try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(AppInfo.Name) != null; }
                catch { return false; }
            }
        }

        public static void Set(bool on, string exe)
        {
            bool task = on && CreateTask(exe);
            if (!task) Schtasks("/Delete /TN \"" + TaskName + "\" /F");
            Settings.AutostartTask = task;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on && !task) k.SetValue(AppInfo.Name, "\"" + exe + "\" /tray");
                    else k.DeleteValue(AppInfo.Name, false);
                }
            }
            catch { }
        }

        static bool CreateTask(string exe)
        {
            string file = Path.Combine(Path.GetTempPath(), "reband-task-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
                string xml =
                    "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                    "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                    "  <RegistrationInfo><Description>Starts the Reband tray app at sign-in.</Description></RegistrationInfo>\r\n" +
                    "  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + sid + "</UserId></LogonTrigger></Triggers>\r\n" +
                    "  <Principals><Principal id=\"Author\"><UserId>" + sid + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>\r\n" +
                    "  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
                    "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>4</Priority><Enabled>true</Enabled></Settings>\r\n" +
                    "  <Actions Context=\"Author\"><Exec><Command>" + System.Security.SecurityElement.Escape(exe) + "</Command><Arguments>/tray</Arguments></Exec></Actions>\r\n" +
                    "</Task>\r\n";
                File.WriteAllText(file, xml, Encoding.Unicode);
                return Schtasks("/Create /TN \"" + TaskName + "\" /XML \"" + file + "\" /F") == 0;
            }
            catch { return false; }
            finally { try { File.Delete(file); } catch { } }
        }

        internal static int Schtasks(string arguments)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments);
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                using (Process p = Process.Start(psi))
                {
                    if (!p.WaitForExit(15000)) return -1;
                    return p.ExitCode;
                }
            }
            catch { return -1; }
        }
    }

    /// <summary>
    /// Windows 11 keeps a per-icon "show in taskbar" switch in HKCU\Control Panel\NotifyIconSettings. This flips the
    /// switch for Reband's own icon - the same thing as Settings > Personalisation > Taskbar > Other system tray icons.
    /// </summary>
    static class TrayPromotion
    {
        const string Root = @"Control Panel\NotifyIconSettings";

        public static bool Set(bool promote)
        {
            bool changed;
            return Set(promote, out changed);
        }

        /// <returns>True when Reband's entry exists (Windows creates it after the icon was shown once).</returns>
        public static bool Set(bool promote, out bool changed)
        {
            changed = false;
            bool found = false;
            try
            {
                string exe = AppInfo.ExePath;
                string tail = "\\" + Path.GetFileName(Path.GetDirectoryName(exe)) + "\\" + Path.GetFileName(exe);
                using (RegistryKey root = Registry.CurrentUser.OpenSubKey(Root, true))
                {
                    if (root == null) return false;
                    foreach (string name in root.GetSubKeyNames())
                    {
                        using (RegistryKey k = root.OpenSubKey(name, true))
                        {
                            string path = k == null ? null : k.GetValue("ExecutablePath") as string;
                            if (path == null || !path.EndsWith(tail, StringComparison.OrdinalIgnoreCase)) continue;
                            found = true;
                            object now = k.GetValue("IsPromoted");
                            int want = promote ? 1 : 0;
                            if (!(now is int) || (int)now != want) { k.SetValue("IsPromoted", want, RegistryValueKind.DWord); changed = true; }
                        }
                    }
                }
            }
            catch { }
            return found;
        }
    }

    /// <summary>Per-user install and uninstall. No administrator rights, no services, nothing outside the user profile.</summary>
    static class Installer
    {
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppInfo.Name;
        const string TrayMutexName = "Local\\Reband.Tray";

        static string StartMenuLink
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppInfo.Name + ".lnk"); }
        }

        public static void Install(bool autostart, bool alwaysShow, bool launch)
        {
            StopRunningCopy();
            string target = AppInfo.InstalledExe;
            Directory.CreateDirectory(AppInfo.InstallDir);
            if (!AppInfo.RunningInstalled)
            {
                for (int i = 0; ; i++)
                {
                    try { File.Copy(AppInfo.ExePath, target, true); break; }
                    catch (IOException) { if (i >= 20) throw; Thread.Sleep(500); }
                }
            }
            CreateShortcut(StartMenuLink, target, "Puts MediaTek Wi-Fi back on 5 GHz after a dropped handshake");
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", AppInfo.Name);
                k.SetValue("DisplayVersion", AppInfo.Version);
                k.SetValue("Publisher", AppInfo.Name + " contributors");
                k.SetValue("DisplayIcon", target);
                k.SetValue("InstallLocation", AppInfo.InstallDir);
                k.SetValue("UninstallString", "\"" + target + "\" /uninstall");
                k.SetValue("QuietUninstallString", "\"" + target + "\" /uninstall /quiet");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("EstimatedSize", (int)(new FileInfo(target).Length / 1024), RegistryValueKind.DWord);
                if (AppInfo.RepoUrl.Length > 0) k.SetValue("URLInfoAbout", AppInfo.RepoUrl);
            }
            Autostart.Set(autostart, target);
            Settings.AlwaysShow = alwaysShow;
            Log.Write("Installed " + AppInfo.Version + " to " + AppInfo.InstallDir);
            if (launch) Process.Start(target, "/tray");
        }

        public static void Uninstall(bool quiet)
        {
            StopRunningCopy();
            // The band helper (Program Files, scheduled tasks) was set up with administrator rights and needs them to go.
            bool helperLeft = BandControl.HelperPresent && !BandControl.RunElevated("bandremove");
            Autostart.Set(false, null);
            try { File.Delete(StartMenuLink); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
            Settings.DeleteAll();
            try { if (Directory.Exists(AppInfo.DataDir)) Directory.Delete(AppInfo.DataDir, true); } catch { }
            if (Directory.Exists(AppInfo.InstallDir))
            {
                // A running .exe cannot delete itself: let cmd remove the folder a moment after we exit.
                ProcessStartInfo cleanup = new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & rmdir /s /q \"" + AppInfo.InstallDir + "\"");
                cleanup.CreateNoWindow = true;
                cleanup.UseShellExecute = false;
                cleanup.WorkingDirectory = Path.GetTempPath();
                try { Process.Start(cleanup); } catch { }
            }
            if (!quiet) MessageBox.Show(AppInfo.Name + " was removed from this computer."
                + (helperLeft ? "\n\nThe band helper was not removed, because that needs an administrator confirmation. Run \"Reband.exe /bandremove\" as administrator, or delete the tasks named \"Reband band ...\" in Task Scheduler and the folder Reband under Program Files." : ""),
                AppInfo.Name, MessageBoxButtons.OK, helperLeft ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }

        /// <summary>Asks a running tray copy to exit and waits for it (it finishes a repair in progress first).</summary>
        static void StopRunningCopy()
        {
            try
            {
                EventWaitHandle exit;
                if (!EventWaitHandle.TryOpenExisting(TrayApp.ExitSignalName, out exit)) return;
                using (exit) exit.Set();
                Stopwatch sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 45000)
                {
                    Mutex m;
                    if (!Mutex.TryOpenExisting(TrayMutexName, out m)) return;
                    m.Dispose();
                    Thread.Sleep(250);
                }
            }
            catch { }
        }

        // ---- Start menu shortcut through the shell's own IShellLink --------------------------------------------

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr findData, uint flags);
            void GetIDList(out IntPtr idList);
            void SetIDList(IntPtr idList);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short hotkey);
            void SetHotkey(short hotkey);
            void GetShowCmd(out int showCmd);
            void SetShowCmd(int showCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder iconPath, int max, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string relativePath, uint reserved);
            void Resolve(IntPtr window, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        static void CreateShortcut(string linkPath, string target, string description)
        {
            try
            {
                IShellLinkW link = (IShellLinkW)new ShellLink();
                link.SetPath(target);
                link.SetWorkingDirectory(Path.GetDirectoryName(target));
                link.SetDescription(description);
                link.SetIconLocation(target, 0);
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(linkPath, false);
                Marshal.ReleaseComObject(link);
            }
            catch (Exception ex) { Log.Write("Start menu shortcut not created: " + ex.Message); }
        }
    }

    enum SetupChoice { Cancel, Install, RunOnce }

    /// <summary>The window you get when you start a downloaded Reband.exe that is not installed yet.</summary>
    sealed class SetupForm : Form
    {
        readonly CheckBox autostart = new CheckBox();
        readonly CheckBox alwaysShow = new CheckBox();
        public SetupChoice Choice = SetupChoice.Cancel;
        public bool StartWithWindows { get { return autostart.Checked; } }
        public bool AlwaysShowIcon { get { return alwaysShow.Checked; } }

        float scale = 1f;
        int S(int designPixels) { return (int)Math.Round(designPixels * scale); }

        public SetupForm()
        {
            Text = AppInfo.Name + " setup";
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.None;       // scaled by hand below: positions follow the screen's DPI like the fonts do
            using (Graphics g = CreateGraphics()) scale = g.DpiX / 96f;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(S(484), S(438));
            BackColor = Color.White;
            using (Bitmap b = IconPainter.Frame("on5", 32)) Icon = IconPainter.ToIcon(b);

            PictureBox picture = new PictureBox();
            picture.Image = IconPainter.Frame("on5", S(64));
            picture.SizeMode = PictureBoxSizeMode.Zoom;
            picture.SetBounds(S(24), S(22), S(64), S(64));

            Label title = new Label();
            title.Text = AppInfo.Name;
            title.Font = new Font("Segoe UI Semibold", 18f);
            title.SetBounds(S(100), S(14), S(360), S(40));

            Label tagline = new Label();
            tagline.Text = "Version " + AppInfo.Version + "  \u00B7  keeps MediaTek MT7922 Wi-Fi on 5 GHz";
            tagline.ForeColor = Color.FromArgb(0x60, 0x68, 0x72);
            tagline.SetBounds(S(104), S(58), S(360), S(22));

            Label body = new Label();
            body.Text = "Reband is made for the MediaTek MT7922 Wi-Fi 6E card (module MT7922A12L, sold by AMD as RZ616). "
                + "When its driver drops the 5 GHz handshake and Windows falls back to 2.4 GHz, Reband reconnects "
                + "until you are back on 5 GHz, and shows what it is doing in the system tray.";
            body.SetBounds(S(24), S(104), S(436), S(76));

            // The card that is actually in this computer.
            CardInfo card = Wlan.Card();
            Panel cardBox = new Panel();
            cardBox.BackColor = Color.FromArgb(0xF3, 0xF5, 0xF8);
            cardBox.SetBounds(S(24), S(186), S(436), S(88));

            Label cardCaption = new Label();
            cardCaption.Text = "Wi-Fi card in this computer";
            cardCaption.ForeColor = Color.FromArgb(0x60, 0x68, 0x72);
            cardCaption.SetBounds(S(12), S(8), S(412), S(18));

            Label cardName = new Label();
            cardName.Text = card.Found ? card.Description : "No Wi-Fi card found";
            cardName.Font = new Font("Segoe UI Semibold", 9f);
            cardName.AutoEllipsis = true;
            cardName.SetBounds(S(12), S(27), S(412), S(20));

            Label cardVerdict = new Label();
            cardVerdict.SetBounds(S(12), S(48), S(412), S(36));
            string chip = card.ChipLine;
            if (!card.Found)
            {
                cardVerdict.Text = "Reband will stay idle on this computer.";
                cardVerdict.ForeColor = Color.FromArgb(0xB3, 0x26, 0x1E);
            }
            else if (card.Tested)
            {
                cardVerdict.Text = chip + ". This is the card Reband was built and tested for.";
                cardVerdict.ForeColor = Color.FromArgb(0x16, 0x7C, 0x42);
            }
            else if (card.MediaTek)
            {
                cardVerdict.Text = (chip.Length > 0 ? chip + ". " : "") + "Same driver family as the MT7922, but not tested. Reband acts only if this driver logs the same failure.";
                cardVerdict.ForeColor = Color.FromArgb(0x9A, 0x5B, 0x00);
            }
            else
            {
                cardVerdict.Text = (chip.Length > 0 ? chip + ". " : "") + "This is not a MediaTek MT7922. Reband will stay idle on this computer.";
                cardVerdict.ForeColor = Color.FromArgb(0xB3, 0x26, 0x1E);
            }
            cardBox.Controls.AddRange(new Control[] { cardCaption, cardName, cardVerdict });

            Label note = new Label();
            note.Text = "Installs for your user only, without administrator rights. To remove it later: "
                + "Settings > Apps > Installed apps.";
            note.ForeColor = Color.FromArgb(0x40, 0x46, 0x4E);
            note.SetBounds(S(24), S(284), S(436), S(38));

            autostart.Text = "Start with Windows";
            autostart.Checked = true;
            autostart.SetBounds(S(26), S(326), S(434), S(24));
            alwaysShow.Text = "Always show the icon in the taskbar (Windows 11)";
            alwaysShow.Checked = true;
            alwaysShow.SetBounds(S(26), S(352), S(434), S(24));

            Button install = new Button();
            install.Text = "Install";
            install.SetBounds(S(24), S(386), S(112), S(34));
            install.Click += delegate { Choice = SetupChoice.Install; Close(); };

            Button runOnce = new Button();
            runOnce.Text = "Run without installing";
            runOnce.SetBounds(S(144), S(386), S(180), S(34));
            runOnce.Click += delegate { Choice = SetupChoice.RunOnce; Close(); };

            Button cancel = new Button();
            cancel.Text = "Cancel";
            cancel.SetBounds(S(368), S(386), S(92), S(34));
            cancel.Click += delegate { Choice = SetupChoice.Cancel; Close(); };

            Controls.AddRange(new Control[] { picture, title, tagline, body, cardBox, note, autostart, alwaysShow, install, runOnce, cancel });
            AcceptButton = install;
            CancelButton = cancel;
        }

        /// <summary>Developer helper: renders the window to a PNG without leaving it on screen.</summary>
        public static void ExportPicture(string path)
        {
            using (SetupForm f = new SetupForm())
            {
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new Point(-4000, -4000);
                f.ShowInTaskbar = false;
                f.Show();
                Application.DoEvents();
                using (Bitmap b = new Bitmap(f.Width, f.Height))
                {
                    f.DrawToBitmap(b, new Rectangle(0, 0, f.Width, f.Height));
                    b.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
                f.Close();
            }
        }
    }
}
