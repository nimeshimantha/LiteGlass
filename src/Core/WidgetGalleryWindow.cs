using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace LiteGlass.Core;

/// <summary>
/// Native Win32 + Direct2D + DWM Acrylic modal gallery window allowing users to
/// browse built-in widgets by category, toggle them onto the desktop, and open
/// per-widget customization options.
/// </summary>
public sealed unsafe partial class WidgetGalleryWindow : IDisposable
{
    private const string WindowClassName = "LiteGlassGalleryWnd";
    private const int LogicalWidth = 680;
    private const int LogicalHeight = 520;

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_TOPMOST = 0x00000008;

    private const uint WM_DESTROY = 0x0002;
    private const uint WM_PAINT = 0x000F;
    private const uint WM_ERASEBKGND = 0x0014;
    private const uint WM_KEYDOWN = 0x0100;
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_MOUSEWHEEL = 0x020A;

    private const int VK_ESCAPE = 0x1B;
    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;
    private const int SW_SHOW = 5;
    private const int SW_HIDE = 0;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_TRANSIENTWINDOW = 3;

    private enum FilterTab
    {
        All,
        Clocks,
        System,
        MediaAndTools
    }

    private readonly record struct CardHit(string WidgetId, Rect CardRect, Rect ToggleRect, Rect GearRect);

    private static WidgetGalleryWindow? _activeInstance;
    private static ushort _classAtom;

    private readonly RenderEngine _renderEngine;
    private readonly Action<string, bool> _onToggleWidget;
    private readonly Action<string> _onCustomizeWidget;

    private readonly List<(FilterTab Tab, string Label, Rect HitRect)> _filterTabs = new(4);
    private readonly List<CardHit> _cardHits = new(8);

    private nint _hwnd;
    private ID2D1HwndRenderTarget? _renderTarget;
    private float _dpiScale = 1f;
    private int _pixelW;
    private int _pixelH;
    private FilterTab _activeFilter = FilterTab.All;
    private float _scrollY;
    private float _maxScrollY;
    private bool _visible;
    private bool _draggingHeader;
    private int _dragStartX;
    private int _dragStartY;
    private int _winStartX;
    private int _winStartY;
    private Rect _closeHitRect;
    private bool _disposed;

    public bool IsVisible => _visible;

    public WidgetGalleryWindow(
        RenderEngine renderEngine,
        Action<string, bool> onToggleWidget,
        Action<string> onCustomizeWidget)
    {
        _renderEngine = renderEngine;
        _onToggleWidget = onToggleWidget;
        _onCustomizeWidget = onCustomizeWidget;
    }

    public void Show()
    {
        if (_disposed) return;

        if (_hwnd == 0)
        {
            CreateGalleryWindow();
        }

        CenterOnScreen();
        _visible = true;
        ShowWindow(_hwnd, SW_SHOW);
        SetForegroundWindow(_hwnd);
        Invalidate();
    }

    public void Hide()
    {
        _visible = false;
        if (_hwnd != 0)
        {
            ShowWindow(_hwnd, SW_HIDE);
        }
    }

    public void Invalidate()
    {
        if (_hwnd != 0 && _visible)
        {
            InvalidateRect(_hwnd, 0, false);
        }
    }

    private void CreateGalleryWindow()
    {
        EnsureWindowClass();

        _pixelW = LogicalWidth;
        _pixelH = LogicalHeight;

        _hwnd = CreateWindowExW(
            WS_EX_TOOLWINDOW | WS_EX_TOPMOST,
            WindowClassName,
            "LiteGlass Widget Gallery",
            WS_POPUP,
            100, 100, _pixelW, _pixelH,
            0, 0, GetModuleHandleW(null), 0);

        if (_hwnd == 0)
        {
            return;
        }

        _activeInstance = this;

        uint dpi = GetDpiForWindow(_hwnd);
        _dpiScale = dpi > 0 ? dpi / 96f : 1f;
        _pixelW = (int)MathF.Round(LogicalWidth * _dpiScale);
        _pixelH = (int)MathF.Round(LogicalHeight * _dpiScale);

        var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(_hwnd, ref margins);

        int dark = 1;
        DwmSetWindowAttribute(_hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, &dark, sizeof(int));
        int round = DWMWCP_ROUND;
        DwmSetWindowAttribute(_hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, &round, sizeof(int));
        int acrylic = DWMSBT_TRANSIENTWINDOW;
        DwmSetWindowAttribute(_hwnd, DWMWA_SYSTEMBACKDROP_TYPE, &acrylic, sizeof(int));
    }

    private void CenterOnScreen()
    {
        if (_hwnd == 0) return;
        int screenW = Math.Max(800, GetSystemMetrics(SM_CXSCREEN));
        int screenH = Math.Max(600, GetSystemMetrics(SM_CYSCREEN));
        int x = (screenW - _pixelW) / 2;
        int y = (screenH - _pixelH) / 2;
        SetWindowPos(_hwnd, 0, x, y, _pixelW, _pixelH, SWP_NOZORDER);
    }

    private void RenderFrame()
    {
        if (_disposed || !_visible || _hwnd == 0) return;

        if (_renderTarget is null)
        {
            _renderTarget = _renderEngine.CreateWindowRenderTarget(_hwnd, _pixelW, _pixelH, _dpiScale * 96f);
        }

        _renderTarget.BeginDraw();
        _renderTarget.Clear(new Color4(0f, 0f, 0f, 0f));

        try
        {
            DrawGallery(_renderTarget);
        }
        finally
        {
            var hr = _renderTarget.EndDraw();
            if (hr.Code == unchecked((int)0x8899000C))
            {
                _renderTarget.Dispose();
                _renderTarget = null;
                Invalidate();
            }
        }
    }

    private void DrawGallery(ID2D1RenderTarget rt)
    {
        const float w = LogicalWidth;
        const float h = LogicalHeight;

        // Outer glass shell
        var outer = RenderEngine.ToRoundedRect(new Rect(0.5f, 0.5f, w - 1f, h - 1f), 20f);
        using var bgBrush = rt.CreateSolidColorBrush(new Color4(0.06f, 0.08f, 0.12f, 0.78f));
        using var borderBrush = rt.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.22f));
        rt.FillRoundedRectangle(outer, bgBrush);
        rt.DrawRoundedRectangle(outer, borderBrush, 1f);

        using var whiteBrush = rt.CreateSolidColorBrush(new Color4(0.96f, 0.98f, 1f, 0.96f));
        using var mutedBrush = rt.CreateSolidColorBrush(new Color4(0.75f, 0.82f, 0.92f, 0.78f));
        using var accentBrush = rt.CreateSolidColorBrush(_renderEngine.AccentColor);
        using var headerFmt = _renderEngine.CreateFormat(_renderEngine.DisplayFontFamily, FontWeight.SemiBold, 19f, TextAlignment.Leading, ParagraphAlignment.Center);
        using var descFmt = _renderEngine.CreateFormat(_renderEngine.TextFontFamily, FontWeight.Normal, 11.5f, TextAlignment.Leading, ParagraphAlignment.Near);
        descFmt.WordWrapping = WordWrapping.Wrap;

        // Header
        rt.DrawText("LiteGlass Widget Gallery", headerFmt, new Rect(24f, 18f, 260f, 30f), whiteBrush, DrawTextOptions.None);
        _renderEngine.DrawPill(
            rt,
            new Rect(270f, 22f, 56f, 22f),
            11f,
            new Color4(_renderEngine.AccentColor.R, _renderEngine.AccentColor.G, _renderEngine.AccentColor.B, 0.22f),
            new Color4(_renderEngine.AccentColor.R, _renderEngine.AccentColor.G, _renderEngine.AccentColor.B, 0.50f));
        rt.DrawText($"v{ConfigStore.CurrentVersion}", _renderEngine.CaptionFormat, new Rect(276f, 23f, 44f, 20f), accentBrush, DrawTextOptions.None);

        // Close button
        _closeHitRect = new Rect(w - 46f, 18f, 28f, 28f);
        _renderEngine.DrawPill(rt, _closeHitRect, 14f, new Color4(1f, 1f, 1f, 0.09f), new Color4(1f, 1f, 1f, 0.16f));
        rt.DrawText("✕", _renderEngine.MonoFormat, _closeHitRect, whiteBrush, DrawTextOptions.None);

        // Category Filter Pills
        _filterTabs.Clear();
        (FilterTab Tab, string Label, float Width)[] tabs =
        [
            (FilterTab.All, "All", 64f),
            (FilterTab.Clocks, "Clocks", 84f),
            (FilterTab.System, "System", 84f),
            (FilterTab.MediaAndTools, "Media & Tools", 122f)
        ];

        float tx = 24f;
        const float ty = 60f;
        foreach (var (tab, label, tw) in tabs)
        {
            bool active = _activeFilter == tab;
            Rect tabRect = new(tx, ty, tw, 28f);
            _filterTabs.Add((tab, label, tabRect));

            Color4 pillBg = active
                ? new Color4(_renderEngine.AccentColor.R, _renderEngine.AccentColor.G, _renderEngine.AccentColor.B, 0.28f)
                : new Color4(1f, 1f, 1f, 0.06f);
            Color4 pillBorder = active
                ? new Color4(_renderEngine.AccentColor.R, _renderEngine.AccentColor.G, _renderEngine.AccentColor.B, 0.65f)
                : new Color4(1f, 1f, 1f, 0.14f);

            _renderEngine.DrawPill(rt, tabRect, 14f, pillBg, pillBorder);
            using var tabFmt = _renderEngine.CreateFormat(_renderEngine.TextFontFamily, FontWeight.SemiBold, 11.5f, TextAlignment.Center, ParagraphAlignment.Center);
            rt.DrawText(label, tabFmt, tabRect, active ? whiteBrush : mutedBrush, DrawTextOptions.None);

            tx += tw + 8f;
        }

        // Divider
        using var divBrush = rt.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.10f));
        rt.DrawLine(new Vector2(24f, 100f), new Vector2(w - 24f, 100f), divBrush, 1f);

        // Scrollable 2-column widget card grid
        _cardHits.Clear();
        List<WidgetDescriptor> items = GetFilteredWidgets();

        const float listTop = 112f;
        const float listBottom = h - 20f;
        const float cardW = 308f;
        const float cardH = 122f;
        const float gapX = 16f;
        const float gapY = 14f;

        int rows = (items.Count + 1) / 2;
        float contentH = rows > 0 ? rows * cardH + (rows - 1) * gapY : 0f;
        _maxScrollY = Math.Max(0f, contentH - (listBottom - listTop));
        _scrollY = Math.Clamp(_scrollY, 0f, _maxScrollY);

        rt.PushAxisAlignedClip(new Rect(18f, listTop - 2f, w - 36f, listBottom - listTop + 4f), AntialiasMode.PerPrimitive);

        for (int i = 0; i < items.Count; i++)
        {
            WidgetDescriptor item = items[i];
            WidgetPlacement placement = ConfigStore.GetPlacement(item.Id);

            int col = i % 2;
            int row = i / 2;
            float cx = 24f + col * (cardW + gapX);
            float cy = listTop + row * (cardH + gapY) - _scrollY;

            if (cy + cardH < listTop || cy > listBottom)
            {
                continue;
            }

            Rect cardRect = new(cx, cy, cardW, cardH);
            Color4 cardBg = placement.Enabled
                ? new Color4(_renderEngine.AccentColor.R, _renderEngine.AccentColor.G, _renderEngine.AccentColor.B, 0.10f)
                : new Color4(1f, 1f, 1f, 0.05f);
            Color4 cardBorder = placement.Enabled
                ? new Color4(_renderEngine.AccentColor.R, _renderEngine.AccentColor.G, _renderEngine.AccentColor.B, 0.38f)
                : new Color4(1f, 1f, 1f, 0.14f);

            _renderEngine.DrawPill(rt, cardRect, 14f, cardBg, cardBorder);

            // Category label
            string catLabel = item.Category switch
            {
                WidgetCategory.Clocks => "CLOCKS",
                WidgetCategory.System => "SYSTEM",
                _ => "MEDIA & TOOLS"
            };
            rt.DrawText(catLabel, _renderEngine.CaptionFormat, new Rect(cx + 14f, cy + 10f, 120f, 16f), mutedBrush, DrawTextOptions.None);

            // NEW badge
            if (item.IsNew)
            {
                Rect newBadge = new(cx + cardW - 56f, cy + 10f, 42f, 17f);
                _renderEngine.DrawPill(
                    rt,
                    newBadge,
                    8.5f,
                    new Color4(0.06f, 0.72f, 0.50f, 0.30f),
                    new Color4(0.18f, 0.88f, 0.62f, 0.75f));
                using var newBrush = rt.CreateSolidColorBrush(new Color4(0.55f, 0.98f, 0.80f, 1f));
                using var newFmt = _renderEngine.CreateFormat(_renderEngine.TextFontFamily, FontWeight.Bold, 9.5f, TextAlignment.Center, ParagraphAlignment.Center);
                rt.DrawText("NEW", newFmt, newBadge, newBrush, DrawTextOptions.None);
            }

            // Title & Description
            rt.DrawText(item.Title, _renderEngine.TitleFormat, new Rect(cx + 14f, cy + 28f, cardW - 28f, 22f), whiteBrush, DrawTextOptions.Clip);
            rt.DrawText(item.Description, descFmt, new Rect(cx + 14f, cy + 50f, cardW - 28f, 34f), mutedBrush, DrawTextOptions.Clip);

            // Toggle button (+ Add to Desktop / Remove)
            Rect toggleRect = new(cx + 14f, cy + cardH - 36f, 136f, 24f);
            Color4 btnBg = placement.Enabled
                ? new Color4(0.95f, 0.36f, 0.38f, 0.22f)
                : new Color4(_renderEngine.AccentColor.R, _renderEngine.AccentColor.G, _renderEngine.AccentColor.B, 0.26f);
            Color4 btnBorder = placement.Enabled
                ? new Color4(0.98f, 0.48f, 0.50f, 0.52f)
                : new Color4(_renderEngine.AccentColor.R, _renderEngine.AccentColor.G, _renderEngine.AccentColor.B, 0.60f);

            _renderEngine.DrawPill(rt, toggleRect, 12f, btnBg, btnBorder);
            using var btnFmt = _renderEngine.CreateFormat(_renderEngine.TextFontFamily, FontWeight.SemiBold, 11f, TextAlignment.Center, ParagraphAlignment.Center);
            rt.DrawText(placement.Enabled ? "Remove" : "+ Add to Desktop", btnFmt, toggleRect, whiteBrush, DrawTextOptions.None);

            // Gear customize button
            Rect gearRect = new(cx + cardW - 42f, cy + cardH - 36f, 28f, 24f);
            _renderEngine.DrawPill(rt, gearRect, 12f, new Color4(1f, 1f, 1f, 0.08f), new Color4(1f, 1f, 1f, 0.16f));
            rt.DrawText("⚙", _renderEngine.MonoFormat, gearRect, whiteBrush, DrawTextOptions.None);

            _cardHits.Add(new CardHit(item.Id, cardRect, toggleRect, gearRect));
        }

        rt.PopAxisAlignedClip();
    }

    private List<WidgetDescriptor> GetFilteredWidgets()
    {
        var list = new List<WidgetDescriptor>(ConfigStore.Registry.Count);
        foreach (WidgetDescriptor d in ConfigStore.Registry)
        {
            if (_activeFilter == FilterTab.All ||
                (_activeFilter == FilterTab.Clocks && d.Category == WidgetCategory.Clocks) ||
                (_activeFilter == FilterTab.System && d.Category == WidgetCategory.System) ||
                (_activeFilter == FilterTab.MediaAndTools && d.Category == WidgetCategory.MediaAndTools))
            {
                list.Add(d);
            }
        }
        return list;
    }

    private nint HandleMessage(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM_ERASEBKGND:
                return 1;

            case WM_PAINT:
                BeginPaint(hwnd, out PAINTSTRUCT ps);
                RenderFrame();
                EndPaint(hwnd, ref ps);
                return 0;

            case WM_KEYDOWN:
                if ((int)wParam == VK_ESCAPE)
                {
                    Hide();
                    return 0;
                }
                break;

            case WM_MOUSEWHEEL:
                {
                    short delta = (short)((wParam >> 16) & 0xFFFF);
                    _scrollY = Math.Clamp(_scrollY - (delta / 120f) * 42f, 0f, _maxScrollY);
                    Invalidate();
                    return 0;
                }

            case WM_LBUTTONDOWN:
                {
                    float lx = (short)(lParam & 0xFFFF) / _dpiScale;
                    float ly = (short)((lParam >> 16) & 0xFFFF) / _dpiScale;

                    if (Contains(_closeHitRect, lx, ly))
                    {
                        Hide();
                        return 0;
                    }

                    foreach (var (tab, _, rect) in _filterTabs)
                    {
                        if (Contains(rect, lx, ly))
                        {
                            _activeFilter = tab;
                            _scrollY = 0f;
                            Invalidate();
                            return 0;
                        }
                    }

                    foreach (CardHit hit in _cardHits)
                    {
                        if (Contains(hit.ToggleRect, lx, ly))
                        {
                            WidgetPlacement p = ConfigStore.GetPlacement(hit.WidgetId);
                            bool next = !p.Enabled;
                            p.Enabled = next;
                            ConfigStore.Save();
                            _onToggleWidget(hit.WidgetId, next);
                            Invalidate();
                            return 0;
                        }

                        if (Contains(hit.GearRect, lx, ly))
                        {
                            _onCustomizeWidget(hit.WidgetId);
                            Invalidate();
                            return 0;
                        }
                    }

                    // Header drag
                    if (ly <= 56f)
                    {
                        _draggingHeader = true;
                        GetCursorPos(out POINT pt);
                        _dragStartX = pt.X;
                        _dragStartY = pt.Y;
                        GetWindowRect(hwnd, out RECT wr);
                        _winStartX = wr.Left;
                        _winStartY = wr.Top;
                        SetCapture(hwnd);
                    }
                    return 0;
                }

            case WM_MOUSEMOVE:
                if (_draggingHeader)
                {
                    GetCursorPos(out POINT pt);
                    SetWindowPos(hwnd, 0, _winStartX + (pt.X - _dragStartX), _winStartY + (pt.Y - _dragStartY), 0, 0, SWP_NOSIZE | SWP_NOZORDER);
                }
                return 0;

            case WM_LBUTTONUP:
                if (_draggingHeader)
                {
                    _draggingHeader = false;
                    ReleaseCapture();
                }
                return 0;

            case WM_RBUTTONUP:
                {
                    float lx = (short)(lParam & 0xFFFF) / _dpiScale;
                    float ly = (short)((lParam >> 16) & 0xFFFF) / _dpiScale;
                    foreach (CardHit hit in _cardHits)
                    {
                        if (Contains(hit.CardRect, lx, ly))
                        {
                            _onCustomizeWidget(hit.WidgetId);
                            Invalidate();
                            return 0;
                        }
                    }
                    return 0;
                }

            case WM_DESTROY:
                _hwnd = 0;
                return 0;
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private static bool Contains(Rect r, float x, float y) =>
        x >= r.X && x <= r.X + r.Width && y >= r.Y && y <= r.Y + r.Height;

    private static void EnsureWindowClass()
    {
        if (_classAtom != 0) return;
        fixed (char* clsPtr = WindowClassName)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                style = 0x0003,
                lpfnWndProc = &StaticWndProc,
                hInstance = GetModuleHandleW(null),
                hCursor = LoadCursorW(0, (nint)32512),
                lpszClassName = clsPtr
            };
            _classAtom = RegisterClassExW(&wc);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint StaticWndProc(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        if (_activeInstance is not null && _activeInstance._hwnd == hwnd)
        {
            return _activeInstance.HandleMessage(hwnd, msg, wParam, lParam);
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _renderTarget?.Dispose();
        _renderTarget = null;
        if (_hwnd != 0)
        {
            DestroyWindow(_hwnd);
            _hwnd = 0;
        }
        if (ReferenceEquals(_activeInstance, this))
        {
            _activeInstance = null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PAINTSTRUCT
    {
        public nint hdc;
        public int fErase;
        public RECT rcPaint;
        public int fRestore;
        public int fIncUpdate;
        public fixed byte rgbReserved[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint> lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public char* lpszMenuName;
        public char* lpszClassName;
        public nint hIconSm;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? lpModuleName);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial ushort RegisterClassExW(WNDCLASSEXW* lpWndClass);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight, nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint hWnd);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hWnd, int nCmdShow);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InvalidateRect(nint hWnd, nint lpRect, [MarshalAs(UnmanagedType.Bool)] bool bErase);

    [LibraryImport("user32.dll")]
    private static partial nint BeginPaint(nint hWnd, out PAINTSTRUCT lpPaint);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EndPaint(nint hWnd, ref PAINTSTRUCT lpPaint);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int nIndex);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint hWnd, out RECT lpRect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out POINT lpPoint);

    [LibraryImport("user32.dll")]
    private static partial nint SetCapture(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReleaseCapture();

    [LibraryImport("user32.dll")]
    private static partial nint LoadCursorW(nint hInstance, nint lpCursorName);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmExtendFrameIntoClientArea(nint hwnd, ref MARGINS pMarInset);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hwnd, int dwAttribute, void* pvAttribute, int cbAttribute);
}
