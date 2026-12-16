using System.Globalization;
using System.Numerics;
using LiteGlass.Core;
using LiteGlass.Providers;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace LiteGlass.Widgets;

/// <summary>
/// Glass telemetry pills and circular progress rings for CPU, RAM, and Network I/O.
/// </summary>
public sealed class SystemWidget : IWidget
{
    private readonly HardwareTelemetry _telemetry;
    private TelemetrySnapshot _rendered;
    private bool _hasRendered;

    public string Id => "system";
    public Rect Bounds { get; set; }
    public WidgetPlacement Placement { get; set; } = new();

    public SystemWidget(HardwareTelemetry telemetry)
    {
        _telemetry = telemetry;
    }

    public bool Update(double dtSeconds)
    {
        TelemetrySnapshot snap = _telemetry.Current;
        if (!_hasRendered)
        {
            _rendered = snap;
            _hasRendered = true;
            return true;
        }

        bool changed =
            MathF.Abs(snap.CpuPercent - _rendered.CpuPercent) >= 0.4f ||
            MathF.Abs(snap.RamPercent - _rendered.RamPercent) >= 0.3f ||
            Math.Abs(snap.NetRxBytesPerSec - _rendered.NetRxBytesPerSec) >= 512.0 ||
            Math.Abs(snap.NetTxBytesPerSec - _rendered.NetTxBytesPerSec) >= 512.0;

        if (changed)
        {
            _rendered = snap;
        }

        return changed;
    }

    public void Render(RenderEngine gfx, ID2D1RenderTarget rt)
    {
        float w = Bounds.Width;
        float h = Bounds.Height;

        gfx.DrawGlassCard(rt, w, h, 18f, Placement.GlassBackground);

        TelemetrySnapshot snap = _telemetry.Current;
        using var whiteBrush = rt.CreateSolidColorBrush(new Color4(0.95f, 0.97f, 1f, 0.94f));
        using var mutedBrush = rt.CreateSolidColorBrush(new Color4(0.75f, 0.81f, 0.90f, 0.72f));
        using var rxBrush = rt.CreateSolidColorBrush(new Color4(0.36f, 0.85f, 0.68f, 0.95f));
        using var txBrush = rt.CreateSolidColorBrush(new Color4(0.98f, 0.68f, 0.38f, 0.95f));

        // Header
        rt.DrawText("SYSTEM", gfx.CaptionFormat, new Rect(18f, 11f, 100f, 18f), mutedBrush, DrawTextOptions.None);

        // CPU Ring
        Vector2 cpuCenter = new(56f, 76f);
        Color4 cpuColor = snap.CpuPercent > 82f
            ? new Color4(0.98f, 0.42f, 0.44f, 1f)
            : gfx.AccentColor;
        gfx.DrawProgressRing(rt, cpuCenter, 28f, 5.5f, snap.CpuPercent / 100f, new Color4(1f, 1f, 1f, 0.11f), cpuColor);
        rt.DrawText($"{snap.CpuPercent:0}%", gfx.MetricFormat, new Rect(cpuCenter.X - 24f, cpuCenter.Y - 12f, 48f, 24f), whiteBrush, DrawTextOptions.None);
        rt.DrawText("CPU", gfx.CaptionFormat, new Rect(cpuCenter.X - 24f, 114f, 48f, 18f), mutedBrush, DrawTextOptions.None);

        // RAM Ring
        Vector2 ramCenter = new(136f, 76f);
        Color4 ramColor = snap.RamPercent > 85f
            ? new Color4(0.98f, 0.65f, 0.30f, 1f)
            : new Color4(0.58f, 0.72f, 0.98f, 1f);
        gfx.DrawProgressRing(rt, ramCenter, 28f, 5.5f, snap.RamPercent / 100f, new Color4(1f, 1f, 1f, 0.11f), ramColor);
        rt.DrawText($"{snap.RamPercent:0}%", gfx.MetricFormat, new Rect(ramCenter.X - 24f, ramCenter.Y - 12f, 48f, 24f), whiteBrush, DrawTextOptions.None);

        double usedGb = snap.RamUsedBytes / (1024.0 * 1024.0 * 1024.0);
        double totalGb = snap.RamTotalBytes / (1024.0 * 1024.0 * 1024.0);
        string ramLabel = totalGb > 0 ? $"{usedGb:0.0}/{totalGb:0}G" : "RAM";
        rt.DrawText(ramLabel, gfx.CaptionFormat, new Rect(ramCenter.X - 32f, 114f, 64f, 18f), mutedBrush, DrawTextOptions.None);

        // Network Pill on right
        Rect netPill = new(186f, 34f, w - 204f, h - 50f);
        gfx.DrawPill(rt, netPill, 12f, new Color4(1f, 1f, 1f, 0.06f), new Color4(1f, 1f, 1f, 0.12f));

        rt.DrawText("NETWORK", gfx.CaptionFormat, new Rect(netPill.X + 12f, netPill.Y + 9f, netPill.Width - 24f, 16f), mutedBrush, DrawTextOptions.None);

        string rxStr = $"↓ {FormatRate(snap.NetRxBytesPerSec)}";
        string txStr = $"↑ {FormatRate(snap.NetTxBytesPerSec)}";

        rt.DrawText(rxStr, gfx.BodyFormat, new Rect(netPill.X + 12f, netPill.Y + 32f, netPill.Width - 24f, 22f), rxBrush, DrawTextOptions.None);
        rt.DrawText(txStr, gfx.BodyFormat, new Rect(netPill.X + 12f, netPill.Y + 58f, netPill.Width - 24f, 22f), txBrush, DrawTextOptions.None);

        // Micro activity bars inside network pill
        float barMaxW = netPill.Width - 24f;
        float rxFill = Math.Clamp((float)Math.Log10(Math.Max(1.0, snap.NetRxBytesPerSec / 1024.0)) / 5f, 0.04f, 1f);
        float txFill = Math.Clamp((float)Math.Log10(Math.Max(1.0, snap.NetTxBytesPerSec / 1024.0)) / 5f, 0.04f, 1f);

        using var trackBrush = rt.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.09f));
        rt.FillRoundedRectangle(RenderEngine.ToRoundedRect(new Rect(netPill.X + 12f, netPill.Y + 53f, barMaxW, 3f), 1.5f), trackBrush);
        rt.FillRoundedRectangle(RenderEngine.ToRoundedRect(new Rect(netPill.X + 12f, netPill.Y + 53f, barMaxW * rxFill, 3f), 1.5f), rxBrush);

        rt.FillRoundedRectangle(RenderEngine.ToRoundedRect(new Rect(netPill.X + 12f, netPill.Y + 79f, barMaxW, 3f), 1.5f), trackBrush);
        rt.FillRoundedRectangle(RenderEngine.ToRoundedRect(new Rect(netPill.X + 12f, netPill.Y + 79f, barMaxW * txFill, 3f), 1.5f), txBrush);
    }

    private static string FormatRate(double bytesPerSec)
    {
        if (bytesPerSec < 1024)
        {
            return $"{bytesPerSec:0} B/s";
        }
        if (bytesPerSec < 1024 * 1024)
        {
            return $"{bytesPerSec / 1024.0:0.0} KB/s";
        }
        return $"{bytesPerSec / (1024.0 * 1024.0):0.0} MB/s";
    }

    public bool OnMouseClick(float x, float y, MouseButton button) => false;

    public void OnDrag(float dx, float dy)
    {
    }
}
