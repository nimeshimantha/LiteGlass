using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiteGlass.Core;

public sealed class WidgetPlacement
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Visible { get; set; } = true;
}

public sealed class DockAppEntry
{
    public string Label { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public string Glyph { get; set; } = "•";
}

public sealed class AppConfig
{
    public string BlurMode { get; set; } = "Acrylic";
    public float GlassTintAlpha { get; set; } = 0.34f;
    public string AccentColorHex { get; set; } = "#7CC4FA";
    public bool Locked { get; set; }
    public bool AutoPauseFullscreen { get; set; } = true;
    public bool DockToDesktop { get; set; } = true;
    public Dictionary<string, WidgetPlacement> Widgets { get; set; } = new(StringComparer.Ordinal);
    public List<DockAppEntry> DockApps { get; set; } = new();
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AppConfig))]
[JsonSerializable(typeof(WidgetPlacement))]
[JsonSerializable(typeof(DockAppEntry))]
internal partial class LiteGlassJsonContext : JsonSerializerContext
{
}

public static class ConfigStore
{
    private static readonly string ConfigDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LiteGlass");

    private static readonly string ConfigFilePath = Path.Combine(ConfigDirectory, "config.json");

    public static string ConfigPath => ConfigFilePath;

    public static AppConfig Current { get; private set; } = CreateDefault();

    public static AppConfig Load()
    {
        try
        {
            if (!File.Exists(ConfigFilePath))
            {
                Current = CreateDefault();
                Save();
                return Current;
            }

            string json = File.ReadAllText(ConfigFilePath);
            AppConfig? parsed = JsonSerializer.Deserialize(json, LiteGlassJsonContext.Default.AppConfig);
            if (parsed is null)
            {
                Current = CreateDefault();
                return Current;
            }

            parsed.Widgets ??= new Dictionary<string, WidgetPlacement>(StringComparer.Ordinal);
            if (parsed.DockApps is null || parsed.DockApps.Count == 0)
            {
                parsed.DockApps = CreateDefaultDockApps();
            }

            parsed.GlassTintAlpha = Math.Clamp(parsed.GlassTintAlpha, 0.08f, 0.85f);
            Current = parsed;
            return Current;
        }
        catch
        {
            Current = CreateDefault();
            return Current;
        }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(ConfigDirectory);
            string json = JsonSerializer.Serialize(Current, LiteGlassJsonContext.Default.AppConfig);
            string tempPath = ConfigFilePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, ConfigFilePath, overwrite: true);
        }
        catch
        {
            // Ignore transient disk/permission errors to keep widget loop resilient.
        }
    }

    public static WidgetPlacement GetOrCreatePlacement(string id, int defaultX, int defaultY, int defaultW, int defaultH)
    {
        if (Current.Widgets.TryGetValue(id, out WidgetPlacement? existing) &&
            existing.Width >= 80 && existing.Height >= 40)
        {
            return existing;
        }

        var placement = new WidgetPlacement
        {
            X = defaultX,
            Y = defaultY,
            Width = defaultW,
            Height = defaultH,
            Visible = true
        };
        Current.Widgets[id] = placement;
        return placement;
    }

    public static void ResetPositions(int screenWidth, int screenHeight)
    {
        int rightMargin = 36;
        int topMargin = 36;

        Current.Widgets["clock"] = new WidgetPlacement
        {
            X = 36,
            Y = topMargin,
            Width = 340,
            Height = 148,
            Visible = GetOrCreatePlacement("clock", 36, topMargin, 340, 148).Visible
        };

        Current.Widgets["system"] = new WidgetPlacement
        {
            X = Math.Max(36, screenWidth - 340 - rightMargin),
            Y = topMargin,
            Width = 340,
            Height = 152,
            Visible = GetOrCreatePlacement("system", 0, topMargin, 340, 152).Visible
        };

        Current.Widgets["media"] = new WidgetPlacement
        {
            X = Math.Max(36, screenWidth - 340 - rightMargin),
            Y = topMargin + 168,
            Width = 340,
            Height = 172,
            Visible = GetOrCreatePlacement("media", 0, topMargin + 168, 340, 172).Visible
        };

        Current.Widgets["dock"] = new WidgetPlacement
        {
            X = Math.Max(36, (screenWidth - 460) / 2),
            Y = Math.Max(36, screenHeight - 138),
            Width = 460,
            Height = 96,
            Visible = GetOrCreatePlacement("dock", 0, 0, 460, 96).Visible
        };

        Save();
    }

    private static AppConfig CreateDefault()
    {
        return new AppConfig
        {
            BlurMode = "Acrylic",
            GlassTintAlpha = 0.34f,
            AccentColorHex = "#7CC4FA",
            Locked = false,
            AutoPauseFullscreen = true,
            DockToDesktop = true,
            Widgets = new Dictionary<string, WidgetPlacement>(StringComparer.Ordinal),
            DockApps = CreateDefaultDockApps()
        };
    }

    private static List<DockAppEntry> CreateDefaultDockApps() =>
    [
        new DockAppEntry { Label = "Terminal", Path = "wt.exe", Glyph = ">_" },
        new DockAppEntry { Label = "Files", Path = "explorer.exe", Glyph = "DIR" },
        new DockAppEntry { Label = "Tasks", Path = "taskmgr.exe", Glyph = "CPU" },
        new DockAppEntry { Label = "Settings", Path = "ms-settings:", Glyph = "CFG" }
    ];
}
