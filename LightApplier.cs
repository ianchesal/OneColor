namespace OneColor;

/// <summary>
/// Owns the OpenRGB connection on a background thread. Callers just say "this is the color";
/// rapid changes (slider drags) collapse into the latest value. Reconnects and re-applies
/// on its own if OpenRGB restarts or devices change.
/// </summary>
sealed class LightApplier : IDisposable
{
    sealed class Device
    {
        public required RgbController Controller;
        public int ModeIndex = -1;
        public RgbMode? Mode;
        public double[] Gain = [1, 1, 1];

        public uint Correct(uint c) => ApplyGain(c, Gain);
    }

    /// <summary>Scale each channel of a packed 0x00BBGGRR color by [R, G, B] gains, clamped to 0–255.</summary>
    internal static uint ApplyGain(uint c, double[] gain)
    {
        static uint Ch(uint v, double k) => (uint)Math.Clamp(Math.Round(v * k), 0, 255);
        return Ch(c & 0xFF, gain[0]) | (Ch((c >> 8) & 0xFF, gain[1]) << 8) | (Ch((c >> 16) & 0xFF, gain[2]) << 16);
    }

    public sealed record Status(bool Connected, string Summary, IReadOnlyList<string> Devices);

    readonly string host;
    readonly int port;
    readonly object gate = new();
    readonly AutoResetEvent wake = new(false);
    readonly Thread thread;
    volatile bool stopping;

    uint? wanted;          // packed 0x00BBGGRR, null until first Set
    bool dirty;
    bool forceFull;

    OpenRgbClient? client;
    List<Device>? devices;
    int lastCount = -1;

    public event Action<Status>? StatusChanged;

    readonly IReadOnlyDictionary<string, double[]> gains;

    public LightApplier(string host, int port, IReadOnlyDictionary<string, double[]> gains)
    {
        this.host = host;
        this.port = port;
        this.gains = gains;
        thread = new Thread(Run) { IsBackground = true, Name = "OneColor applier" };
        thread.Start();
    }

    public void Set(Color c)
    {
        lock (gate)
        {
            wanted = (uint)(c.R | (c.G << 8) | (c.B << 16));
            dirty = true;
        }
        wake.Set();
    }

    /// <summary>Re-read devices and push mode + color to everything again.</summary>
    public void Reapply()
    {
        lock (gate) { dirty = true; forceFull = true; }
        wake.Set();
    }

    void Run()
    {
        bool failed = false;
        while (!stopping)
        {
            // Retry quickly while OpenRGB is unreachable; otherwise do a cheap health check now and then.
            bool signaled = wake.WaitOne(failed ? 5000 : 30000);
            if (stopping) break;

            uint color;
            bool full;
            lock (gate)
            {
                if (wanted is null) continue;
                color = wanted.Value;
                full = forceFull || failed;
                if (!signaled && !failed && !dirty)
                {
                    // Periodic check: detect OpenRGB restarts or device changes.
                    full = NeedsRefresh();
                    if (!full) continue;
                }
                dirty = false;
                forceFull = false;
            }

            try
            {
                Apply(color, full);
                failed = false;
            }
            catch (Exception ex)
            {
                failed = true;
                DropConnection();
                Report(false, ex is SocketExceptionLike ? "Waiting for OpenRGB server…" : $"OpenRGB error: {ex.Message}", []);
            }

            Thread.Sleep(50); // let slider drags coalesce; Static-mode devices get a mode write per change
        }
    }

    bool NeedsRefresh()
    {
        if (client is null) return true;
        try
        {
            int count = client.GetControllerCount();
            return client.DeviceListChanged || count != lastCount;
        }
        catch
        {
            DropConnection();
            return true;
        }
    }

    void Apply(uint color, bool full)
    {
        if (client is null)
        {
            client = new OpenRgbClient();
            try { client.Connect(host, port); }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or TimeoutException or AggregateException)
            {
                throw new SocketExceptionLike();
            }
            full = true;
        }

        if (full || devices is null || client.DeviceListChanged)
        {
            client.DeviceListChanged = false;
            devices = LoadDevices(client);
            full = true;
        }

        foreach (var d in devices)
        {
            if (d.Mode is null) continue;
            var c = d.Controller;
            uint devColor = d.Correct(color);

            if (full || !d.Mode.PerLed)
            {
                if (!d.Mode.PerLed)
                    Array.Fill(d.Mode.Colors, devColor);
                client.UpdateMode(c.Index, d.ModeIndex, d.Mode);
            }
            if (d.Mode.PerLed && c.LedCount > 0)
                client.UpdateLeds(c.Index, c.LedCount, devColor);
        }

        if (full)
        {
            var lines = devices.Select(Describe).ToList();
            int ok = devices.Count(d => d.Mode is not null && (!d.Mode.PerLed || d.Controller.LedCount > 0));
            Report(true, $"{ok} of {devices.Count} device(s) set", lines);
        }
    }

    List<Device> LoadDevices(OpenRgbClient c)
    {
        int count = c.GetControllerCount();
        lastCount = count;
        var list = new List<Device>(count);
        for (int i = 0; i < count; i++)
        {
            var ctrl = c.GetController(i);
            var d = new Device { Controller = ctrl };
            foreach (var (key, g) in gains)
                if (g.Length == 3 && ctrl.Name.Contains(key, StringComparison.OrdinalIgnoreCase)) { d.Gain = g; break; }
            d.ModeIndex = ChooseMode(ctrl.Modes);
            if (d.ModeIndex >= 0)
            {
                var m = ctrl.Modes[d.ModeIndex].Clone();
                if (m.PerLed)
                {
                    m.ColorMode = RgbMode.ColorModePerLed;
                }
                else
                {
                    m.ColorMode = RgbMode.ColorModeModeSpecific;
                    int n = Math.Max(Math.Max((int)m.ColorsMin, m.Colors.Length), 1);
                    if (m.ColorsMax > 0) n = Math.Min(n, (int)m.ColorsMax);
                    m.Colors = new uint[n];
                }
                // Hardware brightness pinned at max; dimming is done by scaling the color,
                // so every device dims identically.
                if ((m.Flags & RgbMode.FlagHasBrightness) != 0)
                    m.Brightness = m.BrightnessMax;
                d.Mode = m;
            }
            list.Add(d);
        }
        return list;
    }

    /// <summary>Pick a steady, non-animated mode we can drive with one color.</summary>
    /// <remarks>
    /// Static goes first: it uses the device firmware's own solid-color mode, which holds after
    /// OpenRGB exits. With OpenRGB 1.1, Direct mode on an ASUS TUF RTX 3090 and a Gigabyte X570
    /// Aorus Ultra drops most of the blue (white comes out yellow), while Static is correct.
    /// </remarks>
    internal static int ChooseMode(List<RgbMode> modes)
    {
        static bool Is(RgbMode m, string name) => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase);

        int i = modes.FindIndex(m => Is(m, "Static") && (m.PerLed || m.ModeSpecific));
        if (i < 0) i = modes.FindIndex(m => Is(m, "Direct") && m.PerLed);
        if (i < 0) i = modes.FindIndex(m => Is(m, "Custom") && m.PerLed);
        if (i < 0) i = modes.FindIndex(m => !m.Animated && (m.PerLed || m.ModeSpecific));
        return i;
    }

    static string Describe(Device d)
    {
        var c = d.Controller;
        if (d.Mode is null) return $"{c.Name} — no steady-color mode, skipped";
        if (d.Mode.PerLed && c.LedCount == 0)
            return $"{c.Name} — 0 LEDs (resize its zones once in OpenRGB)";
        return $"{c.Name} — {d.Mode.Name}, {c.LedCount} LEDs";
    }

    void DropConnection()
    {
        client?.Dispose();
        client = null;
        devices = null;
    }

    void Report(bool connected, string summary, IReadOnlyList<string> lines) =>
        StatusChanged?.Invoke(new Status(connected, summary, lines));

    public void Dispose()
    {
        stopping = true;
        wake.Set();
        thread.Join(2000);
        DropConnection();
    }

    sealed class SocketExceptionLike : Exception;
}
