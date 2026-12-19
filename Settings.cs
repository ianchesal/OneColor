using System.Text.Json;
using System.Text.Json.Serialization;

namespace OneColor;

sealed class Settings
{
    public string Color { get; set; } = "#FFFFFF";
    public int Brightness { get; set; } = 100;
    public bool Off { get; set; }
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 6742;

    /// <summary>
    /// Per-device [R, G, B] multipliers, keyed by a piece of the device name, so LEDs with
    /// different strengths render the same color. Measured on this PC: the Crucial RAM's blue
    /// is about twice as strong as the X570 board's, so it's halved. (The ASUS 3090's blue is
    /// far weaker still, ~3% of the RAM's, and is deliberately left unmatched.)
    /// </summary>
    public Dictionary<string, double[]> ChannelGains { get; set; } = new()
    {
        ["Crucial DRAM"] = [1.0, 1.0, 0.5],
    };

    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OneColor");
    static string FilePath => Path.Combine(Dir, "settings.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* not worth crashing a tray app over */ }
    }

    [JsonIgnore]
    public Color BaseColor
    {
        get { try { return ColorTranslator.FromHtml(Color); } catch { return System.Drawing.Color.White; } }
        set => Color = $"#{value.R:X2}{value.G:X2}{value.B:X2}";
    }

    [JsonIgnore]
    public Color Output
    {
        get
        {
            if (Off) return System.Drawing.Color.Black;
            var c = BaseColor;
            double k = Math.Clamp(Brightness, 0, 100) / 100.0;
            return System.Drawing.Color.FromArgb((int)Math.Round(c.R * k), (int)Math.Round(c.G * k), (int)Math.Round(c.B * k));
        }
    }
}
