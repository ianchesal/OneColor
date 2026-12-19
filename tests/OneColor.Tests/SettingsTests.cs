using System.Text.Json;

namespace OneColor.Tests;

public class SettingsTests
{
    [Fact]
    public void Output_scales_by_brightness()
    {
        var s = new Settings { Color = "#FF8000", Brightness = 50 };
        Assert.Equal(Color.FromArgb(128, 64, 0).ToArgb(), s.Output.ToArgb());
    }

    [Fact]
    public void Output_is_black_when_off_and_keeps_the_color()
    {
        var s = new Settings { Color = "#00FF00", Brightness = 100, Off = true };
        Assert.Equal(Color.Black.ToArgb(), s.Output.ToArgb());
        Assert.Equal("#00FF00", s.Color);
    }

    [Fact]
    public void BaseColor_writes_back_as_hex()
    {
        var s = new Settings { BaseColor = Color.FromArgb(18, 52, 86) };
        Assert.Equal("#123456", s.Color);
    }

    [Fact]
    public void Bad_color_falls_back_to_white()
    {
        var s = new Settings { Color = "not a color" };
        Assert.Equal(Color.White.ToArgb(), s.BaseColor.ToArgb());
    }

    [Fact]
    public void Json_leaves_out_computed_colors_and_round_trips()
    {
        // Regression: serialized BaseColor/Output used to come back as black on load.
        var s = new Settings { Color = "#0000FF", Brightness = 40, Off = true };
        var json = JsonSerializer.Serialize(s);

        Assert.DoesNotContain("BaseColor", json);
        Assert.DoesNotContain("Output", json);

        var back = JsonSerializer.Deserialize<Settings>(json)!;
        Assert.Equal("#0000FF", back.Color);
        Assert.Equal(40, back.Brightness);
        Assert.True(back.Off);
        Assert.Equal([1.0, 1.0, 0.5], back.ChannelGains["Crucial DRAM"]);
    }

    [Fact]
    public void Missing_fields_get_defaults()
    {
        var s = JsonSerializer.Deserialize<Settings>("""{ "Color": "#FF0000" }""")!;
        Assert.Equal(100, s.Brightness);
        Assert.False(s.Off);
        Assert.Equal(6742, s.Port);
        Assert.True(s.ChannelGains.ContainsKey("Crucial DRAM"));
    }
}
