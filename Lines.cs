using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace TwinMix
{
    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float v, IntPtr ctx);
        [PreserveSig] int GetMasterVolume(out float v);
    }
    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation { [PreserveSig] int GetPeakValue(out float v); }

    // A live copy of one app's sound for the stream mix.
    public sealed class Tap
    {
        public readonly uint Pid; public readonly Ring Ring = new Ring(); public readonly Reader Reader;
        float gain; public float Gain { get { return Volatile.Read(ref gain); } set { Volatile.Write(ref gain, value); } }
        public volatile bool Running; volatile bool stop;
        public Tap(uint pid)
        {
            Pid = pid; Reader = new Reader(Ring);
            Thread t = new Thread(Loop); t.IsBackground = true; t.Priority = ThreadPriority.AboveNormal; t.SetApartmentState(ApartmentState.MTA); t.Start();
        }
        public void Stop() { stop = true; }

        void Loop()
        {
            while (!stop)
            {
                bool ok = false; try { Run(); ok = true; } catch { }
                Running = false;
                for (int i = 0; i < 20 && !stop && !ok; i++) Thread.Sleep(100);
            }
        }

        void Run()
        {
            AutoResetEvent ready = new AutoResetEvent(false); IAudioCaptureClient cap = null; IAudioClient c = null; float[] b = new float[9600];
            try
            {
                c = AppCapture.Open(Pid, ready, out cap); Running = true; int heard = Environment.TickCount;
                while (!stop)
                {
                    ready.WaitOne(200); uint k; Devices.Check(cap.GetNextPacketSize(out k));
                    if (k > 0) heard = Environment.TickCount;
                    else if (unchecked((uint)(Environment.TickCount - heard)) > 10000) return; // silent app or stalled capture: reopening is cheap either way
                    while (k > 0)
                    {
                        IntPtr p; uint n, fl; ulong x, y; Devices.Check(cap.GetBuffer(out p, out n, out fl, out x, out y));
                        int f = (int)n; if (b.Length < f * 2) b = new float[f * 2];
                        if ((fl & 2) != 0) Array.Clear(b, 0, f * 2); else Marshal.Copy(p, b, 0, f * 2);
                        Devices.Check(cap.ReleaseBuffer(n));
                        for (int i = 0; i < f * 2; i++) if (!(Math.Abs(b[i]) <= 8f)) b[i] = 0;
                        if (f > 0) Ring.Write(b, f);
                        Devices.Check(cap.GetNextPacketSize(out k));
                    }
                }
            }
            finally { if (c != null) c.Stop(); Devices.Free(cap); Devices.Free(c); ready.Dispose(); }
        }
    }

    // Game, Chat, Media and Aux as groups of apps. What you hear is never touched: a line only sets the
    // Windows volume of its apps, relative to what that volume was before, so there is no delay. The stream
    // mix uses copies of the same apps, corrected for the volume you chose for yourself.
    //
    // Safety rules: every volume call happens on this class's own thread; a session's original volume is on
    // disk before that session is lowered; it stays there until that session has been restored; and the
    // stream copy is always corrected with the loudest volume of the last third of a second, asked for or
    // actually measured, so changing your own volume can only dip the stream. If something outside TwinMix
    // raises an app's volume, that is noticed on the next pass (40 ms) and the limiter caps what got through.
    // A copy includes child processes: a child that must not be streamed silences the copy while it plays.
    public sealed class Lines
    {
        public const int Count = 4;
        const float Floor = 0.001f; // your side of a muted app that the stream still needs: 60 dB down
        sealed class Session { public object Com; public string App, Who, Id, Key; public uint Pid; public bool Fresh = true; public int Line; public SavedVolume O; public float Cur; public bool Wants; }
        sealed class Age { public int At; public bool Done; } // Done sticks, so the 24.8-day tick wraparound cannot undo it
        sealed class History { public readonly float[] Want = new float[8], Act = new float[8]; public float Set = -1; public int At; }

        // Windows calls this when an app opens a new sound session; it only wakes the thread.
        [ComVisible(true)]
        sealed class Notifier : IAudioSessionNotification
        {
            readonly Lines l; public Notifier(Lines l) { this.l = l; }
            public int OnSessionCreated(IntPtr session) { l.newSession = true; l.wake.Set(); return 0; }
        }
        readonly Dictionary<string, IAudioSessionManager2> managers = new Dictionary<string, IAudioSessionManager2>(); // this thread only
        readonly AutoResetEvent wake = new AutoResetEvent(false); Notifier notifier; volatile bool newSession, watching = true;
        // Whether a window is showing meters. Without one, and with no stream copies, there is nothing to do 25 times a second.
        public bool Watching { get { return watching; } set { watching = value; wake.Set(); } }

        readonly Settings s; readonly Func<bool> persist; readonly Func<bool> streamOn; Thread thread; volatile bool stop, crash;
        List<Session> sessions = new List<Session>(); // this thread only
        // When each session was first seen. Windows puts an app's remembered volume back shortly after its session
        // appears, so until it has settled a volume is neither trusted as the original nor considered restored.
        const int Settle = 1200; readonly Dictionary<string, Age> seen = new Dictionary<string, Age>(); bool unsaved, retrying; int retryAt;
        readonly Dictionary<string, History> history = new Dictionary<string, History>();
        public readonly float[] Peak = new float[Count];
        public volatile List<string> Playing = new List<string>();
        public volatile Tap[] Taps = new Tap[0];
        public Lines(Settings s, Func<bool> persist, Func<bool> streamOn) { this.s = s; this.persist = persist; this.streamOn = streamOn; }

        public void Start() { thread = new Thread(Loop); thread.IsBackground = true; thread.SetApartmentState(ApartmentState.MTA); thread.Start(); }

        // Ends the thread, which restores every app on its way out. If Windows stalls past the wait, the
        // originals are still on disk and the next start carries on from them.
        public void Stop() { stop = true; wake.Set(); if (thread != null) thread.Join(6000); }
        internal void SimulateCrash() { crash = stop = true; wake.Set(); thread.Join(); } // tests only: ends without restoring

        public float Gain(int line)
        {
            LineSettings l = s.Lines[line]; if (l.Mute) return 0;
            float m = line == 0 ? Math.Min(1, 2 * (1 - s.ChatMix)) : line == 1 ? Math.Min(1, 2 * s.ChatMix) : 1;
            return l.Volume * m;
        }
        public float StreamGain(int line) { LineSettings l = s.Lines[line]; return l.StreamMute ? 0 : l.Stream; }

        public int LineOf(string who) { lock (s.Sync) { AppLine a = s.Find(who); return a == null ? -1 : a.Line; } }

        // who: the app's .exe path (or bare name, see AppId), as listed in Playing or AppLine.Id.
        public void Assign(string who, int line)
        {
            lock (s.Sync)
            {
                AppLine a = s.Find(who);
                if (a == null) s.Apps.Add(a = new AppLine { App = AppId.Name(who), Path = AppId.IsPath(who) ? who : "" });
                a.Line = line;
            }
            newSession = true; wake.Set(); // act on a fresh list
        }

        void Loop()
        {
            notifier = new Notifier(this); int full = 0, quick = 0, again = 0, scans = 0; bool repeat = false; string ids = null;
            while (!stop)
            {
                try
                {
                    int t = Environment.TickCount; bool scan = ids == null || t - full >= 5000 || newSession || (repeat && t - again >= 0);
                    if (!scan && t - quick >= 1000) { quick = t; scan = string.Join("|", Devices.Ids(0)) != ids; }
                    if (repeat && t - again >= 0) repeat = false;
                    if (newSession) { repeat = true; again = t + 300; } // in case the session was not listed yet when Windows announced it
                    if (scan && ++scans % 120 == 0) DropManagers(new List<string>()); // backstop: fresh registrations every few minutes
                    if (scan) { newSession = false; full = quick = t; List<string> now = Devices.Ids(0); Rescan(now); ids = string.Join("|", now); }
                    Apply(false);
                }
                catch { }
                bool busy = watching || Taps.Length > 0;
                if (!busy) wake.WaitOne(250);
                else if (!stop) Thread.Sleep(40); // a fixed pace: the stream safety margin is counted in passes
            }
            DropManagers(new List<string>());
            SetTaps(new Dictionary<uint, float>());
            if (crash) return;
            try { Rescan(Devices.Ids(0)); } catch { }
            DropManagers(new List<string>());
            try { Apply(true); } catch { }
            foreach (Session x in sessions) Devices.Free(x.Com);
            sessions.Clear();
        }

        static bool Set(Session x, float v)
        {
            try { return ((ISimpleAudioVolume)x.Com).SetMasterVolume(Math.Max(0, Math.Min(1, v)), IntPtr.Zero) >= 0; }
            catch { return false; }
        }

        // A closed app's session still accepts a volume, but nothing comes of it.
        static bool Alive(Session x)
        {
            int st; if (((IAudioSessionControl2)x.Com).GetState(out st) < 0 || st == 2) return false;
            try { using (Process p = Process.GetProcessById((int)x.Pid)) return !p.HasExited && string.Equals(p.ProcessName, x.App, StringComparison.OrdinalIgnoreCase); }
            catch (System.ComponentModel.Win32Exception) { return true; } // protected process: it exists, we just may not look inside
            catch { return false; }
        }

        // The copy that carries this process: its own, or a parent's.
        Tap Covering(uint pid)
        {
            Tap[] taps = Taps; if (taps.Length == 0) return null;
            foreach (Tap t in taps) if (t.Pid == pid) return t;
            foreach (uint up in Ancestors(pid)) foreach (Tap t in taps) if (t.Pid == up) return t;
            return null;
        }
        static bool Active(Session x) { int st; return ((IAudioSessionControl2)x.Com).GetState(out st) >= 0 && st == 1; }
        bool Settled(Session x)
        {
            Age a = seen[x.Key]; if (!a.Done && unchecked((uint)(Environment.TickCount - a.At)) >= Settle) a.Done = true;
            return a.Done;
        }
        static void Cap(Dictionary<uint, float> roots, uint root, float gain) { if (gain < roots[root]) roots[root] = gain; }

        void Apply(bool quitting)
        {
            float[] p = new float[Count]; bool dirty = false, stream = !quitting && streamOn(), wanted = false;
            List<SavedVolume> restored = new List<SavedVolume>(), failed = new List<SavedVolume>();
            foreach (Session x in sessions)
            {
                AppLine a; string old = null;
                lock (s.Sync)
                {
                    a = s.Find(x.Who); x.Line = a == null || quitting ? -1 : a.Line; x.O = a == null ? null : a.Find(x.Id);
                    if (a != null && AppId.IsPath(x.Who) && !string.Equals(a.Path, x.Who, StringComparison.OrdinalIgnoreCase)) old = a.Path ?? "";
                }
                // Remember where it lives: an entry from an older version, or the app moved to a new version folder.
                // The disk is checked outside the lock, and never on a network path.
                if (old != null && (old == "" || (!old.StartsWith("\\\\") && !System.IO.File.Exists(old))))
                    lock (s.Sync) if ((a.Path ?? "") == old) { a.Path = x.Who; a.App = AppId.Name(x.Who); dirty = true; }
                x.Wants = stream && x.Line >= 0 && x.O != null && x.O.OnDisk && x.O.Original > 0 && StreamGain(x.Line) > 0; wanted |= x.Wants;
                x.Cur = -1;
            }
            // Which processes to copy. A copy includes child processes, so never copy both a parent and its child.
            Dictionary<uint, float> roots = new Dictionary<uint, float>();
            if (wanted)
            {
                foreach (Session x in sessions) if (!parents.ContainsKey(x.Pid)) { RefreshParents(); break; }
                HashSet<uint> pids = new HashSet<uint>(); foreach (Session x in sessions) if (x.Wants) pids.Add(x.Pid);
                foreach (uint pid in pids) { uint top = pid; foreach (uint up in Ancestors(pid)) if (pids.Contains(up)) top = up; roots[top] = 1 / Floor; }
            }
            foreach (Session x in sessions)
            {
                uint root = 0; bool rooted = false;
                try
                {
                    if (wanted)
                    {
                        if (roots.ContainsKey(x.Pid)) { root = x.Pid; rooted = true; }
                        else foreach (uint up in Ancestors(x.Pid)) if (roots.ContainsKey(up)) { root = up; rooted = true; break; }
                    }
                    SavedVolume o = x.O; Tap cover = Covering(x.Pid);
                    if (rooted || cover != null) { float cur; if (((ISimpleAudioVolume)x.Com).GetMasterVolume(out cur) >= 0) x.Cur = cur; else x.Cur = 1; }
                    bool settled = Settled(x); float sg = x.Line < 0 ? 0 : StreamGain(x.Line);
                    if (rooted && sg <= 0 && Active(x)) Cap(roots, root, 0); // must not be heard on the stream
                    if (x.Line < 0)
                    {
                        if (o == null) continue;
                        // The stream copy goes first; the volume comes back on a later pass.
                        if (cover != null && (cover.Pid == x.Pid || (cover.Gain != 0 && Active(x)))) { failed.Add(o); continue; }
                        if (!Alive(x)) continue;
                        float back; bool ok = !o.OnDisk || (Set(x, o.Original) && ((ISimpleAudioVolume)x.Com).GetMasterVolume(out back) >= 0 && Math.Abs(back - o.Original) < 0.002f);
                        // Not settled: Windows may still put the lowered volume back, so the original stays on disk.
                        (ok && settled ? restored : failed).Add(o); history.Remove(x.Key);
                        continue;
                    }
                    if (o == null || !o.OnDisk)
                    {
                        if (rooted && sg > 0) Cap(roots, root, sg); // still at its own volume, so no correction is due
                        if (o != null) { dirty = true; continue; }
                        if (!settled || !Alive(x)) continue;
                        float now; if (((ISimpleAudioVolume)x.Com).GetMasterVolume(out now) < 0) continue;
                        lock (s.Sync) { AppLine a = s.Find(x.Who); if (a != null && a.Find(x.Id) == null) a.Saved.Add(new SavedVolume { Id = x.Id, Original = now }); }
                        dirty = true; continue;
                    }

                    float want = Math.Min(1, o.Original * Gain(x.Line)); if (x.Wants) want = Math.Max(want, Floor);
                    History h; if (!history.TryGetValue(x.Key, out h)) { history[x.Key] = h = new History(); for (int i = 0; i < 8; i++) h.Want[i] = i < 3 ? want : 1; }
                    h.At = (h.At + 1) & 7; h.Want[h.At] = want; h.Act[h.At] = Math.Max(0, x.Cur);
                    float max = 0, min3 = 1; for (int i = 0; i < 8; i++) { max = Math.Max(max, Math.Max(h.Want[i], h.Act[i])); if (((h.At - i) & 7) < 3) min3 = Math.Min(min3, h.Want[i]); }
                    if (!settled) max = 1; // Windows may put a remembered volume back at any moment
                    if (x.Cur >= 0 && Math.Abs(x.Cur - h.Set) > 0.002f) h.Set = -1; // changed from outside: put it back now
                    float set = x.Wants || cover != null ? min3 : want; // raises wait until the stream copy has been turned down
                    if (x.Fresh || !settled || Math.Abs(set - h.Set) > 0.0005f || (set != h.Set && set < 0.01f)) { if (Set(x, set)) { h.Set = set; x.Fresh = false; } }
                    if (rooted && sg > 0 && o.Original > 0) Cap(roots, root, o.Original * sg / Math.Max(Floor, max));
                    float v; IAudioMeterInformation m = watching ? x.Com as IAudioMeterInformation : null;
                    if (m != null && m.GetPeakValue(out v) >= 0) p[x.Line] = Math.Max(p[x.Line], v * o.Original);
                }
                catch { if (rooted) Cap(roots, root, 0); } // unknown state: keep it off the stream, and carry on with the other apps
            }
            SetTaps(roots);
            for (int i = 0; i < Count; i++) if (p[i] > Peak[i]) Peak[i] = p[i];
            if (restored.Count > 0)
            {
                lock (s.Sync) foreach (AppLine a in s.Apps) a.Saved.RemoveAll(delegate(SavedVolume o) { return restored.Contains(o) && !failed.Contains(o); });
                dirty = true;
            }
            unsaved |= dirty;
            if (!unsaved || (!quitting && retrying && Environment.TickCount - retryAt < 0)) return;
            for (int attempt = 0; attempt < (quitting ? 5 : 1); attempt++)
            {
                List<SavedVolume> pending = new List<SavedVolume>();
                lock (s.Sync) foreach (AppLine a in s.Apps) foreach (SavedVolume o in a.Saved) if (!o.OnDisk) pending.Add(o);
                if (persist()) { foreach (SavedVolume o in pending) o.OnDisk = true; unsaved = retrying = false; return; }
                if (quitting) Thread.Sleep(200);
            }
            retrying = true; retryAt = Environment.TickCount + 500; // disk trouble: nothing new is lowered until it clears
        }

        void SetTaps(Dictionary<uint, float> want)
        {
            Tap[] now = Taps; List<Tap> next = new List<Tap>(); bool changed = false;
            foreach (Tap t in now) { float g; if (want.TryGetValue(t.Pid, out g)) { t.Gain = g; next.Add(t); want.Remove(t.Pid); } else { t.Stop(); changed = true; } }
            foreach (KeyValuePair<uint, float> w in want) { next.Add(new Tap(w.Key) { Gain = w.Value }); changed = true; }
            if (changed) Taps = next.ToArray();
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ProcessEntry
        {
            public uint Size, Usage, Pid; public IntPtr Heap; public uint Module, Threads, Parent; public int Priority; public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File;
        }
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")] static extern bool Process32First(IntPtr h, ref ProcessEntry e);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")] static extern bool Process32Next(IntPtr h, ref ProcessEntry e);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")] static extern bool QueryFullProcessImageName(IntPtr h, int flags, System.Text.StringBuilder name, ref int size);
        [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr h, out long created, out long exited, out long kernel, out long user);
        Dictionary<uint, uint> parents = new Dictionary<uint, uint>(); readonly Dictionary<uint, uint[]> chains = new Dictionary<uint, uint[]>();

        void RefreshParents()
        {
            Dictionary<uint, uint> r = new Dictionary<uint, uint>(); chains.Clear();
            IntPtr h = CreateToolhelp32Snapshot(2, 0);
            if (h != new IntPtr(-1))
                try
                {
                    ProcessEntry e = new ProcessEntry(); e.Size = (uint)Marshal.SizeOf(typeof(ProcessEntry));
                    for (bool ok = Process32First(h, ref e); ok; ok = Process32Next(h, ref e)) r[e.Pid] = e.Parent;
                }
                finally { CloseHandle(h); }
            // A process that has already gone must not trigger a new snapshot on every pass.
            foreach (Session x in sessions) if (!r.ContainsKey(x.Pid)) r[x.Pid] = 0;
            parents = r;
        }

        // Where the app's .exe is, or null if Windows will not say (some protected processes).
        static string ExePath(uint pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid); if (h == IntPtr.Zero) return null;
            try { System.Text.StringBuilder b = new System.Text.StringBuilder(1024); int n = b.Capacity; return QueryFullProcessImageName(h, 0, b, ref n) && n > 0 ? b.ToString(0, n) : null; }
            finally { CloseHandle(h); }
        }
        readonly Dictionary<string, string> paths = new Dictionary<string, string>(); // "pid|start time" -> path, this thread only

        string WhoIs(string k, uint pid, string name)
        {
            string p;
            if (!paths.TryGetValue(k, out p)) { p = ExePath(pid); if (p != null && !k.EndsWith("|0")) paths[k] = p; } // no start time: do not cache, the number may be reused
            return AppId.IsPath(p) ? p : name;
        }

        static long Started(uint pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid); if (h == IntPtr.Zero) return 0;
            try { long c, e, k, u; return GetProcessTimes(h, out c, out e, out k, out u) ? c : 0; } finally { CloseHandle(h); }
        }

        // Nearest first. Windows keeps a dead parent's number, which another process may have by now: a real parent is never younger.
        uint[] Ancestors(uint pid)
        {
            uint[] r; if (chains.TryGetValue(pid, out r)) return r;
            List<uint> l = new List<uint>(); uint at = pid, up; long born = Started(pid);
            while (l.Count < 12 && parents.TryGetValue(at, out up) && up != 0 && up != at && !l.Contains(up))
            {
                long b = Started(up); if (b != 0 && born != 0 && b > born) break;
                l.Add(up); at = up; born = b;
            }
            return chains[pid] = l.ToArray();
        }
        void DropManagers(List<string> keep)
        {
            foreach (string id in new List<string>(managers.Keys))
                if (!keep.Contains(id)) { try { managers[id].UnregisterSessionNotification(notifier); } catch { } Devices.Free(managers[id]); managers.Remove(id); }
        }

        // The notification only arrives while its manager is kept and has been asked for its sessions once.
        void Listen(List<string> ids)
        {
            DropManagers(ids);
            foreach (string id in ids)
            {
                IAudioSessionManager2 m = null; IAudioSessionEnumerator e = null;
                try
                {
                    if (managers.ContainsKey(id))
                    {
                        if (managers[id].GetSessionEnumerator(out e) >= 0) continue;
                        Devices.Free(managers[id]); managers.Remove(id); // Windows Audio restarted: listen again
                    }
                    m = (IAudioSessionManager2)Devices.Activate(id, typeof(IAudioSessionManager2).GUID);
                    Devices.Check(m.RegisterSessionNotification(notifier)); int n; Devices.Check(m.GetSessionEnumerator(out e)); e.GetCount(out n); managers[id] = m; m = null;
                }
                catch { }
                finally { Devices.Free(e); Devices.Free(m); }
            }
        }

        static readonly uint self = Self();
        static uint Self() { using (Process me = Process.GetCurrentProcess()) return (uint)me.Id; }

        void Rescan(List<string> ids)
        {
            List<Session> found = new List<Session>(); HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase), pidKeys = new HashSet<string>();
            if (!stop) Listen(ids);
            foreach (string device in ids)
            {
                IAudioSessionManager2 m = null; IAudioSessionEnumerator e = null;
                try
                {
                    m = (IAudioSessionManager2)Devices.Activate(device, typeof(IAudioSessionManager2).GUID);
                    Devices.Check(m.GetSessionEnumerator(out e)); int n; Devices.Check(e.GetCount(out n));
                    for (int i = 0; i < n; i++)
                    {
                        object o; if (e.GetSession(i, out o) < 0) continue;
                        string name = null, id = null, inst = null; int st; uint pid = 0;
                        try
                        {
                            IAudioSessionControl2 c = (IAudioSessionControl2)o;
                            if (c.GetState(out st) >= 0 && st != 2 && c.GetProcessId(out pid) >= 0 && pid != 0 && pid != self && c.IsSystemSoundsSession() != 0 && c.GetSessionIdentifier(out id) >= 0 && c.GetSessionInstanceIdentifier(out inst) >= 0)
                                using (Process p = Process.GetProcessById((int)pid)) name = p.ProcessName;
                        }
                        catch { }
                        if (name == null || string.IsNullOrEmpty(id) || name.Equals("audiodg", StringComparison.OrdinalIgnoreCase) || name.StartsWith("SteelSeries", StringComparison.OrdinalIgnoreCase)) { Devices.Free(o); continue; }
                        string pk = pid + "|" + Started(pid), who = WhoIs(pk, pid, name); pidKeys.Add(pk);
                        found.Add(new Session { Com = o, App = name, Who = who, Id = id, Key = pid + "|" + inst, Pid = pid }); names.Add(who);
                    }
                }
                catch { }
                finally { Devices.Free(e); Devices.Free(m); }
            }
            List<string> list = new List<string>(names); list.Sort(StringComparer.OrdinalIgnoreCase);
            List<Session> old = sessions; sessions = found; Playing = list;
            foreach (Session x in old) Devices.Free(x.Com);
            HashSet<string> keys = new HashSet<string>(); foreach (Session x in found) { keys.Add(x.Key); if (!seen.ContainsKey(x.Key)) seen[x.Key] = new Age { At = Environment.TickCount }; }
            foreach (string k in new List<string>(history.Keys)) if (!keys.Contains(k)) history.Remove(k);
            foreach (string k in new List<string>(seen.Keys)) if (!keys.Contains(k)) seen.Remove(k);
            foreach (string k in new List<string>(paths.Keys)) if (!pidKeys.Contains(k)) paths.Remove(k);
            if (Taps.Length > 0 || streamOn()) RefreshParents(); // only the stream copies need it
        }
    }
}
