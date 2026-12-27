using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace Reband
{
    /// <summary>The tray icon: shows the band, animates while a dropped connection is being repaired, and holds the menu.</summary>
    sealed class TrayApp : ApplicationContext
    {
        public const string ExitSignalName = "Local\\Reband.Exit";

        readonly NotifyIcon icon = new NotifyIcon();
        readonly Engine engine = new Engine();
        readonly System.Windows.Forms.Timer animation = new System.Windows.Forms.Timer();
        readonly Control ui = new Control();          // only used to get back onto the UI thread
        readonly Dictionary<string, Icon> frames;
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        ToolStripMenuItem miStatus, miNote, miStats, miRetry, miEnabled, miReturn, miNotifyOff, miNotifyProblems, miNotifyAll, miAlwaysShow, miAutostart, miAbout;
        Status status = new Status();
        double speed;                               // link speed in Mbit/s, 0 = unknown or no link
        int tick;
        EventWaitHandle exitSignal;

        public TrayApp()
        {
            IntPtr force = ui.Handle;
            frames = IconPainter.BuildFrames(Math.Max(16, SystemInformation.SmallIconSize.Width));
            BuildMenu();

            icon.Icon = frames["unknown"];
            icon.Text = AppInfo.Name;
            icon.ContextMenuStrip = menu;
            icon.MouseUp += OnIconMouseUp;
            icon.Visible = true;

            animation.Interval = 190;
            animation.Tick += OnTick;

            engine.Changed += delegate(Status s) { try { ui.BeginInvoke((Action)delegate { OnStatus(s); }); } catch { } };
            engine.SpeedChanged += delegate(double v) { try { ui.BeginInvoke((Action)delegate { speed = v; Show(); }); } catch { } };
            engine.Start();

            ListenForExit();
            if (Settings.AlwaysShow) PromoteLater();
        }

        // ---- state -> icon ---------------------------------------------------------------------------------

        void OnStatus(Status s)
        {
            Status before = status;
            status = s;
            if (s.Activity == Activity.Drop || s.Activity == Activity.Retrying || s.Activity == Activity.Success)
            {
                if (before.Activity != s.Activity) tick = 0;
                animation.Start();
            }
            else animation.Stop();
            Show();

            if (s.Activity == Activity.Success && Settings.Notify >= 2)
                icon.ShowBalloonTip(4000, "Back on " + s.Band, s.Ssid + ": " + s.Note, ToolTipIcon.None);
            else if (s.Activity == Activity.GaveUp && Settings.Notify >= 1)
                icon.ShowBalloonTip(6000, "Still on 2.4 GHz", s.Ssid + ": " + s.Note + ". Use \"Retry 5 GHz now\" in the Reband menu to try again.", ToolTipIcon.Warning);
        }

        void OnTick(object sender, EventArgs e)
        {
            tick++;
            if (status.Activity == Activity.Success && tick > 12)
            {
                // The pulse is over; keep showing the steady 5 GHz icon.
                animation.Stop();
                status.Activity = Activity.Idle;
            }
            Show();
        }

        void Show()
        {
            icon.Icon = frames[FrameName()];
            string tip = Tooltip();
            if (tip.Length > 63 && status.Ssid.Length > 8)
            {
                // Windows allows 63 characters: shorten the network name, keep band and speed.
                string shortName = status.Ssid.Substring(0, Math.Max(6, status.Ssid.Length - (tip.Length - 62))) + "\u2026";
                tip = tip.Replace(status.Ssid, shortName);
            }
            icon.Text = tip.Length > 63 ? tip.Substring(0, 62) + "\u2026" : tip;
        }

        string FrameName()
        {
            switch (status.Activity)
            {
                case Activity.Drop: return tick % 2 == 0 ? "drop1" : "drop0";
                case Activity.Retrying: return "retry" + (tick % 4);
                case Activity.Success: return tick % 2 == 0 ? "ok1" : "ok0";
                case Activity.GaveUp: return "gaveup";
            }
            bool off = !Settings.Enabled || status.Link == Link.Unsupported;
            switch (status.Link)
            {
                case Link.High: return off ? "on5-off" : "on5";
                case Link.Low: return off ? "on24-off" : "on24";
                case Link.Unknown: return off ? "on24-off" : "unknown";
                default: return off ? "offline-off" : "offline";
            }
        }

        string Tooltip()
        {
            string name = AppInfo.Name + ": ";
            switch (status.Activity)
            {
                case Activity.Drop: return name + "5 GHz handshake dropped";
                case Activity.Retrying: return name + "reconnecting to 5 GHz (try " + status.Try + " of " + Engine.MaxTries + ")";
            }
            return name + Line() + (Settings.Enabled || status.Link == Link.Unsupported ? "" : " (retries off)");
        }

        string Line()
        {
            switch (status.Link)
            {
                case Link.Unsupported: return "no supported MediaTek adapter";
                case Link.Disconnected: return "not connected";
                case Link.Unknown: return status.Ssid.Length > 0 ? status.Ssid + ", band unknown" : "connected, band unknown";
                default: return status.Ssid + " on " + status.Band + (speed > 0 ? ", " + SpeedText(speed) : "");
            }
        }

        /// <summary>"2402 Mbps", "286.8 Mbps".</summary>
        static string SpeedText(double mbps)
        {
            double rounded = Math.Round(mbps, 1);
            bool whole = Math.Abs(rounded - Math.Round(rounded)) < 0.05;
            return rounded.ToString(whole ? "0" : "0.0", System.Globalization.CultureInfo.InvariantCulture) + " Mbps";
        }

        // ---- menu --------------------------------------------------------------------------------------------

        void BuildMenu()
        {
            ToolStripMenuItem title = Disabled(AppInfo.Name + " " + AppInfo.Version);
            title.Font = new Font(menu.Font, FontStyle.Bold);
            miStatus = Disabled("");
            miNote = Disabled("");
            miStats = Disabled("");
            miRetry = new ToolStripMenuItem("Retry 5 GHz now", null, delegate { engine.RetryNow(); });
            miEnabled = new ToolStripMenuItem("Repair dropped connections automatically", null, delegate
            {
                Settings.Enabled = !Settings.Enabled;
                Log.Write("Automatic retries switched " + (Settings.Enabled ? "on" : "off"));
                Show();
            });
            miReturn = new ToolStripMenuItem("Also return to 5 GHz after a roam to 2.4 GHz", null, delegate
            {
                Settings.ReturnToHighBand = !Settings.ReturnToHighBand;
                Log.Write("Return to 5 GHz after a roam switched " + (Settings.ReturnToHighBand ? "on" : "off"));
            });
            miNotifyOff = new ToolStripMenuItem("Off", null, delegate { Settings.Notify = 0; });
            miNotifyProblems = new ToolStripMenuItem("Only when a repair fails", null, delegate { Settings.Notify = 1; });
            miNotifyAll = new ToolStripMenuItem("Every repair", null, delegate { Settings.Notify = 2; });
            ToolStripMenuItem notify = new ToolStripMenuItem("Notifications");
            notify.DropDownItems.AddRange(new ToolStripItem[] { miNotifyOff, miNotifyProblems, miNotifyAll });
            miAlwaysShow = new ToolStripMenuItem("Always show this icon in the taskbar", null, delegate
            {
                Settings.AlwaysShow = !Settings.AlwaysShow;
                if (TrayPromotion.Set(Settings.AlwaysShow)) RefreshIcon();
            });
            miAutostart = new ToolStripMenuItem("Start with Windows", null, delegate { Autostart.Set(!Autostart.Enabled, AppInfo.ExePath); });
            ToolStripMenuItem log = new ToolStripMenuItem("Open log", null, delegate
            {
                try { if (File.Exists(Log.FilePath)) Process.Start("notepad.exe", "\"" + Log.FilePath + "\""); } catch { }
            });
            miAbout = new ToolStripMenuItem("Project page", null, delegate { try { Process.Start(AppInfo.RepoUrl); } catch { } });
            ToolStripMenuItem exit = new ToolStripMenuItem("Exit", null, delegate { Quit(); });

            menu.Items.AddRange(new ToolStripItem[]
            {
                title, miStatus, miNote, miStats, new ToolStripSeparator(),
                miRetry, miEnabled, miReturn, notify, miAlwaysShow, miAutostart, new ToolStripSeparator(),
                log, miAbout, new ToolStripSeparator(), exit
            });
            menu.Opening += delegate { RefreshMenu(); };
        }

        static ToolStripMenuItem Disabled(string text)
        {
            ToolStripMenuItem i = new ToolStripMenuItem(text);
            i.Enabled = false;
            return i;
        }

        void RefreshMenu()
        {
            string line = Line();
            miStatus.Text = char.ToUpperInvariant(line[0]) + line.Substring(1);
            if (status.Activity == Activity.Retrying || status.Activity == Activity.Drop)
                miStatus.Text = "Reconnecting to 5 GHz (try " + status.Try + " of " + Engine.MaxTries + ")";
            miNote.Text = status.Note;
            miNote.Visible = status.Note.Length > 0;
            int drops = Settings.Drops, recovered = Settings.Recovered;
            miStats.Text = drops == 0 ? "No dropped 5 GHz handshakes seen yet" : "Repaired " + recovered + " of " + drops + " dropped connections";
            miRetry.Enabled = !engine.Busy && (status.Link == Link.Low || status.Link == Link.Unknown);
            miEnabled.Checked = Settings.Enabled;
            miReturn.Checked = Settings.ReturnToHighBand;
            miReturn.Enabled = Settings.Enabled;
            int n = Settings.Notify;
            miNotifyOff.Checked = n == 0; miNotifyProblems.Checked = n == 1; miNotifyAll.Checked = n >= 2;
            miAlwaysShow.Checked = Settings.AlwaysShow;
            miAutostart.Checked = Autostart.Enabled;
            miAbout.Visible = AppInfo.RepoUrl.Length > 0;
        }

        void OnIconMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            // Left click opens the same menu as right click.
            MethodInfo show = typeof(NotifyIcon).GetMethod("ShowContextMenu", BindingFlags.Instance | BindingFlags.NonPublic);
            if (show != null) show.Invoke(icon, null);
        }

        // ---- housekeeping --------------------------------------------------------------------------------------

        void RefreshIcon()
        {
            icon.Visible = false;
            icon.Visible = true;
        }

        // Windows creates its per-icon settings entry a moment after the icon first appears; mark it "always shown" then.
        void PromoteLater()
        {
            Thread t = new Thread(delegate()
            {
                for (int i = 0; i < 20; i++)
                {
                    Thread.Sleep(1500);
                    bool changed;
                    if (TrayPromotion.Set(true, out changed))
                    {
                        if (changed) { try { ui.BeginInvoke((Action)RefreshIcon); } catch { } }
                        return;
                    }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        // The installer and the uninstaller ask a running copy to quit through this named event.
        void ListenForExit()
        {
            try
            {
                exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ExitSignalName);
                Thread t = new Thread(delegate()
                {
                    exitSignal.WaitOne();
                    try { ui.BeginInvoke((Action)Quit); } catch { }
                });
                t.IsBackground = true;
                t.Start();
            }
            catch { }
        }

        void Quit()
        {
            animation.Stop();
            icon.Visible = false;
            engine.Dispose();
            icon.Dispose();
            ExitThread();
        }
    }
}
