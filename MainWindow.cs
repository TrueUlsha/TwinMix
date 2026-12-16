using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace TwinMix
{
    public sealed partial class MainWindow : Window
    {
        readonly Engine engine; readonly Settings s; readonly Grid lines = new Grid(), micPage = new Grid();
        readonly Button linesTab, micTab; 
        readonly TextBlock othersNote = Label("", 12, Ui.Dim), status = Label("", 12, Ui.Warn); readonly float[] peak = new float[4];
        ComboBox micPick, cablePick, hpPick; Fader level; float micPeak; TextBlock gateLabel; readonly ContentControl filters = new ContentControl { Focusable = false };
        string appsKey = "", saved = ""; int tick; bool loading; public bool Quitting;

        public MainWindow(Engine e)
        {
            engine = e; s = e.Settings;
            Title = "TwinMix"; Width = 1240; Height = 800; MinWidth = 1100; MinHeight = 740; Background = Ui.Window; Foreground = Ui.Text;
            FontFamily = new FontFamily("Segoe UI"); FontSize = 13; UseLayoutRounding = true; WindowStartupLocation = WindowStartupLocation.CenterScreen;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            Grid root = Rows(Auto, Star); root.Margin = new Thickness(24, 18, 24, 20);
            DockPanel nav = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
            linesTab = Btn("Mixer", delegate { Page(false); }); micTab = Btn("Mic filters", delegate { Page(true); });
            linesTab.Style = micTab.Style = (Style)FindResource("Tab");
            StackPanel tabs = new StackPanel { Orientation = Orientation.Horizontal }; tabs.Children.Add(linesTab); tabs.Children.Add(micTab);
            Border tabBar = new Border { Background = Ui.Well, BorderBrush = Ui.CardEdge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(3), Child = tabs, Margin = new Thickness(28, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
            bool syncing = false; CheckBox boot = null;
            Action sync = delegate { syncing = true; boot.IsChecked = Startup.Enabled; syncing = false; };
            boot = Toggle("Start with Windows", Startup.Enabled, delegate(bool x) { if (!syncing) Startup.Enabled = x; });
            boot.Foreground = Ui.Dim; boot.FontSize = 12; boot.Margin = new Thickness(16, 0, 0, 0); DockPanel.SetDock(boot, Dock.Right);
            // Always shows the real state: after every change (from here or the tray), and when the window comes back.
            Startup.Changed += delegate { Dispatcher.BeginInvoke(sync); }; Activated += delegate { sync(); };
            status.HorizontalAlignment = HorizontalAlignment.Right; nav.Children.Add(Brand()); nav.Children.Add(tabBar); nav.Children.Add(boot); nav.Children.Add(status);
            Put(root, nav, 0, 0); Put(root, lines, 1, 0); Put(root, micPage, 1, 0); Content = root;
            Rect wa = SystemParameters.WorkArea; double fit = Math.Min(1, Math.Min((wa.Width - 16) / MinWidth, (wa.Height - 16) / MinHeight));
            if (fit < 1) { root.LayoutTransform = new ScaleTransform(fit, fit); MinWidth *= fit; MinHeight *= fit; } // small or heavily scaled screens
            Width = Math.Min(Width, wa.Width); Height = Math.Min(Height, wa.Height); Deactivated += delegate { CancelCapture(); };
            BuildLines(); BuildMic(); Page(false);
            engine.DevicesChanged += delegate { Dispatcher.BeginInvoke(new Action(RefreshDevices)); }; RefreshDevices();
            timer.Tick += delegate { Tick(); };
            IsVisibleChanged += delegate { Wake(); }; StateChanged += delegate { Wake(); }; Wake();
            Closing += delegate(object o, System.ComponentModel.CancelEventArgs a) { Save(); if (!Quitting) { a.Cancel = true; Hide(); } };
        }

        // Knight icon, the name in the accent gradient, and what it is.
        UIElement Brand()
        {
            StackPanel p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            try { p.Children.Add(new System.Windows.Controls.Image { Source = Program.Logo(), Width = 34, Height = 34, Margin = new Thickness(0, 0, 10, 0) }); } catch { }
            StackPanel t = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            TextBlock n = Label("TwinMix", 21, Ui.Title); n.FontWeight = FontWeights.Bold; n.Margin = new Thickness(0, -3, 0, -2); t.Children.Add(n);
            TextBlock sub = Label("VOICE  ·  GAME  ·  STREAM", 9.5, Ui.Dim); sub.FontWeight = FontWeights.SemiBold; t.Children.Add(sub);
            p.Children.Add(t); return p;
        }

        // Windows 11: a dark title bar in the window's own colour (older Windows just ignores this).
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try { IntPtr h = new System.Windows.Interop.WindowInteropHelper(this).Handle; int on = 1, caption = 0x00211A1B, text = 0x00ECF0F2; DwmSetWindowAttribute(h, 20, ref on, 4); DwmSetWindowAttribute(h, 35, ref caption, 4); DwmSetWindowAttribute(h, 36, ref text, 4); } catch { }
        }

        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        // Nothing is measured or drawn while nobody can see it. Changes are saved on the way out.
        void Wake()
        {
            bool show = IsVisible && WindowState != WindowState.Minimized; engine.Lines.Watching = show; hpVolume.Idle = !show;
            if (show) { tick = 0; timer.Start(); } else { CancelCapture(); if (timer.IsEnabled) { timer.Stop(); Save(); } }
        }

        static TextBlock Label(string t, double size, Brush b) { return new TextBlock { Text = t, FontSize = size, Foreground = b, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }; }
        static Border Card(UIElement c) { return new Border { Background = Ui.CardFill, BorderBrush = Ui.CardEdge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(16), Child = c }; }
        static void Put(Grid g, UIElement e, int row, int col) { Grid.SetRow(e, row); Grid.SetColumn(e, col); g.Children.Add(e); }
        static Grid Rows(params GridLength[] r) { Grid g = new Grid(); foreach (GridLength x in r) g.RowDefinitions.Add(new RowDefinition { Height = x }); return g; }
        static GridLength Auto { get { return GridLength.Auto; } }
        static GridLength Star { get { return new GridLength(1, GridUnitType.Star); } }
        static T Named<T>(T e, string n) where T : DependencyObject { AutomationProperties.SetName(e, n); return e; }
        static Button Btn(string t, Action a) { Button b = new Button { Content = t }; b.Click += delegate { a(); }; return b; }
        static string Db(double v) { return "+" + v.ToString("0") + " dB"; }
        static string Pct(double v) { return Math.Round(v * 100) + "%"; }

        void Page(bool mic)
        {
            lines.Visibility = mic ? Visibility.Collapsed : Visibility.Visible; micPage.Visibility = mic ? Visibility.Visible : Visibility.Collapsed;
            linesTab.Foreground = mic ? Ui.Dim : Ui.Text; micTab.Foreground = mic ? Ui.Text : Ui.Dim;
            linesTab.Background = mic ? Brushes.Transparent : TabOn; micTab.Background = mic ? TabOn : Brushes.Transparent;
            linesTab.FontWeight = mic ? FontWeights.Normal : FontWeights.SemiBold; micTab.FontWeight = mic ? FontWeights.SemiBold : FontWeights.Normal;
        }
        public void ShowMic() { Page(true); }
        static readonly Brush TabOn = Ui.G("#3A3A43", "#2C2C33", false);

        static TextBlock Head(string t) { TextBlock l = Label(t, 14, Ui.Text); l.Margin = new Thickness(0, 0, 0, 10); return l; }

        ComboBox Picker(string name, Action<DeviceInfo> set)
        {
            ComboBox c = Named(new ComboBox(), name);
            c.SelectionChanged += delegate { DeviceInfo d = c.SelectedItem as DeviceInfo; if (loading || d == null) return; c.ToolTip = d.Name; set(d); engine.Refresh(); };
            return c;
        }

        void Fill(ComboBox c, List<DeviceInfo> all, string id, string name, bool wantVirtual)
        {
            List<DeviceInfo> items = new List<DeviceInfo>(); items.Add(new DeviceInfo { Id = "", Name = "Off" });
            if (id == "auto") items.Add(new DeviceInfo { Id = "auto", Name = "Waiting for a device" });
            // Sonar's own devices are never offered as the output: Sonar writes to them too.
            foreach (DeviceInfo d in all) if (d.Virtual == wantVirtual && !d.Name.Contains("Sonar") && !d.Name.StartsWith("CABLE In 16ch")) items.Add(d);
            DeviceInfo now = string.IsNullOrEmpty(id) ? items[0] : id == "auto" ? items[1] : Devices.Resolve(items, id, name);
            if (now == null) { now = new DeviceInfo { Id = id, Name = name }; items.Add(now); }
            foreach (DeviceInfo d in items) d.Full = false;
            List<string> shown = items.ConvertAll(delegate(DeviceInfo d) { return d.ToString(); });
            for (int i = 0; i < items.Count; i++) if (shown.IndexOf(shown[i]) != shown.LastIndexOf(shown[i])) items[i].Full = true;
            c.ItemsSource = items; c.SelectedItem = now; c.ToolTip = now.Name;
        }

        void RefreshDevices()
        {
            loading = true;
            try
            {
                Fill(micPick, engine.Capture, s.Mic.DeviceId, s.Mic.DeviceName, false); Fill(cablePick, engine.Render, s.Cable.DeviceId, s.Cable.DeviceName, true);
                Fill(streamPick, engine.Render, s.StreamOut.DeviceId, s.StreamOut.DeviceName, true); Fill(hpPick, engine.Render, s.Headphones.DeviceId, s.Headphones.DeviceName, false);
            }
            finally { loading = false; }
        }

        static List<Preset> BuiltIn()
        {
            List<Preset> r = new List<Preset>(); r.Add(new Preset { Name = "Deep voice", Fx = Settings.DeepVoice() }); r.Add(new Preset { Name = "No filter" }); return r;
        }

        void BuildFilters()
        {
            gateLabel = null; ChannelSettings c = s.Mic; Fx fx = c.Fx; Brush col = Ui.Channel[3]; Grid g = Rows(Star, Auto);
            List<Preset> list = BuiltIn(); int builtIn = list.Count; list.AddRange(s.Presets);
            ComboBox pick = Named(new ComboBox { Width = 140 }, "Preset"); foreach (Preset p in list) pick.Items.Add(p.Name); pick.Items.Add("Custom");
            int at = list.FindIndex(delegate(Preset p) { return p.Name == c.Preset; }); pick.SelectedIndex = at < 0 ? list.Count : at; bool filling = false;
            Button del = null;
            Action dirty = delegate { c.Preset = "Custom"; if (del != null) del.Visibility = Visibility.Collapsed; filling = true; pick.SelectedIndex = list.Count; filling = false; };
            pick.SelectionChanged += delegate
            {
                if (filling || pick.SelectedIndex < 0) return;
                if (pick.SelectedIndex >= list.Count) { if (c.Preset == "Custom") return; if (c.Custom != null) c.Fx = c.Custom.Clone(); c.Preset = "Custom"; BuildFilters(); return; }
                if (c.Preset == "Custom") c.Custom = c.Fx.Clone(); // so comparing presets cannot lose it
                c.Fx = list[pick.SelectedIndex].Fx.Clone(); c.Preset = list[pick.SelectedIndex].Name; BuildFilters();
            };
            TextBox name = Named(new TextBox { Width = 110, Margin = new Thickness(8, 0, 8, 0), MaxLength = 30, Text = at >= builtIn ? c.Preset : FreeName("My preset") }, "New preset name");
            Button save = Btn("Save preset", delegate
            {
                string n = new string(Array.FindAll(name.Text.ToCharArray(), delegate(char x) { return !char.IsControl(x) && !char.IsSurrogate(x) && x < 0xFFFE; })).Trim(); if (n == "" || n == "Custom") return;
                if (BuiltIn().Exists(delegate(Preset p) { return p.Name == n; })) n += " (mine)";
                if (at < builtIn || n != list[at].Name) n = FreeName(n); // only the preset you loaded is ever replaced
                s.Presets.RemoveAll(delegate(Preset p) { return p.Name == n; }); s.Presets.Add(new Preset { Name = n, Fx = c.Fx.Clone() }); c.Preset = n; BuildFilters();
            });
            StackPanel tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            tools.Children.Add(pick); tools.Children.Add(name); tools.Children.Add(save);
            if (at >= builtIn) { del = Btn("Delete", delegate { s.Presets.Remove(list[at]); c.Preset = "Custom"; BuildFilters(); }); del.Margin = new Thickness(8, 0, 0, 0); tools.Children.Add(del); }
            Button reset = Btn("Reset to defaults", ResetMic); reset.Margin = new Thickness(8, 0, 0, 0); AutomationProperties.SetName(reset, "Reset mic to defaults"); tools.Children.Add(reset);
            Grid eq = Rows(Auto, Star); DockPanel head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            head.Children.Add(Toggle("Equalizer", fx.EqOn, delegate(bool x) { fx.EqOn = x; dirty(); })); head.Children.Add(tools);
            EqCurve curve = Named(new EqCurve { Bands = fx.Eq, Color = col, MinHeight = 140 }, "Equalizer curve"); curve.Changed += dirty; Put(eq, head, 0, 0); Put(eq, curve, 1, 0); Put(g, Card(eq), 0, 0);
            UniformGrid f = new UniformGrid { Columns = 2, Margin = new Thickness(-6, 6, -6, -6) };
            f.Children.Add(Filter("Noise suppression", "Room noise around your voice. Adds 21 ms.", fx.NoiseOn, fx.Noise, 0, 1, 0.6, col, delegate(bool x) { fx.NoiseOn = x; dirty(); }, delegate(double v) { fx.Noise = (float)v; dirty(); }, Pct, null));
            f.Children.Add(Filter("Impact reduction", "Key clicks and bumps.", fx.ImpactOn, fx.Impact, 0, 1, 0.4, col, delegate(bool x) { fx.ImpactOn = x; dirty(); }, delegate(double v) { fx.Impact = (float)v; dirty(); }, Pct, null));
            CheckBox auto = Toggle("Auto", fx.GateAuto, delegate(bool x) { fx.GateAuto = x; dirty(); });
            f.Children.Add(Filter("Noise gate", "Silent when you don't talk.", fx.GateOn, fx.GateDb, -80, -10, -60, col, delegate(bool x) { fx.GateOn = x; dirty(); }, delegate(double v) { fx.GateDb = (float)v; dirty(); }, delegate(double v) { return v.ToString("0") + " dB"; }, auto));
            f.Children.Add(Filter("Compressor", "Evens out your volume.", fx.CompOn, fx.Comp, 0, 1, 0.3, col, delegate(bool x) { fx.CompOn = x; dirty(); }, delegate(double v) { fx.Comp = (float)v; dirty(); }, Pct, null));
            Put(g, f, 1, 0); filters.Content = g;
        }

        // Everything on the Mic filters page goes back to how TwinMix ships. The chosen mic and saved presets stay.
        void ResetMic()
        {
            string ask = "Put the mic settings back to their defaults?\n\nFilters go back to Deep voice (noise suppression 60%, gate -60 dB), boost to +12 dB, voice chat level to 100% and unmuted, and Listen to yourself off. Unsaved filter changes are lost.\n\nYour mic choice and saved presets stay.";
            if (MessageBox.Show(this, ask, "Reset mic", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            ChannelSettings c = s.Mic; c.Fx = Settings.DeepVoice(); c.Preset = "Deep voice"; c.Custom = null;
            c.BoostDb = 12; c.Stream = 1; c.StreamMute = false; c.YouMute = true;
            engine.Refresh(); BuildFilters(); foreach (Action r in redraw) r();
        }

        string FreeName(string n)
        {
            string r = n; for (int i = 2; s.Presets.Exists(delegate(Preset p) { return p.Name == r; }); i++) r = n + " " + i;
            return r;
        }

        static CheckBox Toggle(string t, bool on, Action<bool> set)
        {
            CheckBox c = new CheckBox { Content = t, IsChecked = on, VerticalAlignment = VerticalAlignment.Center }; c.Checked += delegate { set(true); }; c.Unchecked += delegate { set(false); }; return c;
        }

        UIElement Filter(string title, string help, bool on, double v, double min, double max, double def, Brush col, Action<bool> toggle, Action<double> change, Func<double, string> fmt, CheckBox extra)
        {
            StackPanel p = new StackPanel(); DockPanel h = new DockPanel(); h.Children.Add(Toggle(title, on, toggle));
            TextBlock d = Label(help, 12, Ui.Dim); d.TextAlignment = TextAlignment.Right; d.Margin = new Thickness(12, 0, 0, 0); h.Children.Add(d); p.Children.Add(h);
            DockPanel r = new DockPanel { Margin = new Thickness(-9, 10, 0, 0) };
            Fader f = Named(new Fader { Min = min, Max = max, Default = def, Step = (max - min) / 50, ShowMeter = false, Color = col, Height = 24, Value = v }, title + " amount");
            TextBlock n = Label(fmt(f.Value), 12, Ui.Dim); n.Width = 52; n.TextAlignment = TextAlignment.Right; DockPanel.SetDock(n, Dock.Right); r.Children.Add(n);
            if (extra != null)
            {
                DockPanel.SetDock(extra, Dock.Right); extra.Margin = new Thickness(12, 0, 0, 0); r.Children.Add(extra);
                Action sync = delegate { bool a = extra.IsChecked == true; f.IsEnabled = !a; f.Opacity = a ? 0.35 : 1; gateLabel = a ? n : null; if (!a) n.Text = fmt(f.Value); };
                extra.Checked += delegate { sync(); }; extra.Unchecked += delegate { sync(); }; sync();
            }
            f.Changed += delegate(double x) { n.Text = fmt(x); change(x); }; r.Children.Add(f); p.Children.Add(r); Border b = Card(p); b.Margin = new Thickness(6); return b;
        }

        void Tick()
        {
            tick++; if (tick % 90 == 0) Save();
            if (!IsVisible || WindowState == WindowState.Minimized) return;
            TickMixer();
            if (gateLabel != null) gateLabel.Text = engine.Sources[0].Chain.GateThreshold.ToString("0") + " dB";
            if (tick % 15 == 1) TickNotes();
        }
        public void Save()
        {
            s.Save(ref saved);
        }
    }
}
