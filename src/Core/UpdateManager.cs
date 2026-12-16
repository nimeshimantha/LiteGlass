using System.Diagnostics;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace LiteGlass.Core;

public sealed record UpdateInfo(
    string VersionTag,
    string Summary,
    string DownloadUrl);

/// <summary>
/// Native AOT-safe GitHub Releases updater with a DWM Acrylic desktop toast
/// notification and self-replacing batch script flow.
/// </summary>
public sealed partial class UpdateManager : IDisposable
{
    private const string LatestReleaseUrl = "https://api.github.com/repos/nimeshimantha/LiteGlass/releases/latest";
    private const string ToastWindowClass = "LiteGlassUpdateToastWnd";

    private const int ToastWidth = 376;
    private const int ToastHeight = 164;

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_TOPMOST = 0x00000008;

    private const uint WM_DESTROY = 0x0002;
    private const uint WM_PAINT = 0x000F;
    private const uint WM_ERASEBKGND = 0x0014;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint SPI_GETWORKAREA = 0x0030;
    private const int SW_SHOWNOACTIVATE = 4;
    private const int SW_HIDE = 0;

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_TRANSIENTWINDOW = 3;

    private static readonly HttpClient Http = CreateHttpClient();
    private static UpdateManager? _activeToastOwner;
    private static ushort _classAtom;

    private readonly RenderEngine _renderEngine;
    private readonly Action _requestExit;

    private nint _toastHwnd;
    private ID2D1HwndRenderTarget? _renderTarget;
    private float _dpiScale = 1f;
    private int _pixelW;
    private int _pixelH;
    private bool _toastVisible;
    private bool _disposed;

    private UpdateInfo? _pendingUpdate;
    private string _statusTitle = string.Empty;
    private string _statusBody = string.Empty;
    private bool _isUpdateAvailable;
    private bool _isDownloading;
    private float _downloadProgress;
    private Rect _updateBtnRect;
    private Rect _laterBtnRect;

    public UpdateInfo? PendingUpdate => _pendingUpdate;

    public UpdateManager(RenderEngine renderEngine, Action requestExit)
    {
        _renderEngine = renderEngine;
        _requestExit = requestExit;
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LiteGlass-Updater");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public void ScheduleStartupCheck(nint notifyHwnd, uint updateFoundMsg)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(5000).ConfigureAwait(false);
                UpdateInfo? info = await CheckLatestAsync().ConfigureAwait(false);
                if (info is not null && !_disposed && notifyHwnd != 0)
                {
                    _pendingUpdate = info;
                    PostMessageW(notifyHwnd, updateFoundMsg, 1, 0);
                }
            }
            catch
            {
                // Silent check never interrupts user on network errors.
            }
        });
    }

    public void CheckManually(nint notifyHwnd, uint updateResultMsg)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                UpdateInfo? info = await CheckLatestAsync().ConfigureAwait(false);
                if (_disposed || notifyHwnd == 0) return;

                _pendingUpdate = info;
                PostMessageW(notifyHwnd, updateResultMsg, info is not null ? (nuint)1 : (nuint)2, 0);
            }
            catch
            {
                if (!_disposed && notifyHwnd != 0)
                {
                    PostMessageW(notifyHwnd, updateResultMsg, 3, 0);
                }
            }
        });
    }

    public async Task<UpdateInfo?> CheckLatestAsync()
    {
        using var response = await Http.GetAsync(LatestReleaseUrl).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        await using Stream stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        GitHubReleaseDto? release = await JsonSerializer.DeserializeAsync(
            stream,
            LiteGlassJsonContext.Default.GitHubReleaseDto).ConfigureAwait(false);

        if (release is null || string.IsNullOrWhiteSpace(release.TagName))
        {
            return null;
        }

        if (!IsNewerVersion(release.TagName, ConfigStore.CurrentVersion))
        {
            return null;
        }

        string? exeUrl = null;
        foreach (GitHubAssetDto asset in release.Assets)
        {
            if (asset.Name.Equals("LiteGlass.exe", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(asset.BrowserDownloadUrl))
            {
                exeUrl = asset.BrowserDownloadUrl;
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(exeUrl))
        {
            return null;
        }

        string summary = SummarizeChangelog(release.Body);
        return new UpdateInfo(release.TagName, summary, exeUrl);
    }

    public void ShowAvailableToast()
    {
        if (_pendingUpdate is null) return;
        _isUpdateAvailable = true;
        _isDownloading = false;
        _downloadProgress = 0f;
        _statusTitle = $"LiteGlass {_pendingUpdate.VersionTag} Available";
        _statusBody = _pendingUpdate.Summary;
        ShowToastWindow();
    }

    public void ShowInfoToast(string title, string message)
    {
        _isUpdateAvailable = false;
        _isDownloading = false;
        _statusTitle = title;
        _statusBody = message;
        ShowToastWindow();
    }

    public void HideToast()
    {
        _toastVisible = false;
        if (_toastHwnd != 0)
        {
            ShowWindow(_toastHwnd, SW_HIDE);
        }
    }

    private unsafe void ShowToastWindow()
    {
        if (_disposed) return;

        if (_toastHwnd == 0)
        {
            CreateToastWindow();
        }

        if (_toastHwnd == 0) return;

        RECT workArea = default;
        SystemParametersInfoW(SPI_GETWORKAREA, 0, &workArea, 0);
        int right = workArea.Right > 0 ? workArea.Right : 1920;
        int bottom = workArea.Bottom > 0 ? workArea.Bottom : 1040;
        int margin = (int)MathF.Round(20f * _dpiScale);

        int x = right - _pixelW - margin;
        int y = bottom - _pixelH - margin;

        SetWindowPos(_toastHwnd, 0, x, y, _pixelW, _pixelH, 0x0004 | 0x0010);
        _toastVisible = true;
        ShowWindow(_toastHwnd, SW_SHOWNOACTIVATE);
        InvalidateRect(_toastHwnd, 0, false);
    }

    private void BeginUpdateDownload()
    {
        if (_isDownloading || _pendingUpdate is null) return;
        _isDownloading = true;
        _downloadProgress = 0.05f;
        _statusBody = "Downloading LiteGlass.exe.update...";
        InvalidateRect(_toastHwnd, 0, false);

        string downloadUrl = _pendingUpdate.DownloadUrl;

        _ = Task.Run(async () =>
        {
            try
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    return;
                }

                string updatePath = exePath + ".update";
                using HttpResponseMessage resp = await Http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();

                long? totalBytes = resp.Content.Headers.ContentLength;
                await using (Stream src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                await using (FileStream dst = new(updatePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                {
                    byte[] buffer = new byte[32768];
                    long readTotal = 0;
                    int read;
                    while ((read = await src.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                    {
                        await dst.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                        readTotal += read;
                        if (totalBytes is > 0)
                        {
                            _downloadProgress = Math.Clamp((float)readTotal / totalBytes.Value, 0.05f, 1f);
                            if (_toastHwnd != 0) InvalidateRect(_toastHwnd, 0, false);
                        }
                    }
                }

                LaunchSelfReplaceBatchAndExit(exePath, updatePath);
            }
            catch
            {
                _isDownloading = false;
                _statusTitle = "Update Download Failed";
                _statusBody = "Check your connection or download manually from GitHub Releases.";
                _isUpdateAvailable = false;
                if (_toastHwnd != 0) InvalidateRect(_toastHwnd, 0, false);
            }
        });
    }

    private void LaunchSelfReplaceBatchAndExit(string exePath, string updatePath)
    {
        int pid = Environment.ProcessId;
        string batchPath = Path.Combine(Path.GetTempPath(), "update.cmd");

        string script = $"""
            @echo off
            setlocal
            set "PID={pid}"
            set "SRC={updatePath}"
            set "DST={exePath}"
            :waitloop
            tasklist /FI "PID eq %PID%" 2>NUL | find /I "%PID%" >NUL
            if not errorlevel 1 (
              timeout /t 1 /nobreak >NUL
              goto waitloop
            )
            move /Y "%SRC%" "%DST%" >NUL
            start "" "%DST%"
            del "%~f0"
            """;

        File.WriteAllText(batchPath, script, Encoding.ASCII);

        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c \"{batchPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        });

        _requestExit();
    }

    private static bool IsNewerVersion(string remoteTag, string currentVersion)
    {
        string cleanRemote = remoteTag.Trim().TrimStart('v', 'V');
        int dash = cleanRemote.IndexOf('-');
        if (dash > 0) cleanRemote = cleanRemote[..dash];

        string cleanCurrent = currentVersion.Trim().TrimStart('v', 'V');

        if (Version.TryParse(cleanRemote, out Version? remoteVer) &&
            Version.TryParse(cleanCurrent, out Version? localVer))
        {
            return remoteVer > localVer;
        }

        return false;
    }

    private static string SummarizeChangelog(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return "Includes new glass widgets and performance improvements.";
        }

        var lines = new List<string>(3);
        foreach (string raw in body.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = raw.Trim().TrimStart('#', '-', '*', '•', ' ');
            if (trimmed.Length < 4) continue;
            lines.Add(trimmed);
            if (lines.Count >= 2) break;
        }

        string joined = lines.Count > 0
            ? string.Join(" • ", lines)
            : "Includes new widgets and improvements.";

        return joined.Length > 130 ? joined[..127] + "..." : joined;
    }

    private unsafe void CreateToastWindow()
    {
        EnsureWindowClass();

        _pixelW = ToastWidth;
        _pixelH = ToastHeight;

        _toastHwnd = CreateWindowExW(
            WS_EX_TOOLWINDOW | WS_EX_TOPMOST,
            ToastWindowClass,
            "LiteGlass Update",
            WS_POPUP,
            0, 0, _pixelW, _pixelH,
            0, 0, GetModuleHandleW(null), 0);

        if (_toastHwnd == 0) return;

        _activeToastOwner = this;
        uint dpi = GetDpiForWindow(_toastHwnd);
        _dpiScale = dpi > 0 ? dpi / 96f : 1f;
        _pixelW = (int)MathF.Round(ToastWidth * _dpiScale);
        _pixelH = (int)MathF.Round(ToastHeight * _dpiScale);

        var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(_toastHwnd, ref margins);

        int dark = 1;
        DwmSetWindowAttribute(_toastHwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, &dark, sizeof(int));
        int round = DWMWCP_ROUND;
        DwmSetWindowAttribute(_toastHwnd, DWMWA_WINDOW_CORNER_PREFERENCE, &round, sizeof(int));
        int acrylic = DWMSBT_TRANSIENTWINDOW;
        DwmSetWindowAttribute(_toastHwnd, DWMWA_SYSTEMBACKDROP_TYPE, &acrylic, sizeof(int));
    }

    private void RenderToastFrame()
    {
        if (_disposed || !_toastVisible || _toastHwnd == 0) return;

        if (_renderTarget is null)
        {
            _renderTarget = _renderEngine.CreateWindowRenderTarget(_toastHwnd, _pixelW, _pixelH, _dpiScale * 96f);
        }

        _renderTarget.BeginDraw();
        _renderTarget.Clear(new Color4(0f, 0f, 0f, 0f));

        try
        {
            const float w = ToastWidth;
            const float h = ToastHeight;

            var outer = RenderEngine.ToRoundedRect(new Rect(0.5f, 0.5f, w - 1f, h - 1f), 16f);
            using var bgBrush = _renderTarget.CreateSolidColorBrush(new Color4(0.06f, 0.09f, 0.14f, 0.84f));
            using var borderBrush = _renderTarget.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.22f));
            _renderTarget.FillRoundedRectangle(outer, bgBrush);
            _renderTarget.DrawRoundedRectangle(outer, borderBrush, 1f);

            using var whiteBrush = _renderTarget.CreateSolidColorBrush(new Color4(0.96f, 0.98f, 1f, 0.96f));
            using var mutedBrush = _renderTarget.CreateSolidColorBrush(new Color4(0.76f, 0.83f, 0.92f, 0.80f));
            using var accentBrush = _renderTarget.CreateSolidColorBrush(_renderEngine.AccentColor);

            _renderTarget.DrawText(_statusTitle, _renderEngine.TitleFormat, new Rect(18f, 14f, w - 36f, 22f), accentBrush, DrawTextOptions.Clip);

            using var bodyFmt = _renderEngine.CreateFormat(_renderEngine.TextFontFamily, FontWeight.Normal, 11.5f, TextAlignment.Leading, ParagraphAlignment.Near);
            bodyFmt.WordWrapping = WordWrapping.Wrap;
            _renderTarget.DrawText(_statusBody, bodyFmt, new Rect(18f, 40f, w - 36f, 64f), mutedBrush, DrawTextOptions.Clip);

            if (_isDownloading)
            {
                using var trackBrush = _renderTarget.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.14f));
                _renderTarget.FillRoundedRectangle(RenderEngine.ToRoundedRect(new Rect(18f, h - 42f, w - 36f, 6f), 3f), trackBrush);
                _renderTarget.FillRoundedRectangle(RenderEngine.ToRoundedRect(new Rect(18f, h - 42f, (w - 36f) * _downloadProgress, 6f), 3f), accentBrush);
                _updateBtnRect = default;
                _laterBtnRect = default;
            }
            else if (_isUpdateAvailable)
            {
                _updateBtnRect = new Rect(18f, h - 42f, 118f, 26f);
                _laterBtnRect = new Rect(146f, h - 42f, 84f, 26f);

                _renderEngine.DrawPill(
                    _renderTarget,
                    _updateBtnRect,
                    13f,
                    new Color4(_renderEngine.AccentColor.R, _renderEngine.AccentColor.G, _renderEngine.AccentColor.B, 0.28f),
                    new Color4(_renderEngine.AccentColor.R, _renderEngine.AccentColor.G, _renderEngine.AccentColor.B, 0.65f));
                _renderEngine.DrawPill(_renderTarget, _laterBtnRect, 13f, new Color4(1f, 1f, 1f, 0.08f), new Color4(1f, 1f, 1f, 0.16f));

                using var btnFmt = _renderEngine.CreateFormat(_renderEngine.TextFontFamily, FontWeight.SemiBold, 11.5f, TextAlignment.Center, ParagraphAlignment.Center);
                _renderTarget.DrawText("Update Now", btnFmt, _updateBtnRect, whiteBrush, DrawTextOptions.None);
                _renderTarget.DrawText("Later", btnFmt, _laterBtnRect, mutedBrush, DrawTextOptions.None);
            }
            else
            {
                _updateBtnRect = default;
                _laterBtnRect = new Rect(w - 98f, h - 42f, 80f, 26f);
                _renderEngine.DrawPill(_renderTarget, _laterBtnRect, 13f, new Color4(1f, 1f, 1f, 0.08f), new Color4(1f, 1f, 1f, 0.18f));
                using var btnFmt = _renderEngine.CreateFormat(_renderEngine.TextFontFamily, FontWeight.SemiBold, 11.5f, TextAlignment.Center, ParagraphAlignment.Center);
                _renderTarget.DrawText("Close", btnFmt, _laterBtnRect, whiteBrush, DrawTextOptions.None);
            }
        }
        finally
        {
            var hr = _renderTarget.EndDraw();
            if (hr.Code == unchecked((int)0x8899000C))
            {
                _renderTarget.Dispose();
                _renderTarget = null;
                InvalidateRect(_toastHwnd, 0, false);
            }
        }
    }

    private nint HandleToastMessage(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM_ERASEBKGND:
                return 1;

            case WM_PAINT:
                BeginPaint(hwnd, out PAINTSTRUCT ps);
                RenderToastFrame();
                EndPaint(hwnd, ref ps);
                return 0;

            case WM_LBUTTONDOWN:
                {
                    float lx = (short)(lParam & 0xFFFF) / _dpiScale;
                    float ly = (short)((lParam >> 16) & 0xFFFF) / _dpiScale;

                    if (_isUpdateAvailable && !_isDownloading && Contains(_updateBtnRect, lx, ly))
                    {
                        BeginUpdateDownload();
                        return 0;
                    }

                    if (Contains(_laterBtnRect, lx, ly))
                    {
                        HideToast();
                        return 0;
                    }
                    return 0;
                }

            case WM_DESTROY:
                _toastHwnd = 0;
                return 0;
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private static bool Contains(Rect r, float x, float y) =>
        r.Width > 0 && x >= r.X && x <= r.X + r.Width && y >= r.Y && y <= r.Y + r.Height;

    private static unsafe void EnsureWindowClass()
    {
        if (_classAtom != 0) return;
        fixed (char* clsPtr = ToastWindowClass)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                style = 0x0003,
                lpfnWndProc = &StaticToastWndProc,
                hInstance = GetModuleHandleW(null),
                hCursor = LoadCursorW(0, (nint)32512),
                lpszClassName = clsPtr
            };
            _classAtom = RegisterClassExW(&wc);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint StaticToastWndProc(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        if (_activeToastOwner is not null && _activeToastOwner._toastHwnd == hwnd)
        {
            return _activeToastOwner.HandleToastMessage(hwnd, msg, wParam, lParam);
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _renderTarget?.Dispose();
        _renderTarget = null;
        if (_toastHwnd != 0)
        {
            DestroyWindow(_toastHwnd);
            _toastHwnd = 0;
        }
        if (ReferenceEquals(_activeToastOwner, this))
        {
            _activeToastOwner = null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct PAINTSTRUCT
    {
        public nint hdc;
        public int fErase;
        public RECT rcPaint;
        public int fRestore;
        public int fIncUpdate;
        public fixed byte rgbReserved[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WNDCLASSEXW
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
    private static unsafe partial ushort RegisterClassExW(WNDCLASSEXW* lpWndClass);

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
    private static partial bool PostMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hWnd, int nCmdShow);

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
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SystemParametersInfoW(uint uiAction, uint uiParam, void* pvParam, uint fWinIni);

    [LibraryImport("user32.dll")]
    private static partial nint LoadCursorW(nint hInstance, nint lpCursorName);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmExtendFrameIntoClientArea(nint hwnd, ref MARGINS pMarInset);

    [LibraryImport("dwmapi.dll")]
    private static unsafe partial int DwmSetWindowAttribute(nint hwnd, int dwAttribute, void* pvAttribute, int cbAttribute);
}
