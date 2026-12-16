using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace TwinMix
{
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int Register(IntPtr p); [PreserveSig] int Unregister(IntPtr p); [PreserveSig] int GetChannelCount(out uint n);
        [PreserveSig] int SetDb(float f, IntPtr g); [PreserveSig] int SetScalar(float f, IntPtr g);
        [PreserveSig] int GetDb(out float f); [PreserveSig] int GetScalar(out float f);
        [PreserveSig] int SetChDb(uint c, float f, IntPtr g); [PreserveSig] int SetChScalar(uint c, float f, IntPtr g);
        [PreserveSig] int GetChDb(uint c, out float f); [PreserveSig] int GetChScalar(uint c, out float f);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool m, IntPtr g); [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool m);
    }

    // The headphones' own Windows volume, kept off the interface thread.
    sealed class HeadphoneVolume
    {
        readonly Engine engine; readonly object gate = new object(); float want = -1; int wantMute = -1; volatile bool stop;
        public volatile float Now = -1; public volatile bool Muted;
        public HeadphoneVolume(Engine e) { engine = e; Thread t = new Thread(Loop); t.IsBackground = true; t.SetApartmentState(ApartmentState.MTA); t.Start(); }
        public void Set(float v) { lock (gate) { want = v; Now = v; } wake.Set(); }
        public void Mute(bool m) { lock (gate) { wantMute = m ? 1 : 0; Muted = m; } wake.Set(); }
        readonly AutoResetEvent wake = new AutoResetEvent(false); volatile bool idle;
        // While the window is hidden only a shortcut can need the value, and it wakes this.
        public bool Idle { set { idle = value; wake.Set(); } }
        public void Stop() { stop = true; wake.Set(); }
        void Loop()
        {
            while (!stop)
            {
                float v; int m; lock (gate) { v = want; m = wantMute; want = -1; wantMute = -1; }
                {
                    object o = null;
                    try
                    {
                        Settings s = engine.Settings; DeviceInfo d = Devices.Resolve(engine.Render, s.Headphones.DeviceId, s.Headphones.DeviceName);
                        if (d == null) Now = -1;
                        else
                        {
                            o = Devices.Activate(d.Id, typeof(IAudioEndpointVolume).GUID); IAudioEndpointVolume e = (IAudioEndpointVolume)o;
                            if (v >= 0) e.SetScalar(Math.Min(1, v), IntPtr.Zero); if (m >= 0) e.SetMute(m == 1, IntPtr.Zero);
                            float a; bool b; bool ok = e.GetScalar(out a) >= 0 & e.GetMute(out b) >= 0;
                            lock (gate) if (ok && want < 0 && wantMute < 0) { Now = a; Muted = b; }
                        }
                    }
                    catch { }
                    finally { Devices.Free(o); }
                }
                if (v >= 0 || m >= 0) Thread.Sleep(30); // a drag sends many values; only the latest matters
                wake.WaitOne(idle ? 2000 : 600);
            }
        }
    }

    public sealed partial class MainWindow
    {
        readonly Fader[] you = new Fader[5], send = new Fader[5]; readonly Panel[] box = new Panel[4]; readonly List<Action> redraw = new List<Action>();
        Border[] strip = new Border[5]; Border addAux; Grid strips; Fader hpFader, streamFader, cableFader; TextBlock hpPct; HeadphoneVolume hpVolume; CheckBox hear; ComboBox streamPick;
        readonly TextBlock[] note = new TextBlock[4]; readonly WrapPanel others = new WrapPanel { Background = Brushes.Transparent, MinHeight = 34 }; readonly Button[] keyBtn = new Button[6]; int capturing = -1; HwndSource hwnd;
        static readonly Brush[] Col = { Ui.Channel[0], Ui.Channel[1], Ui.Channel[2], Ui.B("#A99BE8"), Ui.Channel[3] };

        Button Mute(string what, Func<bool> get, Action<bool> set)
        {
            Button b = new Button { Padding = new Thickness(9, 4, 9, 4), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center };
            Action draw = delegate { bool m = get(); string t = m ? "Muted" : "Mute"; if ((b.Content as string) == t) return; b.Content = t; b.Foreground = m ? Ui.Warn : Ui.Dim; AutomationProperties.SetName(b, (m ? "Unmute " : "Mute ") + what); };
            b.Click += delegate { set(!get()); foreach (Action a in redraw) a(); }; redraw.Add(draw); draw(); return b;
        }

        // ---- mixer page
        void BuildLines()
        {
            hpVolume = new HeadphoneVolume(engine); Closed += delegate { hpVolume.Stop(); };
            lines.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) }); lines.ColumnDefinitions.Add(new ColumnDefinition());
            Put(lines, Master(), 0, 0);
            Grid right = Rows(Star, Auto); right.Margin = new Thickness(12, 0, 0, 0);
            strips = new Grid { Margin = new Thickness(-4, 0, -4, 8) };
            for (int i = 0; i < 6; i++) strips.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < 5; i++) { strip[i] = Strip(i); Put(strips, strip[i], 0, i); }
            addAux = Card(Btn("Add aux channel", delegate { s.ShowAux = true; ShowAux(); })); addAux.Margin = new Thickness(4, 0, 4, 0); addAux.Padding = new Thickness(6); ((Button)addAux.Child).VerticalAlignment = VerticalAlignment.Center; ((Button)addAux.Child).Padding = new Thickness(6); ((Button)addAux.Child).FontSize = 12; Put(strips, addAux, 0, 5);
            Put(right, strips, 0, 0);
            Grid bottom = new Grid { Margin = new Thickness(-4, 0, -4, 0) };
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) }); bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            StackPanel cm = new StackPanel(); cm.Children.Add(Head("ChatMix")); DockPanel m = new DockPanel(); TextBlock a = Label("Game", 12, Col[0]), b = Label("Chat", 12, Col[1]); DockPanel.SetDock(b, Dock.Right);
            Fader f = Named(new Fader { Default = 0.5, ShowMeter = false, Color = Ui.Track, Height = 24, Margin = new Thickness(6, 0, 6, 0), Value = s.ChatMix }, "Chat mix"); f.Changed += delegate(double v) { s.ChatMix = (float)v; };
            m.Children.Add(a); m.Children.Add(b); m.Children.Add(f); cm.Children.Add(m); Border cb = Card(cm); cb.Margin = new Thickness(4, 0, 4, 0); Put(bottom, cb, 0, 0);
            StackPanel o = new StackPanel(); DockPanel oh = new DockPanel(); oh.Children.Add(Head("Apps without a channel")); othersNote.Margin = new Thickness(10, 0, 0, 10); oh.Children.Add(othersNote); o.Children.Add(oh); DropOn(others, -1);
            o.Children.Add(new ScrollViewer { Content = others, MaxHeight = 70, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }); Border ob = Card(o); ob.Margin = new Thickness(4, 0, 4, 0); Put(bottom, ob, 0, 1);
            Put(right, bottom, 1, 0); Put(lines, right, 0, 1); ShowAux();
            SourceInitialized += delegate { hwnd = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle); hwnd.AddHook(Hook); RegisterKeys(); };
            PreviewKeyDown += CaptureKey;
            PreviewMouseDown += delegate(object o2, MouseButtonEventArgs e) { if (capturing >= 0 && !keyBtn[capturing].IsMouseOver) CancelCapture(); };
        }

        void ShowAux()
        {
            strip[3].Visibility = s.ShowAux ? Visibility.Visible : Visibility.Collapsed; addAux.Visibility = s.ShowAux ? Visibility.Collapsed : Visibility.Visible;
            strips.ColumnDefinitions[3].Width = s.ShowAux ? Star : new GridLength(0); strips.ColumnDefinitions[5].Width = s.ShowAux ? new GridLength(0) : new GridLength(124);
        }

        UIElement Master()
        {
            StackPanel p = new StackPanel(); TextBlock t = Label("Master", 18, Ui.Text); t.FontWeight = FontWeights.SemiBold; t.HorizontalAlignment = HorizontalAlignment.Center; t.Margin = new Thickness(0, 0, 0, 12); p.Children.Add(t);
            hpPick = Picker("Headphones", delegate(DeviceInfo d) { s.Headphones.DeviceId = d.Id; s.Headphones.DeviceName = d.Name; });
            hpFader = new Fader { ShowMeter = false, Default = 0.4 }; hpFader.Changed += delegate(double v) { hpVolume.Set((float)v); };
            Section(p, "Personal mix", hpPick, hpFader, "Personal mix", delegate { return hpVolume.Muted; }, delegate(bool x) { hpVolume.Mute(x); }, 0, delegate { return hpVolume.Now < 0 ? "" : Pct(hpVolume.Now); });
            streamPick = Picker("Stream mix device", delegate(DeviceInfo d) { s.StreamOut.DeviceId = d.Id; s.StreamOut.DeviceName = d.Name; });
            streamFader = new Fader { Value = s.StreamOut.Volume }; streamFader.Changed += delegate(double v) { s.StreamOut.Volume = (float)v; };
            Section(p, "Stream mix", streamPick, streamFader, "Stream mix", delegate { return s.StreamOut.Mute; }, delegate(bool x) { s.StreamOut.Mute = x; }, 1, delegate { return Pct(s.StreamOut.Volume); });
            micPick = Picker("Microphone", delegate(DeviceInfo d) { s.Mic.DeviceId = d.Id; s.Mic.DeviceName = d.Name; });
            Section(p, "Mic input", micPick, null, null, null, null, 2, null);
            cablePick = Picker("Mic output", delegate(DeviceInfo d) { s.Cable.DeviceId = d.Id; s.Cable.DeviceName = d.Name; });
            cableFader = new Fader { Value = s.Cable.Volume, Color = Col[4] }; cableFader.Changed += delegate(double v) { s.Cable.Volume = (float)v; };
            Section(p, "Voice chat (Discord, games)", cablePick, cableFader, "Voice chat", delegate { return s.Cable.Mute; }, delegate(bool x) { s.Cable.Mute = x; }, 3, delegate { return Pct(s.Cable.Volume); });
            p.Children.Add(Head("Shortcuts")); Grid k = new Grid(); for (int c = 0; c < 3; c++) k.ColumnDefinitions.Add(new ColumnDefinition { Width = c == 0 ? new GridLength(52) : Star }); for (int r = 0; r < 4; r++) k.RowDefinitions.Add(new RowDefinition { Height = r == 0 ? Auto : new GridLength(30) });
            Put(k, Label("Personal", 12, Ui.Dim), 0, 1); Put(k, Label("Stream", 12, Ui.Dim), 0, 2); string[] n = { "Down", "Up", "Mute" };
            for (int i = 0; i < 6; i++)
            {
                int id = i; if (i < 3) Put(k, Label(n[i], 12, Ui.Dim), i + 1, 0);
                Button b = keyBtn[i] = Btn("", delegate { StartCapture(id); }); b.LostKeyboardFocus += delegate { if (capturing == id) CancelCapture(); }; b.Padding = new Thickness(2); b.FontSize = 11; b.Margin = new Thickness(0, 3, 4, 0); b.ToolTip = "Click, then press a shortcut. Esc clears it; click elsewhere to leave it as it was."; AutomationProperties.SetName(b, (i < 3 ? "Personal " : "Stream ") + n[i % 3] + " shortcut"); Put(k, b, i % 3 + 1, i < 3 ? 1 : 2);
            }
            p.Children.Add(k); KeyText(); Border card = Card(new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }); card.Padding = new Thickness(14); return card;
        }

        void Section(StackPanel p, string title, ComboBox pick, Fader f, string name, Func<bool> get, Action<bool> set, int slot, Func<string> pct)
        {
            TextBlock h = Label(title, 12, Ui.Dim); h.Margin = new Thickness(0, 0, 0, 5); p.Children.Add(h); p.Children.Add(pick);
            if (f != null)
            {
                DockPanel r = new DockPanel { Margin = new Thickness(-9, 6, 0, 0) }; f.Height = 24; Named(f, name + " volume"); Button m = Mute(name, get, set); DockPanel.SetDock(m, Dock.Right); r.Children.Add(m);
                TextBlock v = Label("", 12, Ui.Dim); v.Width = 36; v.TextAlignment = TextAlignment.Right; v.Margin = new Thickness(0, 0, 6, 0); DockPanel.SetDock(v, Dock.Right); r.Children.Add(v); r.Children.Add(f); p.Children.Add(r);
                redraw.Add(delegate { v.Text = pct(); f.Muted = get(); }); f.Changed += delegate { v.Text = pct(); }; v.Text = pct(); f.Muted = get();
            }
            note[slot] = new TextBlock { FontSize = 11, Foreground = Ui.Warn, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 9) }; p.Children.Add(note[slot]);
        }

        Border Strip(int i)
        {
            bool mic = i == 4; string title = mic ? "Mic" : s.Lines[i].Name; Grid g = Rows(Auto, Auto, Star, Auto, new GridLength(112));
            TextBlock t = Label(title, 16, Col[i]); t.FontWeight = FontWeights.SemiBold; t.HorizontalAlignment = HorizontalAlignment.Center; Put(g, t, 0, 0);
            FrameworkElement sub; if (mic) { Button fx = Btn("Filters", delegate { Page(true); }); fx.FontSize = 12; fx.Padding = new Thickness(10, 3, 10, 3); fx.HorizontalAlignment = HorizontalAlignment.Center; sub = fx; }
            else if (i == 3) { Button rm = Btn("Remove", delegate { foreach (string a in InLine(3)) engine.Lines.Assign(a, -1); s.ShowAux = false; ShowAux(); appsKey = ""; }); rm.FontSize = 12; rm.Padding = new Thickness(10, 3, 10, 3); rm.HorizontalAlignment = HorizontalAlignment.Center; sub = rm; }
            else sub = new Border { Height = 25 };
            sub.Margin = new Thickness(0, 6, 0, 6); Put(g, sub, 1, 0);
            Grid pair = new Grid(); pair.ColumnDefinitions.Add(new ColumnDefinition()); pair.ColumnDefinitions.Add(new ColumnDefinition());
            if (mic)
            {
                ChannelSettings c = s.Mic;
                Put(pair, Column(i, true, title, c.You, delegate(float v) { c.You = v; }, delegate { return c.YouMute; }, delegate(bool x) { c.YouMute = x; engine.Refresh(); }), 0, 0);
                Put(pair, Column(i, false, title, c.Mix, delegate(float v) { c.Mix = v; }, delegate { return c.MixMute; }, delegate(bool x) { c.MixMute = x; }), 0, 1);
            }
            else
            {
                LineSettings l = s.Lines[i];
                Put(pair, Column(i, true, title, l.Volume, delegate(float v) { l.Volume = v; }, delegate { return l.Mute; }, delegate(bool x) { l.Mute = x; }), 0, 0);
                Put(pair, Column(i, false, title, l.Stream, delegate(float v) { l.Stream = v; }, delegate { return l.StreamMute; }, delegate(bool x) { l.StreamMute = x; }), 0, 1);
            }
            Put(g, pair, 2, 0); TextBlock al = Label(mic ? "Voice chat level" : "Apps", 12, Ui.Dim); al.Margin = new Thickness(0, 8, 0, 4); Put(g, al, 3, 0);
            if (mic)
            {
                StackPanel p = new StackPanel(); TextBlock x = new TextBlock { FontSize = 12, Foreground = Ui.Dim, TextWrapping = TextWrapping.Wrap, Text = "Set on the Filters page. In Discord, choose CABLE Output as your mic." }; p.Children.Add(x); Put(g, p, 4, 0);
            }
            else
            {
                box[i] = new StackPanel { Background = Ui.Well, MinHeight = 96 }; DropOn(box[i], i);
                Put(g, new Border { Background = Ui.Well, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(5), Child = new ScrollViewer { Content = box[i], VerticalScrollBarVisibility = ScrollBarVisibility.Auto } }, 4, 0);
            }
            Border b = Card(g); b.Padding = new Thickness(10, 12, 10, 12); b.Margin = new Thickness(4, 0, 4, 0); return b;
        }

        UIElement Column(int i, bool mine, string title, float val, Action<float> set, Func<bool> muted, Action<bool> mute)
        {
            DockPanel d = new DockPanel(); string n = mine ? "You" : "Stream"; TextBlock t = Label(n, 12, Ui.Dim); t.HorizontalAlignment = HorizontalAlignment.Center; DockPanel.SetDock(t, Dock.Top); d.Children.Add(t);
            Fader f = Named(new Fader { Vertical = true, Color = Col[i], Value = val, MinHeight = 110, Margin = new Thickness(0, 4, 0, 2) }, title + " " + n + " volume"); if (mine) you[i] = f; else send[i] = f;
            TextBlock pct = Label(Pct(val), 12, Ui.Dim); pct.HorizontalAlignment = HorizontalAlignment.Center; pct.Margin = new Thickness(0, 0, 0, 5); f.Changed += delegate(double v) { set((float)v); pct.Text = Pct(v); };
            Button m = Mute(title + " " + n, muted, mute); redraw.Add(delegate { f.Muted = muted(); }); f.Muted = muted();
            DockPanel.SetDock(m, Dock.Bottom); DockPanel.SetDock(pct, Dock.Bottom); d.Children.Add(m); d.Children.Add(pct); d.Children.Add(f); return d;
        }

        // ---- apps: drag a chip onto a channel, or click it for a menu
        List<string> InLine(int line) { List<string> r = new List<string>(); lock (s.Sync) foreach (AppLine a in s.Apps) if (a.Line == line) r.Add(a.Id); return r; }

        void DropOn(Panel p, int line)
        {
            p.AllowDrop = true; p.Drop += delegate(object o, DragEventArgs e) { string a = e.Data.GetData("TwinMix.App") as string; if (a != null) Move(a, line); };
        }
        void Move(string app, int line) { engine.Lines.Assign(app, line); appsKey = ""; Dispatcher.BeginInvoke(new Action(RefreshApps)); }

        Button Chip(string app, string shown, int line, bool on)
        {
            string where = AppId.IsPath(app) ? app + "\n" : "";
            Button b = new Button { Content = shown, FontSize = 12, Padding = new Thickness(10, 3, 10, 3), Margin = line < 0 ? new Thickness(0, 0, 6, 6) : new Thickness(0, 0, 0, 4), Foreground = line < 0 ? Ui.Text : Col[line], BorderBrush = line < 0 ? Ui.Line : Col[line], Opacity = on ? 1 : 0.5, ToolTip = where + (on ? "Drag to a channel, or click" : "Not running"), Style = (Style)FindResource("Chip") };
            AutomationProperties.SetName(b, "App " + shown); Point start = new Point(); bool down = false;
            b.PreviewMouseLeftButtonDown += delegate(object o, MouseButtonEventArgs e) { start = e.GetPosition(this); down = true; };
            b.PreviewMouseLeftButtonUp += delegate { down = false; };
            b.PreviewMouseMove += delegate(object o, MouseEventArgs e)
            {
                if (!down || e.LeftButton != MouseButtonState.Pressed || (e.GetPosition(this) - start).Length < 6) return;
                down = false; dragging = true; try { DragDrop.DoDragDrop(b, new DataObject("TwinMix.App", app), DragDropEffects.Move); } finally { dragging = false; }
            };
            b.Click += delegate
            {
                ContextMenu m = new ContextMenu { PlacementTarget = b }; string[] names = { "No channel", "Game", "Chat", "Media", "Aux" };
                for (int i = -1; i < (s.ShowAux ? 4 : 3); i++) { int to = i; MenuItem x = new MenuItem { Header = names[i + 1], IsChecked = i == line }; x.Click += delegate { Move(app, to); }; m.Items.Add(x); }
                dragging = true; m.Closed += delegate { dragging = false; }; m.IsOpen = true;
            };
            return b;
        }
        bool dragging;

        void RefreshApps()
        {
            if (dragging) return; List<string> playing = engine.Lines.Playing; string k = "x";
            // Keyed by where each app is. A saved app that is playing right now shows once, under its current path.
            Dictionary<string, int> all = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            lock (s.Sync)
            {
                // Only apps that are open are shown. A closed app keeps its channel and shows up there again when it next plays.
                foreach (string a in playing) { AppLine e = s.Find(a); all[a] = e == null ? -1 : e.Line; }
            }
            // Two different apps with the same name get their folder added.
            Dictionary<string, int> names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string a in all.Keys) { string n = AppId.Name(a); int c; names.TryGetValue(n, out c); names[n] = c + 1; }
            List<KeyValuePair<string, string>> order = new List<KeyValuePair<string, string>>();
            foreach (string a in all.Keys) { string n = AppId.Name(a), f = AppId.Folder(a); order.Add(new KeyValuePair<string, string>(a, names[n] > 1 && f != "" ? n + " (" + f + ")" : n)); }
            order.Sort(delegate(KeyValuePair<string, string> x, KeyValuePair<string, string> y) { int c = StringComparer.OrdinalIgnoreCase.Compare(x.Value, y.Value); return c != 0 ? c : StringComparer.OrdinalIgnoreCase.Compare(x.Key, y.Key); });
            foreach (KeyValuePair<string, string> x in order) k += x.Key + "\u0001" + all[x.Key];
            if (k == appsKey) return; appsKey = k; others.Children.Clear(); foreach (Panel p in box) if (p != null) p.Children.Clear();
            foreach (KeyValuePair<string, string> x in order) { int l = all[x.Key]; if (l >= box.Length || (l >= 0 && box[l] == null)) l = -1; (l < 0 ? (Panel)others : box[l]).Children.Add(Chip(x.Key, x.Value, l, true)); } // only open apps are listed
            othersNote.Text = others.Children.Count == 0 ? "Apps appear here when they play sound." : "";
        }

        // ---- mic page top
        void BuildMic()
        {
            micPage.RowDefinitions.Add(new RowDefinition { Height = Auto }); micPage.RowDefinitions.Add(new RowDefinition { Height = Star });
            Grid g = new Grid { Margin = new Thickness(-6, 0, -6, 12) }; for (int i = 0; i < 3; i++) g.ColumnDefinitions.Add(new ColumnDefinition());
            StackPanel a = new StackPanel(); a.Children.Add(Head("Voice chat level")); DockPanel lv = new DockPanel { Margin = new Thickness(-9, 0, 0, 0) };
            level = Named(new Fader { Height = 24, Color = Col[4], Value = s.Mic.Stream }, "Mic volume"); level.Changed += delegate(double v) { s.Mic.Stream = (float)v; };
            Button mute = Mute("mic", delegate { return s.Mic.StreamMute; }, delegate(bool x) { s.Mic.StreamMute = x; }); redraw.Add(delegate { level.Muted = s.Mic.StreamMute; }); level.Muted = s.Mic.StreamMute; DockPanel.SetDock(mute, Dock.Right); lv.Children.Add(mute); lv.Children.Add(level); a.Children.Add(lv);
            StackPanel b = new StackPanel(); b.Children.Add(Head("Boost")); DockPanel bs = new DockPanel { Margin = new Thickness(-9, 0, 0, 0) }; TextBlock bv = Label(Db(s.Mic.BoostDb), 12, Ui.Dim); bv.Width = 52; bv.TextAlignment = TextAlignment.Right; DockPanel.SetDock(bv, Dock.Right);
            Fader bf = Named(new Fader { Height = 24, Min = 0, Max = 24, Default = 12, Step = 1, ShowMeter = false, Color = Col[4], Value = s.Mic.BoostDb }, "Mic boost"); bf.Changed += delegate(double v) { s.Mic.BoostDb = (float)v; bv.Text = Db(v); }; redraw.Add(delegate { bf.Value = s.Mic.BoostDb; bv.Text = Db(s.Mic.BoostDb); level.Value = s.Mic.Stream; }); bs.Children.Add(bv); bs.Children.Add(bf); b.Children.Add(bs);
            StackPanel h = new StackPanel(); h.Children.Add(Head("Listen to yourself")); hear = Toggle("Hear my filtered voice", false, delegate(bool x) { if (s.Mic.YouMute == !x) return; s.Mic.YouMute = !x; engine.Refresh(); foreach (Action r in redraw) r(); }); hear.Margin = new Thickness(0, 3, 0, 0); redraw.Add(delegate { hear.IsChecked = !s.Mic.YouMute; }); h.Children.Add(hear);
            UIElement[] cards = { Card(a), Card(b), Card(h) }; for (int i = 0; i < 3; i++) { ((Border)cards[i]).Margin = new Thickness(6, 0, 6, 0); Put(g, cards[i], 0, i); }
            Put(micPage, g, 0, 0); Put(micPage, filters, 1, 0); BuildFilters();
        }

        // ---- shortcuts
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
        readonly bool[] keyOk = { true, true, true, true, true, true };

        void RegisterKeys()
        {
            Unregister();
            if (hwnd != null) for (int i = 0; i < 6; i++) { int k = s.Keys[i]; keyOk[i] = k == 0 || RegisterHotKey(hwnd.Handle, 100 + i, (uint)(k >> 16) | (i % 3 == 2 ? 0x4000u : 0), (uint)(k & 0xFFFF)); } // holding a mute key must not flip it repeatedly
            KeyText();
        }
        void Unregister() { if (hwnd != null) for (int i = 0; i < 6; i++) UnregisterHotKey(hwnd.Handle, 100 + i); }
        void StartCapture(int id) { CancelCapture(); Unregister(); capturing = id; keyBtn[id].Content = "Press keys"; }
        void CancelCapture() { if (capturing < 0) return; capturing = -1; RegisterKeys(); }
        void KeyText()
        {
            for (int i = 0; i < 6; i++)
            {
                int k = s.Keys[i], m = k >> 16; string t = "";
                if (k != 0) t = ((m & 2) != 0 ? "Ctrl+" : "") + ((m & 1) != 0 ? "Alt+" : "") + ((m & 4) != 0 ? "Shift+" : "") + KeyInterop.KeyFromVirtualKey(k & 0xFFFF);
                keyBtn[i].Content = !keyOk[i] ? "In use" : t == "" ? "None" : t; keyBtn[i].Foreground = !keyOk[i] ? Ui.Warn : t == "" ? Ui.Dim : Ui.Text;
            }
        }
        void CaptureKey(object o, KeyEventArgs e)
        {
            if (capturing < 0) return; Key k = e.Key == Key.System ? e.SystemKey : e.Key; e.Handled = true;
            if (k == Key.LeftCtrl || k == Key.RightCtrl || k == Key.LeftAlt || k == Key.RightAlt || k == Key.LeftShift || k == Key.RightShift || k == Key.LWin || k == Key.RWin) return;
            ModifierKeys m = Keyboard.Modifiers; int mods = ((m & ModifierKeys.Alt) != 0 ? 1 : 0) | ((m & ModifierKeys.Control) != 0 ? 2 : 0) | ((m & ModifierKeys.Shift) != 0 ? 4 : 0);
            bool free = (k >= Key.F1 && k <= Key.F24) || (k >= Key.BrowserBack && k <= Key.LaunchApplication2), two = (mods & (mods - 1)) != 0;
            if (k != Key.Escape && ((!free && !two) || (k == Key.F4 && mods == 1))) { keyBtn[capturing].Content = "Use Ctrl+Alt"; return; } // Ctrl+C or Alt+F4 would stop working everywhere else
            int v = k == Key.Escape ? 0 : mods << 16 | KeyInterop.VirtualKeyFromKey(k), me = capturing; capturing = -1; s.Keys[me] = v;
            if (v != 0) for (int i = 0; i < 6; i++) if (i != me && s.Keys[i] == v) s.Keys[i] = 0;
            RegisterKeys();
        }
        IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            int id = (int)w.ToInt64() - 100; if (msg == 0x0312 && id >= 0 && id < 6) { handled = true; Shortcut(id); }
            return IntPtr.Zero;
        }
        void Shortcut(int id)
        {
            if (id == 2) { if (hpVolume.Now >= 0) hpVolume.Mute(!hpVolume.Muted); }
            else if (id < 2) { if (hpVolume.Now >= 0) hpVolume.Set(Math.Max(0, Math.Min(1, hpVolume.Now + (id == 0 ? -0.05f : 0.05f)))); }
            else if (id == 5) s.StreamOut.Mute = !s.StreamOut.Mute;
            else { s.StreamOut.Volume = Math.Max(0, Math.Min(1, s.StreamOut.Volume + (id == 3 ? -0.05f : 0.05f))); streamFader.Value = s.StreamOut.Volume; }
            foreach (Action a in redraw) a(); if (!timer.IsEnabled) Save();
        }

        // ---- live
        void TickMixer()
        {
            for (int i = 0; i < 4; i++) { peak[i] = Math.Max(engine.Lines.Peak[i], peak[i] * 0.86f); engine.Lines.Peak[i] = 0; you[i].Meter = peak[i] * engine.Lines.Gain(i); send[i].Meter = peak[i] * engine.Lines.StreamGain(i); }
            Source m = engine.Sources[0]; micPeak = Math.Max(m.Peak, micPeak * 0.86f); m.Peak = 0;
            level.Meter = Math.Min(1, micPeak * engine.Gain(0, 1)); you[4].Meter = Math.Min(1, micPeak * engine.Gain(0, 0)); send[4].Meter = Math.Min(1, micPeak * engine.Gain(0, 2));
            for (int i = 1; i < 3; i++) { Output o = engine.Outputs[i]; outPeak[i] = Math.Max(o.Peak, outPeak[i] * 0.86f); o.Peak = 0; (i == 1 ? cableFader : streamFader).Meter = outPeak[i]; }
            if (hpVolume.Now >= 0 && !hpFader.IsMouseCaptured && Math.Abs(hpFader.Value - hpVolume.Now) > 0.004) hpFader.Value = hpVolume.Now;
        }
        readonly float[] outPeak = new float[3];
        void TickNotes()
        {
            string[] n = { engine.Notes[1] ?? engine.Outputs[0].Error, engine.Notes[3] ?? engine.Outputs[2].Error, engine.Notes[0] ?? engine.Sources[0].Error, engine.Notes[2] ?? engine.Outputs[1].Error };
            for (int i = 0; i < 4; i++) if (note[i].Text != (n[i] ?? "")) note[i].Text = n[i] ?? "";
            DeviceInfo hd = Devices.Resolve(engine.Render, s.Headphones.DeviceId, s.Headphones.DeviceName); string d = engine.DefaultRender, hp = hd == null ? "" : hd.Id; // apps play to Windows' default device, whatever is picked here
            if (note[0].Text == "" && !string.IsNullOrEmpty(hp) && !string.IsNullOrEmpty(d) && !string.Equals(d, hp, StringComparison.OrdinalIgnoreCase)) note[0].Text = "Windows plays apps to another device.";
            foreach (Action a in redraw) a(); RefreshApps();
        }
    }
}
