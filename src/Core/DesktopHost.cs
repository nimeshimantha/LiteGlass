using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace LiteGlass.Core;

/// <summary>
/// Hooks widget windows onto the Windows desktop WorkerW/Progman layer so
/// Win+D (Show Desktop) keeps widgets visible while staying below normal app windows.
/// </summary>
public static partial class DesktopHost
{
    private const uint SMTO_NORMAL = 0x0000;
    private const uint WM_SPAWN_WORKER = 0x052C;
    private const int GWLP_HWNDPARENT = -8;

    private static readonly nint HWND_BOTTOM = 1;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    private static nint _discoveredWorkerW;
    private static nint _progmanHwnd;

    public static nint ResolveDesktopLayer()
    {
        _progmanHwnd = FindWindowW("Progman", null);
        if (_progmanHwnd == 0)
        {
            return 0;
        }

        // Ask Progman to spawn the WorkerW behind desktop icons if not yet present.
        SendMessageTimeoutW(_progmanHwnd, WM_SPAWN_WORKER, 0x0000000D, 0x00000001, SMTO_NORMAL, 1000, out _);

        _discoveredWorkerW = 0;
        unsafe
        {
            EnumWindows(&EnumWindowsCallback, 0);
        }

        if (_discoveredWorkerW == 0)
        {
            // Fallback for Windows 11 24H2+ where WorkerW can be a child of Progman.
            nint childWorker = FindWindowExW(_progmanHwnd, 0, "WorkerW", null);
            _discoveredWorkerW = childWorker != 0 ? childWorker : _progmanHwnd;
        }

        return _discoveredWorkerW;
    }

    public static void AttachToDesktop(nint hwnd)
    {
        if (hwnd == 0)
        {
            return;
        }

        nint desktopLayer = ResolveDesktopLayer();
        if (desktopLayer != 0)
        {
            // Setting owner (GWLP_HWNDPARENT) rather than SetParent keeps top-level
            // DWM Acrylic/Mica composition working while anchoring to the desktop layer
            // so Win+D does not minimize/hide the widgets.
            SetWindowLongPtrW(hwnd, GWLP_HWNDPARENT, desktopLayer);
        }

        SendToDesktopBottom(hwnd);
    }

    public static void DetachFromDesktop(nint hwnd)
    {
        if (hwnd == 0)
        {
            return;
        }

        SetWindowLongPtrW(hwnd, GWLP_HWNDPARENT, 0);
    }

    public static void SendToDesktopBottom(nint hwnd)
    {
        if (hwnd == 0)
        {
            return;
        }

        SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public static bool IsFullscreenAppActive()
    {
        if (SHQueryUserNotificationState(out QUERY_USER_NOTIFICATION_STATE state) != 0)
        {
            return false;
        }

        return state is QUERY_USER_NOTIFICATION_STATE.QUNS_BUSY
            or QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
            or QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int EnumWindowsCallback(nint topHandle, nint lParam)
    {
        nint shellView = FindWindowExW(topHandle, 0, "SHELLDLL_DefView", null);
        if (shellView != 0)
        {
            nint worker = FindWindowExW(0, topHandle, "WorkerW", null);
            if (worker != 0)
            {
                _discoveredWorkerW = worker;
                return 0;
            }

            _discoveredWorkerW = topHandle;
            return 0;
        }

        return 1;
    }

    private enum QUERY_USER_NOTIFICATION_STATE
    {
        QUNS_NOT_PRESENT = 1,
        QUNS_BUSY = 2,
        QUNS_RUNNING_D3D_FULL_SCREEN = 3,
        QUNS_PRESENTATION_MODE = 4,
        QUNS_ACCEPTS_NOTIFICATIONS = 5,
        QUNS_QUIET_TIME = 6,
        QUNS_APP = 7
    }

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowW(string? lpClassName, string? lpWindowName);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowExW(nint hwndParent, nint hwndChildAfter, string? lpszClass, string? lpszWindow);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint SendMessageTimeoutW(
        nint hWnd,
        uint msg,
        nuint wParam,
        nint lParam,
        uint fuFlags,
        uint uTimeout,
        out nuint lpdwResult);

    [LibraryImport("user32.dll")]
    private static unsafe partial int EnumWindows(delegate* unmanaged[Stdcall]<nint, nint, int> lpEnumFunc, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static partial nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [LibraryImport("shell32.dll")]
    private static partial int SHQueryUserNotificationState(out QUERY_USER_NOTIFICATION_STATE pquns);
}
