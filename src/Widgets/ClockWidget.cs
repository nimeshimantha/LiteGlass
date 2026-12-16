using System.Globalization;
using System.Numerics;
using LiteGlass.Core;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace LiteGlass.Widgets;

/// <summary>
/// Minimalist oversized variable-weight typography clock, seconds badge, and date strip.
/// Click to toggle 12-hour / 24-hour format.
/// </summary>
public sealed class ClockWidget : IWidget
{
    private int _lastSecond = -1;
    private bool _use24Hour = true;

    public string Id => "clock";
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

        gfx.DrawGlassCard(rt, w, h, 18f, Placement.GlassBackground);

        DateTime now = DateTime.Now;
        string hourText = _use24Hour
            ? now.Hour.ToString("00", CultureInfo.InvariantCulture)
            : (now.Hour % 12 == 0 ? 12 : now.Hour % 12).ToString("00", CultureInfo.InvariantCulture);
        string minText = now.Minute.ToString("00", CultureInfo.InvariantCulture);
        string secText = now.Second.ToString("00", CultureInfo.InvariantCulture);
        string dateText = now.ToString("dddd, MMM d", CultureInfo.InvariantCulture).ToUpperInvariant();

        using var primaryBrush = rt.CreateSolidColorBrush(new Color4(0.96f, 0.98f, 1.0f, 0.96f));
        using var mutedBrush = rt.CreateSolidColorBrush(new Color4(0.76f, 0.82f, 0.90f, 0.72f));
        using var accentBrush = rt.CreateSolidColorBrush(gfx.AccentColor);

        // Oversized variable-weight time: Light hours + subtle colon + SemiBold minutes
        rt.DrawText(hourText, gfx.ClockLightFormat, new Rect(24f, 14f, 92f, 74f), primaryBrush, DrawTextOptions.None);
        rt.DrawText(":", gfx.ClockLightFormat, new Rect(104f, 10f, 24f, 74f), accentBrush, DrawTextOptions.None);
        rt.DrawText(minText, gfx.ClockBoldFormat, new Rect(124f, 14f, 96f, 74f), primaryBrush, DrawTextOptions.None);

        // Seconds & 12h/24h pill on right
        Rect secPill = new(w - 78f, 28f, 54f, 44f);
        gfx.DrawPill(
            rt,
            secPill,
            12f,
            new Color4(1f, 1f, 1f, 0.07f),
            new Color4(1f, 1f, 1f, 0.14f));

        rt.DrawText(secText, gfx.ClockSecondFormat, new Rect(secPill.X + 15f, secPill.Y + 6f, 36f, 20f), accentBrush, DrawTextOptions.None);

        string modeLabel = _use24Hour ? "24H" : (now.Hour >= 12 ? "PM" : "AM");
        rt.DrawText(modeLabel, gfx.CaptionFormat, new Rect(secPill.X + 14f, secPill.Y + 23f, 36f, 16f), mutedBrush, DrawTextOptions.None);

        // Subtle divider + date strip
        using var dividerBrush = rt.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.10f));
        rt.DrawLine(new Vector2(24f, h - 46f), new Vector2(w - 24f, h - 46f), dividerBrush, 1f);

        rt.FillEllipse(new Ellipse(new Vector2(28f, h - 25f), 3.5f, 3.5f), accentBrush);
        rt.DrawText(dateText, gfx.DateFormat, new Rect(40f, h - 38f, w - 64f, 26f), mutedBrush, DrawTextOptions.None);
    }

    public bool OnMouseClick(float x, float y, MouseButton button)
    {
        if (button != MouseButton.Left)
        {
            return false;
        }

        _use24Hour = !_use24Hour;
        return true;
    }

    public void OnDrag(float dx, float dy)
    {
    }
}
