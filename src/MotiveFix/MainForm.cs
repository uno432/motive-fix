// Main window: MOTIV-style single column of MV7+ settings, kept in sync with the mic.
//
// Threads:
//   UI thread     - owns all controls and the `current` value cache.
//   worker thread - connects/reconnects, reads all settings, sends queued writes (latest value per address).
//   reader thread - inside Mv7Device; reports values the mic announces (touch panel, other apps, acks).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace MotiveFix
{
    sealed class MainForm : Form
    {
        // ------------------------------------------------ shared with the worker (guarded by sync)
        readonly object sync = new object();
        Mv7Device dev;
        bool deviceLost;
        readonly Dictionary<uint, byte[]> queued = new Dictionary<uint, byte[]>();
        readonly Dictionary<uint, Recent> recent = new Dictionary<uint, Recent>();
        struct Recent { public DateTime At; public byte[] Value; }
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        Thread worker;
        volatile bool closing;

        // ------------------------------------------------ UI state (UI thread only)
        readonly Dictionary<uint, byte[]> current = new Dictionary<uint, byte[]>();
        readonly Dictionary<uint, Action<byte[]>> binders = new Dictionary<uint, Action<byte[]>>();
        readonly List<Control> inputs = new List<Control>();
        bool connected;

        readonly Panel header, content, footer;
        Label titleLabel, statusLabel, gainNote, colorHex;
        Button muteButton, saveButton, loadButton;
        Slider gainSlider;
        ToggleSwitch autoLevelToggle;
        Panel colorSwatch;
        int y, M, W;

        static int S(float v) { return Theme.S(v); }

        public MainForm()
        {
            Text = "MOTIVE FIX";
            Font = new Font("Segoe UI", 9f);
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            Icon = MakeIcon();

            int width = S(430);
            int height = Math.Min(S(820), Screen.PrimaryScreen.WorkingArea.Height - S(40));
            ClientSize = new Size(width, height);
            MinimumSize = new Size(Width, S(320));
            MaximumSize = new Size(Width, 10000);

            header = new Panel { Dock = DockStyle.Top, Height = S(118), BackColor = Theme.Panel };
            footer = new Panel { Dock = DockStyle.Bottom, Height = S(52), BackColor = Theme.Panel };
            content = new DoubleBufferedPanel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Back };
            Controls.Add(content);
            Controls.Add(footer);
            Controls.Add(header);

            M = S(18);
            W = width - 2 * M - SystemInformation.VerticalScrollBarWidth;

            BuildHeader(width);
            BuildFooter(width);
            BuildContent();
            SetConnected(false, "Looking for the MV7+…");
        }

        // ================================================================ layout
        void BuildHeader(int width)
        {
            titleLabel = new Label { Text = "MV7+", Font = new Font("Segoe UI Semibold", 15f), AutoSize = true, Location = new Point(M, S(10)), ForeColor = Theme.Text };
            statusLabel = new Label { AutoSize = false, Location = new Point(M, S(44)), Size = new Size(width - 2 * M, S(20)), ForeColor = Theme.Dim };
            muteButton = new Button { Location = new Point(M, S(68)), Size = new Size(width - 2 * M, S(38)), FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI Semibold", 10f), Cursor = Cursors.Hand };
            muteButton.FlatAppearance.BorderSize = 0;
            muteButton.Click += delegate { if (connected) Send(Settings.Mute, Settings.Mute.EncodeBool(!Bool(Settings.Mute))); };
            header.Controls.AddRange(new Control[] { titleLabel, statusLabel, muteButton });
            inputs.Add(muteButton);
            binders[Settings.Mute.Addr] = raw => { };
        }

        void BuildFooter(int width)
        {
            int bw = (width - 2 * M - S(10)) / 2;
            saveButton = FlatButton("Save preset…", new Point(M, S(10)), new Size(bw, S(32)));
            loadButton = FlatButton("Load preset…", new Point(M + bw + S(10), S(10)), new Size(bw, S(32)));
            saveButton.Click += delegate { SavePreset(); };
            loadButton.Click += delegate { LoadPreset(); };
            footer.Controls.Add(saveButton);
            footer.Controls.Add(loadButton);
            inputs.Add(saveButton);
            inputs.Add(loadButton);
        }

        static Button FlatButton(string text, Point at, Size size)
        {
            var b = new Button { Text = text, Location = at, Size = size, FlatStyle = FlatStyle.Flat, BackColor = Theme.Track, ForeColor = Theme.Text, Cursor = Cursors.Hand };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(90, 90, 90);
            return b;
        }

        void BuildContent()
        {
            content.SuspendLayout();
            y = S(4);

            Section("Microphone");
            Toggle("Disable Mute Button", Settings.MuteButton, true);

            Section("Gain");
            autoLevelToggle = Toggle("Auto-level", Settings.AutoLevel);
            gainSlider = SliderRow("Manual", Settings.Gain, 0, 36, 1, p => p == 0 ? "0 dB" : "+" + p + " dB",
                raw => (int)Math.Round((double)Settings.Gain.Decode(raw)), p => Settings.Gain.EncodeDb(p), false);
            Toggle("Gain lock", Settings.GainLock);
            gainNote = new Label { AutoSize = false, Location = new Point(M, y - S(6)), Size = new Size(W, S(18)), ForeColor = Theme.Dim };
            content.Controls.Add(gainNote);
            y += S(14);

            Section("Dynamics");
            SegmentRow("Compressor", Settings.Compressor, "Off", "Light", "Med", "Heavy");
            Toggle("Limiter", Settings.Limiter);

            Section("Monitor Mix");
            SliderRow("Mic Level", Settings.MonitorMic, 0, 100, 1, p => p + "%", IntPos(Settings.MonitorMic), p => Settings.MonitorMic.EncodeInt(p), false);
            SliderRow("Playback Level", Settings.MonitorPlayback, 0, 100, 1, p => p + "%", IntPos(Settings.MonitorPlayback), p => Settings.MonitorPlayback.EncodeInt(p), false);

            Section("Tone");
            SliderRow("Dark  ·  Natural  ·  Bright", Settings.Tone, -100, 100, 10,
                p => p == 0 ? "Natural" : (p < 0 ? "Dark " + (-p / 10) : "Bright " + (p / 10)),
                IntPos(Settings.Tone), p => Settings.Tone.EncodeInt(p), true);

            Section("Reverb");
            Toggle("Reverb on Output", Settings.Reverb);
            Toggle("Apply to Direct Monitoring", Settings.ReverbMonitoring);
            SegmentRow(null, Settings.ReverbType, "Studio", "Plate", "Hall");
            SliderRow("Intensity", Settings.ReverbIntensity, 0, 100, 1, p => p + "%", IntPos(Settings.ReverbIntensity), p => Settings.ReverbIntensity.EncodeInt(p), false);

            Section("Clean-up");
            Toggle("Real-time Denoiser", Settings.Denoiser);
            Toggle("Popper Stopper", Settings.PopperStopper);
            SegmentRow("High Pass Filter", Settings.HighPass, "Off", "75 Hz", "150 Hz");

            Section("LEDs");
            SegmentRow("Behavior", Settings.LedBehavior, "Live", "Pulsing", "Solid");
            SegmentRow("Brightness", Settings.LedBrightness, "Low", "Med", "High", "Max");
            SegmentRow("Meter Color Theme", Settings.MeterTheme, "Shure", "Custom");
            ColorRow("Custom Color", Settings.LedColor);

            content.Controls.Add(new Label { Location = new Point(0, y), Size = new Size(1, S(12)) });   // bottom padding
            content.ResumeLayout();
        }

        static Func<byte[], int> IntPos(Setting s) { return raw => (int)s.Decode(raw); }

        void Section(string title)
        {
            y += S(10);
            content.Controls.Add(new Label { Text = title, Font = new Font("Segoe UI Semibold", 10.5f), ForeColor = Theme.Accent, AutoSize = true, Location = new Point(M - S(2), y) });
            y += S(26);
            content.Controls.Add(new Panel { BackColor = Theme.Track, Location = new Point(M, y), Size = new Size(W, 1) });
            y += S(10);
        }

        Label RowLabel(string text, int top)
        {
            var l = new Label { Text = text, AutoSize = true, Location = new Point(M, top), ForeColor = Theme.Text };
            content.Controls.Add(l);
            return l;
        }

        ToggleSwitch Toggle(string text, Setting s, bool invert = false)
        {
            var t = new ToggleSwitch();
            t.Location = new Point(M + W - t.Width, y);
            RowLabel(text, y + (t.Height - Font.Height) / 2);
            t.UserChanged += delegate { Send(s, s.EncodeBool(t.Checked ^ invert)); };
            binders[s.Addr] = raw => t.SetSilently((bool)s.Decode(raw) ^ invert);
            content.Controls.Add(t);
            inputs.Add(t);
            y += t.Height + S(12);
            return t;
        }

        Segmented SegmentRow(string text, Setting s, params string[] display)
        {
            if (text != null) { RowLabel(text, y); y += S(22); }
            var g = new Segmented(display) { Location = new Point(M, y), Width = W };
            g.UserChanged += delegate { Send(s, s.EncodeChoice(g.SelectedIndex)); };
            binders[s.Addr] = raw => g.SetSilently((int)s.Decode(raw));
            content.Controls.Add(g);
            inputs.Add(g);
            y += g.Height + S(14);
            return g;
        }

        Slider SliderRow(string text, Setting s, int min, int max, int step, Func<int, string> fmt,
                         Func<byte[], int> toPos, Func<int, byte[]> fromPos, bool centered)
        {
            RowLabel(text, y);
            var val = new Label { AutoSize = false, TextAlign = ContentAlignment.TopRight, Location = new Point(M + W - S(140), y), Size = new Size(S(140), S(20)), ForeColor = Theme.Dim };
            content.Controls.Add(val);
            y += S(20);
            var sl = new Slider { Minimum = min, Maximum = max, Step = step, Centered = centered, Location = new Point(M - S(6), y), Width = W + S(12) };
            sl.UserChanged += delegate { val.Text = fmt(sl.Value); Send(s, fromPos(sl.Value)); };
            sl.Committed += delegate { Send(s, fromPos(sl.Value)); };
            binders[s.Addr] = raw => { int p = toPos(raw); sl.SetSilently(p); if (!sl.Dragging) val.Text = fmt(sl.Value); };
            content.Controls.Add(sl);
            inputs.Add(sl);
            y += sl.Height + S(10);
            return sl;
        }

        void ColorRow(string text, Setting s)
        {
            colorSwatch = new Panel { Size = new Size(S(64), S(26)), Location = new Point(M + W - S(64), y), Cursor = Cursors.Hand, BorderStyle = BorderStyle.FixedSingle };
            RowLabel(text, y + S(4));
            colorHex = new Label { AutoSize = false, TextAlign = ContentAlignment.MiddleRight, Size = new Size(S(90), S(26)), Location = new Point(M + W - S(64) - S(98), y), ForeColor = Theme.Dim };
            colorSwatch.Click += delegate { PickColor(s); };
            binders[s.Addr] = raw => { };
            content.Controls.Add(colorHex);
            content.Controls.Add(colorSwatch);
            inputs.Add(colorSwatch);
            y += S(38);
        }

        void PickColor(Setting s)
        {
            if (!colorSwatch.Enabled) return;
            using (var dlg = new ColorDialog { FullOpen = true, AnyColor = true, Color = colorSwatch.BackColor })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                Send(s, s.EncodeColor(dlg.Color.ToArgb() & 0xFFFFFF));
            }
        }

        // ================================================================ state <-> UI
        bool Bool(Setting s) { byte[] r; return current.TryGetValue(s.Addr, out r) && (bool)s.Decode(r); }
        int Choice(Setting s) { byte[] r; return current.TryGetValue(s.Addr, out r) ? (int)s.Decode(r) : -1; }

        void Apply(uint addr, byte[] raw)
        {
            current[addr] = raw;
            Action<byte[]> bind;
            if (binders.TryGetValue(addr, out bind)) bind(raw);
            UpdateDependent();
        }

        void UpdateDependent()
        {
            bool locked = Bool(Settings.GainLock), auto = Bool(Settings.AutoLevel), muted = Bool(Settings.Mute);
            autoLevelToggle.Enabled = connected && !locked;
            gainSlider.Enabled = connected && !locked && !auto;
            gainNote.Text = !connected ? "" : locked ? "Gain adjustment for this mic is locked." : auto ? "Auto-level is setting the gain." : "";

            if (!connected) { muteButton.Text = "Not connected"; muteButton.BackColor = Theme.Track; muteButton.ForeColor = Theme.Dim; }
            else if (muted) { muteButton.Text = "MUTED  ·  click to unmute"; muteButton.BackColor = Theme.Danger; muteButton.ForeColor = Color.White; }
            else { muteButton.Text = "LIVE  ·  click to mute"; muteButton.BackColor = Theme.Accent; muteButton.ForeColor = Theme.AccentText; }
            muteButton.FlatAppearance.MouseOverBackColor = ControlPaint.Light(muteButton.BackColor, 0.15f);

            byte[] c;
            if (current.TryGetValue(Settings.LedColor.Addr, out c))
            {
                int rgb = (int)Settings.LedColor.Decode(c);
                colorSwatch.BackColor = Color.FromArgb(rgb >> 16 & 255, rgb >> 8 & 255, rgb & 255);
                colorHex.Text = "#" + rgb.ToString("X6");
            }
            colorSwatch.Enabled = connected && Choice(Settings.MeterTheme) == 1;
            colorSwatch.Visible = true;
            colorHex.ForeColor = colorSwatch.Enabled ? Theme.Dim : Theme.Track;
        }

        void SetConnected(bool on, string status)
        {
            connected = on;
            statusLabel.Text = status;
            foreach (var c in inputs) c.Enabled = on;
            UpdateDependent();
        }

        void OnConnected(Dictionary<uint, byte[]> values)
        {
            current.Clear();
            foreach (var kv in values) Apply(kv.Key, kv.Value);
            string model = Text_(Settings.Model), serial = Text_(Settings.Serial);
            titleLabel.Text = string.IsNullOrEmpty(model) ? "MV7+" : model;
            SetConnected(true, "Connected" + (string.IsNullOrEmpty(serial) ? "" : "  ·  serial " + serial) +
                (values.Count < Settings.All.Length ? "  ·  " + (Settings.All.Length - values.Count) + " setting(s) did not answer" : ""));
        }

        string Text_(Setting s) { byte[] r; return current.TryGetValue(s.Addr, out r) ? (string)s.Decode(r) : null; }

        // ================================================================ sending
        void Send(Setting s, byte[] value)
        {
            if (!connected || s.ReadOnly) return;
            Apply(s.Addr, value);
            lock (sync) queued[s.Addr] = value;
            wake.Set();
        }

        void UI(Action a)
        {
            if (closing || !IsHandleCreated) return;
            try { BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        // ================================================================ worker thread
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            worker = new Thread(WorkerLoop) { IsBackground = true, Name = "MV7 worker" };
            worker.Start();
        }

        void WorkerLoop()
        {
            DateTime nextTry = DateTime.MinValue;
            while (!closing)
            {
                Mv7Device d; bool lost;
                lock (sync) { d = dev; lost = deviceLost; deviceLost = false; }
                if (lost && d != null) { Drop(d, "MV7+ disconnected. Waiting for it to come back…"); continue; }

                if (d == null)
                {
                    if (DateTime.UtcNow >= nextTry)
                    {
                        nextTry = DateTime.UtcNow.AddSeconds(2);
                        d = Connect();
                    }
                    if (d == null) { wake.WaitOne(500); continue; }
                }

                KeyValuePair<uint, byte[]>[] batch;
                lock (sync) { batch = queued.ToArray(); queued.Clear(); }
                try
                {
                    foreach (var kv in batch)
                    {
                        lock (sync) recent[kv.Key] = new Recent { At = DateTime.UtcNow, Value = kv.Value };
                        d.Set(kv.Key, kv.Value);
                    }
                }
                catch (Exception ex) { Drop(d, "Lost the MV7+ (" + ex.Message + "). Reconnecting…"); continue; }

                if (batch.Length > 0) Thread.Sleep(40);     // pacing while a slider is dragged (MOTIV uses ~100 ms)
                else wake.WaitOne(1000);
            }
            Mv7Device last;
            lock (sync) { last = dev; dev = null; }
            if (last != null) last.Dispose();
        }

        Mv7Device Connect()
        {
            Mv7Device d = null;
            try
            {
                d = Mv7Device.Open();
                if (d == null) { UI(() => SetConnected(false, "No MV7+ found. Plug it in, it will connect automatically.")); return null; }
                d.ValueReported += OnReported;
                d.Disconnected += () => { lock (sync) deviceLost = true; wake.Set(); };
                var values = new Dictionary<uint, byte[]>();
                foreach (var s in Settings.All)
                {
                    try { values[s.Addr] = d.Get(s.Addr); }
                    catch (TimeoutException) { }
                }
                if (values.Count == 0) throw new IOException("the microphone did not answer");
                lock (sync) { dev = d; queued.Clear(); recent.Clear(); deviceLost = false; }
                UI(() => OnConnected(values));
                return d;
            }
            catch (Exception ex)
            {
                if (d != null) d.Dispose();
                UI(() => SetConnected(false, "Could not talk to the MV7+: " + ex.Message));
                return null;
            }
        }

        void Drop(Mv7Device d, string why)
        {
            lock (sync) { if (dev == d) dev = null; queued.Clear(); }
            d.Dispose();
            UI(() => SetConnected(false, why));
        }

        // Reader thread: the mic announced a value (touch panel, another app, or an ack of ours).
        void OnReported(uint addr, byte[] value)
        {
            lock (sync)
            {
                byte[] q;
                if (queued.TryGetValue(addr, out q) && !q.SequenceEqual(value)) return;      // newer local value pending
                Recent r;
                if (recent.TryGetValue(addr, out r) && (DateTime.UtcNow - r.At).TotalMilliseconds < 600 && !r.Value.SequenceEqual(value))
                    return;                                                                    // echo of an older drag step
            }
            UI(() => { if (connected) Apply(addr, value); });
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            closing = true;
            wake.Set();
            if (worker != null) worker.Join(1500);
            base.OnFormClosing(e);
        }

        // ================================================================ presets (same JSON as mv7ctl.py)
        string PresetFolder()
        {
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "presets");
            if (!Directory.Exists(dir)) dir = Path.Combine(Path.GetDirectoryName(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\')) ?? "", "presets");
            return Directory.Exists(dir) ? dir : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }

        void SavePreset()
        {
            using (var dlg = new SaveFileDialog { Filter = "MV7 preset (*.json)|*.json", InitialDirectory = PresetFolder(), FileName = "my-preset.json" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                var sb = new StringBuilder("{\n");
                var rows = new List<string>();
                foreach (var s in Settings.All)
                {
                    byte[] raw;
                    if (s.ReadOnly || !current.TryGetValue(s.Addr, out raw)) continue;
                    string v = s.ToPresetText(raw);
                    if (v == null) continue;
                    bool number = s.Kind == Kind.Int || s.Kind == Kind.Int16 || s.Kind == Kind.Db;
                    rows.Add("  \"" + s.Name + "\": " + (number ? v : "\"" + v + "\""));
                }
                sb.Append(string.Join(",\n", rows)).Append("\n}\n");
                try { File.WriteAllText(dlg.FileName, sb.ToString()); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not save preset", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            }
        }

        void LoadPreset()
        {
            using (var dlg = new OpenFileDialog { Filter = "MV7 preset (*.json)|*.json|All files|*.*", InitialDirectory = PresetFolder() })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                string json;
                try { json = File.ReadAllText(dlg.FileName); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not open preset", MessageBoxButtons.OK, MessageBoxIcon.Error); return; }

                var problems = new List<string>();
                var changes = new List<KeyValuePair<Setting, byte[]>>();
                foreach (Match m in Regex.Matches(json, "\"([^\"]+)\"\\s*:\\s*(?:\"([^\"]*)\"|(true|false|-?[0-9.]+(?:[eE][-+]?[0-9]+)?))"))
                {
                    string name = m.Groups[1].Value, value = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
                    Setting s;
                    if (!Settings.ByName.TryGetValue(name, out s)) { problems.Add("unknown setting '" + name + "'"); continue; }
                    if (s.ReadOnly) continue;
                    try { changes.Add(new KeyValuePair<Setting, byte[]>(s, s.FromPresetText(value))); }
                    catch (Exception ex) { problems.Add(ex.Message); }
                }
                if (changes.Count == 0) problems.Insert(0, "No settings found in this file.");
                foreach (var c in changes) Send(c.Key, c.Value);
                if (problems.Count > 0)
                    MessageBox.Show(this, string.Join("\n", problems), "Preset loaded with problems", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // ================================================================ cosmetics
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int on = 1; DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch { }      // dark title bar (Win10 20H1+)
            try { SetWindowTheme(content.Handle, "DarkMode_Explorer", null); } catch { }     // dark scrollbar
        }

        static Icon MakeIcon()
        {
            using (var bmp = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using (var b = new SolidBrush(Theme.Accent)) g.FillEllipse(b, 1, 1, 30, 30);
                    using (var b = new SolidBrush(Theme.AccentText))
                    {
                        g.FillRectangle(b, 12, 6, 8, 14);
                        g.FillEllipse(b, 12, 2 + 2, 8, 6);
                        g.FillEllipse(b, 12, 16, 8, 6);
                        g.FillRectangle(b, 15, 21, 2, 5);
                        g.FillRectangle(b, 11, 25, 10, 2);
                    }
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

        sealed class DoubleBufferedPanel : Panel
        {
            public DoubleBufferedPanel() { DoubleBuffered = true; }
        }
    }
}
