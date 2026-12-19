namespace OneColor;

/// <summary>The little panel that pops up when you click the tray icon.</summary>
sealed class PopupForm : Form
{
    static readonly Color[] Presets =
    [
        Color.FromArgb(255, 255, 255), // white
        Color.FromArgb(255, 170, 90),  // warm white
        Color.FromArgb(255, 0, 0),     // red
        Color.FromArgb(255, 80, 0),    // orange
        Color.FromArgb(255, 190, 0),   // amber
        Color.FromArgb(0, 255, 0),     // green
        Color.FromArgb(0, 255, 200),   // teal
        Color.FromArgb(0, 120, 255),   // blue
        Color.FromArgb(130, 0, 255),   // purple
        Color.FromArgb(255, 0, 150),   // pink
    ];

    readonly TrackBar slider;
    readonly Label brightnessLabel;
    readonly Panel current;
    readonly Button power;
    bool dialogOpen;
    DateTime hiddenAt;

    public event Action<Color>? ColorPicked;
    public event Action<int>? BrightnessChanged;
    public event Action? OffToggled;

    public PopupForm(Color color, int brightness, bool off)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        BackColor = Color.FromArgb(32, 32, 32);
        ForeColor = Color.Gainsboro;
        Font = new Font("Segoe UI", 9f);
        Padding = new Padding(12);
        ClientSize = new Size(244, 180);

        var swatches = new FlowLayoutPanel
        {
            Location = new Point(12, 12),
            Size = new Size(220, 80),
            Margin = Padding.Empty,
        };
        foreach (var c in Presets)
        {
            var b = MakeSwatch(c);
            b.Click += (_, _) => Pick(c);
            swatches.Controls.Add(b);
        }

        current = new Panel { Location = new Point(12, 98), Size = new Size(28, 24), BackColor = color };
        var custom = new Button
        {
            Text = "Custom color…",
            Location = new Point(48, 97),
            Size = new Size(118, 26),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(50, 50, 50),
        };
        custom.FlatAppearance.BorderColor = Color.FromArgb(80, 80, 80);
        custom.Click += (_, _) => PickCustom();

        power = new Button
        {
            Location = new Point(172, 97),
            Size = new Size(60, 26),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(50, 50, 50),
        };
        power.FlatAppearance.BorderColor = Color.FromArgb(80, 80, 80);
        power.Click += (_, _) => OffToggled?.Invoke();
        SetOff(off);

        brightnessLabel = new Label { Location = new Point(12, 130), AutoSize = true };
        slider = new TrackBar
        {
            Location = new Point(6, 146),
            Size = new Size(232, 30),
            Minimum = 0,
            Maximum = 100,
            TickStyle = TickStyle.None,
            SmallChange = 5,
            LargeChange = 10,
            Value = Math.Clamp(brightness, 0, 100),
        };
        slider.ValueChanged += (_, _) =>
        {
            UpdateBrightnessLabel();
            BrightnessChanged?.Invoke(slider.Value);
        };
        UpdateBrightnessLabel();

        Controls.AddRange([swatches, current, custom, power, brightnessLabel, slider]);
        Deactivate += (_, _) => { if (!dialogOpen) { Hide(); hiddenAt = DateTime.UtcNow; } };
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Hide(); };
    }

    static Button MakeSwatch(Color c)
    {
        var b = new Button
        {
            Size = new Size(36, 34),
            Margin = new Padding(3),
            FlatStyle = FlatStyle.Flat,
            BackColor = c,
            TabStop = false,
        };
        b.FlatAppearance.BorderColor = Color.FromArgb(70, 70, 70);
        b.FlatAppearance.MouseOverBackColor = ControlPaint.Light(c, 0.3f);
        return b;
    }

    void Pick(Color c)
    {
        current.BackColor = c;
        ColorPicked?.Invoke(c);
    }

    void PickCustom()
    {
        using var dlg = new ColorDialog { FullOpen = true, AnyColor = true, Color = current.BackColor };
        dialogOpen = true;
        try
        {
            if (dlg.ShowDialog(this) == DialogResult.OK) Pick(dlg.Color);
        }
        finally
        {
            dialogOpen = false;
            Activate();
        }
    }

    /// <summary>Reflect the on/off state; the button shows what clicking it will do.</summary>
    public void SetOff(bool off) => power.Text = off ? "Turn on" : "Off";

    void UpdateBrightnessLabel() =>
        brightnessLabel.Text = slider.Value == 0 ? "Brightness: off" : $"Brightness: {slider.Value}%";

    /// <summary>Toggle the popup next to the cursor (i.e. next to the tray icon).</summary>
    public void Toggle()
    {
        if (Visible) { Hide(); return; }
        // Clicking the tray icon while open first deactivates (hides) us; don't immediately reopen.
        if ((DateTime.UtcNow - hiddenAt).TotalMilliseconds < 250) return;

        var cursor = Cursor.Position;
        var area = Screen.FromPoint(cursor).WorkingArea;
        int x = Math.Clamp(cursor.X - Width / 2, area.Left + 8, area.Right - Width - 8);
        int y = cursor.Y > area.Top + area.Height / 2 ? area.Bottom - Height - 8 : area.Top + 8;
        Location = new Point(x, y);
        Show();
        Activate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Color.FromArgb(70, 70, 70));
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            const int CS_DROPSHADOW = 0x20000;
            var cp = base.CreateParams;
            cp.ClassStyle |= CS_DROPSHADOW;
            return cp;
        }
    }
}
