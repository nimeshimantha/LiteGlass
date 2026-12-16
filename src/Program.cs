using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LiteGlass.Core;
using LiteGlass.Providers;
using LiteGlass.Widgets;

namespace LiteGlass;

internal static unsafe partial class Program
{
    private const string MutexName = "LiteGlass_SingleInstance_Mutex";
    private const string TrayWindowClass = "LiteGlassTrayHostWnd";

    private const uint WM_APP = 0x8000;
    private const uint WM_TRAYICON = WM_APP + 1;
    private const uint WM_MEDIA_WAKE = WM_APP + 2;
    private const uint WM_UPDATE_CHECK_DONE = WM_APP + 3;

    private const uint WM_NULL = 0x0000;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_COMMAND = 0x0111;
    private const uint WM_TIMER = 0x0113;
    private const uint WM_DISPLAYCHANGE = 0x007E;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONUP = 0x0205;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;

    private const uint MF_STRING = 0x00000000;
    private const uint MF_SEPARATOR = 0x00000800;
    private const uint MF_CHECKED = 0x00000008;
    private const uint MF_UNCHECKED = 0x00000000;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_RETURNCMD = 0x0100;

    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;

    private const nuint TIMER_TELEMETRY = 1;
    private const nuint TIMER_AUDIO_WATCH = 2;
    private const nuint TIMER_SPECTRUM = 3;

    // Tray menu command IDs
    private const uint CMD_OPEN_GALLERY = 1000;
    private const uint CMD_TOGGLE_BASE = 1100; // 1100..1106 map to ConfigStore.Registry indices
    private const uint CMD_BLUR_ACRYLIC = 1010;
    private const uint CMD_BLUR_MICA = 1011;
    private const uint CMD_BLUR_NONE = 1012;
    private const uint CMD_TOGGLE_LOCK = 1020;
    private const uint CMD_TOGGLE_FULLSCREEN_PAUSE = 1021;
    private const uint CMD_TOGGLE_DESKTOP_DOCK = 1022;
    private const uint CMD_RESET_LAYOUT = 1030;
    private const uint CMD_OPEN_CONFIG = 1031;
    private const uint CMD_CHECK_UPDATES = 1040;
    private const uint CMD_EXIT = 1099;

    // Per-widget customization command IDs
    private const uint WCMD_GLASS_BG = 2001;
    private const uint WCMD_CLICK_THROUGH = 2002;
    private const uint WCMD_PIN_DESKTOP = 2003;
    private const uint WCMD_SCALE_80 = 2010;
    private const uint WCMD_SCALE_90 = 2011;
    private const uint WCMD_SCALE_100 = 2012;
    private const uint WCMD_SCALE_115 = 2013;
    private const uint WCMD_SCALE_130 = 2014;
    private const uint WCMD_SCALE_150 = 2015;
    private const uint WCMD_TOGGLE_ENABLED = 2020;
    private const uint WCMD_OPEN_GALLERY = 2021;

    private static nint _trayHwnd;
    private static nint _trayIcon;
    private static uint _taskbarCreatedMsg;

    private static RenderEngine? _renderEngine;
    private static HardwareTelemetry? _telemetry;
    private static MediaController? _media;
    private static AudioSpectrum? _spectrum;
    private static WidgetGalleryWindow? _gallery;
    private static UpdateManager? _updater;

    private static readonly List<GlassWindow> Windows = new(8);
    private static readonly Dictionary<string, GlassWindow> WindowsById = new(StringComparer.Ordinal);
    private static GlassWindow? _mediaWindow;

    private static bool _spectrumTimerActive;
    private static bool _pausedForFullscreen;
    private static double _lastTickSeconds = Environment.TickCount64 / 1000.0;

    [STAThread]
    private static int Main()
    {
        using var singleInstance = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            return 0;
        }

        int screenW = Math.Max(800, GetSystemMetrics(SM_CXSCREEN));
        int screenH = Math.Max(600, GetSystemMetrics(SM_CYSCREEN));
        ConfigStore.Load(screenW, screenH);

        _renderEngine = new RenderEngine();
        _telemetry = new HardwareTelemetry();
        _media = new MediaController();
        _spectrum = new AudioSpectrum();

        _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");
        _trayHwnd = CreateTrayHostWindow();
        if (_trayHwnd == 0)
        {
            return 1;
        }

        _trayIcon = CreateGlassTrayIcon();
        AddTrayIcon();

        InitializeWidgets();

        _gallery = new WidgetGalleryWindow(
            _renderEngine,
            onToggleWidget: SetWidgetEnabled,
            onCustomizeWidget: ShowWidgetCustomizationMenu);

        _updater = new UpdateManager(_renderEngine, () => PostQuitMessage(0));
        _updater.ScheduleStartupCheck(_trayHwnd, WM_UPDATE_CHECK_DONE);

        _media.Changed += () =>
        {
            if (_trayHwnd != 0)
            {
                PostMessageW(_trayHwnd, WM_MEDIA_WAKE, 0, 0);
            }
        };

        // Event-driven timers: 1000ms telemetry/clock, 200ms audio/SMTC watch; 33ms spectrum starts ONLY when sound plays.
        SetTimer(_trayHwnd, TIMER_TELEMETRY, 1000, 0);
        SetTimer(_trayHwnd, TIMER_AUDIO_WATCH, 200, 0);

        // Initial paint for enabled widgets
        foreach (GlassWindow gw in Windows)
        {
            if (gw.IsVisible)
            {
                gw.Widget.Update(0);
                gw.Invalidate();
            }
        }

        // Trim one-time startup pages (COM/PDH initialization) from the working set.
        SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);

        MSG msg = default;
        while (GetMessageW(out msg, 0, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        Cleanup();
        return (int)msg.wParam;
    }

    private static void InitializeWidgets()
    {
        RegisterWidget(new MondClockWidget());
        RegisterWidget(new EleganceSplitClockWidget());
        RegisterWidget(new RadialArcClockWidget());
        RegisterWidget(new WordClockWidget());
        RegisterWidget(new SystemWidget(_telemetry!));
        _mediaWindow = RegisterWidget(new MediaWidget(_media!, _spectrum!));
        RegisterWidget(new DockWidget());
    }

    private static GlassWindow RegisterWidget(IWidget widget)
    {
        WidgetPlacement placement = ConfigStore.GetPlacement(widget.Id);
        var window = new GlassWindow(_renderEngine!, widget, placement);
        window.PositionCommitted += OnWidgetPositionCommitted;
        window.SettingsRequested += gw => ShowWidgetCustomizationMenu(gw.Widget.Id);
        window.RightClicked += (gw, _, _) => ShowWidgetCustomizationMenu(gw.Widget.Id);
        Windows.Add(window);
        WindowsById[widget.Id] = window;
        return window;
    }

    private static void OnWidgetPositionCommitted(GlassWindow gw)
    {
        if (GetWindowRect(gw.Handle, out RECT rect))
        {
            gw.Placement.X = rect.Left;
            gw.Placement.Y = rect.Top;
            ConfigStore.Save();
        }
    }

    private static void OnTelemetryTimerTick()
    {
        bool fullscreenActive = ConfigStore.Current.AutoPauseFullscreen && DesktopHost.IsFullscreenAppActive();
        if (fullscreenActive != _pausedForFullscreen)
        {
            _pausedForFullscreen = fullscreenActive;
            _spectrum?.SetPaused(fullscreenActive);
            if (fullscreenActive && _spectrumTimerActive)
            {
                KillTimer(_trayHwnd, TIMER_SPECTRUM);
                _spectrumTimerActive = false;
            }
        }

        if (_pausedForFullscreen)
        {
            return;
        }

        double now = Environment.TickCount64 / 1000.0;
        double dt = Math.Max(0.01, now - _lastTickSeconds);
        _lastTickSeconds = now;

        // Only poll system telemetry if SystemWidget is actually enabled
        if (WindowsById.TryGetValue("system", out GlassWindow? sysWin) && sysWin.IsVisible)
        {
            _telemetry?.Poll();
        }

        foreach (GlassWindow gw in Windows)
        {
            if (gw.IsVisible && gw.Widget.Update(dt))
            {
                gw.Invalidate();
            }
        }
    }

    private static void OnAudioWatchTimerTick()
    {
        if (_pausedForFullscreen || _mediaWindow is null || !_mediaWindow.IsVisible)
        {
            if (_spectrumTimerActive)
            {
                KillTimer(_trayHwnd, TIMER_SPECTRUM);
                _spectrumTimerActive = false;
            }
            return;
        }

        bool activeAudio = _spectrum?.IsReceivingAudio ?? false;
        if (activeAudio && !_spectrumTimerActive)
        {
            SetTimer(_trayHwnd, TIMER_SPECTRUM, 33, 0);
            _spectrumTimerActive = true;
        }
        else if (!activeAudio && _spectrumTimerActive)
        {
            KillTimer(_trayHwnd, TIMER_SPECTRUM);
            _spectrumTimerActive = false;
            if (_mediaWindow.Widget.Update(0.033))
            {
                _mediaWindow.Invalidate();
            }
        }
    }

    private static void OnSpectrumTimerTick()
    {
        if (_pausedForFullscreen || _mediaWindow is null || !_mediaWindow.IsVisible)
        {
            return;
        }

        if (_mediaWindow.Widget.Update(0.033))
        {
            _mediaWindow.Invalidate();
        }
    }

    private static void ShowTrayContextMenu()
    {
        nint menu = CreatePopupMenu();
        if (menu == 0) return;

        try
        {
            AppConfig cfg = ConfigStore.Current;

            AppendMenuW(menu, MF_STRING, CMD_OPEN_GALLERY, "Add Widgets (Gallery)...");
            AppendMenuW(menu, MF_SEPARATOR, 0, null);

            for (int i = 0; i < ConfigStore.Registry.Count; i++)
            {
                WidgetDescriptor d = ConfigStore.Registry[i];
                bool enabled = WindowsById.TryGetValue(d.Id, out GlassWindow? gw) && gw.IsVisible;
                AppendMenuW(menu, MF_STRING | (enabled ? MF_CHECKED : MF_UNCHECKED), CMD_TOGGLE_BASE + (uint)i, d.Title);
            }

            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, MF_STRING | (cfg.GlassStyle.Equals("Acrylic", StringComparison.OrdinalIgnoreCase) ? MF_CHECKED : MF_UNCHECKED), CMD_BLUR_ACRYLIC, "Blur: Acrylic");
            AppendMenuW(menu, MF_STRING | (cfg.GlassStyle.Equals("Mica", StringComparison.OrdinalIgnoreCase) ? MF_CHECKED : MF_UNCHECKED), CMD_BLUR_MICA, "Blur: Mica");
            AppendMenuW(menu, MF_STRING | (cfg.GlassStyle.Equals("None", StringComparison.OrdinalIgnoreCase) ? MF_CHECKED : MF_UNCHECKED), CMD_BLUR_NONE, "Blur: Clear Glass");
            AppendMenuW(menu, MF_SEPARATOR, 0, null);

            AppendMenuW(menu, MF_STRING | (cfg.Locked ? MF_CHECKED : MF_UNCHECKED), CMD_TOGGLE_LOCK, "Lock Widget Positions");
            AppendMenuW(menu, MF_STRING | (cfg.AutoPauseFullscreen ? MF_CHECKED : MF_UNCHECKED), CMD_TOGGLE_FULLSCREEN_PAUSE, "Auto-Pause in Fullscreen");
            AppendMenuW(menu, MF_STRING | (cfg.PinToDesktop ? MF_CHECKED : MF_UNCHECKED), CMD_TOGGLE_DESKTOP_DOCK, "Pin to Desktop Layer (Win+D)");
            AppendMenuW(menu, MF_STRING, CMD_RESET_LAYOUT, "Reset Default Layout");
            AppendMenuW(menu, MF_STRING, CMD_OPEN_CONFIG, "Open liteglass.config.json");
            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, MF_STRING, CMD_CHECK_UPDATES, "Check for Updates");
            AppendMenuW(menu, MF_STRING, CMD_EXIT, "Exit LiteGlass");

            GetCursorPos(out POINT pt);
            SetForegroundWindow(_trayHwnd);

            uint cmd = TrackPopupMenu(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD, pt.X, pt.Y, 0, _trayHwnd, 0);
            PostMessageW(_trayHwnd, WM_NULL, 0, 0);

            if (cmd != 0)
            {
                HandleMenuCommand(cmd);
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private static void ShowWidgetCustomizationMenu(string widgetId)
    {
        if (!WindowsById.TryGetValue(widgetId, out GlassWindow? gw))
        {
            return;
        }

        nint menu = CreatePopupMenu();
        if (menu == 0) return;

        try
        {
            WidgetPlacement p = gw.Placement;
            int scalePct = (int)MathF.Round(p.Scale * 100f);

            AppendMenuW(menu, MF_STRING | (p.GlassBackground ? MF_CHECKED : MF_UNCHECKED), WCMD_GLASS_BG, "Glass Background");
            AppendMenuW(menu, MF_STRING | (p.ClickThrough ? MF_CHECKED : MF_UNCHECKED), WCMD_CLICK_THROUGH, "Click-Through (Ghost Mode)");
            AppendMenuW(menu, MF_STRING | (p.PinToDesktop ? MF_CHECKED : MF_UNCHECKED), WCMD_PIN_DESKTOP, "Pin to Desktop (Win+D)");
            AppendMenuW(menu, MF_SEPARATOR, 0, null);

            AppendMenuW(menu, MF_STRING | (scalePct == 80 ? MF_CHECKED : MF_UNCHECKED), WCMD_SCALE_80, "Scale: 80%");
            AppendMenuW(menu, MF_STRING | (scalePct == 90 ? MF_CHECKED : MF_UNCHECKED), WCMD_SCALE_90, "Scale: 90%");
            AppendMenuW(menu, MF_STRING | (scalePct == 100 ? MF_CHECKED : MF_UNCHECKED), WCMD_SCALE_100, "Scale: 100%");
            AppendMenuW(menu, MF_STRING | (scalePct == 115 ? MF_CHECKED : MF_UNCHECKED), WCMD_SCALE_115, "Scale: 115%");
            AppendMenuW(menu, MF_STRING | (scalePct == 130 ? MF_CHECKED : MF_UNCHECKED), WCMD_SCALE_130, "Scale: 130%");
            AppendMenuW(menu, MF_STRING | (scalePct == 150 ? MF_CHECKED : MF_UNCHECKED), WCMD_SCALE_150, "Scale: 150%");
            AppendMenuW(menu, MF_SEPARATOR, 0, null);

            AppendMenuW(menu, MF_STRING, WCMD_TOGGLE_ENABLED, p.Enabled ? "Remove Widget" : "Add to Desktop");
            AppendMenuW(menu, MF_STRING, WCMD_OPEN_GALLERY, "Add Widgets (Gallery)...");

            GetCursorPos(out POINT pt);
            SetForegroundWindow(_trayHwnd);

            uint cmd = TrackPopupMenu(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD, pt.X, pt.Y, 0, _trayHwnd, 0);
            PostMessageW(_trayHwnd, WM_NULL, 0, 0);

            switch (cmd)
            {
                case WCMD_GLASS_BG:
                    p.GlassBackground = !p.GlassBackground;
                    gw.ApplyPreferences();
                    ConfigStore.Save();
                    break;

                case WCMD_CLICK_THROUGH:
                    p.ClickThrough = !p.ClickThrough;
                    gw.ApplyPreferences();
                    ConfigStore.Save();
                    break;

                case WCMD_PIN_DESKTOP:
                    p.PinToDesktop = !p.PinToDesktop;
                    gw.ApplyPreferences();
                    ConfigStore.Save();
                    break;

                case WCMD_SCALE_80: SetWidgetScale(gw, 0.80f); break;
                case WCMD_SCALE_90: SetWidgetScale(gw, 0.90f); break;
                case WCMD_SCALE_100: SetWidgetScale(gw, 1.00f); break;
                case WCMD_SCALE_115: SetWidgetScale(gw, 1.15f); break;
                case WCMD_SCALE_130: SetWidgetScale(gw, 1.30f); break;
                case WCMD_SCALE_150: SetWidgetScale(gw, 1.50f); break;

                case WCMD_TOGGLE_ENABLED:
                    bool next = !p.Enabled;
                    p.Enabled = next;
                    ConfigStore.Save();
                    SetWidgetEnabled(widgetId, next);
                    _gallery?.Invalidate();
                    break;

                case WCMD_OPEN_GALLERY:
                    _gallery?.Show();
                    break;
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private static void SetWidgetScale(GlassWindow gw, float scale)
    {
        gw.Placement.Scale = Math.Clamp(scale, 0.80f, 1.50f);
        gw.ApplyPreferences();
        ConfigStore.Save();
    }

    private static void HandleMenuCommand(uint cmd)
    {
        AppConfig cfg = ConfigStore.Current;

        if (cmd >= CMD_TOGGLE_BASE && cmd < CMD_TOGGLE_BASE + (uint)ConfigStore.Registry.Count)
        {
            WidgetDescriptor d = ConfigStore.Registry[(int)(cmd - CMD_TOGGLE_BASE)];
            WidgetPlacement p = ConfigStore.GetPlacement(d.Id);
            bool next = !p.Enabled;
            p.Enabled = next;
            ConfigStore.Save();
            SetWidgetEnabled(d.Id, next);
            _gallery?.Invalidate();
            return;
        }

        switch (cmd)
        {
            case CMD_OPEN_GALLERY:
                _gallery?.Show();
                break;

            case CMD_BLUR_ACRYLIC:
                SetBlurMode("Acrylic");
                break;
            case CMD_BLUR_MICA:
                SetBlurMode("Mica");
                break;
            case CMD_BLUR_NONE:
                SetBlurMode("None");
                break;

            case CMD_TOGGLE_LOCK:
                cfg.Locked = !cfg.Locked;
                ConfigStore.Save();
                foreach (GlassWindow gw in Windows)
                {
                    if (gw.IsVisible) gw.Invalidate();
                }
                break;

            case CMD_TOGGLE_FULLSCREEN_PAUSE:
                cfg.AutoPauseFullscreen = !cfg.AutoPauseFullscreen;
                if (!cfg.AutoPauseFullscreen && _pausedForFullscreen)
                {
                    _pausedForFullscreen = false;
                    _spectrum?.SetPaused(false);
                }
                ConfigStore.Save();
                break;

            case CMD_TOGGLE_DESKTOP_DOCK:
                cfg.PinToDesktop = !cfg.PinToDesktop;
                foreach (GlassWindow gw in Windows)
                {
                    gw.ApplyPreferences();
                }
                ConfigStore.Save();
                break;

            case CMD_RESET_LAYOUT:
                ResetWidgetLayout();
                break;

            case CMD_OPEN_CONFIG:
                ConfigStore.Save();
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = ConfigStore.ConfigPath,
                        UseShellExecute = true
                    });
                }
                catch { }
                break;

            case CMD_CHECK_UPDATES:
                _updater?.CheckManually(_trayHwnd, WM_UPDATE_CHECK_DONE);
                break;

            case CMD_EXIT:
                PostQuitMessage(0);
                break;
        }
    }

    private static void SetWidgetEnabled(string id, bool enabled)
    {
        if (!WindowsById.TryGetValue(id, out GlassWindow? gw))
        {
            return;
        }

        gw.Placement.Enabled = enabled;
        gw.SetVisible(enabled);
        if (enabled)
        {
            if (id == "system")
            {
                _telemetry?.Poll();
            }
            gw.ApplyPreferences();
            gw.Widget.Update(0);
            gw.Invalidate();
        }
    }

    private static void SetBlurMode(string mode)
    {
        ConfigStore.Current.GlassStyle = mode;
        ConfigStore.Save();
        foreach (GlassWindow gw in Windows)
        {
            gw.ApplyPreferences();
        }
    }

    private static void ResetWidgetLayout()
    {
        int screenW = Math.Max(800, GetSystemMetrics(SM_CXSCREEN));
        int screenH = Math.Max(600, GetSystemMetrics(SM_CYSCREEN));
        ConfigStore.ResetPositions(screenW, screenH);

        foreach (GlassWindow gw in Windows)
        {
            WidgetPlacement p = ConfigStore.GetPlacement(gw.Widget.Id);
            gw.MoveTo(p.X, p.Y, p.Width, p.Height);
            gw.ApplyPreferences();
        }
    }

    private static nint CreateTrayHostWindow()
    {
        fixed (char* clsPtr = TrayWindowClass)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &TrayWndProc,
                hInstance = GetModuleHandleW(null),
                lpszClassName = clsPtr
            };
            RegisterClassExW(&wc);
        }

        return CreateWindowExW(
            0,
            TrayWindowClass,
            "LiteGlassTrayHost",
            0,
            0, 0, 0, 0,
            0, 0, GetModuleHandleW(null), 0);
    }

    private static void AddTrayIcon()
    {
        var nid = new NOTIFYICONDATAW
        {
            cbSize = (uint)sizeof(NOTIFYICONDATAW),
            hWnd = _trayHwnd,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_TRAYICON,
            hIcon = _trayIcon
        };

        const string tip = "LiteGlass - Desktop Glass Widgets";
        for (int i = 0; i < tip.Length && i < 127; i++)
        {
            nid.szTip[i] = tip[i];
        }

        Shell_NotifyIconW(NIM_ADD, &nid);
    }

    private static void RemoveTrayIcon()
    {
        if (_trayHwnd == 0) return;
        var nid = new NOTIFYICONDATAW
        {
            cbSize = (uint)sizeof(NOTIFYICONDATAW),
            hWnd = _trayHwnd,
            uID = 1
        };
        Shell_NotifyIconW(NIM_DELETE, &nid);
    }

    private static nint CreateGlassTrayIcon()
    {
        const int size = 16;
        uint* pixels = stackalloc uint[size * size];

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                bool border = x == 1 || x == size - 2 || y == 1 || y == size - 2;
                bool outer = x == 0 || x == size - 1 || y == 0 || y == size - 1;
                if (outer)
                {
                    pixels[y * size + x] = 0x00000000;
                }
                else if (border)
                {
                    pixels[y * size + x] = 0xE69ED8FF;
                }
                else
                {
                    bool highlight = y <= 5 && x <= 10;
                    pixels[y * size + x] = highlight ? 0xCC7CC4FA : 0xB82D6594;
                }
            }
        }

        nint colorBmp = CreateBitmap(size, size, 1, 32, pixels);
        nint maskBmp = CreateBitmap(size, size, 1, 1, null);
        if (colorBmp == 0 || maskBmp == 0)
        {
            if (colorBmp != 0) DeleteObject(colorBmp);
            if (maskBmp != 0) DeleteObject(maskBmp);
            return LoadIconW(0, (nint)32512);
        }

        var info = new ICONINFO
        {
            fIcon = 1,
            hbmMask = maskBmp,
            hbmColor = colorBmp
        };
        nint icon = CreateIconIndirect(&info);

        DeleteObject(colorBmp);
        DeleteObject(maskBmp);

        return icon != 0 ? icon : LoadIconW(0, (nint)32512);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint TrayWndProc(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        if (_taskbarCreatedMsg != 0 && msg == _taskbarCreatedMsg)
        {
            AddTrayIcon();
            foreach (GlassWindow gw in Windows)
            {
                gw.ApplyPreferences();
            }
            return 0;
        }

        switch (msg)
        {
            case WM_TIMER:
                if (wParam == TIMER_TELEMETRY) OnTelemetryTimerTick();
                else if (wParam == TIMER_AUDIO_WATCH) OnAudioWatchTimerTick();
                else if (wParam == TIMER_SPECTRUM) OnSpectrumTimerTick();
                return 0;

            case WM_MEDIA_WAKE:
                if (!_pausedForFullscreen && _mediaWindow is not null && _mediaWindow.IsVisible)
                {
                    if (_mediaWindow.Widget.Update(0))
                    {
                        _mediaWindow.Invalidate();
                    }
                }
                return 0;

            case WM_UPDATE_CHECK_DONE:
                if (wParam == 1)
                {
                    _updater?.ShowAvailableToast();
                }
                else if (wParam == 2)
                {
                    _updater?.ShowInfoToast("LiteGlass is Up to Date", $"You are running the latest version (v{ConfigStore.CurrentVersion}).");
                }
                else if (wParam == 3)
                {
                    _updater?.ShowInfoToast("Update Check Failed", "Could not reach GitHub Releases. Please try again later.");
                }
                return 0;

            case WM_TRAYICON:
                uint mouseMsg = (uint)(lParam & 0xFFFF);
                if (mouseMsg == WM_RBUTTONUP)
                {
                    ShowTrayContextMenu();
                }
                else if (mouseMsg == WM_LBUTTONDBLCLK)
                {
                    _gallery?.Show();
                }
                return 0;

            case WM_DISPLAYCHANGE:
                foreach (GlassWindow gw in Windows)
                {
                    gw.ApplyPreferences();
                }
                return 0;

            case WM_COMMAND:
                HandleMenuCommand((uint)(wParam & 0xFFFF));
                return 0;

            case WM_DESTROY:
                PostQuitMessage(0);
                return 0;
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private static void Cleanup()
    {
        if (_trayHwnd != 0)
        {
            KillTimer(_trayHwnd, TIMER_TELEMETRY);
            KillTimer(_trayHwnd, TIMER_AUDIO_WATCH);
            if (_spectrumTimerActive) KillTimer(_trayHwnd, TIMER_SPECTRUM);
        }

        RemoveTrayIcon();

        _updater?.Dispose();
        _gallery?.Dispose();

        foreach (GlassWindow gw in Windows)
        {
            gw.Dispose();
        }
        Windows.Clear();
        WindowsById.Clear();

        _spectrum?.Dispose();
        _media?.Dispose();
        _telemetry?.Dispose();
        _renderEngine?.Dispose();

        if (_trayIcon != 0)
        {
            DestroyIcon(_trayIcon);
            _trayIcon = 0;
        }

        if (_trayHwnd != 0)
        {
            DestroyWindow(_trayHwnd);
            _trayHwnd = 0;
        }

        ConfigStore.Save();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nuint wParam;
        public nint lParam;
        public uint time;
        public POINT pt;
        public uint lPrivate;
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
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        public fixed char szTip[128];
        public uint dwState;
        public uint dwStateMask;
        public fixed char szInfo[256];
        public uint uTimeoutOrVersion;
        public fixed char szInfoTitle[64];
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public int fIcon;
        public uint xHotspot;
        public uint yHotspot;
        public nint hbmMask;
        public nint hbmColor;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? lpModuleName);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessWorkingSetSize(nint hProcess, nint dwMinimumWorkingSetSize, nint dwMaximumWorkingSetSize);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial ushort RegisterClassExW(WNDCLASSEXW* lpWndClass);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight, nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint hWnd);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial int GetMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TranslateMessage(ref MSG lpMsg);

    [LibraryImport("user32.dll")]
    private static partial nint DispatchMessageW(ref MSG lpMsg);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial void PostQuitMessage(int nExitCode);

    [LibraryImport("user32.dll")]
    private static partial nuint SetTimer(nint hWnd, nuint nIDEvent, uint uElapse, nint lpTimerFunc);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool KillTimer(nint hWnd, nuint uIDEvent);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessageW(string lpString);

    [LibraryImport("user32.dll")]
    private static partial nint CreatePopupMenu();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyMenu(nint hMenu);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AppendMenuW(nint hMenu, uint uFlags, nuint uIDNewItem, string? lpNewItem);

    [LibraryImport("user32.dll")]
    private static partial uint TrackPopupMenu(nint hMenu, uint uFlags, int x, int y, int nReserved, nint hWnd, nint prcRect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out POINT lpPoint);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint hWnd, out RECT lpRect);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int nIndex);

    [LibraryImport("user32.dll")]
    private static partial nint LoadIconW(nint hInstance, nint lpIconName);

    [LibraryImport("user32.dll")]
    private static partial nint CreateIconIndirect(ICONINFO* piconinfo);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint hIcon);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, void* lpBits);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint ho);

    [LibraryImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Shell_NotifyIconW(uint dwMessage, NOTIFYICONDATAW* lpData);
}
