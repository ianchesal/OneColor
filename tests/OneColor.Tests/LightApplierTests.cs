namespace OneColor.Tests;

public class LightApplierTests
{
    const uint PerLed = RgbMode.FlagHasPerLedColor;
    const uint ModeSpecific = RgbMode.FlagHasModeSpecificColor;
    const uint Speed = RgbMode.FlagHasSpeed;
    const uint Brightness = RgbMode.FlagHasBrightness;

    // Shaped like the real devices: RAM is per-LED in Static; the board's Static takes one mode color.
    static FakeDevice Ram() => new(
        "Crucial DRAM",
        [
            new FakeMode("Direct", PerLed),
            new FakeMode("Shift", PerLed | Speed),
            new FakeMode("Static", PerLed),
        ],
        [("DRAM", 8)]);

    static FakeDevice Board() => new(
        "X570 AORUS ULTRA",
        [
            new FakeMode("Direct", PerLed | Brightness, BrightnessMax: 255),
            new FakeMode("Static", ModeSpecific | Brightness, Colors: [0], ColorsMin: 1, ColorsMax: 1, BrightnessMax: 255),
        ],
        [("I/O Cover", 1), ("LED_CPU", 1)]);

    static readonly Dictionary<string, double[]> RamHalfBlue = new() { ["Crucial DRAM"] = [1, 1, 0.5] };

    [Fact]
    public void Sets_every_device_to_static_with_per_device_correction()
    {
        using var server = new FakeOpenRgbServer(Ram(), Board());
        using var applier = new LightApplier("127.0.0.1", server.Port, RamHalfBlue);

        applier.Set(Color.FromArgb(0, 0, 255));

        // RAM: switched to Static (index 2) as per-LED, then 8 LEDs at half blue.
        var ramMode = PacketReader.Mode(server.WaitFor(p => p.Id == 1101 && p.Device == 0));
        Assert.Equal(2, ramMode.Index);
        Assert.Equal(RgbMode.ColorModePerLed, ramMode.ColorMode);
        var ramLeds = PacketReader.Leds(server.WaitFor(p => p.Id == 1050 && p.Device == 0));
        Assert.Equal(Enumerable.Repeat(0x00800000u, 8), ramLeds);

        // Board: Static (index 1) carries the full-blue color itself, at max hardware brightness.
        var boardMode = PacketReader.Mode(server.WaitFor(p => p.Id == 1101 && p.Device == 1));
        Assert.Equal(1, boardMode.Index);
        Assert.Equal(RgbMode.ColorModeModeSpecific, boardMode.ColorMode);
        Assert.Equal(255u, boardMode.Brightness);
        Assert.Equal([0x00FF0000u], boardMode.Colors);
    }

    [Fact]
    public void Later_changes_only_resend_what_is_needed()
    {
        using var server = new FakeOpenRgbServer(Ram(), Board());
        using var applier = new LightApplier("127.0.0.1", server.Port, new Dictionary<string, double[]>());

        applier.Set(Color.FromArgb(255, 0, 0));
        server.WaitFor(p => p.Id == 1101 && p.Device == 1);
        Thread.Sleep(200);
        while (server.Received.TryTake(out _)) { }

        applier.Set(Color.FromArgb(0, 255, 0));

        // Per-LED RAM gets just an LED update; the board's mode color needs a mode update.
        var ram = PacketReader.Leds(server.WaitFor(p => p.Id == 1050 && p.Device == 0));
        Assert.All(ram, c => Assert.Equal(0x0000FF00u, c));
        var board = PacketReader.Mode(server.WaitFor(p => p.Id == 1101 && p.Device == 1));
        Assert.Equal([0x0000FF00u], board.Colors);

        Thread.Sleep(200);
        Assert.DoesNotContain(server.Received.ToArray(), p => p.Id == 1101 && p.Device == 0);
    }

    [Fact]
    public async Task Reports_status_when_devices_are_set()
    {
        using var server = new FakeOpenRgbServer(Ram(), Board());
        using var applier = new LightApplier("127.0.0.1", server.Port, new Dictionary<string, double[]>());
        var got = new TaskCompletionSource<LightApplier.Status>();
        applier.StatusChanged += s => got.TrySetResult(s);

        applier.Set(Color.White);

        var status = await got.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(status.Connected);
        Assert.Equal("2 of 2 device(s) set", status.Summary);
        Assert.Contains("Crucial DRAM — Static, 8 LEDs", status.Devices);
    }

    [Fact]
    public async Task Reports_waiting_when_no_server()
    {
        using var applier = new LightApplier("127.0.0.1", 1, new Dictionary<string, double[]>());
        var got = new TaskCompletionSource<LightApplier.Status>();
        applier.StatusChanged += s => got.TrySetResult(s);

        applier.Set(Color.White);

        var status = await got.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(status.Connected);
        Assert.Contains("Waiting for OpenRGB", status.Summary);
    }

    [Theory]
    [InlineData(0x00FFFFFFu, new[] { 1.0, 1.0, 0.5 }, 0x0080FFFFu)]
    [InlineData(0x00FFFFFFu, new[] { 1.0, 1.0, 1.0 }, 0x00FFFFFFu)]
    [InlineData(0x00102030u, new[] { 0.0, 0.0, 0.0 }, 0x00000000u)]
    [InlineData(0x00808080u, new[] { 3.0, 1.0, 1.0 }, 0x008080FFu)] // clamps at 255
    public void ApplyGain_scales_each_channel(uint input, double[] gain, uint expected) =>
        Assert.Equal(expected, LightApplier.ApplyGain(input, gain));
}
