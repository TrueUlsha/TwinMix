using System;

namespace TwinMix
{
    // Plain settings; the audio thread reads them once per block.
    public sealed class Fx
    {
        public bool EqOn = true;
        public float[] Eq = new float[10];
        public bool NoiseOn; public float Noise = 0.4f;
        public bool ImpactOn; public float Impact = 0.4f;
        public bool GateOn; public float GateDb = -60; public bool GateAuto;
        public bool CompOn; public float Comp = 0.3f;

        public Fx Clone() { Fx f = (Fx)MemberwiseClone(); f.Eq = (float[])Eq.Clone(); return f; }
    }

    public static class Eq
    {
        public static readonly double[] Freq = { 31.5, 63, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };
        public const double Q = 0.7;

        public static double[] Band(int i, double db) { return i == 0 ? Shelf(Freq[0], db) : Peak(Freq[i], db); }

        static double[] Shelf(double f, double db)
        {
            double a = Math.Pow(10, db / 40), w = 2 * Math.PI * f / 48000, c = Math.Cos(w), s = Math.Sqrt(a) * Math.Sin(w) / Q, a0 = (a + 1) + (a - 1) * c + s;
            return new[] { a * ((a + 1) - (a - 1) * c + s) / a0, 2 * a * ((a - 1) - (a + 1) * c) / a0, a * ((a + 1) - (a - 1) * c - s) / a0, -2 * ((a - 1) + (a + 1) * c) / a0, ((a + 1) + (a - 1) * c - s) / a0 };
        }

        public static double[] Peak(double f, double db)
        {
            double a = Math.Pow(10, db / 40), w = 2 * Math.PI * f / 48000, al = Math.Sin(w) / (2 * Q), c = Math.Cos(w), a0 = 1 + al / a;
            return new[] { (1 + al * a) / a0, -2 * c / a0, (1 - al * a) / a0, -2 * c / a0, (1 - al / a) / a0 };
        }

        // Combined response in dB, used to draw the curve.
        public static double Response(float[] bands, double f)
        {
            double w = 2 * Math.PI * f / 48000, sum = 0;
            for (int i = 0; i < 10; i++)
            {
                if (bands[i] == 0) continue;
                double[] k = Band(i, bands[i]);
                double nr = k[0] + k[1] * Math.Cos(w) + k[2] * Math.Cos(2 * w), ni = -k[1] * Math.Sin(w) - k[2] * Math.Sin(2 * w);
                double dr = 1 + k[3] * Math.Cos(w) + k[4] * Math.Cos(2 * w), di = -k[3] * Math.Sin(w) - k[4] * Math.Sin(2 * w);
                sum += 10 * Math.Log10((nr * nr + ni * ni) / (dr * dr + di * di));
            }
            return sum;
        }
    }

    // Processes an interleaved stereo block in place. Mic chains run in mono and copy to both sides.
    public sealed class Chain
    {
        readonly bool mic;
        readonly float[] bands = new float[10];
        readonly double[][] coef = new double[10][];
        readonly double[,] z1 = new double[10, 2], z2 = new double[10, 2];
        readonly Denoiser denoiser = new Denoiser();
        bool noiseWas;
        double fast, slow, impactGain = 1, gateEnv, gateGain = 1, floorDb = -70, comp, compGainDb;
        int hold; bool open; double learned;
        public float GateThreshold = -60;

        public Chain(bool mic) { this.mic = mic; }

        static double Coef(double ms) { return 1 - Math.Exp(-1.0 / (48 * ms)); }
        static readonly double A05 = Coef(0.5), A2 = Coef(2), A5 = Coef(5), A15 = Coef(15), A40 = Coef(40), A120 = Coef(120), A150 = Coef(150);

        public void Process(float[] b, int n, Fx fx)
        {
            if (mic)
            {
                if (fx.NoiseOn && !noiseWas) denoiser.Reset();
                noiseWas = fx.NoiseOn;
                if (fx.NoiseOn) denoiser.Process(b, n, fx.Noise);
                if (fx.ImpactOn) ImpactReduce(b, n, fx.Impact);
                if (fx.GateOn) Gate(b, n, fx); else { gateGain = 1; open = true; hold = 0; learned = 0; }
            }
            if (fx.EqOn) Equalize(b, n, fx.Eq);
            if (mic)
            {
                if (fx.CompOn) Compress(b, n, fx.Comp);
                for (int i = 0; i < n; i++) b[2 * i + 1] = b[2 * i];
            }
        }

        void Equalize(float[] b, int n, float[] want)
        {
            int channels = mic ? 1 : 2;
            for (int k = 0; k < 10; k++)
            {
                // Step towards the target so dragging a point doesn't click.
                float d = want[k] - bands[k];
                if (d != 0 || coef[k] == null)
                {
                    bands[k] = Math.Abs(d) < 0.05f ? want[k] : bands[k] + d * 0.35f;
                    coef[k] = Eq.Band(k, bands[k]);
                }
                if (bands[k] == 0 && want[k] == 0) { z1[k, 0] = z1[k, 1] = z2[k, 0] = z2[k, 1] = 0; continue; }
                double[] c = coef[k]; double b0 = c[0], b1 = c[1], b2 = c[2], a1 = c[3], a2 = c[4];
                for (int ch = 0; ch < channels; ch++)
                {
                    double s1 = z1[k, ch], s2 = z2[k, ch];
                    for (int i = ch; i < n * 2; i += 2)
                    {
                        double x = b[i], y = b0 * x + s1;
                        s1 = b1 * x - a1 * y + s2 + 1e-20; s2 = b2 * x - a2 * y;
                        b[i] = (float)y;
                    }
                    z1[k, ch] = s1; z2[k, ch] = s2;
                }
            }
        }

        // Pulls down sudden spikes (key clicks, desk bumps) relative to the recent level.
        void ImpactReduce(float[] b, int n, float amount)
        {
            for (int i = 0; i < n; i++)
            {
                double a = Math.Abs(b[2 * i]);
                fast += (a - fast) * (a > fast ? A05 : A15);
                slow += (a - slow) * (a > slow ? A40 : A150);
                double limit = 2.5 * Math.Max(slow, 0.004), g = fast > limit ? Math.Pow(limit / fast, amount) : 1;
                impactGain += (g - impactGain) * (g < impactGain ? A05 : A15);
                b[2 * i] = (float)(b[2 * i] * impactGain);
            }
        }

        void Gate(float[] b, int n, Fx fx)
        {
            double peak = 0;
            for (int i = 0; i < n; i++) peak = Math.Max(peak, Math.Abs(b[2 * i]));
            double db = 20 * Math.Log10(peak + 1e-9), seconds = n / 48000.0;
            // Noise floor: falls quickly, rises slowly, so speech barely moves it. Some mics (the Shure MV7) turn the room down
            // to -100 dB or less when nobody talks; learning from that would leave the gate wide open, so it learns above -90 dB.
            if (db > -90)
            {
                floorDb = db < floorDb ? floorDb + (db - floorDb) * Math.Min(1, seconds * 8) : Math.Min(db, floorDb + (learned < 2 ? 25 : 2.5) * seconds);
                learned += seconds;
            }
            floorDb = Math.Max(-90, floorDb);
            GateThreshold = fx.GateAuto ? (float)Math.Max(-70, Math.Min(-25, floorDb + 10)) : fx.GateDb;
            double up = Math.Pow(10, GateThreshold / 20), down = up * 0.63;
            for (int i = 0; i < n; i++)
            {
                double a = Math.Abs(b[2 * i]);
                gateEnv += (a - gateEnv) * (a > gateEnv ? A05 : A15);
                if (gateEnv > up) { open = true; hold = 7200; }
                else if (gateEnv > down && open) hold = 7200;
                else if (hold > 0) hold--;
                else open = false;
                gateGain += ((open ? 1 : 0) - gateGain) * (open ? A2 : A120);
                b[2 * i] = (float)(b[2 * i] * gateGain);
            }
        }

        void Compress(float[] b, int n, float level)
        {
            double thr = -12 - 18 * level, ratio = 1 + 4 * level, slope = 1 - 1 / ratio, makeup = -thr * slope * 0.5;
            for (int i = 0; i < n; i++)
            {
                double a = Math.Abs(b[2 * i]);
                comp += (a - comp) * (a > comp ? A5 : A120);
                if ((i & 7) == 0)
                {
                    double over = 20 * Math.Log10(comp + 1e-9) - thr;
                    compGainDb = Math.Pow(10, (makeup - (over > 0 ? over * slope : 0)) / 20);
                }
                b[2 * i] = (float)(b[2 * i] * compGainDb);
            }
        }
    }

    // Spectral noise suppression: minimum-statistics noise estimate + decision-directed Wiener gain.
    // Adds 1024 samples (21 ms) of delay.
    public sealed class Denoiser
    {
        const int N = 1024, Hop = 256, Half = N / 2, Sub = 38, Subs = 8, M = N / 2;
        readonly float[] input = new float[N], output = new float[N];
        readonly double[] win = new double[N], re = new double[N], im = new double[N], cos = new double[Half], sin = new double[Half];
        readonly double[] smooth = new double[Half + 1], cur = new double[Half + 1], prev = new double[Half + 1], noise = new double[Half + 1];
        readonly double[,] mins = new double[Subs, Half + 1];
        readonly int[] rev = new int[M]; readonly double[] zr = new double[M], zi = new double[M];
        int pos, frame, sub; bool first = true;
        // A frame only teaches the noise estimate once the mic has been open for Wait frames before and after it (128 ms each
        // way), so the fade when a mic like the MV7 closes or opens is never mistaken for a quieter room.
        const int Wait = 24;
        readonly double[][] seen = new double[Wait + 1][]; int seenAt, openRun;

        public Denoiser()
        {
            for (int i = 0; i < N; i++)
            {
                win[i] = Math.Sqrt(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / N));
            }
            for (int i = 0; i < M; i++) { int r = 0; for (int k = 0; k < 9; k++) if ((i & (1 << k)) != 0) r |= 1 << (8 - k); rev[i] = r; }
            for (int i = 0; i < Half; i++) { cos[i] = Math.Cos(2 * Math.PI * i / N); sin[i] = -Math.Sin(2 * Math.PI * i / N); }
        }

        public void Reset()
        {
            Array.Clear(input, 0, N); Array.Clear(output, 0, N); Array.Clear(prev, 0, Half + 1);
            pos = frame = sub = openRun = 0; first = true;
        }

        public void Process(float[] b, int n, float strength)
        {
            for (int i = 0; i < n; i++)
            {
                input[N - Hop + pos] = b[2 * i];
                b[2 * i] = output[pos];
                if (++pos == Hop) { pos = 0; Frame(strength); }
            }
        }

        void Frame(double s)
        {
            // Some mics (the Shure MV7) turn the room down to -100 dB or less whenever you stop talking, and open up again
            // when you speak. Learning the noise from those quiet stretches would set it far too low and switch suppression
            // off exactly when it is needed, so only frames where the mic is open (above -90 dB) teach it.
            double energy = 0; for (int i = 0; i < N; i++) energy += input[i] * input[i];
            openRun = energy > 1e-9 * N ? openRun + 1 : 0;
            bool learn = openRun > 2 * Wait;
            Forward();
            double[] now = seen[seenAt] ?? (seen[seenAt] = new double[Half + 1]);
            for (int k = 0; k <= Half; k++) now[k] = re[k] * re[k] + im[k] * im[k] + 1e-12;
            seenAt = (seenAt + 1) % (Wait + 1);
            double[] old = seen[seenAt]; // the frame from Wait frames ago, which the mic has now been open on both sides of
            if (first && !learn) { Inverse(); Emit(); return; } // nothing learned yet: pass it through unchanged
            double floor = Math.Pow(10, -36 * s / 20), bias = 1.6 + 1.6 * s;
            for (int k = 0; k <= Half; k++)
            {
                double p = now[k];
                if (first) { smooth[k] = cur[k] = old[k]; for (int j = 0; j < Subs; j++) mins[j, k] = old[k]; }
                if (learn)
                {
                    smooth[k] = 0.85 * smooth[k] + 0.15 * old[k];
                    if (smooth[k] < cur[k]) cur[k] = smooth[k];
                    double m = cur[k]; for (int j = 0; j < Subs; j++) if (mins[j, k] < m) m = mins[j, k];
                    noise[k] = m * bias;
                }
                double post = p / noise[k], prio = 0.96 * prev[k] + 0.04 * Math.Max(post - 1, 0);
                double g = prio / (1 + prio);
                prev[k] = g * g * post;
                if (g < floor) g = floor;
                re[k] *= g; im[k] *= g;
            }
            first = false;
            if (learn && ++frame == Sub)
            {
                frame = 0;
                for (int k = 0; k <= Half; k++) { mins[sub, k] = cur[k]; cur[k] = smooth[k]; }
                sub = (sub + 1) % Subs;
            }
            Inverse(); Emit();
        }

        void Emit()
        {
            Array.Copy(output, Hop, output, 0, N - Hop); Array.Clear(output, N - Hop, Hop);
            for (int i = 0; i < M; i++)
            {
                output[2 * i] += (float)(zr[i] * win[2 * i] * 0.5 / M); output[2 * i + 1] += (float)(zi[i] * win[2 * i + 1] * 0.5 / M);
            }
            Array.Copy(input, Hop, input, 0, N - Hop);
        }

        // The signal is real, so a half-length complex transform does the same job for half the work.
        void Forward()
        {
            for (int i = 0; i < M; i++) { zr[i] = input[2 * i] * win[2 * i]; zi[i] = input[2 * i + 1] * win[2 * i + 1]; }
            Fft(false);
            re[0] = zr[0] + zi[0]; im[0] = 0; re[Half] = zr[0] - zi[0]; im[Half] = 0;
            for (int k = 1; k < M; k++)
            {
                double ar = zr[k], ai = zi[k], br = zr[M - k], bi = -zi[M - k];
                double er = 0.5 * (ar + br), ei = 0.5 * (ai + bi), or = 0.5 * (ai - bi), oi = -0.5 * (ar - br);
                re[k] = er + cos[k] * or - sin[k] * oi; im[k] = ei + cos[k] * oi + sin[k] * or;
            }
        }

        void Inverse()
        {
            for (int k = 0; k < M; k++)
            {
                double ar = re[k], ai = im[k], br = re[M - k], bi = -im[M - k];
                double er = 0.5 * (ar + br), ei = 0.5 * (ai + bi), dr = 0.5 * (ar - br), di = 0.5 * (ai - bi);
                double or = dr * cos[k] + di * sin[k], oi = di * cos[k] - dr * sin[k];
                zr[k] = er - oi; zi[k] = ei + or;
            }
            Fft(true);
        }

        unsafe void Fft(bool inverse)
        {
            fixed (double* r = zr, m = zi, co = cos, si = sin)
            fixed (int* rv = rev)
            {
                for (int i = 0; i < M; i++)
                {
                    int j = rv[i];
                    if (j > i) { double t = r[i]; r[i] = r[j]; r[j] = t; t = m[i]; m[i] = m[j]; m[j] = t; }
                }
                for (int i = 0; i < M; i += 2) { double xr = r[i + 1], xi = m[i + 1]; r[i + 1] = r[i] - xr; m[i + 1] = m[i] - xi; r[i] += xr; m[i] += xi; }
                double sign = inverse ? -1 : 1;
                for (int len = 4; len <= M; len <<= 1)
                {
                    int h = len / 2, step = N / len;
                    for (int k = 0; k < h; k++)
                    {
                        double wr = co[k * step], wi = sign * si[k * step];
                        for (int a = k; a < M; a += len)
                        {
                            int c = a + h; double xr = r[c] * wr - m[c] * wi, xi = r[c] * wi + m[c] * wr;
                            r[c] = r[a] - xr; m[c] = m[a] - xi; r[a] += xr; m[a] += xi;
                        }
                    }
                }
            }
        }
    }
}