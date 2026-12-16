using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace TwinMix
{
    // Lets MicSwitch change the microphone. One line in, one line out, tab separated:
    //   MIC?        -> OK <id> <name>
    //   MIC <id>    -> OK <id> <name>   or   ERR <why>
    // Only this Windows user can write to the pipe, and only a real, connected microphone is accepted.
    static class RemoteMic
    {
        public static string PipeName = "TwinMix.Voice.Control";

        public static void Start(Engine engine)
        {
            Thread t = new Thread(delegate() { Listen(engine); }); t.IsBackground = true; t.Start();
        }

        static void Listen(Engine engine)
        {
            while (true)
            {
                NamedPipeServerStream p = null;
                try
                {
                    p = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 8, PipeTransmissionMode.Byte, PipeOptions.None);
                    p.WaitForConnection();
                }
                catch { if (p != null) p.Dispose(); Thread.Sleep(2000); continue; }
                NamedPipeServerStream one = p;
                ThreadPool.QueueUserWorkItem(delegate { Serve(engine, one); }); // a stuck client cannot hold up the next one
            }
        }

        static void Serve(Engine engine, NamedPipeServerStream p)
        {
            try
            {
                using (p)
                {
                    StreamReader r = new StreamReader(p, new UTF8Encoding(false)); StreamWriter w = new StreamWriter(p, new UTF8Encoding(false));
                    string line = r.ReadLine(); if (line == null) return;
                    w.Write(Answer(engine, line) + "\n"); w.Flush(); p.WaitForPipeDrain();
                }
            }
            catch { }
        }

        static string Answer(Engine engine, string line)
        {
            string[] a = line.Split('\t');
            if (a[0] == "MIC" && a.Length == 2)
            {
                List<DeviceInfo> all = engine.Capture;
                DeviceInfo d = all.Find(delegate(DeviceInfo x) { return !x.Virtual && string.Equals(x.Id, a[1], StringComparison.OrdinalIgnoreCase); });
                if (d == null) return "ERR\tThat microphone is not connected";
                engine.SetMic(d);
            }
            else if (line != "MIC?") return "ERR\tUnknown command";
            ChannelSettings m = engine.Settings.Mic; return "OK\t" + m.DeviceId + "\t" + m.DeviceName;
        }
    }
}
