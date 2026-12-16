using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace TwinMix
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IMMDeviceCollection c);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice d);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice d);
    }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint n);
        [PreserveSig] int Item(uint i, out IMMDevice d);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore s);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }
    [StructLayout(LayoutKind.Sequential)] struct PropKey { public Guid fmt; public int pid; }
    [StructLayout(LayoutKind.Sequential)] struct PropVar { public short vt; public short a, b, c; public IntPtr p; public IntPtr q; }
    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int n);
        [PreserveSig] int GetAt(int i, out PropKey k);
        [PreserveSig] int GetValue(ref PropKey k, out PropVar v);
    }
    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        [PreserveSig] int Initialize(int mode, uint flags, long dur, long period, ref WaveFormat f, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint n);
        [PreserveSig] int GetStreamLatency(out long l);
        [PreserveSig] int GetCurrentPadding(out uint n);
        [PreserveSig] int IsFormatSupported(int mode, IntPtr f, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr f);
        [PreserveSig] int GetDevicePeriod(out long d, out long m);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr h);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }
    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(uint n, out IntPtr p);
        [PreserveSig] int ReleaseBuffer(uint n, int flags);
    }
    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr p, out uint n, out uint flags, out ulong devPos, out ulong qpc);
        [PreserveSig] int ReleaseBuffer(uint n);
        [PreserveSig] int GetNextPacketSize(out uint n);
    }
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int A(); [PreserveSig] int B();
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator e);
        [PreserveSig] int RegisterSessionNotification(IAudioSessionNotification n);
        [PreserveSig] int UnregisterSessionNotification(IAudioSessionNotification n);
    }
    [ComImport, Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionNotification { [PreserveSig] int OnSessionCreated(IntPtr session); }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int n);
        [PreserveSig] int GetSession(int i, [MarshalAs(UnmanagedType.IUnknown)] out object s);
    }
    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int s);
        [PreserveSig] int M2(); [PreserveSig] int M3(); [PreserveSig] int M4(); [PreserveSig] int M5();
        [PreserveSig] int M6(); [PreserveSig] int M7(); [PreserveSig] int M8(); [PreserveSig] int M9();
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id); [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference(bool optOut);
    }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct WaveFormat
    {
        public ushort tag, channels; public uint rate, bytesPerSec; public ushort align, bits, extra;
        public static WaveFormat Float(int ch)
        {
            WaveFormat f = new WaveFormat();
            f.tag = 3; f.channels = (ushort)ch; f.rate = 48000; f.bits = 32;
            f.align = (ushort)(4 * ch); f.bytesPerSec = (uint)(48000 * 4 * ch);
            return f;
        }
    }

    public sealed class DeviceInfo
    {
        public string Id, Name; public bool Capture, Full; // Full: two devices would otherwise show the same short name
        public bool Virtual { get { return Devices.IsVirtual(Name); } }
        // Short form for the narrow pickers; the tooltip has the full name.
        public override string ToString()
        {
            int a = (Name ?? "").IndexOf(" ("); if (Full || a < 0 || !Name.EndsWith(")")) return Name;
            return Virtual ? Name.Substring(0, a).Replace("SteelSeries ", "") : Capture ? Name.Substring(a + 2, Name.Length - a - 3) : Name;
        }
    }

    static class Devices
    {
        public static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }
        public static void Free(object o) { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }
        public static IMMDeviceEnumerator Enumerator() { return (IMMDeviceEnumerator)new MMDeviceEnumeratorCom(); }

        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVar v);

        static string NameOf(IMMDevice d)
        {
            IPropertyStore s; if (d.OpenPropertyStore(0, out s) < 0) return "Unknown device";
            try
            {
                PropKey k = new PropKey(); k.fmt = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"); k.pid = 14;
                PropVar v; if (s.GetValue(ref k, out v) < 0) return "Unknown device";
                string n = v.vt == 31 ? Marshal.PtrToStringUni(v.p) : "Unknown device";
                PropVariantClear(ref v); return n;
            }
            finally { Free(s); }
        }

        // flow: 0 = playback, 1 = recording
        public static List<DeviceInfo> List(int flow)
        {
            List<DeviceInfo> r = new List<DeviceInfo>();
            IMMDeviceEnumerator e = Enumerator(); IMMDeviceCollection c = null;
            try
            {
                Check(e.EnumAudioEndpoints(flow, 1, out c));
                uint n; Check(c.GetCount(out n));
                for (uint i = 0; i < n; i++)
                {
                    IMMDevice d; if (c.Item(i, out d) < 0) continue;
                    try { string id; if (d.GetId(out id) >= 0) r.Add(new DeviceInfo { Id = id, Name = NameOf(d), Capture = flow == 1 }); }
                    finally { Free(d); }
                }
            }
            finally { Free(c); Free(e); }
            r.Sort(delegate(DeviceInfo a, DeviceInfo b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            return r;
        }

        // Ids only: much cheaper than List, for noticing that something changed.
        public static List<string> Ids(int flow)
        {
            List<string> r = new List<string>(); IMMDeviceEnumerator e = Enumerator(); IMMDeviceCollection c = null;
            try
            {
                Check(e.EnumAudioEndpoints(flow, 1, out c)); uint n; Check(c.GetCount(out n));
                for (uint i = 0; i < n; i++) { IMMDevice d; if (c.Item(i, out d) < 0) continue; try { string id; if (d.GetId(out id) >= 0) r.Add(id); } finally { Free(d); } }
            }
            finally { Free(c); Free(e); }
            return r;
        }

        public static string DefaultId(int flow)
        {
            IMMDeviceEnumerator e = Enumerator(); IMMDevice d = null;
            try { if (e.GetDefaultAudioEndpoint(flow, 0, out d) < 0) return ""; string id; return d.GetId(out id) < 0 ? "" : id; }
            finally { Free(d); Free(e); }
        }

        public static bool IsVirtual(string n)
        {
            n = (n ?? "").ToLowerInvariant();
            foreach (string s in new[] { "virtual", "sonar", "cable", "voicemeeter", "stereo mix", "what u hear" }) if (n.Contains(s)) return true;
            return false;
        }

        // Windows adds "2- " when a USB device moves ports and gives it a new id.
        public static string Normal(string n)
        {
            return System.Text.RegularExpressions.Regex.Replace(n ?? "", @"\(\d+- ", "(").Trim().ToLowerInvariant();
        }

        public static DeviceInfo Resolve(List<DeviceInfo> all, string id, string name)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (DeviceInfo d in all) if (string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase)) return d;
            string want = Normal(name);
            foreach (DeviceInfo d in all) if (want != "" && Normal(d.Name) == want) return d;
            return null;
        }

        public static object Activate(string id, Guid iid)
        {
            IMMDeviceEnumerator e = Enumerator(); IMMDevice d = null;
            try { Check(e.GetDevice(id, out d)); object o; Check(d.Activate(ref iid, 23, IntPtr.Zero, out o)); return o; }
            finally { Free(d); Free(e); }
        }

        public static List<uint> Sessions(string id, bool activeOnly)
        {
            List<uint> r = new List<uint>();
            IAudioSessionManager2 m = (IAudioSessionManager2)Activate(id, typeof(IAudioSessionManager2).GUID);
            IAudioSessionEnumerator e = null;
            try
            {
                Check(m.GetSessionEnumerator(out e)); int n; Check(e.GetCount(out n));
                for (int i = 0; i < n; i++)
                {
                    object o; if (e.GetSession(i, out o) < 0) continue;
                    try
                    {
                        IAudioSessionControl2 s = (IAudioSessionControl2)o; int st; uint pid;
                        if (s.GetState(out st) < 0 || st == 2 || (activeOnly && st != 1)) continue;
                        if (s.GetProcessId(out pid) >= 0 && pid != 0 && s.IsSystemSoundsSession() != 0) r.Add(pid);
                    }
                    finally { Free(o); }
                }
            }
            finally { Free(e); Free(m); }
            return r;
        }
    }

    // One shared-mode WASAPI stream, always 48 kHz float (Windows converts).
    sealed class Stream : IDisposable
    {
        public IAudioClient Client; public IAudioRenderClient Render; public IAudioCaptureClient Capture;
        public System.Threading.AutoResetEvent Event = new System.Threading.AutoResetEvent(false);
        public uint Buffer;
        public Stream(string id, bool capture, bool loopback, int channels)
        {
            try
            {
                Client = (IAudioClient)Devices.Activate(id, typeof(IAudioClient).GUID);
                WaveFormat f = WaveFormat.Float(channels);
                uint flags = 0x80000000u | 0x08000000u | 0x40000u | (loopback ? 0x20000u : 0u);
                bool input = capture || loopback;
                Devices.Check(Client.Initialize(0, flags, input ? 1000000 : 200000, 0, ref f, IntPtr.Zero));
                Devices.Check(Client.GetBufferSize(out Buffer));
                Devices.Check(Client.SetEventHandle(Event.SafeWaitHandle.DangerousGetHandle()));
                object o;
                Guid g = input ? typeof(IAudioCaptureClient).GUID : typeof(IAudioRenderClient).GUID;
                Devices.Check(Client.GetService(ref g, out o));
                if (input) Capture = (IAudioCaptureClient)o; else Render = (IAudioRenderClient)o;
                if (!input)
                {
                    Guid sc = new Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD");
                    if (Client.GetService(ref sc, out o) >= 0)
                    {
                        IAudioSessionControl2 s = o as IAudioSessionControl2;
                        if (s != null) s.SetDuckingPreference(true); // don't let Windows dip the mix during calls
                        Devices.Free(o);
                    }
                }
            }
            catch { Dispose(); throw; }
        }
        public void Dispose()
        {
            if (Client != null) Client.Stop();
            Devices.Free(Render); Devices.Free(Capture); Devices.Free(Client);
            Render = null; Capture = null; Client = null; Event.Dispose();
        }
    }
}
