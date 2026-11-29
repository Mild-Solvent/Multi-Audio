// Dual Audio: copies whatever plays on the Windows default output (e.g. wired headphones)
// to a second output (e.g. Bluetooth headphones) so both play at once.
// Tray app. Left-click the icon toggles on/off; right-click picks the second device.
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace DualAudio
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            using var mutex = new Mutex(true, "DualAudio.SingleInstance", out bool first);
            if (!first) return;
            // Games eat the CPU; audio copying must not wait behind them.
            try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.High; } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new TrayApp(args.Contains("--off")));
        }
    }

    // Plays silence until a cushion of audio has built up, and again after the buffer runs dry,
    // so the output plays one steady stream instead of tiny bursts with gaps (crackle).
    class Cushion : IWaveProvider
    {
        readonly BufferedWaveProvider source;
        readonly int primeBytes;
        bool primed;

        public Cushion(BufferedWaveProvider source, int primeBytes)
        {
            this.source = source;
            this.primeBytes = primeBytes;
        }

        public WaveFormat WaveFormat => source.WaveFormat;

        public int Read(byte[] buffer, int offset, int count)
        {
            if (!primed && source.BufferedBytes >= primeBytes) primed = true;
            if (!primed || source.BufferedBytes < count)
            {
                primed = false;
                Array.Clear(buffer, offset, count);
                return count;
            }
            return source.Read(buffer, offset, count);
        }
    }

    class Relay : IDisposable
    {
        WasapiLoopbackCapture capture;
        WasapiOut output;
        readonly BufferedWaveProvider buffer;
        readonly int maxBufferedBytes;

        public Relay(MMDevice source, MMDevice target)
        {
            capture = new WasapiLoopbackCapture(source);
            buffer = new BufferedWaveProvider(capture.WaveFormat)
            {
                BufferDuration = TimeSpan.FromSeconds(1),
                DiscardOnBufferOverflow = true,
                ReadFully = true,
            };
            // Keep a cushion so a busy game can't starve the output (that crackles),
            // but don't let delay grow: past 250 ms, drop the oldest audio down to 100 ms.
            var fmt = capture.WaveFormat;
            int ms = fmt.AverageBytesPerSecond / 1000;
            maxBufferedBytes = ms * 250;
            int keepBytes = ms * 100 / fmt.BlockAlign * fmt.BlockAlign;
            var scratch = new byte[fmt.AverageBytesPerSecond];
            capture.DataAvailable += (s, e) =>
            {
                buffer.AddSamples(e.Buffer, 0, e.BytesRecorded);
                int excess = buffer.BufferedBytes - keepBytes;
                if (buffer.BufferedBytes > maxBufferedBytes && excess > 0)
                {
                    excess = excess / fmt.BlockAlign * fmt.BlockAlign;
                    buffer.Read(scratch, 0, Math.Min(excess, scratch.Length));
                }
            };

            var mix = target.AudioClient.MixFormat;
            ISampleProvider sp = new Cushion(buffer, keepBytes).ToSampleProvider();
            if (sp.WaveFormat.Channels == 1 && mix.Channels >= 2) sp = new MonoToStereoSampleProvider(sp);
            else if (sp.WaveFormat.Channels > 2 && mix.Channels == 2)
            {
                var mux = new MultiplexingSampleProvider(new[] { sp }, 2);
                mux.ConnectInputToOutput(0, 0);
                mux.ConnectInputToOutput(1, 1);
                sp = mux;
            }
            if (sp.WaveFormat.SampleRate != mix.SampleRate) sp = new WdlResamplingSampleProvider(sp, mix.SampleRate);

            output = new WasapiOut(target, AudioClientShareMode.Shared, true, 60);
            output.Init(sp);
            capture.StartRecording();
            output.Play();
        }

        public bool Faulted => output == null || output.PlaybackState == PlaybackState.Stopped
                               || capture == null || capture.CaptureState == CaptureState.Stopped;

        public void Dispose()
        {
            try { capture?.StopRecording(); } catch { }
            try { output?.Stop(); } catch { }
            try { capture?.Dispose(); } catch { }
            try { output?.Dispose(); } catch { }
            capture = null;
            output = null;
        }
    }

    class TrayApp : ApplicationContext
    {
        static readonly string ConfigDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DualAudio");
        static readonly string ConfigFile = Path.Combine(ConfigDir, "target.txt");

        readonly NotifyIcon tray;
        readonly MMDeviceEnumerator enumerator = new MMDeviceEnumerator();
        readonly System.Windows.Forms.Timer watchdog = new System.Windows.Forms.Timer { Interval = 3000 };
        Relay relay;
        bool wantOn;
        string targetId;
        string sourceId;

        public TrayApp(bool startOff)
        {
            try { targetId = File.ReadAllText(ConfigFile).Trim(); } catch { }
            var ico = typeof(TrayApp).Assembly.GetManifestResourceStream("app.ico");
            tray = new NotifyIcon { Icon = ico != null ? new Icon(ico) : SystemIcons.Application, Visible = true };
            tray.MouseUp += (s, e) => { if (e.Button == MouseButtons.Left) Toggle(); };
            tray.ContextMenuStrip = new ContextMenuStrip();
            tray.ContextMenuStrip.Opening += (s, e) => { BuildMenu(); e.Cancel = false; };
            BuildMenu();
            // Follow default-device changes and recover after a Bluetooth reconnect.
            watchdog.Tick += (s, e) =>
            {
                if (!wantOn) return;
                if (relay == null || relay.Faulted || DefaultId() != sourceId) Start();
            };
            watchdog.Start();
            wantOn = !startOff;
            if (wantOn) Start(); else UpdateTip();
        }

        string DefaultId()
        {
            try { return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID; } catch { return null; }
        }

        MMDevice[] Outputs() => enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToArray();

        MMDevice PickTarget(string defaultId)
        {
            var outs = Outputs().Where(d => d.ID != defaultId).ToArray();
            var t = outs.FirstOrDefault(d => d.ID == targetId);
            // First run: guess the other pair of headphones (skip streaming, HDMI and hands-free sinks).
            if (t == null && string.IsNullOrEmpty(targetId))
            {
                var real = outs.Where(d => !Regex.IsMatch(d.FriendlyName ?? "", "Steam|NVIDIA|HDMI|Display|Hands-Free|Virtual", RegexOptions.IgnoreCase)).ToArray();
                t = real.FirstOrDefault(d => Regex.IsMatch(d.FriendlyName ?? "", "Headphone|Headset|Earbud|Buds", RegexOptions.IgnoreCase)) ?? real.FirstOrDefault();
            }
            return t;
        }

        void Start()
        {
            Stop();
            var def = DefaultId();
            if (def == null) { UpdateTip("no default output"); return; }
            var target = PickTarget(def);
            if (target == null) { UpdateTip("waiting for " + (string.IsNullOrEmpty(targetId) ? "a second device" : Name(targetId))); return; }
            try
            {
                relay = new Relay(enumerator.GetDevice(def), target);
                sourceId = def;
                targetId = target.ID;
                Save();
                UpdateTip();
            }
            catch (Exception ex)
            {
                relay?.Dispose();
                relay = null;
                UpdateTip("failed: " + ex.Message);
            }
        }

        void Stop()
        {
            relay?.Dispose();
            relay = null;
            sourceId = null;
        }

        void Toggle()
        {
            wantOn = !wantOn;
            if (wantOn) Start(); else { Stop(); UpdateTip(); }
            tray.ShowBalloonTip(1500, "Dual Audio", relay != null ? "ON: also playing on " + Name(targetId) : (wantOn ? tray.Text : "OFF"), ToolTipIcon.None);
        }

        string Name(string id)
        {
            try { return string.IsNullOrEmpty(id) ? "?" : enumerator.GetDevice(id).FriendlyName; } catch { return "?"; }
        }

        void UpdateTip(string problem = null)
        {
            string t = relay != null ? "Dual Audio ON\n" + Name(sourceId) + "\n+ " + Name(targetId)
                     : problem != null ? "Dual Audio: " + problem
                     : "Dual Audio OFF (click to turn on)";
            tray.Text = t.Length > 127 ? t.Substring(0, 127) : t;
            Log(t.Replace("\n", " | "));
        }

        static void Log(string line)
        {
            try
            {
                Directory.CreateDirectory(ConfigDir);
                var f = Path.Combine(ConfigDir, "log.txt");
                if (File.Exists(f) && new FileInfo(f).Length > 100_000) File.Delete(f);
                File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + line + Environment.NewLine);
            }
            catch { }
        }

        void Save()
        {
            try { Directory.CreateDirectory(ConfigDir); File.WriteAllText(ConfigFile, targetId ?? ""); } catch { }
        }

        void BuildMenu()
        {
            var m = tray.ContextMenuStrip;
            m.Items.Clear();
            var onOff = new ToolStripMenuItem(wantOn ? "Turn OFF" : "Turn ON");
            onOff.Font = new Font(m.Font, FontStyle.Bold);
            onOff.Click += (s, e) => Toggle();
            m.Items.Add(onOff);
            m.Items.Add(new ToolStripSeparator());
            var def = DefaultId();
            m.Items.Add(new ToolStripMenuItem("Main (Windows default): " + Name(def)) { Enabled = false });
            m.Items.Add(new ToolStripMenuItem("Also play on:") { Enabled = false });
            foreach (var d in Outputs().Where(d => d.ID != def))
            {
                var id = d.ID;
                var item = new ToolStripMenuItem("    " + d.FriendlyName) { Checked = id == targetId };
                item.Click += (s, e) => { targetId = id; Save(); wantOn = true; Start(); };
                m.Items.Add(item);
            }
            m.Items.Add(new ToolStripSeparator());
            var autostart = new ToolStripMenuItem("Start with Windows (off until clicked)") { Checked = AutoStart };
            autostart.Click += (s, e) => AutoStart = !AutoStart;
            m.Items.Add(autostart);
            var sound = new ToolStripMenuItem("Windows sound settings");
            sound.Click += (s, e) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:sound") { UseShellExecute = true });
            m.Items.Add(sound);
            var quit = new ToolStripMenuItem("Quit");
            quit.Click += (s, e) => { wantOn = false; Stop(); tray.Visible = false; Application.Exit(); };
            m.Items.Add(quit);
        }

        static bool AutoStart
        {
            get
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                return k?.GetValue("DualAudio") != null;
            }
            set
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                if (value) k.SetValue("DualAudio", "\"" + Environment.ProcessPath + "\" --off");
                else k.DeleteValue("DualAudio", false);
            }
        }
    }
}
