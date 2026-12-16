using System.Globalization;
using System.Numerics;
using LiteGlass.Core;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace LiteGlass.Widgets;

/// <summary>
/// Rainmeter Elegance2-inspired split clock: vertical 1px glass divider separating
/// oversized HH on the left from mm and stacked ddd / dd MMM on the right.
/// </summary>
public sealed class EleganceSplitClockWidget : IWidget
{
    private int _lastMinute = -1;
    private bool _use24Hour = true;

    public string Id => "elegance-clock";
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
        string hours = _use24Hour
            ? now.Hour.ToString("00", CultureInfo.InvariantCulture)
            : (now.Hour % 12 == 0 ? 12 : now.Hour % 12).ToString("00", CultureInfo.InvariantCulture);
        string minutes = now.Minute.ToString("00", CultureInfo.InvariantCulture);
        string dayShort = now.ToString("ddd", CultureInfo.InvariantCulture).ToUpperInvariant();
        string dateShort = now.ToString("dd MMM", CultureInfo.InvariantCulture).ToUpperInvariant();

        using var primaryBrush = rt.CreateSolidColorBrush(new Color4(0.96f, 0.98f, 1.0f, 0.96f));
        using var mutedBrush = rt.CreateSolidColorBrush(new Color4(0.80f, 0.86f, 0.94f, 0.78f));
        using var accentBrush = rt.CreateSolidColorBrush(gfx.AccentColor);
        using var dividerBrush = rt.CreateSolidColorBrush(new Color4(1f, 1f, 1f, glass ? 0.22f : 0.45f));

        float splitX = w * 0.43f;

        // Oversized hours on the left
        gfx.DrawTextWithOptionalShadow(
            rt,
            hours,
            gfx.SplitHourFormat,
            new Rect(14f, 14f, splitX - 28f, h - 28f),
            primaryBrush,
            !glass);

        // Crisp 1px vertical glass divider
        rt.DrawLine(new Vector2(splitX, 24f), new Vector2(splitX, h - 24f), dividerBrush, 1f);

        // Oversized light minutes on the right + stacked ddd / dd MMM
        gfx.DrawTextWithOptionalShadow(
            rt,
            minutes,
            gfx.SplitMinuteFormat,
            new Rect(splitX + 14f, 14f, 100f, h - 28f),
            accentBrush,
            !glass);

        float stackX = splitX + 104f;
        float stackW = Math.Max(40f, w - stackX - 16f);
        gfx.DrawTextWithOptionalShadow(
            rt,
            dayShort,
            gfx.TitleFormat,
            new Rect(stackX, h * 0.5f - 22f, stackW, 20f),
            primaryBrush,
            !glass);

        gfx.DrawTextWithOptionalShadow(
            rt,
            dateShort,
            gfx.CaptionFormat,
            new Rect(stackX, h * 0.5f + 2f, stackW, 18f),
            mutedBrush,
            !glass);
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
