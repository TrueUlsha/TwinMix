using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Markup;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("TwinMix")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace TwinMix
{
    // The "Start with Windows" entry. Shared by the tray menu and the window, which re-read it whenever they are shown.
    static class Startup
    {
        const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run", Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        static string Command { get { return "\"" + Forms.Application.ExecutablePath + "\" --tray"; } }
        // On: the Run entry starts exactly this exe, and Task Manager / Settings have not switched it off.
        public static bool Enabled
        {
            get
            {
                try
                {
                    using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Run))
                        if (k == null || !string.Equals(k.GetValue("TwinMix") as string, Command, StringComparison.OrdinalIgnoreCase)) return false;
                    using (Microsoft.Win32.RegistryKey a = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Approved))
                    { byte[] b = a == null ? null : a.GetValue("TwinMix") as byte[]; return b == null || b.Length == 0 || (b[0] & 1) == 0; }
                }
                catch { return false; }
            }
            set
            {
                try
                {
                    if (value)
                    {
                        using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Run)) if (k != null) k.SetValue("TwinMix", Command);
                        using (Microsoft.Win32.RegistryKey a = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Approved, true)) if (a != null) a.DeleteValue("TwinMix", false); // undo a Task Manager "Disable"
                    }
                    else using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Run, true)) if (k != null) k.DeleteValue("TwinMix", false);
                }
                catch { } // policy-locked registry: the switches re-read the real state
                Action c = Changed; if (c != null) c();
            }
        }
        public static event Action Changed;
    }

    static class Program
    {
        public static ResourceDictionary Theme()
        {
            using (System.IO.Stream x = Assembly.GetExecutingAssembly().GetManifestResourceStream("Theme.xaml")) return (ResourceDictionary)XamlReader.Load(x);
        }

        // The tray picks the size Windows wants; the window gets every size so the taskbar stays sharp.
        static Icon TrayIcon()
        {
            using (System.IO.Stream x = Assembly.GetExecutingAssembly().GetManifestResourceStream("Knight.ico")) return new Icon(x, Forms.SystemInformation.SmallIconSize);
        }
        public static System.Windows.Media.ImageSource Logo()
        {
            using (System.IO.Stream x = Assembly.GetExecutingAssembly().GetManifestResourceStream("Knight.ico"))
            {
                System.Windows.Media.Imaging.IconBitmapDecoder d = new System.Windows.Media.Imaging.IconBitmapDecoder(x, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                System.Windows.Media.Imaging.BitmapFrame best = d.Frames[0]; foreach (System.Windows.Media.Imaging.BitmapFrame f in d.Frames) if (f.PixelWidth > best.PixelWidth && f.PixelWidth <= 256) best = f;
                best.Freeze(); return best;
            }
        }
        static System.Windows.Media.ImageSource WindowIcon()
        {
            using (System.IO.Stream x = Assembly.GetExecutingAssembly().GetManifestResourceStream("Knight.ico")) return System.Windows.Media.Imaging.BitmapFrame.Create(x, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);

        [STAThread]
        static void Main(string[] args)
        {
            bool first; EventWaitHandle show;
            try
            {
                show = new EventWaitHandle(false, EventResetMode.AutoReset, "TwinMix.Voice.Show", out first);
                for (int i = 0; !first; i++)
                {
                    EventWaitHandle going; bool leaving = EventWaitHandle.TryOpenExisting("TwinMix.Voice.Quitting", out going);
                    if (!leaving || i >= 100) { AllowSetForegroundWindow(-1); show.Set(); return; } // already running: bring that window forward
                    going.Dispose(); show.Dispose(); Thread.Sleep(250); // the old copy is on its way out: wait and take over
                    show = new EventWaitHandle(false, EventResetMode.AutoReset, "TwinMix.Voice.Show", out first);
                }
            }
            catch (UnauthorizedAccessException) { return; } // a copy run as administrator already has it
            System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
            Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Engine engine;
            try { engine = new Engine(Settings.Load()); }
            catch (Exception e) { MessageBox.Show("TwinMix could not read your audio devices.\n\n" + e.Message, "TwinMix"); return; }
            engine.Start(); RemoteMic.Start(engine); engine.Lines.Watching = false; MainWindow w = null; Action build = null; bool quitting = false; EventWaitHandle goingNow = null;
            AppDomain.CurrentDomain.UnhandledException += delegate { engine.Lines.Stop(); }; // even then, give apps their volume back // the window is only built when first needed
            Action open = delegate { if (quitting) return; if (w == null) build(); w.Show(); if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal; w.Activate(); };
            Icon icon = TrayIcon();
            Forms.NotifyIcon tray = new Forms.NotifyIcon { Icon = icon, Text = "TwinMix", Visible = true, ContextMenuStrip = new Forms.ContextMenuStrip() };
            tray.ContextMenuStrip.Items.Add("Open", null, delegate { open(); });
            Forms.ToolStripMenuItem boot = new Forms.ToolStripMenuItem("Start with Windows") { Checked = Startup.Enabled };
            boot.Click += delegate { Startup.Enabled = !boot.Checked; };
            tray.ContextMenuStrip.Opening += delegate { boot.Checked = Startup.Enabled; }; // the window may have changed it
            tray.ContextMenuStrip.Items.Add(boot);
            tray.ContextMenuStrip.Items.Add("Quit", null, delegate { if (quitting) return; quitting = true; goingNow = new EventWaitHandle(false, EventResetMode.ManualReset, "TwinMix.Voice.Quitting"); if (w != null) { w.Quitting = true; w.Close(); } app.Shutdown(); });
            tray.DoubleClick += delegate { open(); };
            bool told = false;
            build = delegate
            {
                app.Resources = Theme(); w = new MainWindow(engine);
                w.Icon = WindowIcon();
                new System.Windows.Interop.WindowInteropHelper(w).EnsureHandle(); // shortcuts work while in the tray
                w.IsVisibleChanged += delegate { if (!w.IsVisible && !w.Quitting && !told) { told = true; tray.ShowBalloonTip(4000, "TwinMix is still running", "Right-click this icon to quit.", Forms.ToolTipIcon.None); } };
            };
            Thread t = new Thread(delegate() { while (true) { show.WaitOne(); app.Dispatcher.BeginInvoke(open); } }); t.IsBackground = true; t.Start();
            app.SessionEnding += delegate { quitting = true; if (w != null) { w.Quitting = true; w.Save(); } engine.Lines.Stop(); if (w != null) w.Save(); };
            if (Settings.ReadOnly) tray.ShowBalloonTip(8000, "TwinMix cannot open its settings file", "It is using defaults and will not save anything until it is restarted.", Forms.ToolTipIcon.Warning);
            if (args.Length == 0 || args[0] != "--tray") open(); else if (Array.Exists(engine.Settings.Keys, delegate(int k) { return k != 0; })) build();
            app.Run();
            tray.Visible = false; tray.Dispose(); try { engine.Stop(); } finally { if (w != null) w.Save(); if (goingNow != null) goingNow.Dispose(); }
        }
    }
}
