using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed class PresetBar : Control {
    internal event Action<int> Picked;
    internal event Action SaveRequested;

    // Order: none, low, medium, high, xhigh, max, ultra.
    static readonly string[] Levels = { "none", "low", "medium", "high", "xhigh", "max", "ultra" };
    static readonly int[] Starts = { 0x8793AC, 0x16A69D, 0x278EDC, 0x5059EC, 0x8055EF, 0x395AF8, 0xF27222 };
    static readonly int[] Ends = { 0xB0B9CD, 0x4BD99B, 0x47C7FB, 0x8795FF, 0xC18BFF, 0xBE83FF, 0xFFB34B };
    static readonly Color White = Color.White;
    readonly Timer timer = new Timer { Interval = 33 };
    readonly Font title = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel);
    readonly Font caption = new Font("Microsoft YaHei UI", 11f, GraphicsUnit.Pixel);
    readonly Font button = new Font("Microsoft YaHei UI", 12f, GraphicsUnit.Pixel);
    string[] captions = new string[0];
    internal void Describe(string[] lines) {
        captions = (string[])lines.Clone(); Announce(); Invalidate();
    }
    string Caption(int i) {return i>=0 && i<captions.Length ? captions[i] : "压缩预设";}
    string[] items = new string[0];
    int current = -1, preview = -1, started;
    bool night, dragging, pressingSave, overSave, overRail;
    float from;
    bool animating;

    internal PresetBar() {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
            ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Size = new Size(440, 76);
        TabStop = true;
        AccessibleRole = AccessibleRole.Slider;
        AccessibleName = "压缩预设";
        AccessibleDescription = "方向键切换，Home / End 跳到首尾，Ctrl+S 保存为预设";
        timer.Tick += Tick;
    }

    // Bind is silent, including when called synchronously from a Picked handler.
    internal void Bind(string[] names, int selectedIndex, bool dark) {
        int count = names == null ? 0 : names.Length;
        int next = count == 0 ? -1 : Math.Max(0, Math.Min(count - 1, selectedIndex));
        bool same = items.Length == count;
        for (int i = 0; same && i < count; ++i) same = items[i] == names[i];
        night = dark;
        if (!same || current != next) {
            CancelGesture();
            if (!same) items = count == 0 ? new string[0] : (string[])names.Clone();
            current = next;
            animating = false;
            timer.Stop();
            Announce();
        }
        Invalidate();
    }

    string ItemName(int i) {
        if (i < 0) return "暂无预设";
        return String.IsNullOrWhiteSpace(items[i]) ? "预设 " + (i + 1) : items[i].Trim();
    }

    static int StyleIndex(string name) {
        for (int i = 0; i < Levels.Length; ++i)
            if (String.Equals(name, Levels[i], StringComparison.OrdinalIgnoreCase)) return i;
        int hash = 0;
        foreach (char c in name) hash = unchecked(31 * hash + c);
        return 1 + (hash & Int32.MaxValue) % 5;
    }

    void Announce() {
        AccessibleName = "压缩预设：" + ItemName(current) + "，" + Caption(current);
        if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
    }

    float ScaleFactor { get { return Math.Max(.1f, Math.Min(Height / 76f, Width / 286f)); } }
    float LogicalWidth { get { return Width / ScaleFactor; } }
    RectangleF SaveBox { get { return new RectangleF(LogicalWidth - 107, 8, 96, 27); } }
    PointF LogicalPoint(Point p) {
        float s = ScaleFactor;
        return new PointF(p.X / s, (p.Y - (Height - 76 * s) / 2f) / s);
    }
    float Position(int index) {
        return items.Length <= 1 ? 0 : index / (float)(items.Length - 1);
    }
    int Nearest(float x) {
        double fraction = Math.Max(0, Math.Min(1, (x - 25) / (LogicalWidth - 50)));
        return (int)Math.Round(fraction * (items.Length - 1), MidpointRounding.AwayFromZero);
    }
    float Elapsed { get { return unchecked((uint)(Environment.TickCount - started)) / 1000f; } }
    float ShownPosition() {
        float target = Position(dragging ? preview : current);
        if (!animating) return target;
        float remain = Math.Max(0, 1 - Elapsed / .21f);
        return target + (from - target) * remain * remain * remain;
    }
    void Animate(float start) {
        from = start;
        started = Environment.TickCount;
        animating = Visible && Enabled && IsHandleCreated && SystemInformation.IsMenuAnimationEnabled;
        if (animating) timer.Start();
        Invalidate();
    }
    void Tick(object sender, EventArgs e) {
        if (!Visible || !Enabled || !IsHandleCreated || Elapsed >= 1.35f) {
            timer.Stop();
            animating = false;
        }
        Invalidate();
    }
    void Pick(int index, float start) {
        if (index < 0 || index >= items.Length || index == current) return;
        current = index;
        Announce();
        Animate(start);
        Action<int> handler = Picked;
        if (handler != null) handler(index);
    }
    void Save() {
        Action handler = SaveRequested;
        if (handler != null) handler();
    }

    void Hover(PointF p) {
        bool save = SaveBox.Contains(p);
        bool rail = items.Length > 1 && p.Y >= 37 && p.Y <= 74 && p.X >= 6 && p.X <= LogicalWidth - 6;
        if (save == overSave && rail == overRail) return;
        overSave = save;
        overRail = rail;
        Cursor = save || rail || dragging ? Cursors.Hand : Cursors.Default;
        if (rail && !dragging && !animating) Animate(Position(current));
        Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);
        PointF p = LogicalPoint(e.Location);
        Hover(p);
        if (dragging && preview != Nearest(p.X)) {
            float start = ShownPosition();
            preview = Nearest(p.X);
            Animate(start);
        }
    }
    protected override void OnMouseLeave(EventArgs e) {
        base.OnMouseLeave(e);
        Hover(new PointF(-1, -1));
    }
    protected override void OnMouseDown(MouseEventArgs e) {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Focus();
        PointF p = LogicalPoint(e.Location);
        Hover(p);
        if (!overSave && !overRail) return;
        float start = ShownPosition();
        pressingSave = overSave;
        dragging = overRail;
        preview = dragging ? Nearest(p.X) : -1;
        Capture = true;
        if (dragging) Animate(start);
        Invalidate();
    }
    void CancelGesture() {
        if (!dragging && !pressingSave) return;
        pressingSave = dragging = false;
        preview = -1;
        Capture = false;
        Cursor = overRail || overSave ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }
    protected override void OnMouseCaptureChanged(EventArgs e) {
        base.OnMouseCaptureChanged(e);
        if (!Capture) CancelGesture();
    }
    protected override void OnMouseUp(MouseEventArgs e) {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        PointF p = LogicalPoint(e.Location);
        bool save = pressingSave && SaveBox.Contains(p);
        int index = dragging ? Nearest(p.X) : -1;
        float start = ShownPosition();
        CancelGesture();
        if (save) Save();
        else if (index >= 0) Pick(index, start);
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) {
        if (keyData == Keys.Escape && (dragging || pressingSave)) { CancelGesture(); return true; }
        if (dragging || pressingSave) return base.ProcessCmdKey(ref msg, keyData);
        if (keyData == (Keys.Control | Keys.S)) { Save(); return true; }
        int next = current;
        switch (keyData) {
            case Keys.Left: case Keys.Down: next--; break;
            case Keys.Right: case Keys.Up: next++; break;
            case Keys.Home: next = 0; break;
            case Keys.End: next = items.Length - 1; break;
            default: return base.ProcessCmdKey(ref msg, keyData);
        }
        Pick(next, ShownPosition());
        return true;
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { CancelGesture(); base.OnLostFocus(e); Invalidate(); }
    protected override void Dispose(bool disposing) {
        if (disposing) {
            timer.Dispose();
            title.Dispose();
            caption.Dispose();
            button.Dispose();
        }
        base.Dispose(disposing);
    }

    static Color Rgb(int value) { return Color.FromArgb(255, Color.FromArgb(value)); }
    static Color Mix(Color a, Color b, float k) {
        return Color.FromArgb((int)(a.R + (b.R - a.R) * k),
            (int)(a.G + (b.G - a.G) * k), (int)(a.B + (b.B - a.B) * k));
    }
    static void Pill(Graphics g, RectangleF r, float radius, Brush brush, Color border) {
        float d = radius * 2;
        using (GraphicsPath path = new GraphicsPath()) {
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            g.FillPath(brush, path);
            if (border.A > 0) using (Pen pen = new Pen(border)) g.DrawPath(pen, path);
        }
    }
    static void Dot(Graphics g, Color c, float x, float y, float r) {
        using (Brush brush = new SolidBrush(c)) g.FillEllipse(brush, x - r, y - r, r * 2, r * 2);
    }
    static void LabelText(Graphics g, string text, Font font, Color c, RectangleF bounds) {
        using (Brush brush = new SolidBrush(c))
        using (StringFormat format = new StringFormat()) {
            format.Alignment = format.LineAlignment = StringAlignment.Center;
            format.FormatFlags = StringFormatFlags.NoWrap;
            format.Trimming = StringTrimming.EllipsisCharacter;
            g.DrawString(text, font, brush, bounds, format);
        }
    }

    void Header(Graphics g, float w, int index, Color ink, Color muted, Color surface) {
        using (Brush bolt = new SolidBrush(ink))
            g.FillPolygon(bolt, new PointF[] { new PointF(27, 12), new PointF(16, 23),
                new PointF(22, 23), new PointF(20, 31), new PointF(32, 19),
                new PointF(25, 19) });
        if (index >= 0)
            LabelText(g, (index + 1) + " / " + items.Length, caption, muted, new RectangleF(32, 9, 48, 25));

        // Keep the heading centered until the save button needs the space.
        float right = SaveBox.Left - 3;
        float left = Math.Max(79, Math.Min(w - right, right - 132));
        LabelText(g, ItemName(index), title, ink, new RectangleF(left, 3, right - left, 22));
        LabelText(g, Caption(index), caption, muted, new RectangleF(70, 23, w - 180, 18));

        RectangleF box = SaveBox;
        Color tint = Mix(surface, ink, pressingSave && overSave ? .27f : overSave ? .18f : .075f);
        using (Brush fill = new SolidBrush(tint))
            Pill(g, box, 10, fill, Color.FromArgb(overSave ? 115 : 42, ink));
        float x = box.Left + 15, y = box.Top + 13;
        using (Pen pen = new Pen(ink, 1.45f)) {
            pen.LineJoin = LineJoin.Round;
            g.DrawPolygon(pen, new PointF[] { new PointF(x - 4.5f, y - 5.5f), new PointF(x + 4.5f, y - 5.5f),
                new PointF(x + 4.5f, y + 6), new PointF(x, y + 3), new PointF(x - 4.5f, y + 6) });
        }
        LabelText(g, "保存为预设", button, ink, new RectangleF(box.Left + 22, box.Y, 69, box.Height));
    }

    // Motion is a short burst on interaction, never an idle render loop.
    static void Lights(Graphics g, int style, float length, float t, float energy) {
        if (style < 2 || length < 24) return;
        int n = Math.Min(36, (int)(length / 14));
        for (int i = 0; i < n; i++) {
            float k = (i + .5f) / n;
            float x = 24 + length * k;
            float y = 55, r = .85f;
            float wave = (float)Math.Sin(6.283 * (k * 2 - t * 1.6));
            switch (style) {
                case 2: y += 2.6f * wave * energy; break; // ripple
                case 3: // moving highlights
                    if (wave > 0 && energy > 0) {
                        using (Pen p = new Pen(Color.FromArgb((int)(160 * wave * energy), White), 1.5f))
                            g.DrawLine(p, x - 4, y, x + 4, y);
                    }
                    break;
                case 4: // twin orbits
                    y += 3 * wave;
                    Dot(g, Color.FromArgb(100, White), x, 110 - y, .75f);
                    break;
                case 6: // rising embers
                    y += 4 - 8 * ((i * .39f + t * 1.4f) % 1);
                    r += .4f * wave;
                    break;
                case 5: // constellation
                    y += (i * 7 % 9) - 4;
                    r += .42f * (float)Math.Sin(i * 13 + t * 9);
                    if (i % 5 == 2) {
                        float s = 1.5f + r;
                        using (Pen p = new Pen(Color.FromArgb(155, White))) {
                            g.DrawLine(p, x - s, y, x + s, y);
                            g.DrawLine(p, x, y - s, x, y + s);
                        }
                    }
                    break;
            }
            Dot(g, Color.FromArgb((int)(95 + 60 * energy * wave), White), x, y, r);
        }
    }

    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);
        if (Width < 1 || Height < 1) return;
        Graphics g = e.Graphics;
        GraphicsState state = g.Save();
        try {
            float s = ScaleFactor, w = LogicalWidth;
            g.TranslateTransform(0, (Height - s * 76) / 2);
            g.ScaleTransform(s, s);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            int index = dragging ? preview : current;
            int style = !Enabled || index < 0 ? 0 : StyleIndex(ItemName(index));
            Color a = Rgb(Starts[style]), b = Rgb(Ends[style]);
            Color surface = night ? Rgb(0x252232) : White;
            Color muted = night ? Rgb(0xBAB2CD) : Rgb(0x706780);
            Color ink = night ? Mix(b, White, .29f) : Mix(a, Rgb(0x15132F), .4f);
            if (!Enabled) ink = muted;
            RectangleF card = new RectangleF(1, 1, w - 2, 74);
            using (LinearGradientBrush fill = new LinearGradientBrush(card, surface,
                Mix(surface, b, night ? .12f : .09f), 12f))
                Pill(g, card, 15, fill, Focused && ShowFocusCues ? ink :
                    Mix(surface, b, night ? .29f : .25f));
            Header(g, w, index, ink, muted, surface);

            float thumb = 25 + (w - 50) * ShownPosition();
            RectangleF rail = new RectangleF(17, 47, w - 34, 16);
            using (Brush bg = new SolidBrush(night ? Rgb(0x443D58) : Rgb(0xE7E4F1)))
                Pill(g, rail, 8, bg, Color.Transparent);
            float t = animating ? Math.Min(Elapsed, 1.35f) : 0;
            float energy = animating ? 1 - t / 1.35f : 0;
            if (thumb > 25) {
                RectangleF active = new RectangleF(17, 47, thumb - 9, 16);
                using (LinearGradientBrush gradient = new LinearGradientBrush(active, a, b, 0f))
                    Pill(g, active, 8, gradient, Color.Transparent);
                Lights(g, style, thumb - 34, t, energy);
            }
            // Decimate only painted ticks; navigation always uses the full list.
            int last = items.Length - 1;
            int stride = Math.Max(1, (int)Math.Ceiling(last * 10.0 / (w - 50)));
            for (int i = 0; i <= last; i += stride) {
                float x = 25 + (w - 50) * Position(i);
                Dot(g, x < thumb ? Color.FromArgb(200, White) : Color.FromArgb(145, muted), x, 55, 1.55f);
            }
            if (index < 0) return;
            float pulse = style == 0 ? energy * energy : energy *
                (.5f + .5f * (float)Math.Sin(t * (4 + style * 1.7)));
            float radius = dragging ? 12 : overRail ? 11.5f : 10.5f;
            Dot(g, Color.FromArgb(45 + (int)(40 * pulse), b), thumb, 55, radius + 2 + 3 * pulse);
            Dot(g, Color.FromArgb(42, Color.Black), thumb, 56.5f, radius + .6f);
            Dot(g, White, thumb, 55, radius);
            if (dragging || (Focused && ShowFocusCues)) Dot(g, a, thumb, 55, 3);
        } finally { g.Restore(state); }
    }
}
