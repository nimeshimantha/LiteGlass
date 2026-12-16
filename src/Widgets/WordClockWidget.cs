using System.Globalization;
using LiteGlass.Core;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace LiteGlass.Widgets;

/// <summary>
/// Natural-language typographic clock ("IT IS TEN TO TEN") inside a compact glass pill.
/// </summary>
public sealed class WordClockWidget : IWidget
{
    private static readonly string[] HourWords =
    [
        "TWELVE", "ONE", "TWO", "THREE", "FOUR", "FIVE",
        "SIX", "SEVEN", "EIGHT", "NINE", "TEN", "ELEVEN"
    ];

    private int _lastBucket = -1;

    public string Id => "word-clock";
    public Rect Bounds { get; set; }
    public WidgetPlacement Placement { get; set; } = new();

    public bool Update(double dtSeconds)
    {
        DateTime now = DateTime.Now;
        int bucket = now.Hour * 60 + now.Minute;
        if (bucket == _lastBucket)
        {
            return false;
        }

        _lastBucket = bucket;
        return true;
    }

    public void Render(RenderEngine gfx, ID2D1RenderTarget rt)
    {
        float w = Bounds.Width;
        float h = Bounds.Height;
        bool glass = Placement.GlassBackground;

        gfx.DrawGlassCard(rt, w, h, 24f, glass);

        DateTime now = DateTime.Now;
        string phrase = BuildTimePhrase(now);
        string exact = now.ToString("HH:mm • ddd dd MMM", CultureInfo.InvariantCulture).ToUpperInvariant();

        using var mutedBrush = rt.CreateSolidColorBrush(new Color4(0.76f, 0.83f, 0.92f, 0.78f));
        using var primaryBrush = rt.CreateSolidColorBrush(new Color4(0.97f, 0.98f, 1.0f, 0.96f));
        using var accentBrush = rt.CreateSolidColorBrush(gfx.AccentColor);

        using var prefixFmt = gfx.CreateFormat(gfx.TextFontFamily, Vortice.DirectWrite.FontWeight.SemiBold, 10.5f, Vortice.DirectWrite.TextAlignment.Center, Vortice.DirectWrite.ParagraphAlignment.Center);
        gfx.DrawTextWithOptionalShadow(rt, "IT IS", prefixFmt, new Rect(16f, 14f, w - 32f, 18f), accentBrush, !glass);

        gfx.DrawTextWithOptionalShadow(rt, phrase, gfx.WordClockFormat, new Rect(18f, 30f, w - 36f, h - 56f), primaryBrush, !glass);

        using var footFmt = gfx.CreateFormat(gfx.TextFontFamily, Vortice.DirectWrite.FontWeight.Medium, 10f, Vortice.DirectWrite.TextAlignment.Center, Vortice.DirectWrite.ParagraphAlignment.Center);
        gfx.DrawTextWithOptionalShadow(rt, exact, footFmt, new Rect(16f, h - 28f, w - 32f, 18f), mutedBrush, !glass);
    }

    public static string BuildTimePhrase(DateTime time)
    {
        int roundedMin = ((time.Minute + 2) / 5) * 5;
        int hour = time.Hour;

        if (roundedMin == 60)
        {
            roundedMin = 0;
            hour = (hour + 1) % 24;
        }

        int h12 = hour % 12;
        int nextH12 = (hour + 1) % 12;

        return roundedMin switch
        {
            0 => $"{HourWords[h12]} O'CLOCK",
            5 => $"FIVE PAST {HourWords[h12]}",
            10 => $"TEN PAST {HourWords[h12]}",
            15 => $"QUARTER PAST {HourWords[h12]}",
            20 => $"TWENTY PAST {HourWords[h12]}",
            25 => $"TWENTY-FIVE PAST {HourWords[h12]}",
            30 => $"HALF PAST {HourWords[h12]}",
            35 => $"TWENTY-FIVE TO {HourWords[nextH12]}",
            40 => $"TWENTY TO {HourWords[nextH12]}",
            45 => $"QUARTER TO {HourWords[nextH12]}",
            50 => $"TEN TO {HourWords[nextH12]}",
            55 => $"FIVE TO {HourWords[nextH12]}",
            _ => $"{HourWords[h12]} O'CLOCK"
        };
    }

    public bool OnMouseClick(float x, float y, MouseButton button) => false;

    public void OnDrag(float dx, float dy)
    {
    }
}
