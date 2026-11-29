// Dual Audio: copies whatever plays on the Windows default output (e.g. Bluetooth headphones)
// to a second output (e.g. wired headphones) so both play at once.
// A small window shows it running (meters, devices, volumes, buffer); closing it keeps the
// copy going in the tray. Clicking the tray icon opens the window; its menu toggles on/off and quits.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text.Json;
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
            if (!first)
            {
                // Second launch (e.g. the desktop shortcut): ask the running copy to show its window.
                try { using var ev = EventWaitHandle.OpenExisting("DualAudio.Show"); ev.Set(); } catch { }
                return;
            }
            // Games eat the CPU; audio copying must not wait behind them.
            try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.High; } catch { }
            // Devices come and go while Windows switches outputs; a failed call must never
            // pop a crash box. Log it and carry on (the watchdog restarts the copy).
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Settings.Log("ERROR " + e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Settings.Log("FATAL " + e.ExceptionObject);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new App(args.Contains("--off")));
        }
    }

    class Settings
    {
        public string TargetId { get; set; }
        public int CushionMs { get; set; } = 100;
        public float CopyGain { get; set; } = 1f;
        public bool StartMinimized { get; set; }
        public bool OnAtStart { get; set; } = true;

        static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DualAudio");
        static string FilePath => Path.Combine(Dir, "settings.json");
        public static string LogPath => Path.Combine(Dir, "log.txt");

        public static Settings Load()
        {
            try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings(); } catch { }
            var s = new Settings();
            try { s.TargetId = File.ReadAllText(Path.Combine(Dir, "target.txt")).Trim(); } catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        public static void Log(string line)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 100_000) File.Delete(LogPath);
                File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + line + Environment.NewLine);
            }
            catch { }
        }
    }

    // Plays silence until a cushion of audio has built up, and again after the buffer runs dry,
    // so the output plays one steady stream instead of tiny bursts with gaps (crackle).
    class Cushion : IWaveProvider
    {
        readonly BufferedWaveProvider source;
        readonly int primeBytes;
        bool primed;
        public int Dropouts;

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
                if (primed) Dropouts++;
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
        readonly Cushion cushion;
        readonly VolumeSampleProvider gain;
        readonly int bytesPerMs;

        public Relay(MMDevice source, MMDevice target, int cushionMs, float copyGain)
        {
            capture = new WasapiLoopbackCapture(source);
            var fmt = capture.WaveFormat;
            buffer = new BufferedWaveProvider(fmt)
            {
                BufferDuration = TimeSpan.FromSeconds(2),
                DiscardOnBufferOverflow = true,
                ReadFully = true,
            };
            // Keep a cushion so a busy game can't starve the output, but don't let delay grow:
            // past 2.5x the cushion, drop the oldest audio back down to the cushion.
            bytesPerMs = fmt.AverageBytesPerSecond / 1000;
            int keepBytes = bytesPerMs * cushionMs / fmt.BlockAlign * fmt.BlockAlign;
            int maxBufferedBytes = keepBytes * 5 / 2;
            var scratch = new byte[fmt.AverageBytesPerSecond * 2];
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

            cushion = new Cushion(buffer, keepBytes);
            var mix = target.AudioClient.MixFormat;
            ISampleProvider sp = cushion.ToSampleProvider();
            if (sp.WaveFormat.Channels == 1 && mix.Channels >= 2) sp = new MonoToStereoSampleProvider(sp);
            else if (sp.WaveFormat.Channels > 2 && mix.Channels == 2)
            {
                var mux = new MultiplexingSampleProvider(new[] { sp }, 2);
                mux.ConnectInputToOutput(0, 0);
                mux.ConnectInputToOutput(1, 1);
                sp = mux;
            }
            if (sp.WaveFormat.SampleRate != mix.SampleRate) sp = new WdlResamplingSampleProvider(sp, mix.SampleRate);
            gain = new VolumeSampleProvider(sp) { Volume = copyGain };

            output = new WasapiOut(target, AudioClientShareMode.Shared, true, 60);
            output.Init(gain);
            capture.StartRecording();
            output.Play();
        }

        public float Gain { set { gain.Volume = value; } }
        public int Dropouts => cushion.Dropouts;
        public int BufferedMs => bytesPerMs > 0 ? buffer.BufferedBytes / bytesPerMs : 0;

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

    // Owns the relay, the settings and the tray icon; the window is just a view onto it.
    class App : ApplicationContext
    {
        public readonly Settings S = Settings.Load();
        public readonly MMDeviceEnumerator Devices = new MMDeviceEnumerator();
        public Relay Relay;
        public bool WantOn;
        public string SourceId;
        public string Problem;
        public event Action Changed;

        readonly NotifyIcon tray;
        readonly System.Windows.Forms.Timer watchdog = new System.Windows.Forms.Timer { Interval = 3000 };
        readonly EventWaitHandle showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "DualAudio.Show");
        public readonly Icon AppIcon;
        MainForm form;

        public App(bool autostart)
        {
            var ico = typeof(App).Assembly.GetManifestResourceStream("app.ico");
            AppIcon = ico != null ? new Icon(ico) : SystemIcons.Application;
            tray = new NotifyIcon { Icon = AppIcon, Visible = true };
            // Left-click only opens the window: a toggle here fired twice on a double-click
            // and switched the copy off by accident.
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
            var menu = new ContextMenuStrip();
            menu.Items.Add("Open Dual Audio", null, (s, e) => ShowWindow());
            menu.Items.Add("Turn on / off", null, (s, e) => Toggle());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit", null, (s, e) => Quit());
            tray.ContextMenuStrip = menu;

            // Follow default-device changes and recover after a Bluetooth reconnect.
            watchdog.Tick += (s, e) =>
            {
                if (WantOn && (Relay == null || Relay.Faulted || DefaultId() != SourceId)) Start();
            };
            watchdog.Start();
            ThreadPool.RegisterWaitForSingleObject(showSignal, (o, t) => form?.BeginInvoke((Action)ShowWindow), null, -1, false);

            form = new MainForm(this);
            var _ = form.Handle; // create it now so the show signal can marshal onto it
            WantOn = autostart ? S.OnAtStart : true;
            if (WantOn) Start(); else Report();
            if (!(autostart || S.StartMinimized)) ShowWindow();
        }

        public void ShowWindow()
        {
            form.Show();
            if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
            form.Activate();
        }

        public string DefaultId()
        {
            try { return Devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID; } catch { return null; }
        }

        public MMDevice[] Outputs()
        {
            try { return Devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToArray(); } catch { return new MMDevice[0]; }
        }

        public MMDevice Device(string id)
        {
            try { return string.IsNullOrEmpty(id) ? null : Devices.GetDevice(id); } catch { return null; }
        }

        public string Name(string id) => SafeName(Device(id)) ?? "(not connected)";

        // An endpoint that Windows is busy switching can throw on any property read.
        public static string SafeName(MMDevice d)
        {
            try { return d?.FriendlyName; } catch { return null; }
        }

        public static string SafeId(MMDevice d)
        {
            try { return d?.ID; } catch { return null; }
        }

        MMDevice PickTarget(string defaultId)
        {
            var outs = Outputs().Where(d => SafeId(d) is string id && id != defaultId).ToArray();
            var t = outs.FirstOrDefault(d => SafeId(d) == S.TargetId);
            // First run: guess the other pair of headphones (skip streaming, HDMI and hands-free sinks).
            if (t == null && string.IsNullOrEmpty(S.TargetId))
            {
                var real = outs.Where(d => !Regex.IsMatch(SafeName(d) ?? "", "Steam|NVIDIA|HDMI|Display|Hands-Free|Virtual", RegexOptions.IgnoreCase)).ToArray();
                t = real.FirstOrDefault(d => Regex.IsMatch(SafeName(d) ?? "", "Headphone|Headset|Earbud|Buds", RegexOptions.IgnoreCase)) ?? real.FirstOrDefault();
            }
            return t;
        }

        public void Start()
        {
            Stop();
            Problem = null;
            var def = DefaultId();
            if (def == null) { Problem = "No Windows default output"; Report(); return; }
            MMDevice target;
            try { target = PickTarget(def); }
            catch (Exception ex) { Settings.Log("ERROR picking device: " + ex.Message); target = null; }
            if (target == null)
            {
                Problem = string.IsNullOrEmpty(S.TargetId) ? "Pick a second device" : "Waiting for " + Name(S.TargetId);
                Report();
                return;
            }
            try
            {
                Relay = new Relay(Devices.GetDevice(def), target, S.CushionMs, S.CopyGain);
                SourceId = def;
                S.TargetId = target.ID;
                S.Save();
            }
            catch (Exception ex)
            {
                Relay?.Dispose();
                Relay = null;
                Problem = "Failed: " + ex.Message;
            }
            Report();
        }

        public void Stop()
        {
            Relay?.Dispose();
            Relay = null;
            SourceId = null;
        }

        public void Toggle()
        {
            WantOn = !WantOn;
            if (WantOn) Start(); else { Stop(); Problem = null; Report(); }
            tray.ShowBalloonTip(1200, "Dual Audio", Relay != null ? "ON: also playing on " + Name(S.TargetId) : WantOn ? (Problem ?? "Waiting") : "OFF", ToolTipIcon.None);
        }

        public void SetTarget(string id)
        {
            if (id == S.TargetId) return;
            S.TargetId = id;
            S.Save();
            if (WantOn) Start(); else Report();
        }

        public void Restart()
        {
            S.Save();
            if (WantOn) Start();
        }

        void Report()
        {
            string t = Relay != null ? "Dual Audio ON\n" + Name(SourceId) + "\n+ " + Name(S.TargetId)
                     : Problem != null ? "Dual Audio: " + Problem
                     : "Dual Audio OFF";
            tray.Text = t.Length > 127 ? t.Substring(0, 127) : t;
            Settings.Log(t.Replace("\n", " | ") + " | buffer " + S.CushionMs + " ms");
            Changed?.Invoke();
        }

        public void Quit()
        {
            WantOn = false;
            Stop();
            tray.Visible = false;
            Application.Exit();
        }

        public static bool AutoStart
        {
            get
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                return k?.GetValue("DualAudio") != null;
            }
            set
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                if (value) k.SetValue("DualAudio", "\"" + Environment.ProcessPath + "\" --autostart");
                else k.DeleteValue("DualAudio", false);
            }
        }
    }

    // ---- UI ----

    static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(18, 20, 26);
        public static readonly Color Panel = Color.FromArgb(28, 31, 40);
        public static readonly Color Edge = Color.FromArgb(48, 53, 66);
        public static readonly Color Text = Color.FromArgb(228, 231, 238);
        public static readonly Color Dim = Color.FromArgb(140, 147, 163);
        public static readonly Color On = Color.FromArgb(61, 220, 132);
        public static readonly Color Off = Color.FromArgb(95, 100, 115);
        public static readonly Color Warn = Color.FromArgb(255, 184, 77);
        public static readonly Color Blue = Color.FromArgb(43, 138, 255);
        public static Font F(float size, FontStyle st = FontStyle.Regular)
        {
            var f = new Font("Bahnschrift", size, st);
            return f.Name == "Bahnschrift" ? f : new Font("Segoe UI", size, st);
        }
    }

    // Horizontal LED meter: green, then amber near the top, peak-hold tick.
    class Meter : Control
    {
        float level, hold;
        int holdAge;
        public Color Accent = Theme.On;

        public Meter()
        {
            DoubleBuffered = true;
            Height = 14;
        }

        public void Push(float v)
        {
            v = Math.Clamp(v, 0f, 1f);
            level = Math.Max(v, level * 0.82f);
            if (v >= hold) { hold = v; holdAge = 0; } else if (++holdAge > 25) hold = Math.Max(0, hold - 0.02f);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Panel);
            const int segs = 32;
            float w = (Width - (segs - 1) * 2f) / segs;
            // perceptual: show sqrt so quiet game audio still moves the meter
            int lit = (int)Math.Round(Math.Sqrt(level) * segs);
            int holdSeg = (int)Math.Round(Math.Sqrt(hold) * segs) - 1;
            for (int i = 0; i < segs; i++)
            {
                var c = i < segs * 0.75 ? Accent : i < segs * 0.92 ? Theme.Warn : Color.FromArgb(255, 90, 90);
                bool on = i < lit || i == holdSeg;
                using var b = new SolidBrush(on ? c : Color.FromArgb(40, c));
                g.FillRectangle(b, i * (w + 2), 0, w, Height);
            }
        }
    }

    // Big round on/off button with a lamp ring.
    class PowerButton : Control
    {
        public bool On;
        bool hover;

        public PowerButton()
        {
            DoubleBuffered = true;
            Size = new Size(84, 84);
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? Theme.Bg);
            var c = On ? Theme.On : Theme.Off;
            var r = new Rectangle(4, 4, Width - 9, Height - 9);
            using (var glow = new SolidBrush(Color.FromArgb(On ? 40 : 0, c))) g.FillEllipse(glow, r);
            using (var fill = new SolidBrush(hover ? Color.FromArgb(44, 48, 60) : Theme.Panel)) g.FillEllipse(fill, Rectangle.Inflate(r, -6, -6));
            using (var ring = new Pen(c, 4)) g.DrawEllipse(ring, Rectangle.Inflate(r, -3, -3));
            // power glyph
            var cx = Width / 2f; var cy = Height / 2f;
            using var p = new Pen(c, 4) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(p, cx - 16, cy - 14, 32, 32, -60, 300);
            g.DrawLine(p, cx, cy - 20, cx, cy - 2);
        }
    }

    class MainForm : Form
    {
        readonly App app;
        readonly PowerButton power = new PowerButton();
        readonly Label state = new Label(), detail = new Label();
        readonly Label mainName = new Label(), copyHint = new Label();
        readonly ComboBox copyPick = new ComboBox();
        readonly Meter mainMeter = new Meter(), copyMeter = new Meter { Accent = Theme.Blue };
        readonly TrackBar mainVol = new TrackBar(), copyVol = new TrackBar(), copyGain = new TrackBar(), cushion = new TrackBar();
        readonly Label mainVolV = new Label(), copyVolV = new Label(), copyGainV = new Label(), cushionV = new Label();
        readonly CheckBox autostart = new CheckBox(), minimized = new CheckBox(), onAtStart = new CheckBox();
        readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 50 };
        readonly System.Windows.Forms.Timer cushionDebounce = new System.Windows.Forms.Timer { Interval = 500 };
        bool filling;
        MMDevice mainDev, copyDev;

        public MainForm(App app)
        {
            this.app = app;
            filling = true; // building the sliders clamps their values; that must not count as the user's change
            Text = "Dual Audio";
            Icon = app.AppIcon;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.F(10f);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(520, 640);

            int x = 20, w = 480, y = 18;

            // Header: power + state
            power.Location = new Point(x, y);
            power.Click += (s, e) => app.Toggle();
            Controls.Add(power);
            Place(state, x + 100, y + 14, 380, 30, Theme.F(18f, FontStyle.Bold));
            Place(detail, x + 100, y + 46, 380, 40, Theme.F(9.5f), Theme.Dim);
            y += 104;

            // MAIN strip
            y = Section("MAIN  ·  the Windows default output, where the game plays", y);
            Place(mainName, x, y, w - 120, 24, Theme.F(11f, FontStyle.Bold));
            var change = new LinkLabel { Text = "Change…", LinkColor = Theme.Blue, ActiveLinkColor = Theme.On, AutoSize = true, Location = new Point(x + w - 62, y + 2), Font = Theme.F(9.5f) };
            change.Click += (s, e) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:sound") { UseShellExecute = true });
            Controls.Add(change);
            y += 28;
            mainMeter.SetBounds(x, y, w, 14); Controls.Add(mainMeter); y += 24;
            y = Slider("Volume", mainVol, mainVolV, 0, 100, y, v =>
            {
                try { if (mainDev != null) mainDev.AudioEndpointVolume.MasterVolumeLevelScalar = v / 100f; } catch { }
            });
            y += 10;

            // COPY strip
            y = Section("COPY  ·  also plays here", y);
            copyPick.SetBounds(x, y, w, 28);
            copyPick.DropDownStyle = ComboBoxStyle.DropDownList;
            copyPick.FlatStyle = FlatStyle.Flat;
            copyPick.BackColor = Theme.Panel;
            copyPick.ForeColor = Theme.Text;
            copyPick.Font = Theme.F(11f, FontStyle.Bold);
            copyPick.DropDown += (s, e) => FillDevices();
            copyPick.SelectedIndexChanged += (s, e) => { if (!filling && copyPick.SelectedItem is DevItem d) app.SetTarget(d.Id); };
            Controls.Add(copyPick);
            y += 34;
            copyMeter.SetBounds(x, y, w, 14); Controls.Add(copyMeter); y += 24;
            y = Slider("Volume", copyVol, copyVolV, 0, 100, y, v =>
            {
                try { if (copyDev != null) copyDev.AudioEndpointVolume.MasterVolumeLevelScalar = v / 100f; } catch { }
            });
            y = Slider("Copy level", copyGain, copyGainV, 0, 100, y, v =>
            {
                app.S.CopyGain = v / 100f;
                if (app.Relay != null) app.Relay.Gain = app.S.CopyGain;
                app.S.Save();
            }, v => v + " %");
            y += 10;

            // SETTINGS
            y = Section("SETTINGS", y);
            y = Slider("Buffer", cushion, cushionV, 40, 300, y, v =>
            {
                app.S.CushionMs = v;
                cushionDebounce.Stop();
                cushionDebounce.Start();
            }, v => v + " ms");
            Place(copyHint, x, y - 4, w, 34, Theme.F(8.5f), Theme.Dim).Text =
                "Lower = the copy is less behind, but it may crackle while a game runs. Raise it if you hear crackle.";
            y += 34;
            cushionDebounce.Tick += (s, e) => { cushionDebounce.Stop(); app.Restart(); };
            y = Check(onAtStart, "Turn on by itself when the app starts", y, v => { app.S.OnAtStart = v; app.S.Save(); });
            y = Check(autostart, "Start with Windows", y, v => App.AutoStart = v);
            y = Check(minimized, "Start hidden in the tray", y, v => { app.S.StartMinimized = v; app.S.Save(); });

            var foot = Place(new Label(), x, ClientSize.Height - 28, w, 20, Theme.F(8.5f), Theme.Dim);
            foot.Text = "Closing the window keeps it running in the tray. Quit from the tray icon's menu.";

            tick.Tick += (s, e) => Poll();
            tick.Start();
            app.Changed += Refresh;
            Refresh();
        }

        Label Place(Label l, int x, int y, int w, int h, Font f, Color? c = null)
        {
            l.SetBounds(x, y, w, h);
            l.Font = f;
            l.ForeColor = c ?? Theme.Text;
            l.BackColor = Color.Transparent;
            Controls.Add(l);
            return l;
        }

        int Section(string title, int y)
        {
            var line = new Panel { BackColor = Theme.Edge, Bounds = new Rectangle(20, y, 480, 1) };
            Controls.Add(line);
            Place(new Label { Text = title }, 20, y + 8, 480, 20, Theme.F(8.5f, FontStyle.Bold), Theme.Dim);
            return y + 32;
        }

        int Slider(string label, TrackBar tb, Label val, int min, int max, int y, Action<int> changed, Func<int, string> fmt = null)
        {
            Place(new Label { Text = label }, 20, y + 4, 90, 22, Theme.F(10f), Theme.Dim);
            tb.Minimum = min;
            tb.Maximum = max;
            tb.TickStyle = TickStyle.None;
            tb.AutoSize = false;
            tb.SetBounds(110, y, 320, 30);
            tb.BackColor = Theme.Bg;
            fmt ??= v => v.ToString();
            tb.ValueChanged += (s, e) => { val.Text = fmt(tb.Value); if (!filling) changed(tb.Value); };
            Controls.Add(tb);
            Place(val, 436, y + 4, 64, 22, Theme.F(10f, FontStyle.Bold));
            val.TextAlign = ContentAlignment.TopRight;
            return y + 34;
        }

        int Check(CheckBox cb, string text, int y, Action<bool> changed)
        {
            cb.Text = text;
            cb.SetBounds(20, y, 480, 24);
            cb.ForeColor = Theme.Text;
            cb.FlatStyle = FlatStyle.Flat;
            cb.CheckedChanged += (s, e) => { if (!filling) changed(cb.Checked); };
            Controls.Add(cb);
            return y + 28;
        }

        class DevItem
        {
            public string Id, Name;
            public override string ToString() => Name;
        }

        void FillDevices()
        {
            filling = true;
            var def = app.DefaultId();
            copyPick.Items.Clear();
            foreach (var d in app.Outputs())
            {
                var id = App.SafeId(d);
                var name = App.SafeName(d);
                if (id == null || name == null || id == def) continue;
                var it = new DevItem { Id = id, Name = name };
                copyPick.Items.Add(it);
                if (id == app.S.TargetId) copyPick.SelectedItem = it;
            }
            if (copyPick.SelectedItem == null && !string.IsNullOrEmpty(app.S.TargetId))
            {
                var it = new DevItem { Id = app.S.TargetId, Name = app.Name(app.S.TargetId) };
                copyPick.Items.Add(it);
                copyPick.SelectedItem = it;
            }
            filling = false;
        }

        new void Refresh()
        {
            if (InvokeRequired) { BeginInvoke((Action)Refresh); return; }
            filling = true;
            bool on = app.Relay != null;
            power.On = on;
            power.Invalidate();
            state.Text = on ? "ON" : app.WantOn ? "WAITING" : "OFF";
            state.ForeColor = on ? Theme.On : app.WantOn ? Theme.Warn : Theme.Off;
            var defId = app.SourceId ?? app.DefaultId();
            mainDev = app.Device(defId);
            copyDev = app.Device(app.S.TargetId);
            mainName.Text = App.SafeName(mainDev) ?? "(none)";
            FillDevices();
            try { mainVol.Value = (int)Math.Round((mainDev?.AudioEndpointVolume.MasterVolumeLevelScalar ?? 0) * 100); } catch { }
            try { copyVol.Value = (int)Math.Round((copyDev?.AudioEndpointVolume.MasterVolumeLevelScalar ?? 0) * 100); } catch { }
            copyGain.Value = Math.Clamp((int)Math.Round(app.S.CopyGain * 100), 0, 100);
            cushion.Value = Math.Clamp(app.S.CushionMs, cushion.Minimum, cushion.Maximum);
            onAtStart.Checked = app.S.OnAtStart;
            autostart.Checked = App.AutoStart;
            minimized.Checked = app.S.StartMinimized;
            filling = false;
            mainVolV.Text = mainVol.Value.ToString();
            copyVolV.Text = copyVol.Value.ToString();
            copyGainV.Text = copyGain.Value + " %";
            cushionV.Text = cushion.Value + " ms";
        }

        int pollCount;
        void Poll()
        {
            if (!Visible) return;
            try { mainMeter.Push(mainDev?.AudioMeterInformation.MasterPeakValue ?? 0); } catch { mainMeter.Push(0); }
            try { copyMeter.Push(app.Relay != null ? copyDev?.AudioMeterInformation.MasterPeakValue ?? 0 : 0); } catch { copyMeter.Push(0); }
            if (++pollCount % 10 != 0) return;
            if (app.Relay != null)
                detail.Text = "Copying to " + (App.SafeName(copyDev) ?? "?") + "\nIn buffer " + app.Relay.BufferedMs + " ms  ·  dropouts " + app.Relay.Dropouts;
            else
                detail.Text = app.Problem ?? "Click the button to play on both outputs";
            // keep the volume sliders in step with changes made elsewhere (keyboard keys, Windows mixer)
            filling = true;
            try { if (mainDev != null && !mainVol.Focused) mainVol.Value = (int)Math.Round(mainDev.AudioEndpointVolume.MasterVolumeLevelScalar * 100); } catch { }
            try { if (copyDev != null && !copyVol.Focused) copyVol.Value = (int)Math.Round(copyDev.AudioEndpointVolume.MasterVolumeLevelScalar * 100); } catch { }
            filling = false;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }
    }
}
