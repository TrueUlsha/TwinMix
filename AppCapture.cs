using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace TwinMix
{
    [ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAgileObject { }
    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateAudioInterfaceAsyncOperation
    {
        [PreserveSig] int GetActivateResult(out int hr, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }
    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateAudioInterfaceCompletionHandler
    {
        [PreserveSig] int ActivateCompleted(IActivateAudioInterfaceAsyncOperation op);
    }

    // Windows' per-process capture (Windows 10 2004 and later): a copy of one app's sound. What you hear is not touched.
    static class AppCapture
    {
        [ComVisible(true)]
        sealed class Handler : IActivateAudioInterfaceCompletionHandler, IAgileObject
        {
            public readonly ManualResetEvent Done = new ManualResetEvent(false); public int Hr = -1; public object Result;
            public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation op)
            {
                try { int hr; object o; int r = op.GetActivateResult(out hr, out o); Hr = r < 0 ? r : hr; Result = o; } catch (Exception e) { Hr = e.HResult; }
                Done.Set(); return 0;
            }
        }
        [StructLayout(LayoutKind.Sequential)] struct Params { public int Type; public uint Pid; public int Mode; }
        [StructLayout(LayoutKind.Sequential)] struct BlobVariant { public ushort Vt, a, b, c; public uint Size; public IntPtr Data; }
        [DllImport("mmdevapi.dll", CharSet = CharSet.Unicode)]
        static extern int ActivateAudioInterfaceAsync(string path, ref Guid iid, IntPtr activation, IActivateAudioInterfaceCompletionHandler h, out IActivateAudioInterfaceAsyncOperation op);

        // Captures the process and its children. 48 kHz stereo float.
        public static IAudioClient Open(uint pid, AutoResetEvent ready, out IAudioCaptureClient capture)
        {
            IntPtr p = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Params))), v = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(BlobVariant)));
            IAudioClient c = null; capture = null; IActivateAudioInterfaceAsyncOperation op = null;
            Handler h = new Handler(); bool finished = false;
            try
            {
                Marshal.StructureToPtr(new Params { Type = 1, Pid = pid, Mode = 0 }, p, false);
                Marshal.StructureToPtr(new BlobVariant { Vt = 65, Size = (uint)Marshal.SizeOf(typeof(Params)), Data = p }, v, false);
                Guid iid = typeof(IAudioClient).GUID;
                int hr = ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iid, v, h, out op);
                if (hr < 0) { finished = true; Devices.Check(hr); }
                finished = h.Done.WaitOne(5000);
                if (!finished) throw new TimeoutException("Windows did not start the app capture.");
                Devices.Check(h.Hr); c = (IAudioClient)h.Result;
                WaveFormat f = WaveFormat.Float(2);
                Devices.Check(c.Initialize(0, 0x20000u | 0x40000u, 200000, 0, ref f, IntPtr.Zero));
                Devices.Check(c.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()));
                Guid g = typeof(IAudioCaptureClient).GUID; object o; Devices.Check(c.GetService(ref g, out o)); capture = (IAudioCaptureClient)o;
                Devices.Check(c.Start()); return c;
            }
            catch { Devices.Free(capture); capture = null; Devices.Free(c); throw; }
            finally { Devices.Free(op); if (finished) { Marshal.FreeHGlobal(p); Marshal.FreeHGlobal(v); } } // on a timeout Windows may still read them
        }
    }
}
