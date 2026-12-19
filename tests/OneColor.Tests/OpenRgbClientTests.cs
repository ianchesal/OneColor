namespace OneColor.Tests;

public class OpenRgbClientTests
{
    const uint PerLed = RgbMode.FlagHasPerLedColor;
    const uint ModeSpecific = RgbMode.FlagHasModeSpecificColor;
    const uint Speed = RgbMode.FlagHasSpeed;
    const uint Brightness = RgbMode.FlagHasBrightness;

    static FakeDevice Board() => new(
        "X570 AORUS ULTRA",
        [
            new FakeMode("Direct", PerLed | Brightness, BrightnessMax: 255),
            new FakeMode("Static", ModeSpecific | Brightness, Colors: [0x0000FF], ColorsMin: 1, ColorsMax: 1, BrightnessMax: 255),
            new FakeMode("Breathing", ModeSpecific | Speed, Colors: [0x00FF00], ColorsMin: 1, ColorsMax: 1),
        ],
        [("D_LED1", 0), ("I/O Cover", 1), ("LED_CPU", 1)],
        ActiveMode: 2);

    [Fact]
    public void Parses_controller_description()
    {
        using var server = new FakeOpenRgbServer(Board());
        using var client = new OpenRgbClient();
        client.Connect("127.0.0.1", server.Port);

        Assert.Equal(1, client.GetControllerCount());
        var c = client.GetController(0);

        Assert.Equal("X570 AORUS ULTRA", c.Name);
        Assert.Equal("FakeVendor", c.Vendor);
        Assert.Equal(2, c.ActiveMode);
        Assert.Equal(["Direct", "Static", "Breathing"], c.Modes.Select(m => m.Name));
        Assert.Equal([("D_LED1", 0u), ("I/O Cover", 1u), ("LED_CPU", 1u)], c.Zones);
        Assert.Equal(2, c.LedCount);
        Assert.Equal([0x00102030u, 0x00102030u], c.Colors);

        var stat = c.Modes[1];
        Assert.True(stat.ModeSpecific);
        Assert.False(stat.PerLed);
        Assert.False(stat.Animated);
        Assert.Equal(255u, stat.BrightnessMax);
        Assert.Equal([0x0000FFu], stat.Colors);
        Assert.True(c.Modes[2].Animated);
    }

    [Fact]
    public void Negotiates_protocol_and_names_itself()
    {
        using var server = new FakeOpenRgbServer(Board());
        using var client = new OpenRgbClient();
        client.Connect("127.0.0.1", server.Port);

        var name = server.WaitFor(p => p.Id == 50);
        Assert.Equal("OneColor\0", System.Text.Encoding.ASCII.GetString(name.Data));
        var version = server.WaitFor(p => p.Id == 40);
        Assert.Equal(3u, BitConverter.ToUInt32(version.Data, 0));
    }

    [Fact]
    public void UpdateLeds_sends_one_color_per_led()
    {
        using var server = new FakeOpenRgbServer(Board());
        using var client = new OpenRgbClient();
        client.Connect("127.0.0.1", server.Port);

        client.UpdateLeds(0, 3, 0x00FF8000);

        var p = server.WaitFor(p => p.Id == 1050);
        Assert.Equal(0u, p.Device);
        Assert.Equal([0x00FF8000u, 0x00FF8000u, 0x00FF8000u], PacketReader.Leds(p));
    }

    [Fact]
    public void UpdateMode_round_trips_a_parsed_mode()
    {
        using var server = new FakeOpenRgbServer(Board());
        using var client = new OpenRgbClient();
        client.Connect("127.0.0.1", server.Port);

        var mode = client.GetController(0).Modes[1].Clone();
        mode.ColorMode = RgbMode.ColorModeModeSpecific;
        mode.Brightness = mode.BrightnessMax;
        mode.Colors = [0x00ABCDEF];
        client.UpdateMode(0, 1, mode);

        var m = PacketReader.Mode(server.WaitFor(p => p.Id == 1101));
        Assert.Equal(1, m.Index);
        Assert.Equal("Static", m.Name);
        Assert.Equal(RgbMode.ColorModeModeSpecific, m.ColorMode);
        Assert.Equal(255u, m.Brightness);
        Assert.Equal([0x00ABCDEFu], m.Colors);
    }

    [Fact]
    public void Connect_to_nothing_fails()
    {
        using var client = new OpenRgbClient();
        Assert.ThrowsAny<Exception>(() => client.Connect("127.0.0.1", 1));
    }
}
