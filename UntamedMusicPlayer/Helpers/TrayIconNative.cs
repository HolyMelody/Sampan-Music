using System.Runtime.InteropServices;
using System.Text;

namespace UntamedMusicPlayer.Helpers;

/// <summary>
/// 托盘图标用的 Win32 调用：从 exe 资源取图标（取不到走 Shell 图标缓存），
/// 以及托盘右键用的原生弹出菜单。
/// </summary>
internal static partial class TrayIconNative
{
    internal const uint SHGFI_ICON = 0x000000100;
    internal const uint SHGFI_SMALLICON = 0x000000001;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct SHFILEINFO
    {
        internal nint hIcon;
        internal int iIcon;
        internal uint dwAttributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        internal string szDisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        internal string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern uint ExtractIconEx(
        string file,
        int index,
        out nint largeIcon,
        out nint smallIcon,
        uint count
    );

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    internal static extern nint SHGetFileInfo(
        string path,
        uint fileAttributes,
        ref SHFILEINFO fileInfo,
        uint fileInfoSize,
        uint flags
    );

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DestroyIcon(nint icon);

    // ---- 托盘右键菜单（原生弹出菜单）----

    internal const uint MF_STRING = 0x00000000;
    internal const uint MF_SEPARATOR = 0x00000800;
    internal const uint TPM_RIGHTBUTTON = 0x0002;
    internal const uint TPM_RETURNCMD = 0x0100;
    internal const uint WM_NULL = 0x0000;

    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT
    {
        internal int X;
        internal int Y;
    }

    internal delegate bool EnumWindowsProc(nint hWnd, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    internal static extern nint CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AppendMenu(
        nint hMenu,
        uint uFlags,
        nuint uIDNewItem,
        string? lpNewItem
    );

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DestroyMenu(nint hMenu);

    [DllImport("user32.dll")]
    internal static extern int TrackPopupMenuEx(
        nint hMenu,
        uint uFlags,
        int x,
        int y,
        nint hwnd,
        nint lptpm
    );

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool PostMessage(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int GetClassName(nint hWnd, StringBuilder sb, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int GetWindowText(nint hWnd, StringBuilder sb, int maxCount);

    /// <summary>
    /// 找出 WinUIEx.TrayIcon 自己创建的那个隐藏窗口（标题 "WinUI Desktop"、从不显示）。
    /// 托盘回调消息就是发到这个窗口的，弹出菜单用它当 owner，失焦收起才正常。
    /// </summary>
    internal static nint FindTrayWindow(nint excludeHandle)
    {
        var pid = (uint)Environment.ProcessId;
        nint found = nint.Zero;
        _ = EnumWindows(
            (hWnd, lParam) =>
            {
                if (hWnd == excludeHandle)
                {
                    return true;
                }
                _ = GetWindowThreadProcessId(hWnd, out var winPid);
                if (winPid != pid || IsWindowVisible(hWnd))
                {
                    return true;
                }
                var cls = new StringBuilder(64);
                if (GetClassName(hWnd, cls, cls.Capacity) == 0 || cls.ToString() != "WinUIDesktopWin32WindowClass")
                {
                    return true;
                }
                var title = new StringBuilder(64);
                _ = GetWindowText(hWnd, title, title.Capacity);
                if (title.ToString() != "WinUI Desktop")
                {
                    return true;
                }
                found = hWnd;
                return false;
            },
            nint.Zero
        );
        return found;
    }
}
