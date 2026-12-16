using System.Globalization;
using System.Numerics;
using LiteGlass.Core;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace LiteGlass.Widgets;

/// <summary>
/// Concentric translucent Direct2D progress arcs for seconds, minutes, and hours
/// surrounding a centered digital readout.
/// </summary>
public sealed class RadialArcClockWidget : IWidget
{
    private int _lastSecond = -1;
    private bool _use24Hour = true;

    public string Id => "radial-clock";
    public Rect Bounds { get; set; }
    public WidgetPlacement Placement { get; set; } = new();

    public bool Update(double dtSeconds)
    {
        int sec = DateTime.Now.Second;
        if (sec == _lastSecond)
        {
            return false;
        }

        _lastSecond = sec;
        return true;
    }

    public void Render(RenderEngine gfx, ID2D1RenderTarget rt)
    {
        float w = Bounds.Width;
        float h = Bounds.Height;
        bool glass = Placement.GlassBackground;

        gfx.DrawGlassCard(rt, w, h, 24f, glass);

        DateTime now = DateTime.Now;
        float secProgress = now.Second / 60f;
        float minProgress = (now.Minute + secProgress) / 60f;
        float hourProgress = ((now.Hour % 12) + minProgress) / 12f;

        Vector2 center = new(w * 0.5f, h * 0.5f);
        float maxRadius = Math.Min(w, h) * 0.5f - 18f;

        Color4 trackColor = new(1f, 1f, 1f, glass ? 0.10f : 0.18f);
        Color4 secColor = new(gfx.AccentColor.R, gfx.AccentColor.G, gfx.AccentColor.B, 0.92f);
        Color4 minColor = new(0.62f, 0.78f, 1.0f, 0.84f);
        Color4 hourColor = new(0.95f, 0.97f, 1.0f, 0.75f);

        // Outer: Seconds | Middle: Minutes | Inner: Hours
        gfx.DrawProgressRing(rt, center, maxRadius, 4.5f, secProgress, trackColor, secColor);
        gfx.DrawProgressRing(rt, center, maxRadius - 11f, 4.5f, minProgress, trackColor, minColor);
        gfx.DrawProgressRing(rt, center, maxRadius - 22f, 4.5f, hourProgress, trackColor, hourColor);

        string timeStr = _use24Hour
            ? now.ToString("HH:mm", CultureInfo.InvariantCulture)
            : now.ToString("hh:mm", CultureInfo.InvariantCulture);
        string subStr = now.ToString("ddd • ss", CultureInfo.InvariantCulture).ToUpperInvariant();

        using var primaryBrush = rt.CreateSolidColorBrush(new Color4(0.97f, 0.98f, 1.0f, 0.96f));
        using var mutedBrush = rt.CreateSolidColorBrush(new Color4(0.78f, 0.84f, 0.92f, 0.78f));

        gfx.DrawTextWithOptionalShadow(
            rt,
            timeStr,
            gfx.RadialTimeFormat,
            new Rect(center.X - 54f, center.Y - 22f, 108f, 34f),
            primaryBrush,
            !glass);

        using var subFmt = gfx.CreateFormat(gfx.TextFontFamily, Vortice.DirectWrite.FontWeight.Medium, 10.5f, Vortice.DirectWrite.TextAlignment.Center, Vortice.DirectWrite.ParagraphAlignment.Center);
        gfx.DrawTextWithOptionalShadow(
            rt,
            subStr,
            subFmt,
            new Rect(center.X - 48f, center.Y + 12f, 96f, 18f),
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
