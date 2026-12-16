using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Serialization;

namespace TwinMix
{
    public sealed class ChannelSettings
    {
        public string Name = "", DeviceId = "", DeviceName = "", Preset = "Deep voice";
        public bool Mic = true, YouMute = true, StreamMute;
        public float You = 1, Stream = 1, Mix = 1, BoostDb = 12; public bool MixMute; // boost comes after the filters, before the limiter
        public Fx Fx = new Fx(), Custom; // Custom: your last unsaved tuning, kept while you compare presets
    }
    public sealed class OutputSettings { public string Name = "", DeviceId = "", DeviceName = ""; public float Volume = 1; public bool Mute; }
    public sealed class Preset { public string Name = ""; public Fx Fx = new Fx(); }
    public sealed class LineSettings { public string Name = ""; public float Volume = 1, Stream = 1; public bool Mute, StreamMute = true; }
    public sealed class SavedVolume { public string Id = ""; public float Original = 1; [XmlIgnore] public volatile bool OnDisk; }
    // An app is remembered by where its .exe is (Path). App is just its name, for showing and for files saved
    // by older versions, which only had the name: such an entry takes on the path the first time the app plays.
    public sealed class AppLine
    {
        public string App = "", Path = ""; public int Line = -1; public List<SavedVolume> Saved = new List<SavedVolume>();
        public SavedVolume Find(string id) { foreach (SavedVolume o in Saved) if (o.Id == id) return o; return null; }
        [XmlIgnore] public string Id { get { return string.IsNullOrEmpty(Path) ? App : Path; } }
    }

    // "Who" an app is: the full path of its .exe, or only its name when Windows will not tell us the path.
    public static class AppId
    {
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> keys = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly System.Text.RegularExpressions.Regex version = new System.Text.RegularExpressions.Regex(@"^(app-|v)?\d+(\.\d+)+([-_+][\w.]*)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        public static bool IsPath(string who) { return who != null && who.IndexOf('\\') >= 0; }
        // Plain string work, so an odd or very long path from a saved file can never throw.
        public static string Name(string who)
        {
            if (!IsPath(who)) return who ?? "";
            string f = who.Substring(who.LastIndexOf('\\') + 1); int dot = f.LastIndexOf('.'); return dot > 0 ? f.Substring(0, dot) : f;
        }
        public static string Folder(string who)
        {
            if (!IsPath(who)) return ""; int end = who.LastIndexOf('\\'), start = end > 0 ? who.LastIndexOf('\\', end - 1) : -1;
            return end > 0 ? who.Substring(start + 1, end - start - 1) : "";
        }

        // The same app after an update: version folders (Discord's app-1.0.9035, 2.3.1, ...) do not count.
        public static string Key(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            return keys.GetOrAdd(path, delegate(string p)
            {
                if (keys.Count > 500) keys.Clear(); // only apps that played sound land here; this is a backstop
                string[] parts = p.Split('\\'); for (int i = 0; i < parts.Length - 1; i++) if (version.IsMatch(parts[i])) parts[i] = "*";
                return string.Join("\\", parts).ToLowerInvariant();
            });
        }
        public static bool Same(string a, string b) { return Key(a) == Key(b); }
    }

    public sealed class Settings
    {
        public ChannelSettings Mic = new ChannelSettings();
        // Headphones (only for hearing yourself) and the cable Discord and games record from.
        // A device id of "auto" means: pick the cable as soon as one is installed.
        public OutputSettings Headphones = new OutputSettings { Name = "Headphones" }, Cable = new OutputSettings { Name = "Mic output", DeviceId = "auto" }, StreamOut = new OutputSettings { Name = "Stream mix", DeviceId = "auto" };
        public bool ShowAux; public int[] Keys = new int[6];
        public List<LineSettings> Lines = new List<LineSettings>();
        public List<AppLine> Apps = new List<AppLine>();
        public List<Preset> Presets = new List<Preset>();
        public float ChatMix = 0.5f;
        // Guards Apps and everything in it.
        [XmlIgnore] public readonly object Sync = new object();
        static readonly object file = new object();

        public static string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TwinMix");
        public static string FilePath { get { return Path.Combine(Folder, "voice.xml"); } }

        // who: an .exe path, or a bare name. A path matches its own entry first, then a name-only entry from an older version.
        public AppLine Find(string who)
        {
            if (AppId.IsPath(who))
            {
                foreach (AppLine a in Apps) if (!string.IsNullOrEmpty(a.Path) && AppId.Same(a.Path, who)) return a;
                string name = AppId.Name(who);
                foreach (AppLine a in Apps) if (string.IsNullOrEmpty(a.Path) && string.Equals(a.App, name, StringComparison.OrdinalIgnoreCase)) return a;
                return null;
            }
            foreach (AppLine a in Apps) if (string.IsNullOrEmpty(a.Path) && string.Equals(a.App, who, StringComparison.OrdinalIgnoreCase)) return a;
            // Windows would not give this app's path this time (protected process): fall back to its name.
            foreach (AppLine a in Apps) if (string.Equals(a.App, who, StringComparison.OrdinalIgnoreCase)) return a;
            return null;
        }

        // The Deep Voice settings from the user's Sonar screenshots.
        public static Fx DeepVoice()
        {
            return new Fx { Eq = new float[] { -12, 4, 4, 3, 0, -3, -1, 0, 0, 0 }, NoiseOn = true, Noise = 0.6f, GateOn = true, GateDb = -60 }; // 60%: TwinMix's suppression is gentler than Sonar's AI at the same number
        }

        public string ToXml() { lock (Sync) { StringWriter w = new StringWriter(); new XmlSerializer(typeof(Settings)).Serialize(w, this); return w.ToString(); } }

        // Serializes and writes as one step, so an older snapshot can never land on top of a newer one.
        public bool Save(ref string last)
        {
            try
            {
                if (ReadOnly) return false;
                lock (file) { string x = ToXml(); if (x == last) return true; Write(x); last = x; return true; }
            }
            catch { return false; }
        }

        public static Settings FromXml(TextReader r)
        {
            Settings s = (Settings)new XmlSerializer(typeof(Settings)).Deserialize(r); if (s.Lines.Count == 3) s.Lines.Add(new LineSettings { Name = "Aux" }); // saved by an earlier version
            if (s.Keys == null || s.Keys.Length != 6) s.Keys = new int[6];
            if (!s.Valid()) return null;
            foreach (AppLine a in s.Apps) foreach (SavedVolume o in a.Saved) o.OnDisk = true;
            return s;
        }

        static bool Good(Fx f) { return f != null && f.Eq != null && f.Eq.Length == 10; }
        bool Valid()
        {
            if (Mic == null || !Mic.Mic || !(Mic.BoostDb >= 0 && Mic.BoostDb <= 24) || !Good(Mic.Fx) || (Mic.Custom != null && !Good(Mic.Custom)) || Headphones == null || Cable == null || StreamOut == null || Lines.Count != 4) return false;
            foreach (AppLine a in Apps) if (a.Line < -1 || a.Line > 3) return false;
            foreach (Preset p in Presets) if (!Good(p.Fx)) return false;
            return true;
        }

        // Set when the file is there but cannot be opened: it must then never be overwritten.
        public static bool ReadOnly;

        static Settings TryRead(string path)
        {
            string text;
            using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (StreamReader r = new StreamReader(f)) text = r.ReadToEnd();
            try { Settings s = FromXml(new StringReader(text)); if (s != null) s.Mic.YouMute = true; return s; } catch { return null; }
        }

        public static Settings Load()
        {
            ReadOnly = false; bool main = File.Exists(FilePath);
            foreach (string path in main ? new[] { FilePath, FilePath + ".bak", FilePath + ".tmp" } : new[] { FilePath + ".tmp", FilePath + ".bak" })
            {
                for (int i = 0; File.Exists(path); i++)
                {
                    try { Settings s = TryRead(path); if (s != null) return s; break; }
                    catch (Exception e) // locked by a backup or virus scan: wait, do not mistake it for damage
                    {
                        if (!(e is IOException) && !(e is UnauthorizedAccessException)) break;
                        if (i >= 20) { if (path == FilePath) { ReadOnly = true; return Defaults(Devices.List(0), Devices.List(1)); } break; }
                        System.Threading.Thread.Sleep(250);
                    }
                }
                if (path == FilePath) try { File.Copy(FilePath, FilePath + "." + DateTime.Now.ToString("yyyyMMddHHmmss") + ".bad", true); } catch { }
            }
            return Defaults(Devices.List(0), Devices.List(1));
        }

        static void Write(string xml)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)); string tmp = FilePath + ".tmp";
            using (FileStream f = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            {
                byte[] p = System.Text.Encoding.Unicode.GetPreamble(), b = System.Text.Encoding.Unicode.GetBytes(xml);
                f.Write(p, 0, p.Length); f.Write(b, 0, b.Length); f.Flush(true); // really on the disk before it replaces the old one
            }
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, FilePath + ".bak"); else File.Move(tmp, FilePath);
        }
        public static Settings Defaults(List<DeviceInfo> render, List<DeviceInfo> capture)
        {
            Settings s = new Settings(); s.Mic.Name = "Mic"; s.Mic.Fx = DeepVoice();
            DeviceInfo m = capture.Find(delegate(DeviceInfo d) { return !d.Virtual && d.Name.Contains("Shure"); }) ?? capture.Find(delegate(DeviceInfo d) { return !d.Virtual; });
            if (m != null) { s.Mic.DeviceId = m.Id; s.Mic.DeviceName = m.Name; }
            string def = Devices.DefaultId(0);
            DeviceInfo h = render.Find(delegate(DeviceInfo d) { return !d.Virtual && d.Id == def; }) ?? render.Find(delegate(DeviceInfo d) { return !d.Virtual && d.Name.StartsWith("Speakers"); }) ?? render.Find(delegate(DeviceInfo d) { return !d.Virtual; });
            if (h != null) { s.Headphones.DeviceId = h.Id; s.Headphones.DeviceName = h.Name; }
            foreach (string n in new[] { "Game", "Chat", "Media", "Aux" }) s.Lines.Add(new LineSettings { Name = n });
            s.Apps.Add(new AppLine { App = "Discord", Line = 1 });
            return s;
        }
    }

    public sealed class Engine
    {
        public readonly Settings Settings; public readonly Source[] Sources; public readonly Output[] Outputs; public readonly Lines Lines;
        public volatile List<DeviceInfo> Render = new List<DeviceInfo>(), Capture = new List<DeviceInfo>();
        public readonly string[] Notes = new string[4]; // mic, headphones, cable, stream
        public volatile string DefaultRender = "";
        public event Action DevicesChanged;
        readonly System.Threading.AutoResetEvent poke = new System.Threading.AutoResetEvent(false);
        System.Threading.Thread monitor; volatile bool stop; string key = "";

        public Engine(Settings s)
        {
            Settings = s; Sources = new[] { new Source(s.Mic) };
            Outputs = new[] { new Output(this, 0, s.Headphones), new Output(this, 1, s.Cable), new Output(this, 2, s.StreamOut) };
            Lines = new Lines(s, delegate { string never = null; return s.Save(ref never); }, delegate { return Outputs[2].Running; });
        }

        public float Gain(int ch, int output)
        {
            ChannelSettings c = Settings.Mic;
            float boost = (float)Math.Pow(10, c.BoostDb / 20);
            if (output == 2) return c.MixMute ? 0 : c.Mix * c.Mix * boost;
            return output == 0 ? (c.YouMute ? 0 : c.You * c.You * boost) : (c.StreamMute ? 0 : c.Stream * c.Stream * boost);
        }

        public void Start()
        {
            Sources[0].Start(); foreach (Output o in Outputs) o.Start(); Lines.Start();
            monitor = new System.Threading.Thread(Monitor); monitor.IsBackground = true; monitor.Start();
        }
        public void Refresh() { poke.Set(); }
        // The same as picking it in the window, for RemoteMic. The window then shows the new choice.
        public void SetMic(DeviceInfo d)
        {
            Settings.Mic.DeviceName = d.Name; Settings.Mic.DeviceId = d.Id; Refresh();
            Action a = DevicesChanged; if (a != null) a();
        }
        public void Stop()
        {
            stop = true; poke.Set(); monitor.Join(3000); Lines.Stop();
            foreach (Output o in Outputs) o.Stop(); Sources[0].Stop();
        }

        void Monitor()
        {
            string last = null; bool asked = true;
            while (!stop)
            {
                try
                {
                    string now = string.Join("|", Devices.Ids(0)) + "#" + string.Join("|", Devices.Ids(1));
                    if (asked || now != last) { Update(Devices.List(0), Devices.List(1)); last = now; }
                    DefaultRender = Devices.DefaultId(0);
                }
                catch { last = null; }
                asked = poke.WaitOne(2000);
            }
        }

        public static DeviceInfo FindCable(List<DeviceInfo> render)
        {
            return render.Find(delegate(DeviceInfo d) { return d.Name.StartsWith("CABLE Input"); });
        }

        public void Update(List<DeviceInfo> render, List<DeviceInfo> capture)
        {
            Render = render; Capture = capture;
            OutputSettings c = Settings.Cable;
            if (c.DeviceId == "auto") { DeviceInfo d = FindCable(render); if (d != null) { c.DeviceName = d.Name; c.DeviceId = d.Id; } }
            OutputSettings so = Settings.StreamOut;
            if (so.DeviceId == "auto") { DeviceInfo d = render.Find(delegate(DeviceInfo x) { return x.Name.StartsWith("MOTIV Mix Virtual Input"); }); if (d != null) { so.DeviceName = d.Name; so.DeviceId = d.Id; } }
            string stream = so.DeviceId == "auto" ? null : Pick(3, render, so.DeviceId, so.DeviceName);
            if (so.DeviceId == "auto") Notes[3] = null;
            string mic = Pick(0, capture, Settings.Mic.DeviceId, Settings.Mic.DeviceName);
            string hp = Pick(1, render, Settings.Headphones.DeviceId, Settings.Headphones.DeviceName);
            string cable = c.DeviceId == "auto" ? null : Pick(2, render, c.DeviceId, c.DeviceName);
            if (c.DeviceId == "auto") Notes[2] = "No virtual cable installed yet";
            Sources[0].Target = mic;
            // The headphone stream only exists while you listen to yourself.
            Outputs[0].Target = Settings.Mic.YouMute ? null : hp;
            Outputs[1].Target = cable;
            if (stream != null && stream == cable) { Notes[3] = "Same device as voice chat"; stream = null; } // it would send your game to Discord
            Outputs[2].Target = stream;
            string k = c.DeviceId + so.DeviceId; foreach (DeviceInfo d in render) k += d.Id + d.Name; foreach (DeviceInfo d in capture) k += d.Id + d.Name;
            if (k != key) { key = k; Action a = DevicesChanged; if (a != null) a(); }
        }

        string Pick(int slot, List<DeviceInfo> all, string id, string name)
        {
            DeviceInfo d = Devices.Resolve(all, id, name);
            Notes[slot] = d == null && !string.IsNullOrEmpty(id) ? "Device not connected" : null;
            return d == null ? null : d.Id;
        }
    }
}
