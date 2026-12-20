namespace AreaRecorder;

/// Small floating panel: sound choice + Record before recording, timer + Stop during it.
/// Excluded from capture, so it may sit inside the recorded area.
sealed class ControlPanel : Form
{
    public event Action? RecordClicked, CancelClicked, StopClicked, QuitClicked;

    static readonly Color Back = Color.FromArgb(36, 36, 36);
    static readonly Color ButtonBack = Color.FromArgb(62, 62, 62);
    static readonly Color Accent = Color.FromArgb(0, 95, 184);

    readonly Rectangle selection;
    readonly Screen screen;
    readonly FlowLayoutPanel flow;
    readonly RadioButton[] radios;
    System.Windows.Forms.Timer? timer;
    DateTime startedAt;

    public AudioMode SelectedMode
    {
        get
        {
            int i = Array.FindIndex(radios, r => r.Checked);
            return i < 0 ? AudioMode.None : (AudioMode)i;
        }
    }

    public ControlPanel(AudioMode mode, Rectangle selection, Screen screen)
    {
        this.selection = selection;
        this.screen = screen;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = Back;
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 10f);
        Padding = new Padding(10);
        Location = new Point(selection.X, selection.Bottom + 14);

        flow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = Padding.Empty,
            BackColor = Back,
        };
        Controls.Add(flow);
        MouseDown += DragMove;
        flow.MouseDown += DragMove;

        radios = Enum.GetValues<AudioMode>().Select(m =>
        {
            var r = new RadioButton
            {
                Text = m.Title(),
                Appearance = Appearance.Button,
                FlatStyle = FlatStyle.Flat,
                AutoSize = true,
                Checked = m == mode,
                BackColor = ButtonBack,
                Margin = new Padding(0, 0, 2, 0),
                TextAlign = ContentAlignment.MiddleCenter,
            };
            r.FlatAppearance.BorderColor = Color.FromArgb(80, 80, 80);
            r.FlatAppearance.CheckedBackColor = Accent;
            return r;
        }).ToArray();

        BuildConfigure();
    }

    Button MakeButton(string text, Action? handler, Color? back = null)
    {
        var b = new Button
        {
            Text = text,
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            BackColor = back ?? ButtonBack,
            ForeColor = Color.White,
            Margin = new Padding(8, 0, 0, 0),
        };
        b.FlatAppearance.BorderColor = Color.FromArgb(80, 80, 80);
        b.Click += (_, _) => handler?.Invoke();
        return b;
    }

    Label MakeLabel(string text, Color color, Font? font = null) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = color,
        Font = font ?? Font,
        Margin = new Padding(6, 6, 0, 0),
    };

    void BuildConfigure()
    {
        flow.Controls.Clear();
        flow.Controls.Add(MakeLabel("Звук:", Color.Silver));
        flow.Controls.AddRange(radios);
        var record = MakeButton("● Запись", () => RecordClicked?.Invoke(), Color.FromArgb(196, 43, 28));
        var cancel = MakeButton("Отмена", () => CancelClicked?.Invoke());
        var quit = MakeButton("Выйти", () => QuitClicked?.Invoke());
        flow.Controls.AddRange(new Control[] { record, cancel, quit });
        AcceptButton = record; // Enter
        CancelButton = cancel; // Esc
    }

    public void SetBusy(bool busy) => flow.Enabled = !busy;

    public void SwitchToRecording()
    {
        flow.Controls.Clear();
        AcceptButton = null;
        CancelButton = null;
        var time = MakeLabel("00:00", Color.White, new Font("Segoe UI", 11f, FontStyle.Bold));
        flow.Controls.Add(MakeLabel("●", Color.Red, new Font("Segoe UI", 11f)));
        flow.Controls.Add(time);
        flow.Controls.Add(MakeButton("Стоп", () => StopClicked?.Invoke()));
        flow.Controls.Add(MakeLabel("Ctrl+Shift+6", Color.Gray));
        flow.Enabled = true;

        startedAt = DateTime.Now;
        timer = new System.Windows.Forms.Timer { Interval = 500 };
        timer.Tick += (_, _) =>
        {
            var t = DateTime.Now - startedAt;
            time.Text = t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");
        };
        timer.Start();
        Reposition();
    }

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= Native.WS_EX_TOOLWINDOW; return cp; }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.SetWindowDisplayAffinity(Handle, Native.WDA_EXCLUDEFROMCAPTURE);
        Native.RoundCorners(Handle);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Reposition();
    }

    /// Below the selection; above it if there is no room; inside it as a last resort.
    void Reposition()
    {
        PerformLayout();
        var wa = screen.WorkingArea;
        var size = Size;
        int x = Math.Clamp(selection.X + selection.Width / 2 - size.Width / 2, wa.Left + 8, Math.Max(wa.Left + 8, wa.Right - size.Width - 8));
        int y = selection.Bottom + 14;
        if (y + size.Height > wa.Bottom - 8)
        {
            y = selection.Top - size.Height - 14;
            if (y < wa.Top + 8) y = selection.Bottom - size.Height - 14;
        }
        Location = new Point(x, y);
    }

    void DragMove(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        Native.ReleaseCapture();
        Native.SendMessage(Handle, Native.WM_NCLBUTTONDOWN, Native.HTCAPTION, IntPtr.Zero);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) timer?.Dispose();
        base.Dispose(disposing);
    }
}
