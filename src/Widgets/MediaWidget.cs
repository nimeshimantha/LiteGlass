using System.Globalization;
using System.Numerics;
using LiteGlass.Core;
using LiteGlass.Providers;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace LiteGlass.Widgets;

/// <summary>
/// Event-driven Now Playing card with interactive progress scrubber, transport controls,
/// and 24-band WASAPI FFT live audio spectrum bars (active at ~30 FPS only while audio plays).
/// </summary>
public sealed class MediaWidget : IWidget
{
    private readonly MediaController _media;
    private readonly AudioSpectrum _spectrum;
    private readonly float[] _bands = new float[AudioSpectrum.BandCount];

    private volatile bool _mediaDirty = true;
    private int _lastElapsedSecond = -1;
    private bool _wasReceivingAudio;

    private Rect _scrubberHitRect;
    private Rect _prevHitRect;
    private Rect _playHitRect;
    private Rect _nextHitRect;

    public string Id => "media";
    public Rect Bounds { get; set; }
    public WidgetPlacement Placement { get; set; } = new();

    public MediaWidget(MediaController media, AudioSpectrum spectrum)
    {
        _media = media;
        _spectrum = spectrum;
        _media.Changed += () => _mediaDirty = true;
    }

    public bool Update(double dtSeconds)
    {
        bool needsRepaint = false;

        if (_mediaDirty)
        {
            _mediaDirty = false;
            needsRepaint = true;
        }

        bool receivingAudio = _spectrum.IsReceivingAudio;
        if (receivingAudio || _wasReceivingAudio)
        {
            _wasReceivingAudio = receivingAudio;
            needsRepaint = true;
        }

        MediaSnapshot snap = _media.Current;
        if (snap.HasSession && snap.IsPlaying)
        {
            int sec = (int)_media.GetInterpolatedPosition().TotalSeconds;
            if (sec != _lastElapsedSecond)
            {
                _lastElapsedSecond = sec;
                needsRepaint = true;
            }
        }

        return needsRepaint;
    }

    public void Render(RenderEngine gfx, ID2D1RenderTarget rt)
    {
        float w = Bounds.Width;
        float h = Bounds.Height;

        gfx.DrawGlassCard(rt, w, h, 18f, Placement.GlassBackground);

        MediaSnapshot snap = _media.Current;
        _spectrum.CopyBands(_bands);

        using var whiteBrush = rt.CreateSolidColorBrush(new Color4(0.96f, 0.98f, 1f, 0.95f));
        using var mutedBrush = rt.CreateSolidColorBrush(new Color4(0.75f, 0.81f, 0.90f, 0.70f));
        using var accentBrush = rt.CreateSolidColorBrush(gfx.AccentColor);
        using var trackBrush = rt.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.12f));

        // Top badge & title
        string sourceLabel = snap.HasSession && !string.IsNullOrWhiteSpace(snap.AppName)
            ? snap.AppName.ToUpperInvariant()
            : "MEDIA IDLE";

        gfx.DrawPill(
            rt,
            new Rect(16f, 12f, 88f, 20f),
            10f,
            new Color4(1f, 1f, 1f, 0.08f),
            new Color4(1f, 1f, 1f, 0.14f));

        rt.FillEllipse(
            new Ellipse(new Vector2(26f, 22f), 3f, 3f),
            snap.IsPlaying ? accentBrush : mutedBrush);
        rt.DrawText(sourceLabel, gfx.CaptionFormat, new Rect(34f, 12f, 66f, 20f), mutedBrush, DrawTextOptions.Clip);

        string title = snap.HasSession && !string.IsNullOrWhiteSpace(snap.Title)
            ? snap.Title
            : "No Active Media Session";
        string artist = snap.HasSession && !string.IsNullOrWhiteSpace(snap.Artist)
            ? snap.Artist
            : (_spectrum.IsReceivingAudio ? "Live Desktop Audio" : "Play music or video to activate");

        rt.DrawText(title, gfx.TitleFormat, new Rect(16f, 38f, w - 32f, 22f), whiteBrush, DrawTextOptions.Clip);
        rt.DrawText(artist, gfx.BodyFormat, new Rect(16f, 58f, w - 32f, 20f), mutedBrush, DrawTextOptions.Clip);

        // Live 24-band spectrum bars
        float specX = 16f;
        float specW = w - 32f;
        float specBottom = h - 58f;
        float maxBarH = 34f;
        float step = specW / AudioSpectrum.BandCount;
        float barW = Math.Max(3f, step - 3f);

        using var barBrush = rt.CreateSolidColorBrush(gfx.AccentColor);
        for (int i = 0; i < AudioSpectrum.BandCount; i++)
        {
            float level = Math.Clamp(_bands[i], 0f, 1f);
            float barH = Math.Max(3f, level * maxBarH);
            float bx = specX + i * step;
            float by = specBottom - barH;

            barBrush.Color = level > 0.05f
                ? new Color4(
                    gfx.AccentColor.R,
                    Math.Clamp(gfx.AccentColor.G + level * 0.12f, 0f, 1f),
                    gfx.AccentColor.B,
                    0.45f + level * 0.50f)
                : new Color4(1f, 1f, 1f, 0.14f);

            rt.FillRoundedRectangle(RenderEngine.ToRoundedRect(new Rect(bx, by, barW, barH), barW * 0.5f), barBrush);
        }

        // Scrubber bar
        TimeSpan pos = _media.GetInterpolatedPosition();
        double ratio = snap.Duration.TotalSeconds > 0
            ? Math.Clamp(pos.TotalSeconds / snap.Duration.TotalSeconds, 0.0, 1.0)
            : 0.0;

        float scrubY = h - 46f;
        float scrubW = w - 32f;
        _scrubberHitRect = new Rect(16f, scrubY - 6f, scrubW, 16f);

        rt.FillRoundedRectangle(RenderEngine.ToRoundedRect(new Rect(16f, scrubY, scrubW, 4f), 2f), trackBrush);
        if (ratio > 0.002)
        {
            rt.FillRoundedRectangle(RenderEngine.ToRoundedRect(new Rect(16f, scrubY, (float)(scrubW * ratio), 4f), 2f), accentBrush);
            rt.FillEllipse(new Ellipse(new Vector2(16f + (float)(scrubW * ratio), scrubY + 2f), 4.5f, 4.5f), whiteBrush);
        }

        // Timestamps & Transport buttons
        string timeText = snap.Duration > TimeSpan.Zero
            ? $"{FormatTime(pos)} / {FormatTime(snap.Duration)}"
            : "--:-- / --:--";
        rt.DrawText(timeText, gfx.CaptionFormat, new Rect(16f, h - 32f, 120f, 20f), mutedBrush, DrawTextOptions.None);

        float btnY = h - 35f;
        float btnSize = 24f;
        _nextHitRect = new Rect(w - 16f - btnSize, btnY, btnSize, btnSize);
        _playHitRect = new Rect(_nextHitRect.X - 30f, btnY, btnSize, btnSize);
        _prevHitRect = new Rect(_playHitRect.X - 30f, btnY, btnSize, btnSize);

        DrawTransportButton(gfx, rt, _prevHitRect, "|<", false);
        DrawTransportButton(gfx, rt, _playHitRect, snap.IsPlaying ? "||" : ">", true);
        DrawTransportButton(gfx, rt, _nextHitRect, ">|", false);
    }

    private static void DrawTransportButton(RenderEngine gfx, ID2D1RenderTarget rt, Rect rect, string glyph, bool emphasized)
    {
        Color4 bg = emphasized
            ? new Color4(gfx.AccentColor.R, gfx.AccentColor.G, gfx.AccentColor.B, 0.24f)
            : new Color4(1f, 1f, 1f, 0.08f);
        Color4 border = emphasized
            ? new Color4(gfx.AccentColor.R, gfx.AccentColor.G, gfx.AccentColor.B, 0.55f)
            : new Color4(1f, 1f, 1f, 0.14f);

        gfx.DrawPill(rt, rect, rect.Height * 0.5f, bg, border);
        using var fgBrush = rt.CreateSolidColorBrush(new Color4(0.96f, 0.98f, 1f, 0.95f));
        rt.DrawText(glyph, gfx.MonoFormat, rect, fgBrush, DrawTextOptions.None);
    }

    public bool OnMouseClick(float x, float y, MouseButton button)
    {
        if (button != MouseButton.Left)
        {
            return false;
        }

        if (Contains(_prevHitRect, x, y))
        {
            _media.Previous();
            return true;
        }

        if (Contains(_playHitRect, x, y))
        {
            _media.TogglePlayPause();
            return true;
        }

        if (Contains(_nextHitRect, x, y))
        {
            _media.Next();
            return true;
        }

        if (Contains(_scrubberHitRect, x, y) && _scrubberHitRect.Width > 0)
        {
            double ratio = (x - _scrubberHitRect.X) / _scrubberHitRect.Width;
            _media.SeekRatio(ratio);
            return true;
        }

        return false;
    }

    private static bool Contains(Rect r, float x, float y) =>
        x >= r.X && x <= r.X + r.Width && y >= r.Y && y <= r.Y + r.Height;

    private static string FormatTime(TimeSpan ts) =>
        ts.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{(int)ts.TotalMinutes}:{ts.Seconds:00}");

    public void OnDrag(float dx, float dy)
    {
    }
}
