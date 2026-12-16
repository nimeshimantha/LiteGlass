using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LiteGlass.Widgets;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace LiteGlass.Core;

/// <summary>
/// Raw Win32 composited window host with DWM Acrylic/Mica backdrop blur,
/// Per-Monitor DPI awareness, per-widget scaling, click-through ghost mode,
/// Edit Mode gear badge, and event-driven Direct2D painting.
/// </summary>
public sealed unsafe partial class GlassWindow : IDisposable
{
    private const string WindowClassName = "LiteGlassWidgetWnd";

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_TRANSPARENT = 0x00000020;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const int GWL_EXSTYLE = -20;

    private const uint WM_DESTROY = 0x0002;
    private const uint WM_SIZE = 0x0005;
    private const uint WM_PAINT = 0x000F;
    private const uint WM_ERASEBKGND = 0x0014;
    private const uint WM_WINDOWPOSCHANGING = 0x0046;
    private const uint WM_NCHITTEST = 0x0084;
    private const uint WM_DPICHANGED = 0x02E0;
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_MBUTTONUP = 0x0208;

    private const nint HTTRANSPARENT = -1;
    private const nint HTCLIENT = 1;

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_NONE = 1;
    private const int DWMSBT_MAINWINDOW = 2;      // Mica
    private const int DWMSBT_TRANSIENTWINDOW = 3; // Acrylic

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const int SW_SHOWNOACTIVATE = 4;
    private const int SW_HIDE = 0;

    private static readonly Dictionary<nint, GlassWindow> WindowMap = new();
    private static ushort _classAtom;

    private readonly RenderEngine _renderEngine;
    private readonly IWidget _widget;
    private ID2D1HwndRenderTarget? _renderTarget;

    private float _dpiScale = 1f;
    private int _pixelWidth;
    private int _pixelHeight;
    private bool _isDragging;
    private bool _dragMoved;
    private int _dragStartScreenX;
    private int _dragStartScreenY;
    private int _winStartX;
    private int _winStartY;
    private bool _isVisible;
    private bool _disposed;

    public nint Handle { get; private set; }
    public IWidget Widget => _widget;
    public WidgetPlacement Placement { get; }
    public bool IsVisible => _isVisible;

    public event Action<GlassWindow, float, float>? RightClicked;
    public event Action<GlassWindow>? SettingsRequested;
    public event Action<GlassWindow>? PositionCommitted;

    public GlassWindow(RenderEngine renderEngine, IWidget widget, WidgetPlacement placement)
    {
        _renderEngine = renderEngine;
        _widget = widget;
        Placement = placement;
        _widget.Placement = placement;

        EnsureWindowClass();

        float scale = Math.Clamp(placement.Scale <= 0f ? 1f : placement.Scale, 0.80f, 1.50f);
        _pixelWidth = Math.Max(80, (int)MathF.Round(placement.Width * scale));
        _pixelHeight = Math.Max(40, (int)MathF.Round(placement.Height * scale));

        uint style = WS_POPUP;
        uint exStyle = WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        if (placement.ClickThrough || ConfigStore.Current.ClickThrough)
        {
            exStyle |= WS_EX_TRANSPARENT;
        }

        Handle = CreateWindowExW(
            exStyle,
            WindowClassName,
            $"LiteGlass.{widget.Id}",
            style,
            placement.X,
            placement.Y,
            _pixelWidth,
            _pixelHeight,
            0,
            0,
            GetModuleHandleW(null),
            0);

        if (Handle == 0)
        {
            throw new InvalidOperationException($"CreateWindowExW failed for widget '{widget.Id}' ({Marshal.GetLastWin32Error()}).");
        }

        WindowMap[Handle] = this;

        uint dpi = GetDpiForWindow(Handle);
        _dpiScale = dpi > 0 ? dpi / 96f : 1f;
        UpdateLogicalBounds(placement.X, placement.Y);

        ApplyPreferences();
        SetVisible(placement.Enabled);
    }

    public void ApplyPreferences()
    {
        if (Handle == 0) return;

        float scale = Math.Clamp(Placement.Scale <= 0f ? 1f : Placement.Scale, 0.80f, 1.50f);
        int targetW = Math.Max(80, (int)MathF.Round(Placement.Width * scale * _dpiScale));
        int targetH = Math.Max(40, (int)MathF.Round(Placement.Height * scale * _dpiScale));
        if (targetW != _pixelWidth || targetH != _pixelHeight)
        {
            _pixelWidth = targetW;
            _pixelHeight = targetH;
            SetWindowPos(Handle, 0, Placement.X, Placement.Y, _pixelWidth, _pixelHeight, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
            _renderTarget?.Resize(new SizeI(_pixelWidth, _pixelHeight));
        }

        UpdateLogicalBounds(Placement.X, Placement.Y);

        bool clickThrough = Placement.ClickThrough || ConfigStore.Current.ClickThrough;
        nint exStyle = GetWindowLongPtrW(Handle, GWL_EXSTYLE);
        nint nextExStyle = clickThrough
            ? exStyle | (nint)WS_EX_TRANSPARENT
            : exStyle & ~(nint)WS_EX_TRANSPARENT;
        if (nextExStyle != exStyle)
        {
            SetWindowLongPtrW(Handle, GWL_EXSTYLE, nextExStyle);
            SetWindowPos(Handle, 0, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }

        ConfigureDwmGlass(Placement.GlassBackground ? ConfigStore.Current.GlassStyle : "None");

        if (Placement.PinToDesktop && ConfigStore.Current.PinToDesktop)
        {
            DesktopHost.AttachToDesktop(Handle);
        }
        else
        {
            DesktopHost.DetachFromDesktop(Handle);
        }

        Invalidate();
    }

    public void ConfigureDwmGlass(string blurMode)
    {
        if (Handle == 0) return;

        var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(Handle, ref margins);

        int darkMode = 1;
        DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, &darkMode, sizeof(int));

        int cornerPref = DWMWCP_ROUND;
        DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, &cornerPref, sizeof(int));

        int backdrop = blurMode.ToUpperInvariant() switch
        {
            "MICA" => DWMSBT_MAINWINDOW,
            "NONE" => DWMSBT_NONE,
            _ => DWMSBT_TRANSIENTWINDOW
        };

        int hr = DwmSetWindowAttribute(Handle, DWMWA_SYSTEMBACKDROP_TYPE, &backdrop, sizeof(int));
        if (hr != 0)
        {
            ApplyWin10AccentBlur(blurMode);
        }

        Invalidate();
    }

    private void ApplyWin10AccentBlur(string blurMode)
    {
        var accent = new ACCENT_POLICY
        {
            AccentState = blurMode.Equals("NONE", StringComparison.OrdinalIgnoreCase) ? 0 : 4,
            AccentFlags = 2,
            GradientColor = 0x26141820
        };

        var data = new WINDOWCOMPOSITIONATTRIBDATA
        {
            Attribute = 19,
            Data = &accent,
            SizeOfData = sizeof(ACCENT_POLICY)
        };

        SetWindowCompositionAttribute(Handle, ref data);
    }

    public void SetVisible(bool visible)
    {
        _isVisible = visible;
        if (Handle == 0) return;

        ShowWindow(Handle, visible ? SW_SHOWNOACTIVATE : SW_HIDE);
        if (visible)
        {
            if (Placement.PinToDesktop && ConfigStore.Current.PinToDesktop)
            {
                DesktopHost.SendToDesktopBottom(Handle);
            }
            Invalidate();
        }
    }

    public void MoveTo(int x, int y, int baseWidth, int baseHeight)
    {
        if (Handle == 0) return;

        Placement.X = x;
        Placement.Y = y;
        Placement.Width = baseWidth;
        Placement.Height = baseHeight;

        float scale = Math.Clamp(Placement.Scale <= 0f ? 1f : Placement.Scale, 0.80f, 1.50f);
        _pixelWidth = Math.Max(80, (int)MathF.Round(baseWidth * scale * _dpiScale));
        _pixelHeight = Math.Max(40, (int)MathF.Round(baseHeight * scale * _dpiScale));

        SetWindowPos(Handle, 0, x, y, _pixelWidth, _pixelHeight, SWP_NOZORDER | SWP_NOACTIVATE);
        UpdateLogicalBounds(x, y);
        _renderTarget?.Resize(new SizeI(_pixelWidth, _pixelHeight));
        Invalidate();
    }

    public void Invalidate()
    {
        if (Handle != 0 && _isVisible)
        {
            InvalidateRect(Handle, 0, false);
        }
    }

    private void UpdateLogicalBounds(int x, int y)
    {
        // Widget always renders in its canonical unscaled DIP size; Direct2D Transform scales it cleanly.
        _widget.Bounds = new Rect(x, y, Placement.Width, Placement.Height);
    }

    private Rect GetGearHitRect() => new(Placement.Width - 26f, 6f, 20f, 20f);

    private void EnsureRenderTarget()
    {
        if (_renderTarget is not null || Handle == 0)
        {
            return;
        }

        float dpi = _dpiScale * 96f;
        _renderTarget = _renderEngine.CreateWindowRenderTarget(Handle, _pixelWidth, _pixelHeight, dpi);
    }

    private void RenderFrame()
    {
        if (_disposed || !_isVisible || Handle == 0)
        {
            return;
        }

        EnsureRenderTarget();
        if (_renderTarget is null)
        {
            return;
        }

        float scale = Math.Clamp(Placement.Scale <= 0f ? 1f : Placement.Scale, 0.80f, 1.50f);
        _renderTarget.BeginDraw();
        _renderTarget.Clear(new Color4(0f, 0f, 0f, 0f));
        _renderTarget.Transform = Matrix3x2.CreateScale(scale);

        try
        {
            _widget.Render(_renderEngine, _renderTarget);

            // Subtle Edit Mode outline + gear button when unlocked
            if (!ConfigStore.Current.Locked && !Placement.ClickThrough && !ConfigStore.Current.ClickThrough)
            {
                Rect gear = GetGearHitRect();
                _renderEngine.DrawPill(
                    _renderTarget,
                    gear,
                    10f,
                    new Color4(0.08f, 0.10f, 0.14f, 0.65f),
                    new Color4(1f, 1f, 1f, 0.28f));

                using var gearBrush = _renderTarget.CreateSolidColorBrush(new Color4(0.95f, 0.97f, 1f, 0.88f));
                _renderTarget.DrawText("⚙", _renderEngine.CaptionFormat, new Rect(gear.X + 3.5f, gear.Y + 1f, gear.Width - 4f, gear.Height - 2f), gearBrush, DrawTextOptions.None);
            }
        }
        finally
        {
            _renderTarget.Transform = Matrix3x2.Identity;
            var hr = _renderTarget.EndDraw();
            if (hr.Code == unchecked((int)0x8899000C))
            {
                _renderTarget.Dispose();
                _renderTarget = null;
                Invalidate();
            }
        }
    }

    private nint HandleMessage(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM_ERASEBKGND:
                return 1;

            case WM_NCHITTEST:
                return (Placement.ClickThrough || ConfigStore.Current.ClickThrough)
                    ? HTTRANSPARENT
                    : HTCLIENT;

            case WM_PAINT:
                BeginPaint(hwnd, out PAINTSTRUCT ps);
                RenderFrame();
                EndPaint(hwnd, ref ps);
                return 0;

            case WM_SIZE:
                _pixelWidth = Math.Max(1, (int)(lParam & 0xFFFF));
                _pixelHeight = Math.Max(1, (int)((lParam >> 16) & 0xFFFF));
                if (GetWindowRect(hwnd, out RECT rect))
                {
                    UpdateLogicalBounds(rect.Left, rect.Top);
                }
                _renderTarget?.Resize(new SizeI(_pixelWidth, _pixelHeight));
                return 0;

            case WM_DPICHANGED:
                uint newDpi = (uint)(wParam & 0xFFFF);
                _dpiScale = newDpi > 0 ? newDpi / 96f : 1f;
                if (_renderTarget is not null)
                {
                    _renderTarget.SetDpi(newDpi, newDpi);
                }
                RECT* suggested = (RECT*)lParam;
                if (suggested != null)
                {
                    Placement.X = suggested->Left;
                    Placement.Y = suggested->Top;
                    ApplyPreferences();
                }
                return 0;

            case WM_WINDOWPOSCHANGING:
                if (Placement.PinToDesktop && ConfigStore.Current.PinToDesktop && !_isDragging)
                {
                    WINDOWPOS* pos = (WINDOWPOS*)lParam;
                    if (pos != null)
                    {
                        pos->hwndInsertAfter = 1; // HWND_BOTTOM
                    }
                }
                return 0;

            case WM_LBUTTONDOWN:
                {
                    float scale = Math.Clamp(Placement.Scale <= 0f ? 1f : Placement.Scale, 0.80f, 1.50f);
                    float lx = (short)(lParam & 0xFFFF) / (_dpiScale * scale);
                    float ly = (short)((lParam >> 16) & 0xFFFF) / (_dpiScale * scale);

                    if (!ConfigStore.Current.Locked)
                    {
                        Rect gear = GetGearHitRect();
                        if (lx >= gear.X && lx <= gear.X + gear.Width && ly >= gear.Y && ly <= gear.Y + gear.Height)
                        {
                            SettingsRequested?.Invoke(this);
                            return 0;
                        }

                        _isDragging = true;
                        _dragMoved = false;
                        GetCursorPos(out POINT pt);
                        _dragStartScreenX = pt.X;
                        _dragStartScreenY = pt.Y;
                        GetWindowRect(hwnd, out RECT wr);
                        _winStartX = wr.Left;
                        _winStartY = wr.Top;
                        SetCapture(hwnd);
                    }
                    else
                    {
                        if (_widget.OnMouseClick(lx, ly, MouseButton.Left))
                        {
                            Invalidate();
                        }
                    }
                    return 0;
                }

            case WM_MOUSEMOVE:
                if (_isDragging)
                {
                    GetCursorPos(out POINT pt);
                    int dx = pt.X - _dragStartScreenX;
                    int dy = pt.Y - _dragStartScreenY;
                    if (Math.Abs(dx) > 3 || Math.Abs(dy) > 3)
                    {
                        _dragMoved = true;
                    }

                    if (_dragMoved)
                    {
                        int newX = _winStartX + dx;
                        int newY = _winStartY + dy;
                        Placement.X = newX;
                        Placement.Y = newY;
                        SetWindowPos(hwnd, 0, newX, newY, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                        UpdateLogicalBounds(newX, newY);
                        _widget.OnDrag(dx, dy);
                    }
                }
                return 0;

            case WM_LBUTTONUP:
                if (_isDragging)
                {
                    _isDragging = false;
                    ReleaseCapture();

                    if (_dragMoved)
                    {
                        if (Placement.PinToDesktop && ConfigStore.Current.PinToDesktop)
                        {
                            DesktopHost.SendToDesktopBottom(hwnd);
                        }
                        PositionCommitted?.Invoke(this);
                    }
                    else
                    {
                        float scale = Math.Clamp(Placement.Scale <= 0f ? 1f : Placement.Scale, 0.80f, 1.50f);
                        float lx = (short)(lParam & 0xFFFF) / (_dpiScale * scale);
                        float ly = (short)((lParam >> 16) & 0xFFFF) / (_dpiScale * scale);
                        if (_widget.OnMouseClick(lx, ly, MouseButton.Left))
                        {
                            Invalidate();
                        }
                    }
                }
                return 0;

            case WM_MBUTTONUP:
                {
                    float scale = Math.Clamp(Placement.Scale <= 0f ? 1f : Placement.Scale, 0.80f, 1.50f);
                    float lx = (short)(lParam & 0xFFFF) / (_dpiScale * scale);
                    float ly = (short)((lParam >> 16) & 0xFFFF) / (_dpiScale * scale);
                    if (_widget.OnMouseClick(lx, ly, MouseButton.Middle))
                    {
                        Invalidate();
                    }
                }
                return 0;

            case WM_RBUTTONUP:
                {
                    float scale = Math.Clamp(Placement.Scale <= 0f ? 1f : Placement.Scale, 0.80f, 1.50f);
                    float lx = (short)(lParam & 0xFFFF) / (_dpiScale * scale);
                    float ly = (short)((lParam >> 16) & 0xFFFF) / (_dpiScale * scale);
                    if (_widget.OnMouseClick(lx, ly, MouseButton.Right))
                    {
                        Invalidate();
                    }
                    else
                    {
                        RightClicked?.Invoke(this, lx, ly);
                    }
                }
                return 0;

            case WM_DESTROY:
                WindowMap.Remove(hwnd);
                return 0;
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private static void EnsureWindowClass()
    {
        if (_classAtom != 0)
        {
            return;
        }

        fixed (char* classNamePtr = WindowClassName)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                style = 0x0003,
                lpfnWndProc = &StaticWndProc,
                hInstance = GetModuleHandleW(null),
                hCursor = LoadCursorW(0, (nint)32512),
                lpszClassName = classNamePtr
            };

            _classAtom = RegisterClassExW(&wc);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint StaticWndProc(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        if (WindowMap.TryGetValue(hwnd, out GlassWindow? window))
        {
            return window.HandleMessage(hwnd, msg, wParam, lParam);
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _renderTarget?.Dispose();
        _renderTarget = null;

        if (Handle != 0)
        {
            WindowMap.Remove(Handle);
            DestroyWindow(Handle);
            Handle = 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public nint hwnd;
        public nint hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }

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

    [StructLayout(LayoutKind.Sequential)]
    private struct ACCENT_POLICY
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWCOMPOSITIONATTRIBDATA
    {
        public int Attribute;
        public void* Data;
        public int SizeOfData;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? lpModuleName);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial ushort RegisterClassExW(WNDCLASSEXW* lpWndClass);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        nint hWndParent,
        nint hMenu,
        nint hInstance,
        nint lpParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint hWnd);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hWnd, int nCmdShow);

    [LibraryImport("user32.dll", SetLastError = true)]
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

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtrW(nint hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);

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

    [LibraryImport("user32.dll")]
    private static partial int SetWindowCompositionAttribute(nint hwnd, ref WINDOWCOMPOSITIONATTRIBDATA data);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmExtendFrameIntoClientArea(nint hwnd, ref MARGINS pMarInset);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hwnd, int dwAttribute, void* pvAttribute, int cbAttribute);
}
