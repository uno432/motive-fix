// Small owner-drawn dark-theme controls: toggle switch, segmented buttons, slider.
// Each control raises its "user changed" event only for user input; SetSilently updates it from the mic.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace MotiveFix
{
    static class Theme
    {
        public static readonly Color Back = Color.FromArgb(30, 30, 30);
        public static readonly Color Panel = Color.FromArgb(38, 38, 38);
        public static readonly Color Header = Color.FromArgb(46, 46, 46);
        public static readonly Color Text = Color.FromArgb(235, 235, 235);
        public static readonly Color Dim = Color.FromArgb(160, 160, 160);
        public static readonly Color Track = Color.FromArgb(70, 70, 70);
        public static readonly Color Accent = Color.FromArgb(180, 240, 66);
        public static readonly Color AccentText = Color.FromArgb(20, 20, 20);
        public static readonly Color Danger = Color.FromArgb(232, 80, 86);
        public static float Scale = 1f;
        public static int S(float v) { return (int)Math.Round(v * Scale); }
    }

    class ToggleSwitch : Control
    {
        bool on;
        public event EventHandler UserChanged;
        public ToggleSwitch()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Size = new Size(Theme.S(44), Theme.S(22));
            Cursor = Cursors.Hand;
            TabStop = true;
        }
        public bool Checked { get { return on; } }
        public void SetSilently(bool v) { if (on != v) { on = v; Invalidate(); } }
        void Flip() { if (!Enabled) return; on = !on; Invalidate(); if (UserChanged != null) UserChanged(this, EventArgs.Empty); }
        protected override void OnClick(EventArgs e) { Focus(); Flip(); base.OnClick(e); }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space) Flip(); base.OnKeyDown(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Panel);
            var r = new RectangleF(1, 1, Width - 3, Height - 3);
            float d = r.Height;
            using (var path = new GraphicsPath())
            {
                path.AddArc(r.X, r.Y, d, d, 90, 180);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 180);
                path.CloseFigure();
                Color fill = on ? Theme.Accent : Theme.Track;
                if (!Enabled) fill = Color.FromArgb(120, fill);
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
            }
            float k = d - 6;
            float x = on ? r.Right - k - 3 : r.X + 3;
            using (var b = new SolidBrush(Enabled ? Color.White : Color.Gray)) g.FillEllipse(b, x, r.Y + 3, k, k);
            if (Focused) using (var p = new Pen(Color.FromArgb(90, 255, 255, 255))) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }
    }

    class Segmented : Control
    {
        readonly string[] items;
        int selected = -1;
        public event EventHandler UserChanged;
        public Segmented(params string[] items)
        {
            this.items = items;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = Theme.S(30);
            Cursor = Cursors.Hand;
            TabStop = true;
            Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        }
        public int SelectedIndex { get { return selected; } }
        public void SetSilently(int i) { if (selected != i) { selected = i; Invalidate(); } }
        void Pick(int i)
        {
            if (!Enabled || i < 0 || i >= items.Length || i == selected) return;
            selected = i; Invalidate();
            if (UserChanged != null) UserChanged(this, EventArgs.Empty);
        }
        protected override void OnMouseDown(MouseEventArgs e) { Focus(); Pick(e.X * items.Length / Math.Max(1, Width)); base.OnMouseDown(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left) Pick(Math.Max(0, selected - 1));
            if (e.KeyCode == Keys.Right) Pick(Math.Min(items.Length - 1, selected + 1));
            base.OnKeyDown(e);
        }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Track);
            float w = (float)Width / items.Length;
            for (int i = 0; i < items.Length; i++)
            {
                var cell = new RectangleF(i * w, 0, w, Height);
                bool sel = i == selected;
                if (sel) using (var b = new SolidBrush(Enabled ? Theme.Accent : Color.FromArgb(120, Theme.Accent))) g.FillRectangle(b, cell);
                else if (i > 0 && i - 1 != selected) using (var p = new Pen(Color.FromArgb(110, 110, 110))) g.DrawLine(p, cell.X, Height * 0.3f, cell.X, Height * 0.7f);
                TextRenderer.DrawText(g, items[i], Font, Rectangle.Round(cell), sel ? Theme.AccentText : (Enabled ? Theme.Text : Theme.Dim),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
            if (Focused) using (var p = new Pen(Color.FromArgb(90, 255, 255, 255))) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }
    }

    class Slider : Control
    {
        public int Minimum, Maximum = 100, Step = 1;
        int value;
        public bool Dragging { get; private set; }
        public bool Centered;                       // draw fill from the middle (tone)
        public event EventHandler UserChanged;      // while dragging / keys
        public event EventHandler Committed;        // mouse released / key pressed
        public Slider()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = Theme.S(26);
            Cursor = Cursors.Hand;
            TabStop = true;
        }
        public int Value { get { return value; } }
        public void SetSilently(int v) { v = Clamp(v); if (!Dragging && v != value) { value = v; Invalidate(); } }
        int Clamp(int v) { v = Math.Max(Minimum, Math.Min(Maximum, v)); return Minimum + (int)Math.Round((v - Minimum) / (double)Step) * Step; }
        float Pad { get { return Height / 2f; } }
        float XFor(int v) { return Pad + (Width - 2 * Pad) * (v - Minimum) / (float)Math.Max(1, Maximum - Minimum); }
        int ValueAt(int x) { return Clamp(Minimum + (int)Math.Round((x - Pad) / Math.Max(1f, Width - 2 * Pad) * (Maximum - Minimum))); }
        void Change(int v, bool commit)
        {
            v = Clamp(v);
            if (v != value) { value = v; Invalidate(); if (UserChanged != null) UserChanged(this, EventArgs.Empty); }
            if (commit && Committed != null) Committed(this, EventArgs.Empty);
        }
        protected override void OnMouseDown(MouseEventArgs e) { if (!Enabled) return; Focus(); Dragging = true; Capture = true; Change(ValueAt(e.X), false); base.OnMouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e) { if (Dragging) Change(ValueAt(e.X), false); base.OnMouseMove(e); }
        protected override void OnMouseUp(MouseEventArgs e) { if (Dragging) { Dragging = false; Capture = false; Change(ValueAt(e.X), true); } base.OnMouseUp(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Down) Change(value - Step, true);
            if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Up) Change(value + Step, true);
            base.OnKeyDown(e);
        }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Panel);
            float cy = Height / 2f, th = Theme.S(4);
            using (var b = new SolidBrush(Theme.Track)) g.FillRectangle(b, Pad, cy - th / 2, Width - 2 * Pad, th);
            float x = XFor(value);
            float from = Centered ? XFor(Math.Max(Minimum, Math.Min(Maximum, 0))) : Pad;
            Color fill = Enabled ? Color.FromArgb(225, 225, 225) : Theme.Dim;
            using (var b = new SolidBrush(fill)) g.FillRectangle(b, Math.Min(from, x), cy - th / 2, Math.Abs(x - from), th);
            float k = Height * 0.62f;
            using (var b = new SolidBrush(Enabled ? Color.White : Theme.Dim)) g.FillEllipse(b, x - k / 2, cy - k / 2, k, k);
            if (Focused) using (var p = new Pen(Theme.Accent, 2)) g.DrawEllipse(p, x - k / 2, cy - k / 2, k, k);
        }
    }
}
