// Discord alarm for Windows: the siren, the link to Firefox, and the check that Firefox is still watching.
// Written for the C# 5 compiler that comes with Windows.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace DiscordAlarm
{
    public sealed class Alarm
    {
        const int LostSeconds = 90; // Firefox reports every 5 s; this long without a good report rings
        const string NoFirefox = "Firefox isn't connected. Press Setup steps.";

        readonly string folder, topic;
        readonly int port;
        readonly Dictionary<string, string[]> settings;
        readonly Siren siren = new Siren();
        readonly object gate = new object();
        readonly Stopwatch clock = Stopwatch.StartNew();
        TcpListener listener;
        volatile bool closing, testWanted;
        bool armed;
        double lastReport = double.MinValue, lastGood;
        string report = NoFirefox, title = "", warning = "";

        public Alarm(string folder, string topic, int port)
        {
            this.folder = folder;
            this.topic = topic;
            this.port = port;
            settings = ReadSettings(Path.Combine(folder, "..", "SETTINGS.txt"));
        }

        // Empty when SETTINGS.txt is filled in, otherwise what is missing.
        public string SettingsProblem
        {
            get
            {
                if (Ids("server").Length != 1) return "Put one server ID after \"server =\".";
                if (Ids("voice channels").Length + Ids("text channels").Length == 0) return "Add at least one voice or text channel ID.";
                if (Ids("people").Length == 0) return "Add at least one person's ID after \"people =\".";
                return "";
            }
        }

        public string DiscordLink
        {
            get
            {
                string[] text = Ids("text channels"), voice = Ids("voice channels");
                return "https://discord.com/channels/" + Ids("server")[0] + "/" + (text.Length > 0 ? text[0] : voice[0]);
            }
        }

        string[] Ids(string name)
        {
            string[] ids;
            return settings.TryGetValue(name, out ids) ? ids : new string[0];
        }

        static Dictionary<string, string[]> ReadSettings(string file)
        {
            var settings = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(file)) return settings;
            foreach (string line in File.ReadAllLines(file))
            {
                int equals = line.IndexOf('=');
                if (equals < 0 || line.TrimStart().StartsWith("#")) continue;
                var ids = new List<string>();
                foreach (Match id in Regex.Matches(line.Substring(equals + 1), "[0-9]{15,22}"))
                    if (!ids.Contains(id.Value)) ids.Add(id.Value);
                settings[line.Substring(0, equals).Trim()] = ids.ToArray();
            }
            return settings;
        }

        public bool Ringing { get { return siren.Ringing; } }
        public string SoundError { get { return siren.Error; } }
        public string Title { get { lock (gate) return title; } }
        public string Warning { get { lock (gate) return warning; } }
        public bool IsWarning { get { lock (gate) return warning != ""; } }

        // Empty while Firefox is watching Discord, otherwise what is wrong.
        public string Problem
        {
            get { lock (gate) return clock.Elapsed.TotalSeconds - lastReport > 20 ? NoFirefox : report; }
        }

        public bool Connected { get { return Problem != NoFirefox; } }

        public static string NewTopic()
        {
            const string letters = "abcdefghjkmnpqrstuvwxyz23456789"; // no look-alikes: it gets typed on a phone
            var text = new StringBuilder("wake");
            var one = new byte[1];
            using (var random = RandomNumberGenerator.Create())
                for (int i = 0; i < 12;)
                {
                    random.GetBytes(one);
                    if (one[0] >= 248) continue; // keeps every letter equally likely
                    if (i % 4 == 0) text.Append('-');
                    text.Append(letters[one[0] % 31]);
                    i++;
                }
            return text.ToString();
        }

        // False when the alarm is already open.
        public bool Start()
        {
            listener = new TcpListener(IPAddress.Loopback, port);
            listener.ExclusiveAddressUse = true;
            try { listener.Start(); }
            catch (SocketException) { return false; }
            Background(Serve);
            Background(Watch);
            return true;
        }

        public void Close()
        {
            closing = true;
            listener.Stop();
            siren.Stop();
        }

        public void Stop() { siren.Stop(); }

        // Firefox picks this up and sends a test down the same path as a real alert, phone included.
        public void Test()
        {
            if (Problem == NoFirefox) Ring("Test: siren only", "Firefox isn't connected, so your phone was not tested.");
            else testWanted = true;
        }

        void Ring(string text, string problem)
        {
            lock (gate) { title = text; warning = problem; }
            siren.Start();
        }

        static void Background(ThreadStart work)
        {
            var thread = new Thread(work);
            thread.IsBackground = true;
            thread.Start();
        }

        // ---- Is Firefox still watching? ----

        void Watch()
        {
            while (!closing)
            {
                try { SetThreadExecutionState(0x80000001); } // continuous + system required: the PC won't fall asleep
                catch (Exception) { }
                string problem = Problem;
                bool lost;
                lock (gate)
                {
                    lost = armed && clock.Elapsed.TotalSeconds - lastGood > LostSeconds;
                    if (lost) armed = false; // once is enough: the next good report turns this back on
                }
                if (lost) Ring("The alarm stopped watching", problem);
                Thread.Sleep(1000);
            }
        }

        // ---- A tiny web server that only this PC can reach ----

        void Serve()
        {
            while (!closing)
            {
                try
                {
                    TcpClient client = listener.AcceptTcpClient();
                    Background(delegate { Answer(client); });
                }
                catch (Exception) { if (!closing) Thread.Sleep(200); }
            }
        }

        void Answer(TcpClient client)
        {
            using (client)
                try
                {
                    client.ReceiveTimeout = client.SendTimeout = 5000;
                    NetworkStream stream = client.GetStream();
                    var head = new StringBuilder();
                    while (head.Length < 16384 && !EndsHeaders(head))
                    {
                        int next = stream.ReadByte();
                        if (next < 0) return;
                        head.Append((char)next);
                    }
                    string[] lines = head.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None);
                    string[] first = lines[0].Split(' ');
                    string host = "";
                    int length = 0;
                    foreach (string line in lines)
                    {
                        if (line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)) host = line.Substring(5).Trim();
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) int.TryParse(line.Substring(15), out length);
                    }
                    var body = new byte[Math.Max(0, Math.Min(length, 4096))];
                    for (int done = 0; done < body.Length;)
                    {
                        int count = stream.Read(body, done, body.Length - done);
                        if (count <= 0) return;
                        done += count;
                    }
                    string type = "text/plain";
                    string text = first.Length < 2 || host != "127.0.0.1:" + port ? null // other websites can't get in
                        : Respond(first[0] + " " + first[1], Encoding.UTF8.GetString(body), ref type);
                    byte[] data = Encoding.UTF8.GetBytes(text ?? "Not found");
                    byte[] headers = Encoding.ASCII.GetBytes("HTTP/1.1 " + (text == null ? "404 Not Found" : "200 OK") +
                        "\r\nContent-Type: " + type + "; charset=utf-8\r\nContent-Length: " + data.Length +
                        "\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
                    stream.Write(headers, 0, headers.Length);
                    stream.Write(data, 0, data.Length);
                }
                catch (IOException) { } // the browser hung up
                catch (SocketException) { }
        }

        static bool EndsHeaders(StringBuilder text)
        {
            int n = text.Length;
            return n >= 4 && text[n - 1] == '\n' && text[n - 2] == '\r' && text[n - 3] == '\n' && text[n - 4] == '\r';
        }

        string Respond(string request, string body, ref string type)
        {
            if (request == "GET /") { type = "text/html"; return Page("setup.html"); }
            if (request == "GET /discord-alarm.user.js") { type = "text/javascript"; return Page("discord-alarm.user.js"); }
            if (request == "GET /state") return Problem == "" ? "ok" : Problem;
            if (request == "POST /" + topic + "/ring") { Ring(body, ""); return "ringing"; }
            if (request == "POST /" + topic + "/report")
            {
                lock (gate)
                {
                    lastReport = clock.Elapsed.TotalSeconds;
                    report = body;
                    if (body == "") { armed = true; lastGood = lastReport; }
                }
                if (!testWanted) return "ok";
                testWanted = false;
                return "test";
            }
            return null;
        }

        string Page(string name)
        {
            return File.ReadAllText(Path.Combine(folder, name), Encoding.UTF8)
                .Replace("{{TOPIC}}", topic).Replace("{{PORT}}", port.ToString()).Replace("{{LINK}}", DiscordLink)
                .Replace("{{SERVER}}", Ids("server")[0]).Replace("{{PEOPLE}}", Quoted("people"))
                .Replace("{{TEXT_CHANNELS}}", Quoted("text channels")).Replace("{{VOICE_CHANNELS}}", Quoted("voice channels"));
        }

        string Quoted(string name)
        {
            string[] ids = Ids(name);
            return ids.Length == 0 ? "" : "\"" + string.Join("\", \"", ids) + "\"";
        }

        // ---- Windows ----

        public static void MinimizeConsole() { ShowWindow(GetConsoleWindow(), 7); } // minimized, not activated

        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
        [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int command);
    }

    // Plays on every sound output at full volume, then puts the volumes back.
    public sealed class Siren
    {
        sealed class Volume { public float Level; public bool Muted; }

        sealed class Run
        {
            public readonly ManualResetEvent Stop = new ManualResetEvent(false);
            public readonly Dictionary<string, Volume> Before = new Dictionary<string, Volume>();
            public readonly Stopwatch Clock = new Stopwatch();
            public Thread Thread;
            public int Playing; // outputs making noise now
            public string Error;
        }

        const int MaxSeconds = 10 * 60;
        const double RampSeconds = 4; // starts quieter so a headset at full volume doesn't hurt
        const int Rate = 48000;
        static readonly short[] Sound = MakeSound();
        readonly object gate = new object();
        Run current;

        // Why nothing can be heard. Empty as long as one output plays, and while they are still starting.
        public string Error
        {
            get { lock (gate) return current == null || current.Playing > 0 || current.Clock.Elapsed.TotalSeconds < 2 ? null : current.Error; }
        }

        public bool Ringing
        {
            get { lock (gate) return current != null && current.Thread.IsAlive && !current.Stop.WaitOne(0); }
        }

        public void Start()
        {
            lock (gate)
            {
                if (Ringing) return;
                Run previous = current, run = new Run();
                run.Thread = new Thread(delegate()
                {
                    if (previous != null) previous.Thread.Join(); // let it put the volumes back first
                    Ring(run);
                });
                current = run;
                run.Thread.Start(); // not a background thread: volumes are restored even while closing
            }
        }

        public void Stop()
        {
            Run run;
            lock (gate) run = current;
            if (run == null) return;
            run.Stop.Set();
            run.Thread.Join(5000);
        }

        // One second of a two-tone siren around 3 kHz, where hearing is sharpest.
        static short[] MakeSound()
        {
            var sound = new short[Rate];
            double phase = 0;
            for (int i = 0; i < Rate; i++)
            {
                phase += 2 * Math.PI * (i * 8 / Rate % 2 == 1 ? 3100 : 2300) / Rate;
                sound[i] = (short)(32000 * Math.Tanh(4 * Math.Sin(phase)));
            }
            return sound;
        }

        void Ring(Run run)
        {
            var players = new Dictionary<string, Thread>();
            run.Clock.Start();
            while (run.Clock.Elapsed.TotalSeconds < MaxSeconds && !run.Stop.WaitOne(0))
            {
                try
                {
                    List<string> outputs = Outputs();
                    if (outputs.Count == 0) run.Error = "Windows has no sound output. Plug in speakers.";
                    foreach (string id in outputs) Remember(run, id); // all of them first: some outputs share one volume
                    foreach (string id in outputs) // looked up again every second, so a headset plugged in later rings too
                    {
                        Thread player;
                        if (players.TryGetValue(id, out player) && player.IsAlive) continue;
                        string output = id;
                        player = new Thread(delegate() { Play(output, run); });
                        players[id] = player;
                        player.Start();
                    }
                }
                catch (Exception error) { run.Error = error.Message; }
                run.Stop.WaitOne(1000);
            }
            run.Stop.Set();
            foreach (Thread player in players.Values) player.Join(2000);
            foreach (KeyValuePair<string, Volume> old in run.Before)
                try
                {
                    IAudioEndpointVolume volume = VolumeOf(Device(old.Key));
                    Guid none = Guid.Empty;
                    volume.SetMasterVolumeLevelScalar(old.Value.Level, ref none);
                    volume.SetMute(old.Value.Muted, ref none);
                }
                catch (Exception) { } // unplugged meanwhile
        }

        static void Remember(Run run, string id)
        {
            if (run.Before.ContainsKey(id)) return;
            Try(delegate
            {
                IAudioEndpointVolume volume = VolumeOf(Device(id));
                var before = new Volume();
                Check(volume.GetMasterVolumeLevelScalar(out before.Level));
                Check(volume.GetMute(out before.Muted));
                run.Before[id] = before;
            });
        }

        void Play(string id, Run run)
        {
            IAudioClient client = null;
            Guid none = Guid.Empty;
            bool started = false;
            try
            {
                IMMDevice device = Device(id);
                object made;
                Check(device.Activate(ref AudioClientId, 23, IntPtr.Zero, out made));
                client = (IAudioClient)made;
                var format = new WaveFormat();
                format.Tag = 1; format.Channels = 2; format.Rate = Rate; format.BytesPerSecond = Rate * 4; format.Block = 4; format.Bits = 16;
                Check(client.Initialize(0, 0x88000000, 2000000, 0, ref format, IntPtr.Zero)); // shared, let Windows convert, 200 ms
                uint size;
                Check(client.GetBufferSize(out size));
                Check(client.GetService(ref RenderClientId, out made));
                var render = (IAudioRenderClient)made;

                // Louder where the output allows it. None of this may stop the siren.
                IAudioEndpointVolume volume = null;
                Try(delegate { volume = VolumeOf(device); });
                Try(delegate
                {
                    object session;
                    Check(client.GetService(ref SessionId, out session));
                    ((IAudioSessionControl2)session).SetDuckingPreference(true); // Windows turns other sounds down 80% during calls
                });
                Try(delegate
                {
                    object mixer;
                    Check(client.GetService(ref SimpleVolumeId, out mixer));
                    ((ISimpleAudioVolume)mixer).SetMasterVolume(1, ref none);
                    ((ISimpleAudioVolume)mixer).SetMute(false, ref none);
                });

                int at = 0, turn = 0;
                var block = new short[size * 2];
                do
                {
                    if (volume != null && turn++ % 25 == 0) // every second, so nothing can turn it down
                    {
                        volume.SetMasterVolumeLevelScalar(1, ref none);
                        volume.SetMute(false, ref none);
                    }
                    uint waiting;
                    Check(client.GetCurrentPadding(out waiting));
                    int frames = (int)(size - waiting);
                    if (frames > 0)
                    {
                        double gain = Math.Pow(0.08, Math.Max(0, 1 - run.Clock.Elapsed.TotalSeconds / RampSeconds));
                        for (int i = 0; i < frames; i++, at = (at + 1) % Rate)
                            block[2 * i] = block[2 * i + 1] = (short)(Sound[at] * gain);
                        IntPtr buffer;
                        Check(render.GetBuffer((uint)frames, out buffer));
                        Marshal.Copy(block, 0, buffer, frames * 2);
                        Check(render.ReleaseBuffer((uint)frames, 0));
                    }
                    if (!started) { Check(client.Start()); started = true; Interlocked.Increment(ref run.Playing); }
                }
                while (!run.Stop.WaitOne(40));
            }
            catch (Exception error) // tried again a second later
            {
                bool windowsAudio = (error.HResult >> 16 & 0xFFFF) == 0x8889; // its own messages say nothing useful
                run.Error = windowsAudio ? "Windows can't use the speakers. Close other sound programs or restart the PC." : error.Message;
            }
            finally
            {
                if (started) Interlocked.Decrement(ref run.Playing);
                if (client != null) client.Stop();
            }
        }

        // ---- Windows' own sound interfaces ----

        static void Try(Action step)
        {
            try { step(); }
            catch (Exception) { }
        }

        static void Check(int result) { Marshal.ThrowExceptionForHR(result); }

        static IMMDeviceEnumerator Enumerator()
        {
            return (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
        }

        static List<string> Outputs()
        {
            IMMDeviceCollection all;
            Check(Enumerator().EnumAudioEndpoints(0, 1, out all)); // outputs that are plugged in and enabled
            uint count;
            Check(all.GetCount(out count));
            var ids = new List<string>();
            for (uint i = 0; i < count; i++)
            {
                IMMDevice device;
                string id;
                Check(all.Item(i, out device));
                Check(device.GetId(out id));
                ids.Add(id);
            }
            return ids;
        }

        static IMMDevice Device(string id)
        {
            IMMDevice device;
            Check(Enumerator().GetDevice(id, out device));
            return device;
        }

        static IAudioEndpointVolume VolumeOf(IMMDevice device)
        {
            object made;
            Check(device.Activate(ref EndpointVolumeId, 23, IntPtr.Zero, out made));
            return (IAudioEndpointVolume)made;
        }

        static Guid EndpointVolumeId = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
        static Guid AudioClientId = new Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
        static Guid RenderClientId = new Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");
        static Guid SessionId = new Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD");
        static Guid SimpleVolumeId = new Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8");

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        struct WaveFormat
        {
            public ushort Tag, Channels;
            public uint Rate, BytesPerSecond;
            public ushort Block, Bits, Extra;
        }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, int states, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid id, int context, IntPtr settings, [MarshalAs(UnmanagedType.IUnknown)] out object made);
            [PreserveSig] int OpenPropertyStore(int access, out IntPtr store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr callback);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr callback);
            [PreserveSig] int GetChannelCount(out uint count);
            [PreserveSig] int SetMasterVolumeLevel(float decibels, ref Guid context);
            [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
            [PreserveSig] int GetMasterVolumeLevel(out float decibels);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
            [PreserveSig] int SetChannelVolumeLevel(uint channel, float decibels, ref Guid context);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
            [PreserveSig] int GetChannelVolumeLevel(uint channel, out float decibels);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioClient
        {
            [PreserveSig] int Initialize(int mode, uint flags, long duration, long period, ref WaveFormat format, IntPtr session);
            [PreserveSig] int GetBufferSize(out uint frames);
            [PreserveSig] int GetStreamLatency(out long latency);
            [PreserveSig] int GetCurrentPadding(out uint frames);
            [PreserveSig] int IsFormatSupported(int mode, ref WaveFormat format, out IntPtr closest);
            [PreserveSig] int GetMixFormat(out IntPtr format);
            [PreserveSig] int GetDevicePeriod(out long normal, out long minimum);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr handle);
            [PreserveSig] int GetService(ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioRenderClient
        {
            [PreserveSig] int GetBuffer(uint frames, out IntPtr buffer);
            [PreserveSig] int ReleaseBuffer(uint frames, uint flags);
        }

        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionControl2
        {
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int GetDisplayName(out IntPtr name);
            [PreserveSig] int SetDisplayName(IntPtr name, ref Guid context);
            [PreserveSig] int GetIconPath(out IntPtr path);
            [PreserveSig] int SetIconPath(IntPtr path, ref Guid context);
            [PreserveSig] int GetGroupingParam(out Guid group);
            [PreserveSig] int SetGroupingParam(ref Guid group, ref Guid context);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr callback);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr callback);
            [PreserveSig] int GetSessionIdentifier(out IntPtr id);
            [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
            [PreserveSig] int GetProcessId(out uint id);
            [PreserveSig] int IsSystemSoundsSession();
            [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
        }

        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISimpleAudioVolume
        {
            [PreserveSig] int SetMasterVolume(float level, ref Guid context);
            [PreserveSig] int GetMasterVolume(out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
        }
    }
}
