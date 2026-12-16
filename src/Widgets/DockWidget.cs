using System.Diagnostics;
using System.Globalization;
using LiteGlass.Core;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace LiteGlass.Widgets;

/// <summary>
/// Bottom glass dock combining fixed drive capacity meters (C:\, etc.) and quick app launcher pills.
/// </summary>
public sealed class DockWidget : IWidget
{
    private readonly record struct DriveStat(string Name, double FreeGb, double TotalGb, float UsedRatio);

    private readonly List<DriveStat> _drives = new(3);
    private readonly List<Rect> _appHitRects = new(6);
    private long _lastDrivePollTick;

    public string Id => "dock";
    public Rect Bounds { get; set; }
    public WidgetPlacement Placement { get; set; } = new();

    public DockWidget()
    {
        RefreshDrives();
    }

    public bool Update(double dtSeconds)
    {
        long now = Environment.TickCount64;
        if (now - _lastDrivePollTick < 10_000)
        {
            return false;
        }

        RefreshDrives();
        return true;
    }

    private void RefreshDrives()
    {
        _lastDrivePollTick = Environment.TickCount64;
        _drives.Clear();

        try
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady || drive.TotalSize <= 0)
                {
                    continue;
                }

                double totalGb = drive.TotalSize / (1024.0 * 1024.0 * 1024.0);
                double freeGb = drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                float usedRatio = Math.Clamp((float)(1.0 - freeGb / totalGb), 0f, 1f);
                string label = drive.Name.TrimEnd('\\');
                _drives.Add(new DriveStat(label, freeGb, totalGb, usedRatio));

                if (_drives.Count >= 2)
                {
                    break;
                }
            }
        }
        catch
        {
            // Ignore transient drive enumeration failures.
        }
    }

    public void Render(RenderEngine gfx, ID2D1RenderTarget rt)
    {
        float w = Bounds.Width;
        float h = Bounds.Height;

        gfx.DrawGlassCard(rt, w, h, 20f, Placement.GlassBackground);

        using var whiteBrush = rt.CreateSolidColorBrush(new Color4(0.96f, 0.98f, 1f, 0.95f));
        using var mutedBrush = rt.CreateSolidColorBrush(new Color4(0.75f, 0.81f, 0.90f, 0.72f));
        using var trackBrush = rt.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.12f));

        // Left: Drive capacity meters
        float driveAreaX = 14f;
        float drivePillW = 104f;
        float driveGap = 8f;

        for (int i = 0; i < _drives.Count; i++)
        {
            DriveStat d = _drives[i];
            float dx = driveAreaX + i * (drivePillW + driveGap);
            Rect pill = new(dx, 14f, drivePillW, h - 28f);

            gfx.DrawPill(rt, pill, 12f, new Color4(1f, 1f, 1f, 0.06f), new Color4(1f, 1f, 1f, 0.12f));
            rt.DrawText(d.Name, gfx.TitleFormat, new Rect(pill.X + 10f, pill.Y + 6f, 40f, 20f), whiteBrush, DrawTextOptions.None);
            rt.DrawText(
                string.Create(CultureInfo.InvariantCulture, $"{d.FreeGb:0}G free"),
                gfx.CaptionFormat,
                new Rect(pill.X + 44f, pill.Y + 7f, pill.Width - 52f, 18f),
                mutedBrush,
                DrawTextOptions.Clip);

            float barW = pill.Width - 20f;
            float barY = pill.Y + pill.Height - 16f;
            rt.FillRoundedRectangle(RenderEngine.ToRoundedRect(new Rect(pill.X + 10f, barY, barW, 5f), 2.5f), trackBrush);

            Color4 fillColor = d.UsedRatio > 0.86f
                ? new Color4(0.98f, 0.45f, 0.42f, 0.95f)
                : gfx.AccentColor;
            using var fillBrush = rt.CreateSolidColorBrush(fillColor);
            rt.FillRoundedRectangle(RenderEngine.ToRoundedRect(new Rect(pill.X + 10f, barY, Math.Max(4f, barW * d.UsedRatio), 5f), 2.5f), fillBrush);
        }

        // Right: Quick app launcher pills
        float appsStartX = driveAreaX + _drives.Count * (drivePillW + driveGap) + 8f;
        List<DockAppEntry> apps = ConfigStore.Current.PinnedApps;
        _appHitRects.Clear();

        if (apps.Count == 0)
        {
            return;
        }

        float availW = Math.Max(60f, w - appsStartX - 14f);
        float appGap = 8f;
        float appW = Math.Clamp((availW - appGap * (apps.Count - 1)) / apps.Count, 44f, 68f);

        for (int i = 0; i < apps.Count; i++)
        {
            float ax = appsStartX + i * (appW + appGap);
            if (ax + appW > w - 10f)
            {
                break;
            }

            Rect appRect = new(ax, 14f, appW, h - 28f);
            _appHitRects.Add(appRect);

            gfx.DrawPill(rt, appRect, 12f, new Color4(1f, 1f, 1f, 0.08f), new Color4(1f, 1f, 1f, 0.16f));
            rt.DrawText(apps[i].Glyph, gfx.MonoFormat, new Rect(appRect.X, appRect.Y + 10f, appRect.Width, 24f), whiteBrush, DrawTextOptions.Clip);
            rt.DrawText(apps[i].Label, gfx.CaptionFormat, new Rect(appRect.X + 2f, appRect.Y + 38f, appRect.Width - 4f, 18f), mutedBrush, DrawTextOptions.Clip);
        }
    }

    public bool OnMouseClick(float x, float y, MouseButton button)
    {
        if (button != MouseButton.Left)
        {
            return false;
        }

        List<DockAppEntry> apps = ConfigStore.Current.PinnedApps;
        int count = Math.Min(_appHitRects.Count, apps.Count);
        for (int i = 0; i < count; i++)
        {
            Rect r = _appHitRects[i];
            if (x >= r.X && x <= r.X + r.Width && y >= r.Y && y <= r.Y + r.Height)
            {
                LaunchApp(apps[i]);
                return true;
            }
        }

        return false;
    }

    private static void LaunchApp(DockAppEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Path))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = entry.Path,
                Arguments = entry.Arguments ?? string.Empty,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore invalid/uninstalled launch targets.
        }
    }

    public void OnDrag(float dx, float dy)
    {
    }
}
