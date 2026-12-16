using System.Globalization;
using System.Numerics;
using LiteGlass.Core;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace LiteGlass.Widgets;

/// <summary>
/// Rainmeter Mond-inspired clock: wide-letterspaced uppercase weekday via DirectWrite
/// IDWriteTextLayout1.SetCharacterSpacing, clean date, and minimal HH:mm readout.
/// Supports both frosted glass card and borderless transparent mode.
/// </summary>
public sealed class MondClockWidget : IWidget
{
    private int _lastMinute = -1;
    private bool _use24Hour = true;

    public string Id => "mond-clock";
    public Rect Bounds { get; set; }
    public WidgetPlacement Placement { get; set; } = new();

    public bool Update(double dtSeconds)
    {
        int min = DateTime.Now.Minute;
        if (min == _lastMinute)
        {
            return false;
        }

        _lastMinute = min;
        return true;
    }

    public void Render(RenderEngine gfx, ID2D1RenderTarget rt)
    {
        float w = Bounds.Width;
        float h = Bounds.Height;
        bool glass = Placement.GlassBackground;

        gfx.DrawGlassCard(rt, w, h, 18f, glass);

        DateTime now = DateTime.Now;
        string weekday = now.ToString("dddd", CultureInfo.InvariantCulture).ToUpperInvariant();
        string dateLine = now.ToString("dd MMMM, yyyy", CultureInfo.InvariantCulture);
        string timeLine = _use24Hour
            ? now.ToString("HH:mm", CultureInfo.InvariantCulture)
            : now.ToString("hh:mm tt", CultureInfo.InvariantCulture);

        using var primaryBrush = rt.CreateSolidColorBrush(new Color4(0.97f, 0.98f, 1.0f, 0.96f));
        using var mutedBrush = rt.CreateSolidColorBrush(new Color4(0.84f, 0.88f, 0.94f, 0.80f));
        using var accentBrush = rt.CreateSolidColorBrush(gfx.AccentColor);

        // Wide-letterspaced uppercase weekday via DirectWrite IDWriteTextLayout1
        using var weekdayFmt = gfx.CreateFormat(gfx.DisplayFontFamily, FontWeight.SemiBold, 26f, TextAlignment.Center, ParagraphAlignment.Center);
        using var weekdayLayout = gfx.DWriteFactory.CreateTextLayout(weekday, weekdayFmt, w - 24f, 42f);
        using (var layout1 = weekdayLayout.QueryInterface<IDWriteTextLayout1>())
        {
            layout1.SetCharacterSpacing(0f, 9.0f, 0f, new TextRange(0, (uint)weekday.Length));
        }

        if (!glass)
        {
            using var shadowBrush = rt.CreateSolidColorBrush(new Color4(0f, 0f, 0f, 0.55f));
            rt.DrawTextLayout(new Vector2(13.5f, 21.5f), weekdayLayout, shadowBrush, DrawTextOptions.None);
        }
        rt.DrawTextLayout(new Vector2(12f, 20f), weekdayLayout, primaryBrush, DrawTextOptions.None);

        // Date subtitle
        using var dateFmt = gfx.CreateFormat(gfx.TextFontFamily, FontWeight.Medium, 13.5f, TextAlignment.Center, ParagraphAlignment.Center);
        gfx.DrawTextWithOptionalShadow(rt, dateLine, dateFmt, new Rect(16f, 64f, w - 32f, 24f), mutedBrush, !glass);

        // Minimal time line with subtle accent hyphen framing
        using var timeFmt = gfx.CreateFormat(gfx.TextFontFamily, FontWeight.SemiBold, 16f, TextAlignment.Center, ParagraphAlignment.Center);
        string framedTime = $"-  {timeLine}  -";
        gfx.DrawTextWithOptionalShadow(rt, framedTime, timeFmt, new Rect(16f, 96f, w - 32f, 28f), accentBrush, !glass);
    }

    public bool OnMouseClick(float x, float y, MouseButton button)
    {
        if (button != MouseButton.Left) return false;
        _use24Hour = !_use24Hour;
        return true;
    }

    public void OnDrag(float dx, float dy)
    {
    }
}
