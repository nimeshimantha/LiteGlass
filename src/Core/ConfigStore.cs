using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiteGlass.Core;

public sealed class WidgetPlacement
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Enabled { get; set; }
    public bool GlassBackground { get; set; } = true;
    public bool ClickThrough { get; set; }
    public bool PinToDesktop { get; set; } = true;
    public float Scale { get; set; } = 1.0f;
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
    public string GlassStyle { get; set; } = "Acrylic";
    public string TintHex { get; set; } = "#0E141C";
    public float Opacity { get; set; } = 0.34f;
    public string AccentColorHex { get; set; } = "#7CC4FA";
    public bool ClickThrough { get; set; }
    public bool PinToDesktop { get; set; } = true;
    public bool Locked { get; set; }
    public bool AutoPauseFullscreen { get; set; } = true;
    public Dictionary<string, WidgetPlacement> Widgets { get; set; } = new(StringComparer.Ordinal);
    public List<DockAppEntry> PinnedApps { get; set; } = new();
}

public sealed class GitHubAssetDto
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("browser_download_url")]
    public string BrowserDownloadUrl { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }
}

public sealed class GitHubReleaseDto
{
    [JsonPropertyName("tag_name")]
    public string TagName { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("body")]
    public string Body { get; set; } = string.Empty;

    [JsonPropertyName("html_url")]
    public string HtmlUrl { get; set; } = string.Empty;

    [JsonPropertyName("assets")]
    public List<GitHubAssetDto> Assets { get; set; } = new();
}

public enum WidgetCategory
{
    Clocks,
    System,
    MediaAndTools
}

public sealed record WidgetDescriptor(
    string Id,
    string Title,
    string Description,
    WidgetCategory Category,
    bool IsNew,
    int DefaultWidth,
    int DefaultHeight);

[JsonSourceGenerationOptions(
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AppConfig))]
[JsonSerializable(typeof(WidgetPlacement))]
[JsonSerializable(typeof(DockAppEntry))]
[JsonSerializable(typeof(GitHubReleaseDto))]
[JsonSerializable(typeof(GitHubAssetDto))]
internal partial class LiteGlassJsonContext : JsonSerializerContext
{
}

public static class ConfigStore
{
    public const string CurrentVersion = "1.1.0";

    private static readonly string ConfigDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LiteGlass");

    private static readonly string ConfigFilePath = Path.Combine(ConfigDirectory, "liteglass.config.json");
    private static readonly string LegacyConfigPath = Path.Combine(ConfigDirectory, "config.json");

    public static string ConfigPath => ConfigFilePath;

    public static AppConfig Current { get; private set; } = CreateDefault(1920, 1080);

    public static IReadOnlyList<WidgetDescriptor> Registry { get; } =
    [
        new("mond-clock", "Mond Clock", "Iconic wide-spaced weekday, clean date & minimal time.", WidgetCategory.Clocks, false, 380, 146),
        new("elegance-clock", "Elegance Split Clock", "1px glass divider separating oversized hours from minutes & date.", WidgetCategory.Clocks, true, 320, 136),
        new("radial-clock", "Radial Arc Clock", "Concentric translucent Direct2D seconds, minutes & hours arcs.", WidgetCategory.Clocks, true, 204, 204),
        new("word-clock", "Word Clock", "Natural-language typographic time phrase inside a glass pill.", WidgetCategory.Clocks, true, 340, 112),
        new("system", "System Telemetry", "Circular CPU & RAM progress rings with live Network RX/TX.", WidgetCategory.System, false, 340, 152),
        new("media", "Media & Spectrum", "Event-driven SMTC now-playing bar, scrubber & 24-band FFT.", WidgetCategory.MediaAndTools, false, 340, 172),
        new("dock", "Drive & App Dock", "Fixed drive capacity meters & quick application launcher.", WidgetCategory.MediaAndTools, false, 460, 96)
    ];

    public static AppConfig Load(int screenWidth, int screenHeight)
    {
        try
        {
            string? sourcePath = File.Exists(ConfigFilePath)
                ? ConfigFilePath
                : (File.Exists(LegacyConfigPath) ? LegacyConfigPath : null);

            if (sourcePath is null)
            {
                Current = CreateDefault(screenWidth, screenHeight);
                Save();
                return Current;
            }

            string json = File.ReadAllText(sourcePath);
            AppConfig? parsed = JsonSerializer.Deserialize(json, LiteGlassJsonContext.Default.AppConfig);
            if (parsed is null)
            {
                Current = CreateDefault(screenWidth, screenHeight);
                Save();
                return Current;
            }

            parsed.Widgets ??= new Dictionary<string, WidgetPlacement>(StringComparer.Ordinal);
            if (parsed.PinnedApps is null || parsed.PinnedApps.Count == 0)
            {
                parsed.PinnedApps = CreateDefaultDockApps();
            }

            parsed.Opacity = Math.Clamp(parsed.Opacity, 0.08f, 0.85f);
            Current = parsed;
            EnsureAllWidgetsRegistered(screenWidth, screenHeight);

            if (sourcePath == LegacyConfigPath)
            {
                Save();
            }

            return Current;
        }
        catch
        {
            Current = CreateDefault(screenWidth, screenHeight);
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

    public static WidgetPlacement GetPlacement(string id)
    {
        if (Current.Widgets.TryGetValue(id, out WidgetPlacement? existing))
        {
            existing.Scale = Math.Clamp(existing.Scale <= 0f ? 1.0f : existing.Scale, 0.80f, 1.50f);
            return existing;
        }

        var descriptor = FindDescriptor(id);
        var fallback = new WidgetPlacement
        {
            X = 48,
            Y = 48,
            Width = descriptor?.DefaultWidth ?? 320,
            Height = descriptor?.DefaultHeight ?? 140,
            Enabled = id == "mond-clock",
            GlassBackground = true,
            ClickThrough = false,
            PinToDesktop = Current.PinToDesktop,
            Scale = 1.0f
        };
        Current.Widgets[id] = fallback;
        return fallback;
    }

    public static WidgetDescriptor? FindDescriptor(string id)
    {
        foreach (WidgetDescriptor d in Registry)
        {
            if (d.Id == id) return d;
        }
        return null;
    }

    public static void ResetPositions(int screenWidth, int screenHeight)
    {
        var defaults = CreateDefaultWidgetMap(screenWidth, screenHeight);
        foreach (var (id, def) in defaults)
        {
            if (Current.Widgets.TryGetValue(id, out WidgetPlacement? existing))
            {
                existing.X = def.X;
                existing.Y = def.Y;
                existing.Width = def.Width;
                existing.Height = def.Height;
                existing.Scale = 1.0f;
            }
            else
            {
                Current.Widgets[id] = def;
            }
        }

        Save();
    }

    private static void EnsureAllWidgetsRegistered(int screenWidth, int screenHeight)
    {
        var defaults = CreateDefaultWidgetMap(screenWidth, screenHeight);
        bool added = false;

        foreach (var (id, def) in defaults)
        {
            if (!Current.Widgets.TryGetValue(id, out WidgetPlacement? existing))
            {
                Current.Widgets[id] = def;
                added = true;
            }
            else
            {
                if (existing.Width < 80) existing.Width = def.Width;
                if (existing.Height < 40) existing.Height = def.Height;
                existing.Scale = Math.Clamp(existing.Scale <= 0f ? 1.0f : existing.Scale, 0.80f, 1.50f);
            }
        }

        if (added)
        {
            Save();
        }
    }

    private static AppConfig CreateDefault(int screenWidth, int screenHeight) =>
        new()
        {
            GlassStyle = "Acrylic",
            TintHex = "#0E141C",
            Opacity = 0.34f,
            AccentColorHex = "#7CC4FA",
            ClickThrough = false,
            PinToDesktop = true,
            Locked = false,
            AutoPauseFullscreen = true,
            Widgets = CreateDefaultWidgetMap(screenWidth, screenHeight),
            PinnedApps = CreateDefaultDockApps()
        };

    private static Dictionary<string, WidgetPlacement> CreateDefaultWidgetMap(int screenWidth, int screenHeight)
    {
        int rightX = Math.Max(36, screenWidth - 376);
        int centerX = Math.Max(36, (screenWidth - 380) / 2);

        // Clean First Run: Only MondClockWidget is enabled by default.
        return new Dictionary<string, WidgetPlacement>(StringComparer.Ordinal)
        {
            ["mond-clock"] = new WidgetPlacement
            {
                X = centerX,
                Y = 54,
                Width = 380,
                Height = 146,
                Enabled = true,
                GlassBackground = true,
                ClickThrough = false,
                PinToDesktop = true,
                Scale = 1.0f
            },
            ["elegance-clock"] = new WidgetPlacement
            {
                X = 36,
                Y = 48,
                Width = 320,
                Height = 136,
                Enabled = false,
                GlassBackground = true,
                PinToDesktop = true,
                Scale = 1.0f
            },
            ["radial-clock"] = new WidgetPlacement
            {
                X = 36,
                Y = 204,
                Width = 204,
                Height = 204,
                Enabled = false,
                GlassBackground = true,
                PinToDesktop = true,
                Scale = 1.0f
            },
            ["word-clock"] = new WidgetPlacement
            {
                X = centerX + 20,
                Y = 220,
                Width = 340,
                Height = 112,
                Enabled = false,
                GlassBackground = true,
                PinToDesktop = true,
                Scale = 1.0f
            },
            ["system"] = new WidgetPlacement
            {
                X = rightX,
                Y = 36,
                Width = 340,
                Height = 152,
                Enabled = false,
                GlassBackground = true,
                PinToDesktop = true,
                Scale = 1.0f
            },
            ["media"] = new WidgetPlacement
            {
                X = rightX,
                Y = 204,
                Width = 340,
                Height = 172,
                Enabled = false,
                GlassBackground = true,
                PinToDesktop = true,
                Scale = 1.0f
            },
            ["dock"] = new WidgetPlacement
            {
                X = Math.Max(36, (screenWidth - 460) / 2),
                Y = Math.Max(36, screenHeight - 138),
                Width = 460,
                Height = 96,
                Enabled = false,
                GlassBackground = true,
                PinToDesktop = true,
                Scale = 1.0f
            }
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
