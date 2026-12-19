using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace OneColor;

sealed class TrayContext : ApplicationContext
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunValue = "OneColor";

    readonly Settings settings = Settings.Load();
    readonly NotifyIcon tray;
    readonly PopupForm popup;
    readonly LightApplier applier;
    readonly ToolStripMenuItem statusItem;
    readonly ToolStripMenuItem devicesItem;
    readonly ToolStripMenuItem startupItem;
    readonly ToolStripMenuItem offItem;
    readonly System.Windows.Forms.Timer saveTimer = new() { Interval = 750 };
    IntPtr iconHandle;

    public TrayContext()
    {
        popup = new PopupForm(settings.BaseColor, settings.Brightness, settings.Off);
        _ = popup.Handle; // create the handle now so we can marshal status updates onto the UI thread
        // Picking a color or brightness while off turns the lights back on.
        popup.ColorPicked += c => { settings.BaseColor = c; SetOff(false); };
        popup.BrightnessChanged += b => { settings.Brightness = b; SetOff(false); };
        popup.OffToggled += () => SetOff(!settings.Off);

        offItem = new ToolStripMenuItem("Lights off", null, (_, _) => SetOff(!settings.Off))
        {
            Checked = settings.Off,
        };

        statusItem = new ToolStripMenuItem("Starting…") { Enabled = false };
        devicesItem = new ToolStripMenuItem("Devices") { Enabled = false };
        startupItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleStartup())
        {
            Checked = IsStartupEnabled(),
        };

        var menu = new ContextMenuStrip();
        menu.Items.AddRange(
        [
            statusItem,
            devicesItem,
            new ToolStripSeparator(),
            offItem,
            new ToolStripMenuItem("Reapply now", null, (_, _) => applier!.Reapply()),
            startupItem,
            new ToolStripSeparator(),
            new ToolStripMenuItem("Exit", null, (_, _) => ExitThread()),
        ]);

        tray = new NotifyIcon { ContextMenuStrip = menu, Text = "OneColor", Visible = true };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) popup.Toggle(); };
        UpdateIcon();

        saveTimer.Tick += (_, _) => { saveTimer.Stop(); settings.Save(); };

        applier = new LightApplier(settings.Host, settings.Port, settings.ChannelGains);
        applier.StatusChanged += s =>
        {
            try { popup.BeginInvoke(() => ShowStatus(s)); }
            catch (InvalidOperationException) { /* shutting down */ }
        };
        applier.Set(settings.Output);

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    void SetOff(bool off)
    {
        settings.Off = off;
        offItem.Checked = off;
        popup.SetOff(off);
        Changed();
    }

    void Changed()
    {
        applier.Set(settings.Output);
        UpdateIcon();
        saveTimer.Stop();
        saveTimer.Start();
    }

    void ShowStatus(LightApplier.Status s)
    {
        statusItem.Text = s.Summary;
        tray.Text = Truncate($"OneColor — {s.Summary}", 127);

        devicesItem.DropDownItems.Clear();
        foreach (var line in s.Devices)
            devicesItem.DropDownItems.Add(new ToolStripMenuItem(line) { Enabled = false });
        devicesItem.Enabled = s.Devices.Count > 0;
    }

    // Some controllers lose their state across sleep; push the color again once they've woken up.
    void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) ReapplySoon();
    }

    void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.SessionLogon) ReapplySoon();
    }

    void ReapplySoon()
    {
        Task.Delay(TimeSpan.FromSeconds(3)).ContinueWith(_ => applier.Reapply());
        Task.Delay(TimeSpan.FromSeconds(15)).ContinueWith(_ => applier.Reapply());
    }

    void UpdateIcon()
    {
        int size = SystemInformation.SmallIconSize.Width * 2;
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var rect = new Rectangle(size / 8, size / 8, size * 3 / 4, size * 3 / 4);
            if (settings.Off || settings.Brightness == 0)
            {
                using var pen = new Pen(Color.Gray, size / 10f);
                g.DrawEllipse(pen, rect);
            }
            else
            {
                using var brush = new SolidBrush(settings.BaseColor);
                g.FillEllipse(brush, rect);
                using var pen = new Pen(Color.FromArgb(120, 0, 0, 0), size / 16f);
                g.DrawEllipse(pen, rect);
            }
        }
        var old = iconHandle;
        iconHandle = bmp.GetHicon();
        tray.Icon = Icon.FromHandle(iconHandle);
        if (old != IntPtr.Zero) DestroyIcon(old);
    }

    static bool IsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) is string;
    }

    void ToggleStartup()
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (IsStartupEnabled()) key.DeleteValue(RunValue, false);
        else key.SetValue(RunValue, $"\"{Environment.ProcessPath}\"");
        startupItem.Checked = IsStartupEnabled();
    }

    static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    protected override void ExitThreadCore()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        settings.Save();
        tray.Visible = false;
        tray.Dispose();
        applier.Dispose();
        popup.Dispose();
        if (iconHandle != IntPtr.Zero) DestroyIcon(iconHandle);
        base.ExitThreadCore();
    }

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr handle);
}
