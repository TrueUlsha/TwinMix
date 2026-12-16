using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Media;

namespace TwinMix
{
    static class Ui
    {
        public static SolidColorBrush B(string hex) { SolidColorBrush b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
        public static readonly Brush Back = B("#161618"), Card = B("#1F1F22"), Track = B("#333338"), Text = B("#F2F0EC"), Dim = B("#A5A29C"), Warn = B("#FF8A70"), Knob = B("#F2F0EC"), Line = B("#2C2C30");
        public static readonly Brush[] Channel = { B("#8FC77A"), B("#6FB3E0"), B("#D58BC4"), B("#F0B860"), B("#F08A5D") };
        // The polish: drawn once and frozen, so it costs nothing per frame.
        public static LinearGradientBrush G(string a, string b, bool across)
        {
            LinearGradientBrush g = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(a), (Color)ColorConverter.ConvertFromString(b), across ? new Point(0, 0) : new Point(0, 0), across ? new Point(1, 1) : new Point(0, 1));
            g.Freeze(); return g;
        }
        public static readonly Brush Window = G("#1B1A21", "#111113", false), CardFill = G("#24242A", "#1C1C20", false), CardEdge = G("#3A3A44", "#24242A", false),
            Title = G("#F6C97A", "#F08A5D", true), KnobFill = G("#FFFFFF", "#D4D1CB", false), Well = B("#141417");
        static readonly System.Collections.Generic.Dictionary<Brush, Brush[]> meters = new System.Collections.Generic.Dictionary<Brush, Brush[]>();
        // A channel colour as a meter: deeper at the start, full colour at the top. [0] runs upward, [1] runs to the right.
        public static Brush[] MeterFill(Brush c)
        {
            Brush[] r; if (meters.TryGetValue(c, out r)) return r;
            SolidColorBrush s = c as SolidColorBrush; if (s == null) return meters[c] = new[] { c, c };
            Color hi = s.Color, lo = Color.FromArgb(hi.A, (byte)(hi.R * 0.55), (byte)(hi.G * 0.55), (byte)(hi.B * 0.55));
            LinearGradientBrush up = new LinearGradientBrush(hi, lo, new Point(0, 0), new Point(0, 1)), right = new LinearGradientBrush(lo, hi, new Point(0, 0), new Point(1, 0));
            up.Freeze(); right.Freeze(); return meters[c] = new Brush[] { up, right };
        }
        public static FormattedText Ft(string s, double size, Brush b)
        {
            return new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, b);
        }
    }

    interface IAdjustable { double Now { get; set; } double Low { get; } double High { get; } double Small { get; } string Label(string name); }

    // Lets screen readers and voice control read and set the drawn controls.
    sealed class AdjustPeer : FrameworkElementAutomationPeer, IRangeValueProvider
    {
        readonly IAdjustable a;
        public AdjustPeer(FrameworkElement e) : base(e) { a = (IAdjustable)e; }
        protected override string GetClassNameCore() { return "Slider"; }
        protected override string GetNameCore() { return a.Label(base.GetNameCore()); }
        protected override AutomationControlType GetAutomationControlTypeCore() { return AutomationControlType.Slider; }
        public override object GetPattern(PatternInterface p) { return p == PatternInterface.RangeValue ? this : base.GetPattern(p); }
        public bool IsReadOnly { get { return !IsEnabled(); } }
        public double Value { get { return a.Now; } }
        public double Minimum { get { return a.Low; } }
        public double Maximum { get { return a.High; } }
        public double SmallChange { get { return a.Small; } }
        public double LargeChange { get { return a.Small * 5; } }
        public void SetValue(double v)
        {
            if (!IsEnabled()) throw new System.Windows.Automation.ElementNotEnabledException();
            a.Now = v;
        }
    }

    // Volume fader with a level meter in its track. Wheel and arrow keys adjust; double-click resets.
    public sealed class Fader : FrameworkElement, IAdjustable
    {
        double IAdjustable.Now { get { return v; } set { Set(value); } } double IAdjustable.Low { get { return Min; } } double IAdjustable.High { get { return Max; } } double IAdjustable.Small { get { return Step; } } string IAdjustable.Label(string n) { return n; }
        protected override AutomationPeer OnCreateAutomationPeer() { return new AdjustPeer(this); }
        public bool Vertical; public Brush Color = Ui.Text; public double Min = 0, Max = 1, Default = 1, Step = 0.02; public bool ShowMeter = true;
        double v, meter; bool muted;
        public event Action<double> Changed;
        public Fader() { Focusable = true; Cursor = Cursors.Hand; FocusVisualStyle = null; }
        public double Value { get { return v; } set { v = Math.Max(Min, Math.Min(Max, value)); InvalidateVisual(); } }
        int drawn = -1; // meter length last drawn, in quarter pixels
        public double Meter
        {
            set
            {
                meter = value; int px = (int)Math.Round(Scale(meter) * ((Vertical ? ActualHeight : ActualWidth) - 18) * 4);
                if (px != drawn) { drawn = px; InvalidateVisual(); }
            }
        }
        public bool Muted { set { if (muted != value) { muted = value; InvalidateVisual(); } } }

        void Set(double x)
        {
            x = Math.Max(Min, Math.Min(Max, x)); if (x == v) return;
            Value = x; if (Changed != null) Changed(x);
        }
        double At(Point p)
        {
            double t = Vertical ? 1 - (p.Y - 9) / Math.Max(1, ActualHeight - 18) : (p.X - 9) / Math.Max(1, ActualWidth - 18);
            return Min + t * (Max - Min);
        }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            Focus(); e.Handled = true; if (e.ClickCount == 2) { Set(Default); return; }
            CaptureMouse(); Set(At(e.GetPosition(this)));
        }
        protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) Set(At(e.GetPosition(this))); }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { ReleaseMouseCapture(); }
        protected override void OnMouseWheel(MouseWheelEventArgs e) { Set(v + Math.Sign(e.Delta) * Step); e.Handled = true; }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Up || e.Key == Key.Right) Set(v + Step);
            else if (e.Key == Key.Down || e.Key == Key.Left) Set(v - Step);
            else if (e.Key == Key.Home) Set(Default);
            else return;
            e.Handled = true;
        }
        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { InvalidateVisual(); }
        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { InvalidateVisual(); }

        protected override void OnRender(DrawingContext d)
        {
            double w = ActualWidth, h = ActualHeight, t = (v - Min) / (Max - Min); if (w < 20 || h < 18) return; Brush[] fill = Ui.MeterFill(Color);
            d.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            Pen focus = IsKeyboardFocused ? new Pen(Color, 2) : null;
            d.PushOpacity(muted ? 0.35 : 1);
            if (Vertical)
            {
                double x = w / 2, len = h - 18, y = 9 + (1 - t) * len, m = Scale(meter) * len;
                d.DrawRoundedRectangle(Ui.Track, null, new Rect(x - 4, 9, 8, len), 4, 4);
                if (ShowMeter) d.DrawRoundedRectangle(fill[0], null, new Rect(x - 4, 9 + len - m, 8, m), 4, 4);
                d.DrawRoundedRectangle(Ui.KnobFill, focus, new Rect(x - 15, y - 6, 30, 12), 5, 5);
                d.DrawLine(GripPen, new Point(x - 8, y), new Point(x + 8, y));
            }
            else
            {
                double y = h / 2, len = w - 18, x = 9 + t * len;
                d.DrawRoundedRectangle(Ui.Track, null, new Rect(9, y - 3, len, 6), 3, 3);
                d.DrawRoundedRectangle(fill[1], null, new Rect(9, y - 3, (ShowMeter ? Scale(meter) : t) * len, 6), 3, 3);
                d.DrawRoundedRectangle(Ui.KnobFill, focus, new Rect(x - 6, y - 9, 12, 18), 5, 5);
            }
            d.Pop();
        }
        static readonly Pen GripPen = MakeGrip();
        static Pen MakeGrip() { Pen p = new Pen(Ui.B("#9A968F"), 1.5); p.Freeze(); return p; }
        static double Scale(double peak) { return peak <= 0.001 ? 0 : Math.Max(0, Math.Min(1, 1 + 20 * Math.Log10(peak) / 60)); }
    }

    // Ten-band EQ: drag a point up or down, double-click to zero it.
    public sealed class EqCurve : FrameworkElement, IAdjustable
    {
        // One band at a time: left and right choose it.
        double IAdjustable.Now { get { return Bands[Math.Max(0, sel)]; } set { if (sel < 0) sel = 0; Set(sel, value); } } double IAdjustable.Low { get { return -12; } } double IAdjustable.High { get { return 12; } } double IAdjustable.Small { get { return 0.5; } }
        string IAdjustable.Label(string n) { return n + ", " + Eq.Freq[Math.Max(0, sel)] + " hertz"; }
        protected override AutomationPeer OnCreateAutomationPeer() { return new AdjustPeer(this); }
        public float[] Bands = new float[10]; public Brush Color = Ui.Text; public event Action Changed;
        int drag = -1, sel = -1;
        const double L = 46, R = 14, T = 14, Bt = 28, Lo = 20, Hi = 20000, Range = 14;
        public EqCurve() { Focusable = true; FocusVisualStyle = null; Cursor = Cursors.Hand; ClipToBounds = true; }

        double X(double f) { return L + Math.Log(f / Lo) / Math.Log(Hi / Lo) * (ActualWidth - L - R); }
        double Y(double db) { return T + (1 - (db + Range) / (2 * Range)) * (ActualHeight - T - Bt); }
        int Nearest(Point p) { int k = 0; for (int i = 1; i < 10; i++) if (Math.Abs(X(Eq.Freq[i]) - p.X) < Math.Abs(X(Eq.Freq[k]) - p.X)) k = i; return k; }
        void Set(int i, double db)
        {
            Bands[i] = (float)(Math.Round(Math.Max(-12, Math.Min(12, db)) * 2) / 2); InvalidateVisual(); if (Changed != null) Changed();
        }
        double DbAt(Point p) { return (1 - (p.Y - T) / (ActualHeight - T - Bt)) * 2 * Range - Range; }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            Focus(); e.Handled = true; Point p = e.GetPosition(this); sel = Nearest(p);
            if (e.ClickCount == 2) { drag = -1; Set(sel, 0); return; }
            drag = sel; CaptureMouse(); Set(drag, DbAt(p));
        }
        protected override void OnMouseMove(MouseEventArgs e) { if (drag >= 0 && IsMouseCaptured) Set(drag, DbAt(e.GetPosition(this))); }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { drag = -1; ReleaseMouseCapture(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (sel < 0) sel = 0;
            if (e.Key == Key.Left) sel = Math.Max(0, sel - 1); else if (e.Key == Key.Right) sel = Math.Min(9, sel + 1);
            else if (e.Key == Key.Up) Set(sel, Bands[sel] + 0.5); else if (e.Key == Key.Down) Set(sel, Bands[sel] - 0.5);
            else return;
            e.Handled = true; InvalidateVisual();
        }

        protected override void OnRender(DrawingContext d)
        {
            double w = ActualWidth, h = ActualHeight; if (w < 100 || h < 80) return;
            d.DrawRoundedRectangle(Ui.Back, null, new Rect(0, 0, w, h), 8, 8);
            Pen grid = new Pen(Ui.Line, 1);
            foreach (int db in new[] { 12, 6, 0, -6, -12 })
            {
                d.DrawLine(grid, new Point(L, Y(db)), new Point(w - R, Y(db)));
                FormattedText t = Ui.Ft((db > 0 ? "+" : "") + db, 11, Ui.Dim); d.DrawText(t, new Point(L - 10 - t.Width, Y(db) - t.Height / 2));
            }
            string[] names = { "31", "63", "125", "250", "500", "1k", "2k", "4k", "8k", "16k" };
            StreamGeometry g = new StreamGeometry();
            using (StreamGeometryContext c = g.Open())
                for (int i = 0; i <= 240; i++)
                {
                    double f = Lo * Math.Pow(Hi / Lo, i / 240.0); Point p = new Point(X(f), Y(Eq.Response(Bands, f)));
                    if (i == 0) c.BeginFigure(p, false, false); else c.LineTo(p, true, true);
                }
            d.DrawGeometry(null, new Pen(Color, 2), g);
            for (int i = 0; i < 10; i++)
            {
                double x = X(Eq.Freq[i]);
                FormattedText t = Ui.Ft(names[i], 11, Ui.Dim); d.DrawText(t, new Point(x - t.Width / 2, h - 22));
                d.DrawEllipse(Ui.Knob, i == sel ? new Pen(Color, 3) : null, new Point(x, Y(Bands[i])), 6, 6);
                if (i == sel)
                {
                    FormattedText v = Ui.Ft(Bands[i].ToString("+0.0;-0.0;0") + " dB", 11, Ui.Text);
                    d.DrawText(v, new Point(Math.Min(w - v.Width - 4, x - v.Width / 2), Y(Bands[i]) < T + 26 ? Y(Bands[i]) + 10 : Y(Bands[i]) - 25));
                }
            }
        }
    }
}
