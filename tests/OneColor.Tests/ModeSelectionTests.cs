namespace OneColor.Tests;

public class ModeSelectionTests
{
    static RgbMode M(string name, uint flags) => new() { Name = name, Flags = flags };

    const uint PerLed = RgbMode.FlagHasPerLedColor;
    const uint ModeSpecific = RgbMode.FlagHasModeSpecificColor;
    const uint Speed = RgbMode.FlagHasSpeed;

    [Fact]
    public void Prefers_static_over_direct()
    {
        var modes = new List<RgbMode> { M("Direct", PerLed), M("Breathing", PerLed | Speed), M("Static", PerLed) };
        Assert.Equal(2, LightApplier.ChooseMode(modes));
    }

    [Fact]
    public void Accepts_static_with_a_mode_color()
    {
        var modes = new List<RgbMode> { M("Direct", PerLed), M("Static", ModeSpecific) };
        Assert.Equal(1, LightApplier.ChooseMode(modes));
    }

    [Fact]
    public void Falls_back_to_direct_then_custom()
    {
        Assert.Equal(1, LightApplier.ChooseMode([M("Rainbow", Speed), M("Direct", PerLed)]));
        Assert.Equal(1, LightApplier.ChooseMode([M("Rainbow", Speed), M("Custom", PerLed)]));
    }

    [Fact]
    public void Names_match_case_insensitively()
    {
        Assert.Equal(0, LightApplier.ChooseMode([M("STATIC", ModeSpecific)]));
    }

    [Fact]
    public void Takes_any_steady_colorable_mode_but_never_an_animated_one()
    {
        Assert.Equal(1, LightApplier.ChooseMode([M("Wave", PerLed | Speed), M("Solid", ModeSpecific)]));
        Assert.Equal(-1, LightApplier.ChooseMode([M("Wave", PerLed | Speed), M("Off", 0)]));
    }

    [Fact]
    public void Static_without_color_support_is_skipped()
    {
        Assert.Equal(1, LightApplier.ChooseMode([M("Static", 0), M("Direct", PerLed)]));
    }
}
