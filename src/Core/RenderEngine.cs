using System.Numerics;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace LiteGlass.Core;

/// <summary>
/// Shared Direct2D1 & DirectWrite factory, cached typography formats, and
/// reusable glassmorphic vector drawing helpers.
/// </summary>
public sealed class RenderEngine : IDisposable
{
    public ID2D1Factory1 D2DFactory { get; }
    public IDWriteFactory DWriteFactory { get; }
    public ID2D1StrokeStyle RoundCapStroke { get; }

    public IDWriteTextFormat ClockLightFormat { get; }
    public IDWriteTextFormat ClockBoldFormat { get; }
    public IDWriteTextFormat ClockSecondFormat { get; }
    public IDWriteTextFormat DateFormat { get; }
    public IDWriteTextFormat TitleFormat { get; }
    public IDWriteTextFormat BodyFormat { get; }
    public IDWriteTextFormat CaptionFormat { get; }
    public IDWriteTextFormat MetricFormat { get; }
    public IDWriteTextFormat MonoFormat { get; }

    public Color4 AccentColor { get; private set; }
    public float GlassTintAlpha { get; private set; }

    public RenderEngine()
    {
        D2DFactory = D2D1.D2D1CreateFactory<ID2D1Factory1>(Vortice.Direct2D1.FactoryType.SingleThreaded);
        DWriteFactory = DWrite.DWriteCreateFactory<IDWriteFactory>(Vortice.DirectWrite.FactoryType.Shared);

        RoundCapStroke = D2DFactory.CreateStrokeStyle(new StrokeStyleProperties
        {
            StartCap = CapStyle.Round,
            EndCap = CapStyle.Round,
            DashCap = CapStyle.Round,
            LineJoin = LineJoin.Round
        });

        string displayFont = HasFontFamily("Segoe UI Variable Display") ? "Segoe UI Variable Display" : "Segoe UI";
        string textFont = HasFontFamily("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
        string monoFont = HasFontFamily("Cascadia Mono") ? "Cascadia Mono" : "Consolas";

        ClockLightFormat = CreateFormat(displayFont, FontWeight.Light, 56f, TextAlignment.Leading, ParagraphAlignment.Center);
        ClockBoldFormat = CreateFormat(displayFont, FontWeight.SemiBold, 56f, TextAlignment.Leading, ParagraphAlignment.Center);
        ClockSecondFormat = CreateFormat(textFont, FontWeight.Medium, 14f, TextAlignment.Leading, ParagraphAlignment.Near);
        DateFormat = CreateFormat(textFont, FontWeight.Medium, 12.5f, TextAlignment.Leading, ParagraphAlignment.Center);

        TitleFormat = CreateFormat(textFont, FontWeight.SemiBold, 13f, TextAlignment.Leading, ParagraphAlignment.Center);
        BodyFormat = CreateFormat(textFont, FontWeight.Normal, 11.5f, TextAlignment.Leading, ParagraphAlignment.Center);
        CaptionFormat = CreateFormat(textFont, FontWeight.Medium, 10.5f, TextAlignment.Leading, ParagraphAlignment.Center);
        MetricFormat = CreateFormat(displayFont, FontWeight.SemiBold, 14f, TextAlignment.Center, ParagraphAlignment.Center);
        MonoFormat = CreateFormat(monoFont, FontWeight.SemiBold, 11f, TextAlignment.Center, ParagraphAlignment.Center);

        ReloadTheme();
    }

    public void ReloadTheme()
    {
        AccentColor = ParseHexColor(ConfigStore.Current.AccentColorHex, 1f);
        GlassTintAlpha = ConfigStore.Current.GlassTintAlpha;
    }

    public ID2D1HwndRenderTarget CreateWindowRenderTarget(nint hwnd, int pixelWidth, int pixelHeight, float dpi)
    {
        var rtProps = new RenderTargetProperties
        {
            Type = RenderTargetType.Default,
            PixelFormat = new PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied),
            DpiX = dpi,
            DpiY = dpi,
            Usage = RenderTargetUsage.None,
            MinLevel = FeatureLevel.Default
        };

        var hwndProps = new HwndRenderTargetProperties
        {
            Hwnd = hwnd,
            PixelSize = new SizeI(Math.Max(1, pixelWidth), Math.Max(1, pixelHeight)),
            PresentOptions = PresentOptions.None
        };

        return D2DFactory.CreateHwndRenderTarget(rtProps, hwndProps);
    }

    public void DrawGlassCard(ID2D1RenderTarget rt, float width, float height, float radius = 16f)
    {
        var outer = ToRoundedRect(new Rect(0.5f, 0.5f, Math.Max(1f, width - 1f), Math.Max(1f, height - 1f)), radius);

        using var tintBrush = rt.CreateSolidColorBrush(new Color4(0.08f, 0.10f, 0.14f, GlassTintAlpha));
        rt.FillRoundedRectangle(outer, tintBrush);

        // Subtle inner top specular rim + glass border
        using var borderBrush = rt.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.18f));
        rt.DrawRoundedRectangle(outer, borderBrush, 1f);

        using var topHighlight = rt.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.24f));
        rt.DrawLine(new Vector2(radius, 1.2f), new Vector2(Math.Max(radius, width - radius), 1.2f), topHighlight, 1f);
    }

    public void DrawProgressRing(
        ID2D1RenderTarget rt,
        Vector2 center,
        float radius,
        float strokeWidth,
        float progress01,
        Color4 trackColor,
        Color4 fillColor)
    {
        using var trackBrush = rt.CreateSolidColorBrush(trackColor);
        rt.DrawEllipse(new Ellipse(center, radius, radius), trackBrush, strokeWidth);

        float clamped = Math.Clamp(progress01, 0f, 1f);
        if (clamped <= 0.005f)
        {
            return;
        }

        if (clamped >= 0.998f)
        {
            using var fullBrush = rt.CreateSolidColorBrush(fillColor);
            rt.DrawEllipse(new Ellipse(center, radius, radius), fullBrush, strokeWidth);
            return;
        }

        float startAngle = -MathF.PI / 2f;
        float sweepAngle = clamped * MathF.PI * 2f;
        float endAngle = startAngle + sweepAngle;

        Vector2 startPoint = new(
            center.X + radius * MathF.Cos(startAngle),
            center.Y + radius * MathF.Sin(startAngle));
        Vector2 endPoint = new(
            center.X + radius * MathF.Cos(endAngle),
            center.Y + radius * MathF.Sin(endAngle));

        using var path = D2DFactory.CreatePathGeometry();
        using (var sink = path.Open())
        {
            sink.BeginFigure(startPoint, FigureBegin.Hollow);
            sink.AddArc(new ArcSegment
            {
                Point = endPoint,
                Size = new Size(radius, radius),
                RotationAngle = 0f,
                SweepDirection = SweepDirection.Clockwise,
                ArcSize = sweepAngle > MathF.PI ? ArcSize.Large : ArcSize.Small
            });
            sink.EndFigure(FigureEnd.Open);
            sink.Close();
        }

        using var fillBrush = rt.CreateSolidColorBrush(fillColor);
        rt.DrawGeometry(path, fillBrush, strokeWidth, RoundCapStroke);
    }

    public void DrawPill(
        ID2D1RenderTarget rt,
        Rect rect,
        float radius,
        Color4 background,
        Color4 border)
    {
        var rr = ToRoundedRect(rect, radius);
        using var bgBrush = rt.CreateSolidColorBrush(background);
        using var borderBrush = rt.CreateSolidColorBrush(border);
        rt.FillRoundedRectangle(rr, bgBrush);
        rt.DrawRoundedRectangle(rr, borderBrush, 1f);
    }

    public static RoundedRectangle ToRoundedRect(Rect rect, float radius) =>
        new((System.Drawing.RectangleF)rect, radius, radius);

    public static Color4 ParseHexColor(string? hex, float alpha = 1f)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return new Color4(0.486f, 0.769f, 0.980f, alpha);
        }

        ReadOnlySpan<char> span = hex.AsSpan().Trim();
        if (span.StartsWith("#"))
        {
            span = span[1..];
        }

        if (span.Length == 6 &&
            byte.TryParse(span[..2], System.Globalization.NumberStyles.HexNumber, null, out byte r) &&
            byte.TryParse(span[2..4], System.Globalization.NumberStyles.HexNumber, null, out byte g) &&
            byte.TryParse(span[4..6], System.Globalization.NumberStyles.HexNumber, null, out byte b))
        {
            return new Color4(r / 255f, g / 255f, b / 255f, alpha);
        }

        return new Color4(0.486f, 0.769f, 0.980f, alpha);
    }

    private IDWriteTextFormat CreateFormat(
        string family,
        FontWeight weight,
        float size,
        TextAlignment align,
        ParagraphAlignment valign)
    {
        var fmt = DWriteFactory.CreateTextFormat(family, null, weight, FontStyle.Normal, FontStretch.Normal, size, "en-US");
        fmt.TextAlignment = align;
        fmt.ParagraphAlignment = valign;
        fmt.WordWrapping = WordWrapping.NoWrap;
        return fmt;
    }

    private bool HasFontFamily(string familyName)
    {
        try
        {
            using var collection = DWriteFactory.GetSystemFontCollection(false);
            return collection.FindFamilyName(familyName, out _);
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        ClockLightFormat.Dispose();
        ClockBoldFormat.Dispose();
        ClockSecondFormat.Dispose();
        DateFormat.Dispose();
        TitleFormat.Dispose();
        BodyFormat.Dispose();
        CaptionFormat.Dispose();
        MetricFormat.Dispose();
        MonoFormat.Dispose();
        RoundCapStroke.Dispose();
        DWriteFactory.Dispose();
        D2DFactory.Dispose();
    }
}
