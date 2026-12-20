using System.Drawing.Drawing2D;

namespace AreaRecorder;

/// Full-screen form over one monitor: shows a frozen, dimmed screenshot; drag selects a rectangle.
/// The app is Per-Monitor-V2 DPI aware, so everything here is in physical pixels.
sealed class SelectionForm : Form
{
    readonly Screen screen;
    readonly Bitmap shot;
    readonly Action<Rectangle, Screen> onSelect;
    readonly Action onCancel;
    Point? start, current;

    public SelectionForm(Screen screen, Action<Rectangle, Screen> onSelect, Action onCancel)
    {
        this.screen = screen;
        this.onSelect = onSelect;
        this.onCancel = onCancel;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        KeyPreview = true;
        Cursor = Cursors.Cross;
        Bounds = screen.Bounds;

        shot = new Bitmap(screen.Bounds.Width, screen.Bounds.Height);
        using var g = Graphics.FromImage(shot);
        g.CopyFromScreen(screen.Bounds.Location, Point.Empty, screen.Bounds.Size);
    }

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= Native.WS_EX_TOOLWINDOW; return cp; }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_DPICHANGED) return; // keep exact monitor bounds
        base.WndProc(ref m);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Bounds = screen.Bounds;
    }

    Rectangle? Selection
    {
        get
        {
            if (start is not Point s || current is not Point c) return null;
            var r = Rectangle.FromLTRB(Math.Min(s.X, c.X), Math.Min(s.Y, c.Y), Math.Max(s.X, c.X), Math.Max(s.Y, c.Y));
            r.Intersect(ClientRectangle);
            return r;
        }
    }

    Point Clamp(Point p) => new(Math.Clamp(p.X, 0, ClientSize.Width), Math.Clamp(p.Y, 0, ClientSize.Height));

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.DrawImageUnscaled(shot, 0, 0);
        using var dim = new SolidBrush(Color.FromArgb(110, 0, 0, 0));
        using var region = new Region(ClientRectangle);
        var sel = Selection;
        if (sel is Rectangle r && r.Width > 0 && r.Height > 0)
        {
            region.Exclude(r);
            g.FillRegion(dim, region);
            using var pen = new Pen(Color.White, 1);
            g.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
            DrawLabel(g, $"{r.Width} × {r.Height}", new Point(r.X, r.Bottom + 6), r);
        }
        else
        {
            g.FillRegion(dim, region);
            DrawHint(g, "Выделите область мышкой  ·  Esc — отмена");
        }
    }

    void DrawLabel(Graphics g, string text, Point at, Rectangle sel)
    {
        using var font = new Font("Segoe UI", 10f, FontStyle.Bold);
        var size = g.MeasureString(text, font);
        if (at.Y + size.Height + 4 > ClientSize.Height) at.Y = sel.Bottom - (int)size.Height - 10;
        var bg = new RectangleF(at.X, at.Y, size.Width + 8, size.Height + 4);
        using var brush = new SolidBrush(Color.FromArgb(180, 0, 0, 0));
        g.FillRectangle(brush, bg);
        g.DrawString(text, font, Brushes.White, at.X + 4, at.Y + 2);
    }

    void DrawHint(Graphics g, string text)
    {
        using var font = new Font("Segoe UI", 14f);
        var size = g.MeasureString(text, font);
        var bg = new RectangleF((ClientSize.Width - size.Width) / 2 - 16, (ClientSize.Height - size.Height) / 2 - 10,
                                size.Width + 32, size.Height + 20);
        using var path = RoundedRect(bg, 10);
        using var brush = new SolidBrush(Color.FromArgb(170, 0, 0, 0));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.FillPath(brush, path);
        g.DrawString(text, font, Brushes.White, bg.X + 16, bg.Y + 10);
    }

    static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right) { onCancel(); return; }
        start = current = Clamp(e.Location);
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (start == null || e.Button != MouseButtons.Left) return;
        current = Clamp(e.Location);
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (start == null || e.Button != MouseButtons.Left) return;
        current = Clamp(e.Location);
        if (Selection is Rectangle r && r.Width >= 8 && r.Height >= 8)
        {
            var global = new Rectangle(r.X + screen.Bounds.X, r.Y + screen.Bounds.Y, r.Width, r.Height);
            onSelect(global, screen);
        }
        else
        {
            start = current = null;
            Invalidate();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) onCancel();
        base.OnKeyDown(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) shot.Dispose();
        base.Dispose(disposing);
    }
}

/// Click-through border drawn just outside the selected area; never captured.
sealed class FrameWindow : Form
{
    bool recording;

    public FrameWindow(Rectangle selection)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = Color.Magenta;
        TransparencyKey = Color.Magenta;
        Bounds = Rectangle.Inflate(selection, 3, 3);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW
                          | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.SetWindowDisplayAffinity(Handle, Native.WDA_EXCLUDEFROMCAPTURE);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_DPICHANGED) return;
        base.WndProc(ref m);
    }

    public void SetRecording(bool on)
    {
        recording = on;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        using var pen = new Pen(recording ? Color.Red : Color.White, 3);
        if (!recording) pen.DashStyle = DashStyle.Dash;
        e.Graphics.DrawRectangle(pen, 1.5f, 1.5f, ClientSize.Width - 3, ClientSize.Height - 3);
    }
}
