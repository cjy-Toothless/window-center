using System.Runtime.InteropServices;
using System.Text;

namespace WindowCenter.Probe;

/// <summary>
/// 探针独立声明的 Win32 P/Invoke。刻意不复用被测 App 的 NativeMethods/WindowNative，
/// 使几何期望值来自探针自己的系统查询，而不是 PlacementService 的返回值。
/// </summary>
internal static class ProbeNative
{
    public const uint DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    public const uint DWMWA_CLOAKED = 14;
    public const int GWL_STYLE = -16;
    public const int GWL_EXSTYLE = -20;
    public const long WS_VISIBLE = 0x10000000L;
    public const uint MONITOR_DEFAULTTONEAREST = 2;
    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const int SW_HIDE = 0;
    public const int SW_MINIMIZE = 6;
    public const int SW_SHOWNA = 8;
    public const int SW_RESTORE = 9;
    public const uint WM_CLOSE = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", ExactSpelling = true, SetLastError = true)]
    public static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    public static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute", ExactSpelling = true)]
    public static extern int DwmGetWindowAttributeRect(IntPtr hwnd, uint attribute, out RECT value, uint size);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute", ExactSpelling = true)]
    public static extern int DwmGetWindowAttributeInt(IntPtr hwnd, uint attribute, out int value, uint size);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern IntPtr MonitorFromPoint(POINT point, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorInfoW(IntPtr monitor, ref MONITORINFO info);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint flags);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(IntPtr hWnd, int command);

    [DllImport("user32.dll", EntryPoint = "PostMessageW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostMessageW(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    public static bool TrySetWindowPosition(IntPtr hwnd, int x, int y, out int errorCode)
    {
        if (SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE))
        {
            errorCode = 0;
            return true;
        }

        errorCode = Marshal.GetLastWin32Error();
        return false;
    }

    /// <summary>用探针自己的 GetCursorPos + MonitorFromPoint + GetMonitorInfo 读取鼠标所在工作区。</summary>
    public static CursorContext ReadCursorContext()
    {
        if (!GetCursorPos(out var point))
        {
            throw new ProbeEnvironmentException($"GetCursorPos 失败（Win32 错误 {Marshal.GetLastWin32Error()}）。");
        }

        var monitor = MonitorFromPoint(point, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero)
        {
            throw new ProbeEnvironmentException("MonitorFromPoint 未返回显示器句柄。");
        }

        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(monitor, ref info))
        {
            throw new ProbeEnvironmentException($"GetMonitorInfoW 失败（Win32 错误 {Marshal.GetLastWin32Error()}）。");
        }

        var monitorBounds = new RectI(
            info.rcMonitor.Left,
            info.rcMonitor.Top,
            info.rcMonitor.Right - info.rcMonitor.Left,
            info.rcMonitor.Bottom - info.rcMonitor.Top);
        var workArea = new RectI(
            info.rcWork.Left,
            info.rcWork.Top,
            info.rcWork.Right - info.rcWork.Left,
            info.rcWork.Bottom - info.rcWork.Top);
        if (!workArea.HasArea)
        {
            throw new ProbeEnvironmentException($"鼠标所在显示器的工作区无有效面积：{workArea}。");
        }

        return new CursorContext(
            new PointI(point.X, point.Y),
            monitor.ToInt64(),
            monitorBounds,
            workArea,
            (info.dwFlags & 0x00000001u) != 0);
    }

    public static WindowSnapshot Snapshot(IntPtr hwnd, string label = "window")
    {
        if (hwnd == IntPtr.Zero)
        {
            throw new ProbeEnvironmentException($"{label} 的句柄为空。");
        }

        if (!IsWindow(hwnd))
        {
            throw new ProbeEnvironmentException($"{label} 的窗口句柄 {Hex.Of(hwnd)} 无效或窗口已关闭。");
        }

        if (!GetWindowRect(hwnd, out var outerRaw))
        {
            throw new ProbeEnvironmentException($"GetWindowRect({label}={Hex.Of(hwnd)}) 失败（Win32 错误 {Marshal.GetLastWin32Error()}）。");
        }

        var dwmHr = DwmGetWindowAttributeRect(
            hwnd,
            DWMWA_EXTENDED_FRAME_BOUNDS,
            out var visibleRaw,
            (uint)Marshal.SizeOf<RECT>());
        if (dwmHr != 0)
        {
            throw new ProbeEnvironmentException(
                $"DwmGetWindowAttribute(DWMWA_EXTENDED_FRAME_BOUNDS, {label}={Hex.Of(hwnd)}) 失败，HRESULT=0x{dwmHr:X8}。");
        }

        var outer = new RectI(
            outerRaw.Left,
            outerRaw.Top,
            outerRaw.Right - outerRaw.Left,
            outerRaw.Bottom - outerRaw.Top);
        var visible = new RectI(
            visibleRaw.Left,
            visibleRaw.Top,
            visibleRaw.Right - visibleRaw.Left,
            visibleRaw.Bottom - visibleRaw.Top);
        if (!outer.HasArea || !visible.HasArea)
        {
            throw new ProbeEnvironmentException(
                $"{label}={Hex.Of(hwnd)} 的矩形无有效面积：outer={outer}, visible={visible}。");
        }

        var style = GetWindowLongPtrW(hwnd, GWL_STYLE).ToInt64();
        var exStyle = GetWindowLongPtrW(hwnd, GWL_EXSTYLE).ToInt64();
        GetWindowThreadProcessId(hwnd, out var pid);
        string className;
        try
        {
            var buffer = new StringBuilder(256);
            var length = GetClassNameW(hwnd, buffer, buffer.Capacity);
            className = length > 0 ? buffer.ToString(0, length) : string.Empty;
        }
        catch
        {
            className = string.Empty;
        }

        var cloakedHr = DwmGetWindowAttributeInt(hwnd, DWMWA_CLOAKED, out var cloakedValue, (uint)sizeof(int));
        var isCloaked = cloakedHr == 0 && cloakedValue != 0;

        return new WindowSnapshot(
            hwnd.ToInt64(),
            pid,
            className,
            (style & WS_VISIBLE) != 0,
            IsIconic(hwnd),
            IsZoomed(hwnd),
            isCloaked,
            cloakedHr,
            style,
            exStyle,
            outer,
            visible,
            dwmHr);
    }
}

internal readonly record struct PointI(int X, int Y);

internal sealed record CursorContext(
    PointI Cursor,
    long MonitorHandle,
    RectI MonitorBounds,
    RectI WorkArea,
    bool IsPrimary)
{
    public Dictionary<string, object?> ToJson() => new()
    {
        ["cursorX"] = Cursor.X,
        ["cursorY"] = Cursor.Y,
        ["monitorHandle"] = MonitorHandle,
        ["monitorHandleHex"] = Hex.Of(MonitorHandle),
        ["monitorBounds"] = MonitorBounds.ToJson(),
        ["workArea"] = WorkArea.ToJson(),
        ["isPrimary"] = IsPrimary,
    };
}

internal sealed record WindowSnapshot(
    long Hwnd,
    uint ProcessId,
    string ClassName,
    bool IsVisible,
    bool IsIconic,
    bool IsZoomed,
    bool IsCloaked,
    int CloakedHr,
    long Style,
    long ExStyle,
    RectI Outer,
    RectI Visible,
    int DwmHr)
{
    public Dictionary<string, object?> ToJson() => new()
    {
        ["hwnd"] = Hwnd,
        ["hwndHex"] = Hex.Of(Hwnd),
        ["pid"] = ProcessId,
        ["className"] = ClassName,
        ["isVisible"] = IsVisible,
        ["isIconic"] = IsIconic,
        ["isZoomed"] = IsZoomed,
        ["isCloaked"] = IsCloaked,
        ["cloakedHr"] = $"0x{CloakedHr:X8}",
        ["style"] = Hex.Of(Style),
        ["exStyle"] = Hex.Of(ExStyle),
        ["outerRect"] = Outer.ToJson(),
        ["visibleRect"] = Visible.ToJson(),
        ["dwmHr"] = $"0x{DwmHr:X8}",
    };
}
