using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace TwinMix
{
    // Single writer, many readers.
    public sealed class Ring
    {
        public const int Frames = 1 << 16, Mask = Frames - 1;
        public readonly float[] Data = new float[Frames * 2];
        long written;
        public long Written { get { return Volatile.Read(ref written); } }
        public void Write(float[] b, int n)
        {
            long w = written;
            for (int i = 0; i < n; i++) { int p = (int)((w + i) & Mask) * 2; Data[p] = b[2 * i]; Data[p + 1] = b[2 * i + 1]; }
            Volatile.Write(ref written, w + n);
        }
    }

    // Reads a ring at a very slightly variable speed, so two devices with different clocks stay in step.
    public sealed class Reader
    {
        readonly Ring ring;
        double pos, fill; float gain, lastL, lastR; bool primed; int fade;
        int stoppedAt = Environment.TickCount - 10000;
        public int Target = 1200; public int Underruns;
        public double Latency { get { return fill; } }
        public bool Primed { get { return primed; } }
        public Reader(Ring r) { ring = r; }

        public void Mix(float[] o, int n, float want)
        {
            long w = ring.Written; float g = gain, dg = (want - gain) / n; gain = want;
            double avail = w - pos;
            if (!primed)
            {
                if (pos == 0 && w > 0 && fill == 0 && Underruns == 0 && avail > Target * 2) pos = w; // joined late
                avail = w - pos;
                if (avail < Target) { Tail(o, 0, n); return; }
                // A gap this short was jitter, not an app going quiet: keep a bigger cushion.
                if (Environment.TickCount - stoppedAt < 100) Target = Math.Min(2880, Target + 240);
                pos = w - Target; fill = Target; primed = true; fade = 0;
            }
            avail = w - pos;
            if (avail > Target * 4 + n) { pos = w - Target; avail = Target; fill = Target; fade = 0; }
            fill += (avail - fill) * 0.02;
            double step = 1 + Math.Max(-0.004, Math.Min(0.004, (fill - Target) / Target * 0.01));
            float[] d = ring.Data;
            for (int i = 0; i < n; i++)
            {
                long ip = (long)pos;
                if (ip + 3 > w)
                {
                    primed = false; Underruns++; stoppedAt = Environment.TickCount; pos = w;
                    Tail(o, i, n); return;
                }
                float t = (float)(pos - ip);
                int a = (int)((ip - 1) & Ring.Mask) * 2, b = (int)(ip & Ring.Mask) * 2, c = (int)((ip + 1) & Ring.Mask) * 2, e = (int)((ip + 2) & Ring.Mask) * 2;
                float l = Hermite(d[a], d[b], d[c], d[e], t), r = Hermite(d[a + 1], d[b + 1], d[c + 1], d[e + 1], t);
                if (fade < 96) { float f = fade++ / 96f; l *= f; r *= f; }
                g += dg; lastL = l * g; lastR = r * g;
                o[2 * i] += lastL; o[2 * i + 1] += lastR;
                pos += step;
            }
        }

        void Tail(float[] o, int from, int n)
        {
            for (int i = from; i < n && (lastL != 0 || lastR != 0); i++)
            {
                lastL *= 0.95f; lastR *= 0.95f;
                if (Math.Abs(lastL) + Math.Abs(lastR) < 1e-6f) lastL = lastR = 0;
                o[2 * i] += lastL; o[2 * i + 1] += lastR;
            }
        }

        static float Hermite(float a, float b, float c, float d, float t)
        {
            float c1 = 0.5f * (c - a), c2 = a - 2.5f * b + 2f * c - 0.5f * d, c3 = 0.5f * (d - a) + 1.5f * (b - c);
            return ((c3 * t + c2) * t + c1) * t + b;
        }
    }

    public abstract class Worker
    {
        [DllImport("avrt.dll", CharSet = CharSet.Unicode)] static extern IntPtr AvSetMmThreadCharacteristicsW(string task, ref int index);
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        Thread thread; volatile bool stop; volatile string target;
        public volatile string Error; public volatile bool Running;
        public float Peak;
        protected bool Keep(string id) { return !stop && target == id; }

        public string Target { get { return target; } set { if (target != value) { target = value; wake.Set(); } } }

        public void Start()
        {
            thread = new Thread(Loop); thread.IsBackground = true; thread.Priority = ThreadPriority.Highest; thread.Start();
        }
        public void Stop() { stop = true; wake.Set(); if (thread != null) thread.Join(3000); }

        void Loop()
        {
            int ix = 0; AvSetMmThreadCharacteristicsW("Pro Audio", ref ix);
            while (!stop)
            {
                string id = target;
                if (string.IsNullOrEmpty(id)) { Error = null; Peak = 0; wake.WaitOne(1000); continue; }
                try { Run(id); Error = null; }
                catch (Exception e) { Error = Explain(e); }
                Running = false; Peak = 0;
                if (Error != null) wake.WaitOne(2000);
            }
        }

        static string Explain(Exception e)
        {
            switch ((uint)e.HResult)
            {
                case 0x88890004: return "Disconnected. Reconnecting...";
                case 0x8889000A: return "Another app has exclusive use of this device.";
                case 0x80070005: return "Windows is blocking access. Check microphone privacy settings.";
                default: return e.Message;
            }
        }
        protected abstract void Run(string id);
    }

    public sealed class Source : Worker
    {
        public readonly ChannelSettings Settings; public readonly Ring Ring = new Ring(); public readonly Chain Chain;
        public Source(ChannelSettings s) { Settings = s; Chain = new Chain(s.Mic); }

        protected override void Run(string id)
        {
            bool mic = Settings.Mic; int ch = mic ? 1 : 2; float[] raw = new float[9600], b = new float[9600];
            using (Stream s = new Stream(id, mic, !mic, ch))
            {
                Devices.Check(s.Client.Start()); Running = true; Error = null; int heard = Environment.TickCount;
                while (Keep(id))
                {
                    s.Event.WaitOne(200);
                    uint next; Devices.Check(s.Capture.GetNextPacketSize(out next));
                    if (next > 0) heard = Environment.TickCount;
                    else if (mic && Environment.TickCount - heard > 2000) throw new COMException("Device stopped responding.", unchecked((int)0x88890004)); // reopen it
                    while (next > 0)
                    {
                        IntPtr p; uint n, flags; ulong x, y;
                        Devices.Check(s.Capture.GetBuffer(out p, out n, out flags, out x, out y));
                        int f = (int)n;
                        if (b.Length < f * 2) { raw = new float[f * 2]; b = new float[f * 2]; }
                        if ((flags & 2) != 0) Array.Clear(b, 0, f * 2);
                        else if (mic) { Marshal.Copy(p, raw, 0, f); for (int i = 0; i < f; i++) b[2 * i] = b[2 * i + 1] = raw[i]; }
                        else Marshal.Copy(p, b, 0, f * 2);
                        Devices.Check(s.Capture.ReleaseBuffer(n));
                        for (int i = 0; i < f * 2; i++) if (!(Math.Abs(b[i]) <= 8f)) b[i] = 0; // a NaN would poison every filter for good
                        if (f > 0) { Chain.Process(b, f, Settings.Fx); Ring.Write(b, f); Meter(b, f); }
                        Devices.Check(s.Capture.GetNextPacketSize(out next));
                    }
                }
            }
        }

        void Meter(float[] b, int n)
        {
            float m = 0; for (int i = 0; i < n * 2; i++) { float a = Math.Abs(b[i]); if (a > m) m = a; }
            if (m > Peak) Peak = m;
        }
    }

    public sealed class Output : Worker
    {
        public readonly OutputSettings Settings; readonly Engine engine; readonly int index; public readonly Reader[] Readers;
        float gain, limiter = 1;
        public Output(Engine e, int i, OutputSettings o)
        {
            engine = e; index = i; Settings = o; Readers = new Reader[e.Sources.Length];
            for (int k = 0; k < Readers.Length; k++) Readers[k] = new Reader(e.Sources[k].Ring);
        }

        public void Fill(float[] b, int n)
        {
            Array.Clear(b, 0, n * 2);
            for (int k = 0; k < Readers.Length; k++)
                Readers[k].Mix(b, n, engine.Gain(k, index));
            if (index == 2) foreach (Tap t in engine.Lines.Taps) t.Reader.Mix(b, n, t.Gain);
            float want = Settings.Mute ? 0 : Settings.Volume * Settings.Volume, dg = (want - gain) / n, m = 0;
            for (int i = 0; i < n; i++)
            {
                gain += dg;
                float l = b[2 * i] * gain, r = b[2 * i + 1] * gain, pk = Math.Max(Math.Abs(l), Math.Abs(r));
                if (!(pk <= 1e6f)) l = r = pk = 0;
                limiter += (1 - limiter) * 0.0002f;
                if (pk * limiter > 0.98f) limiter = 0.98f / pk;
                b[2 * i] = l * limiter; b[2 * i + 1] = r * limiter;
                if (pk * limiter > m) m = pk * limiter;
            }
            gain = want;
            if (m > Peak) Peak = m;
        }

        protected override void Run(string id)
        {
            using (Stream s = new Stream(id, false, false, 2))
            {
                float[] b = new float[s.Buffer * 2];
                Devices.Check(s.Client.Start()); Running = true; Error = null;
                while (Keep(id))
                {
                    if (!s.Event.WaitOne(2000)) throw new COMException("Device stopped responding.", unchecked((int)0x88890004));
                    uint pad; Devices.Check(s.Client.GetCurrentPadding(out pad));
                    int n = (int)(s.Buffer - pad); if (n <= 0) continue;
                    IntPtr p; Devices.Check(s.Render.GetBuffer((uint)n, out p));
                    Fill(b, n); Marshal.Copy(b, 0, p, n * 2);
                    Devices.Check(s.Render.ReleaseBuffer((uint)n, 0));
                }
            }
        }
    }
}
