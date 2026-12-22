using System.Runtime.InteropServices;
using System.Text;
using WindowCenter.Core;
using static WindowCenter.App.Native.NativeMethods;

namespace WindowCenter.App.Native;

/// <summary>鼠标所在（最近）显示器的物理像素信息。</summary>
public readonly record struct MonitorWorkArea(
    IntPtr MonitorHandle,
    RectInt MonitorBounds,
    RectInt WorkArea,
    bool IsPrimary)
{
    public bool HasValidWorkArea => MonitorHandle != IntPtr.Zero && WorkArea.HasArea;
}

/// <summary>
/// 窗口快照与系统查询。所有方法都不抛出 Win32 异常：查询失败时返回 false、空字符串或空矩形。
/// 除 <see cref="IsTopLevelWindow"/> 等纯查询外，涉及窗口的调用应由 UI 线程发起。
/// </summary>
public static class WindowNative
{
    private static readonly HashSet<string> ShellSurfaceClassNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Start",
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
        "ForegroundStaging",
        "MultitaskingViewFrame",
        "TaskListThumbnailWnd",
        "tooltips_class32",
        "Shell_InputSwitchTopLevelWindow",
        "Shell_InputSwitchWindow",
        "EdgeUiInputTopWndClass",
    };

    private static readonly string[] TaskbarClassNames = ["Shell_TrayWnd", "Shell_SecondaryTrayWnd"];
    private const string NotificationAreaClassName = "TrayNotifyWnd";

    // 仅当进程是 Windows Shell 的界面宿主时才按类名过滤，避免误伤普通 UWP/WinUI 应用窗口。
    private static readonly HashSet<string> ShellHostProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "StartMenuExperienceHost.exe",
        "SearchHost.exe",
        "ShellExperienceHost.exe",
        "ShellHost.exe",
        "LockApp.exe",
    };

    private static readonly HashSet<string> ShellHostWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows.UI.Core.CoreWindow",
        "Windows.UI.Composition.DesktopWindowContentBridge",
        "Xaml_WindowedPopupClass",
    };

    // 进程映像名在同一进程生命周期内不变。低频核对每次都重新打开几百个进程代价很高，
    // 因此按仍然存在的顶层窗口缓存；完整枚举后清掉已消失的句柄，缓存不会随运行增长。
    private static readonly object ProcessNameCacheGate = new();
    private static readonly Dictionary<IntPtr, (int ProcessId, string Name)> ProcessNameCache = new();

    /// <summary>
    /// 枚举当前桌面的全部顶层窗口（含隐藏、最小化、cloaked），返回只含决策字段的描述。
    /// 单个窗口查询失败会被跳过，不影响其余窗口。
    /// </summary>
    public static IReadOnlyList<WindowDescriptor> EnumerateTopLevelWindows()
    {
        var windows = new List<WindowDescriptor>();
        var notificationAreas = ReadNotificationAreaRegions();
        try
        {
            EnumWindowsProc callback = (hwnd, _) =>
            {
                try
                {
                    if (TryDescribeCore(hwnd, notificationAreas, out var descriptor) && descriptor.IsTopLevel)
                    {
                        windows.Add(descriptor);
                    }
                }
                catch
                {
                    // 枚举期间窗口销毁或进程退出：跳过该项，继续枚举。
                }

                return true;
            };

            _ = EnumWindows(callback, IntPtr.Zero);
            GC.KeepAlive(callback);
            TrimProcessNameCache(windows);
        }
        catch
        {
            // 返回已收集的快照；空快照由 AutomaticCenterEngine 的保活逻辑处理。
        }

        return windows;
    }

    /// <summary>
    /// 读取一个窗口的决策描述。句柄无效/窗口已销毁时返回 false。
    /// 不使用窗口标题，不访问剪贴板；进程映像名只保留文件名部分。
    /// </summary>
    public static bool TryDescribe(IntPtr hwnd, out WindowDescriptor descriptor)
        => TryDescribeCore(hwnd, ReadNotificationAreaRegions(), out descriptor);

    private static bool TryDescribeCore(
        IntPtr hwnd,
        IReadOnlyList<NotificationAreaRegion> notificationAreas,
        out WindowDescriptor descriptor)
    {
        descriptor = new WindowDescriptor();
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            if (!IsWindow(hwnd))
            {
                return false;
            }

            _ = GetWindowThreadProcessId(hwnd, out var processId);
            var style = GetWindowLongPtrW(hwnd, GWL_STYLE).ToInt64();
            var exStyle = GetWindowLongPtrW(hwnd, GWL_EXSTYLE).ToInt64();
            var className = GetWindowClassName(hwnd);
            var processName = TryGetCachedProcessImageName(hwnd, processId);

            var outerBounds = default(RectInt);
            if (GetWindowRect(hwnd, out var outer))
            {
                outerBounds = outer.ToRectInt();
            }

            // 可见边界优先使用 DWM 扩展框架边界（不含阴影/不可见调整边框）；
            // DWM 不可用（例如 DWM 关闭）或返回空矩形时回退 GetWindowRect。
            var visibleBounds = outerBounds;
            try
            {
                var hr = DwmGetWindowAttributeRect(
                    hwnd,
                    DWMWA_EXTENDED_FRAME_BOUNDS,
                    out var extendedFrame,
                    (uint)Marshal.SizeOf<RECT>());
                if (hr == 0)
                {
                    var candidate = extendedFrame.ToRectInt();
                    if (candidate.HasArea)
                    {
                        visibleBounds = candidate;
                    }
                }
            }
            catch
            {
                // 保持外矩形回退。
            }

            var isVisible = (style & WS_VISIBLE) != 0;
            var isCloaked = false;
            try
            {
                var hr = DwmGetWindowAttributeInt(hwnd, DWMWA_CLOAKED, out var cloaked, sizeof(int));
                isCloaked = hr == 0 && cloaked != 0;
            }
            catch
            {
                // 无法读取时按未 cloaked 处理。
            }

            var isToolWindow = (exStyle & WS_EX_TOOLWINDOW) != 0;
            var isNoActivate = (exStyle & WS_EX_NOACTIVATE) != 0;
            var isTopMost = (exStyle & WS_EX_TOPMOST) != 0;
            var isAppWindow = (exStyle & WS_EX_APPWINDOW) != 0;
            var hasSystemMenu = (style & WS_SYSMENU) != 0;
            var described = new WindowDescriptor
            {
                Handle = hwnd,
                ProcessId = unchecked((int)processId),
                ProcessName = processName,
                ClassName = className,
                IsTopLevel = (style & WS_CHILD) == 0,
                IsVisible = isVisible,
                IsMinimized = IsIconic(hwnd),
                IsMaximized = IsZoomed(hwnd),
                IsCloaked = isCloaked,
                IsToolWindow = isToolWindow,
                IsNoActivate = isNoActivate,
                IsTopMost = isTopMost,
                IsAppWindow = isAppWindow,
                HasSystemMenu = hasSystemMenu,
                IsOwnProcess = processId == GetCurrentProcessId(),
                IsShellSurface = IsShellSurface(className, processName),
                OuterBounds = outerBounds,
                VisibleBounds = visibleBounds,
            };
            if (notificationAreas.Count > 0 &&
                NotificationAreaPopupDetector.MatchesAny(described, notificationAreas))
            {
                described = described with { IsNotificationAreaPopup = true };
            }

            descriptor = described;
            return true;
        }
        catch
        {
            descriptor = new WindowDescriptor();
            return false;
        }
    }

    /// <summary>当前前台窗口句柄；没有时为 IntPtr.Zero。</summary>
    public static IntPtr GetForegroundWindowHandle()
    {
        try
        {
            return GetForegroundWindow();
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    /// <summary>读取当前前台窗口；前台为空或无效时返回 false。</summary>
    public static bool TryDescribeForegroundWindow(out WindowDescriptor descriptor)
    {
        return TryDescribe(GetForegroundWindowHandle(), out descriptor);
    }

    /// <summary>读取屏幕物理像素点下、不属于本进程的最上层可见窗口（不处理拾取器遮罩）。</summary>
    public static bool TryGetWindowUnderPoint(PointInt point, out WindowDescriptor descriptor)
        => TryGetWindowUnderPoint(point, IntPtr.Zero, out descriptor);

    /// <summary>
    /// 读取屏幕物理像素点下、不属于本进程的最上层可见窗口，供“点选窗口加入排除”使用。
    /// 可选的 maskWindow（点选拾取器的全屏遮罩）在查询瞬间会临时挖去包含该点的 1×1 像素区域，
    /// 让 WindowFromPoint 返回真实会被点击的窗口：分层窗口的逐像素透明、窗口 Region、禁用状态都由系统判定。
    /// 查询结束立即 SetWindowRgn(NULL) 恢复原窗形，不改变激活或 Z 序。
    /// 随后从 WindowFromPoint 命中窗口开始沿 Z 序 (GetWindow GW_HWNDNEXT) 向下查找，跳过本进程窗口
    /// （描边、提示面板等）、不可见、cloaked、点击穿透、禁用以及矩形不包含该点的窗口；
    /// 首个命中者交给 TryDescribe。不向目标窗口发送消息，不安装任何全局输入钩子。
    /// </summary>
    public static bool TryGetWindowUnderPoint(PointInt point, IntPtr maskWindow, out WindowDescriptor descriptor)
    {
        descriptor = new WindowDescriptor();
        var holeApplied = false;
        try
        {
            if (maskWindow != IntPtr.Zero && IsWindow(maskWindow) && GetWindowRect(maskWindow, out var maskRect))
            {
                holeApplied = TryCutOnePixelHole(maskWindow, maskRect, point);
            }

            var handle = WindowFromPoint(new POINT { X = point.X, Y = point.Y });
            if (handle == IntPtr.Zero)
            {
                return false;
            }

            handle = GetAncestor(handle, GA_ROOT);
            var ownProcessId = GetCurrentProcessId();
            for (var step = 0; step < 512 && handle != IntPtr.Zero; step++)
            {
                if (IsPickableWindow(handle, point, ownProcessId) && TryDescribe(handle, out var candidate))
                {
                    descriptor = candidate;
                    return true;
                }

                handle = GetWindow(handle, GW_HWNDNEXT);
                if (handle != IntPtr.Zero)
                {
                    handle = GetAncestor(handle, GA_ROOT);
                }
            }
        }
        catch
        {
            // 查询失败或窗口在枚举中销毁：按没有可选中窗口处理。
        }
        finally
        {
            if (holeApplied)
            {
                // hRgn 为 NULL：恢复窗口的默认（整个窗口）区域。
                _ = SetWindowRgn(maskWindow, IntPtr.Zero, false);
            }
        }

        descriptor = new WindowDescriptor();
        return false;
    }

    private static bool TryCutOnePixelHole(IntPtr window, RECT maskRect, PointInt point)
    {
        var full = CreateRectRgn(0, 0, maskRect.Right - maskRect.Left, maskRect.Bottom - maskRect.Top);
        if (full == IntPtr.Zero)
        {
            return false;
        }

        var hole = IntPtr.Zero;
        var transferred = false;
        try
        {
            var x = point.X - maskRect.Left;
            var y = point.Y - maskRect.Top;
            hole = CreateRectRgn(x, y, x + 1, y + 1);
            if (hole == IntPtr.Zero)
            {
                return false;
            }

            if (CombineRgn(full, full, hole, RGN_DIFF) == 0)
            {
                return false;
            }

            if (SetWindowRgn(window, full, false) == 0)
            {
                return false;
            }

            // SetWindowRgn 成功后系统拥有 full，不能再 DeleteObject。
            transferred = true;
            return true;
        }
        finally
        {
            if (hole != IntPtr.Zero)
            {
                _ = DeleteObject(hole);
            }

            if (!transferred)
            {
                _ = DeleteObject(full);
            }
        }
    }

    private static bool IsPickableWindow(IntPtr hwnd, PointInt point, uint ownProcessId)
    {
        try
        {
            if (!IsWindowVisible(hwnd))
            {
                return false;
            }

            if (!IsWindowEnabled(hwnd))
            {
                return false;
            }

            _ = GetWindowThreadProcessId(hwnd, out var processId);
            if (processId == 0 || processId == ownProcessId)
            {
                return false;
            }

            var style = GetWindowLongPtrW(hwnd, GWL_STYLE).ToInt64();
            if ((style & WS_CHILD) != 0)
            {
                return false;
            }

            var exStyle = GetWindowLongPtrW(hwnd, GWL_EXSTYLE).ToInt64();
            if ((exStyle & WS_EX_TRANSPARENT) != 0)
            {
                // 点击穿透窗口不会收到这次点击，用户点到的是它下面的窗口。
                return false;
            }

            if (!GetWindowRect(hwnd, out var rect))
            {
                return false;
            }

            if (point.X < rect.Left || point.X >= rect.Right || point.Y < rect.Top || point.Y >= rect.Bottom)
            {
                return false;
            }

            var hr = DwmGetWindowAttributeInt(hwnd, DWMWA_CLOAKED, out var cloaked, sizeof(int));
            return hr != 0 || cloaked == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>窗口是否为有效顶层窗口（WS_CHILD 未设置）。</summary>
    public static bool IsTopLevelWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            if (!IsWindow(hwnd))
            {
                return false;
            }

            var style = GetWindowLongPtrW(hwnd, GWL_STYLE).ToInt64();
            return (style & WS_CHILD) == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// WinEvent 销毁过滤用：句柄仍有效时为 true 仅当它是顶层窗口；句柄已经不存在时为 true
    /// （无法再读样式，交给完整快照处理）；仅当句柄仍存在且是子窗口时为 false。
    /// </summary>
    public static bool IsTopLevelWindowOrGone(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            if (!IsWindow(hwnd))
            {
                return true;
            }

            var style = GetWindowLongPtrW(hwnd, GWL_STYLE).ToInt64();
            return (style & WS_CHILD) == 0;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>仅按类名判断明显的 Shell 表面（任务栏、桌面、开始菜单/通知/提示等）。</summary>
    public static bool IsShellSurfaceClass(string? className)
    {
        return !string.IsNullOrEmpty(className) && ShellSurfaceClassNames.Contains(className);
    }

    /// <summary>
    /// 判断明显 Shell 表面：已知 Shell 类名，或 Shell 界面宿主进程上的 Shell 专用窗口类。
    /// 不按 explorer.exe 进程整体排除，因此普通文件夹窗口仍可居中。
    /// </summary>
    public static bool IsShellSurface(string? className, string? processName)
    {
        if (string.IsNullOrEmpty(className))
        {
            return false;
        }

        if (ShellSurfaceClassNames.Contains(className))
        {
            return true;
        }

        return ShellHostWindowClasses.Contains(className) &&
               !string.IsNullOrEmpty(processName) &&
               ShellHostProcessNames.Contains(processName);
    }

    /// <summary>
    /// 读取当前所有任务栏通知区域的物理像素矩形。应用以 PerMonitorV2 运行，GetWindowRect
    /// 与 DWM 可见边界同为物理像素；某个任务栏查询失败只跳过该项，不影响其余区域。
    /// </summary>
    private static IReadOnlyList<NotificationAreaRegion> ReadNotificationAreaRegions()
    {
        var regions = new List<NotificationAreaRegion>();
        try
        {
            foreach (var taskbarClass in TaskbarClassNames)
            {
                var taskbar = IntPtr.Zero;
                for (var index = 0; index < 32; index++)
                {
                    taskbar = FindWindowExW(IntPtr.Zero, taskbar, taskbarClass, null);
                    if (taskbar == IntPtr.Zero)
                    {
                        break;
                    }

                    var notificationArea = FindNotificationAreaWindow(taskbar);
                    if (notificationArea == IntPtr.Zero ||
                        !GetWindowRect(notificationArea, out var rect))
                    {
                        continue;
                    }

                    var bounds = rect.ToRectInt();
                    if (!bounds.HasArea)
                    {
                        continue;
                    }

                    var dpi = 96;
                    try
                    {
                        var actual = GetDpiForWindow(notificationArea);
                        if (actual > 0 && actual <= int.MaxValue)
                        {
                            dpi = (int)actual;
                        }
                    }
                    catch
                    {
                        // 读取 DPI 失败时按 96 计算容差。
                    }

                    regions.Add(new NotificationAreaRegion(bounds, dpi));
                }
            }
        }
        catch
        {
            // 任务栏重启或接口失败时按没有可识别通知区域处理，不影响普通窗口采集。
        }

        return regions.Count == 0 ? Array.Empty<NotificationAreaRegion>() : regions;
    }

    /// <summary>
    /// 查找指定任务栏的通知区域子窗口。常规任务栏直接包含 TrayNotifyWnd；
    /// 次级任务栏的层级可能多包一层，因此直接查找失败时再枚举后代。
    /// </summary>
    private static IntPtr FindNotificationAreaWindow(IntPtr taskbar)
    {
        var direct = FindWindowExW(taskbar, IntPtr.Zero, NotificationAreaClassName, null);
        if (direct != IntPtr.Zero)
        {
            return direct;
        }

        var found = IntPtr.Zero;
        try
        {
            EnumWindowsProc callback = (child, _) =>
            {
                if (found != IntPtr.Zero)
                {
                    return false;
                }

                if (string.Equals(GetWindowClassName(child), NotificationAreaClassName, StringComparison.OrdinalIgnoreCase))
                {
                    found = child;
                    return false;
                }

                return true;
            };
            EnumChildWindows(taskbar, callback, IntPtr.Zero);
            GC.KeepAlive(callback);
        }
        catch
        {
            // 枚举失败按未找到处理。
        }

        return found;
    }

    /// <summary>
    /// 读取窗口 DPI：优先 GetDpiForWindow，失败时回退 GetDpiForMonitor(有效 DPI)，再失败返回 96。
    /// 不抛出异常。
    /// </summary>
    public static uint GetWindowDpi(IntPtr hwnd)
    {
        try
        {
            uint dpi = 0;
            try
            {
                if (hwnd != IntPtr.Zero)
                {
                    dpi = GetDpiForWindow(hwnd);
                }
            }
            catch (EntryPointNotFoundException)
            {
            }
            catch (DllNotFoundException)
            {
            }

            if (dpi != 0)
            {
                return dpi;
            }

            var monitor = hwnd != IntPtr.Zero
                ? MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST)
                : IntPtr.Zero;
            if (monitor != IntPtr.Zero)
            {
                try
                {
                    if (GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, out var dpiX, out _) == 0 && dpiX != 0)
                    {
                        return dpiX;
                    }
                }
                catch (EntryPointNotFoundException)
                {
                }
                catch (DllNotFoundException)
                {
                }
            }
        }
        catch
        {
        }

        return 96;
    }

    /// <summary>按物理像素读取当前鼠标位置。</summary>
    public static bool TryGetCursorPosition(out PointInt point)
    {
        point = default;
        try
        {
            if (!GetCursorPos(out var cursor))
            {
                return false;
            }

            point = new PointInt(cursor.X, cursor.Y);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 读取真正执行时的鼠标位置所在（或最近）显示器的工作区 rcWork。
    /// 本进程为 Per-Monitor V2，坐标为物理像素。
    /// </summary>
    public static bool TryGetWorkAreaAtCursor(out MonitorWorkArea area)
    {
        area = default;
        try
        {
            if (!GetCursorPos(out var cursor))
            {
                return false;
            }

            var monitor = MonitorFromPoint(new POINT { X = cursor.X, Y = cursor.Y }, MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero)
            {
                return false;
            }

            return TryGetMonitorWorkArea(monitor, out area);
        }
        catch
        {
            area = default;
            return false;
        }
    }

    /// <summary>读取指定显示器句柄的当前信息；显示器已移除或查询失败时返回 false。</summary>
    public static bool TryGetMonitorWorkArea(IntPtr monitorHandle, out MonitorWorkArea area)
    {
        area = default;
        if (monitorHandle == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            var info = MONITORINFO.Create();
            if (!GetMonitorInfoW(monitorHandle, ref info))
            {
                return false;
            }

            area = new MonitorWorkArea(
                monitorHandle,
                info.rcMonitor.ToRectInt(),
                info.rcWork.ToRectInt(),
                (info.dwFlags & MONITORINFOF_PRIMARY) != 0);
            return true;
        }
        catch
        {
            area = default;
            return false;
        }
    }

    /// <summary>
    /// 核对原目标显示器仍存在且显示器矩形、工作区矩形、主显示器标志未变。
    /// 热插拔、分辨率/缩放/任务栏引起的布局变化会使其返回 false。
    /// </summary>
    public static bool IsMonitorLayoutUnchanged(MonitorWorkArea original, out MonitorWorkArea current)
    {
        if (!original.HasValidWorkArea || !TryGetMonitorWorkArea(original.MonitorHandle, out current))
        {
            current = default;
            return false;
        }

        return current.HasValidWorkArea &&
               current.MonitorBounds == original.MonitorBounds &&
               current.WorkArea == original.WorkArea &&
               current.IsPrimary == original.IsPrimary;
    }

    /// <summary>读取进程映像基本名（如 notepad.exe）。无权限或失败时返回空字符串，不抛出异常。</summary>
    private static string TryGetCachedProcessImageName(IntPtr hwnd, uint processId)
    {
        var key = unchecked((int)processId);
        lock (ProcessNameCacheGate)
        {
            if (ProcessNameCache.TryGetValue(hwnd, out var cached) && cached.ProcessId == key)
            {
                return cached.Name;
            }
        }

        var name = TryGetProcessImageName(processId);
        lock (ProcessNameCacheGate)
        {
            ProcessNameCache[hwnd] = (key, name);
        }

        return name;
    }

    private static void TrimProcessNameCache(IReadOnlyList<WindowDescriptor> liveWindows)
    {
        try
        {
            var alive = new HashSet<IntPtr>(liveWindows.Count);
            for (var i = 0; i < liveWindows.Count; i++)
            {
                alive.Add(liveWindows[i].Handle);
            }

            lock (ProcessNameCacheGate)
            {
                if (ProcessNameCache.Count <= alive.Count)
                {
                    return;
                }

                var dead = new List<IntPtr>();
                foreach (var handle in ProcessNameCache.Keys)
                {
                    if (!alive.Contains(handle))
                    {
                        dead.Add(handle);
                    }
                }

                for (var i = 0; i < dead.Count; i++)
                {
                    ProcessNameCache.Remove(dead[i]);
                }
            }
        }
        catch
        {
            // 缓存清理失败不影响窗口查询。
        }
    }

    /// <summary>读取进程映像基本名（如 notepad.exe）。无权限或失败时返回空字符串，不抛出异常。</summary>
    public static string TryGetProcessImageName(uint processId)
    {
        if (processId == 0)
        {
            return string.Empty;
        }

        var process = IntPtr.Zero;
        try
        {
            process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
            if (process == IntPtr.Zero)
            {
                return string.Empty;
            }

            var capacity = 1024u;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var buffer = new StringBuilder((int)capacity);
                var size = capacity;
                if (QueryFullProcessImageNameW(process, 0, buffer, ref size))
                {
                    if (size == 0 || size > buffer.Length)
                    {
                        return string.Empty;
                    }

                    var fullPath = buffer.ToString(0, (int)size);
                    try
                    {
                        var leaf = Path.GetFileName(fullPath);
                        return string.IsNullOrEmpty(leaf) ? string.Empty : leaf;
                    }
                    catch
                    {
                        return string.Empty;
                    }
                }

                var error = Marshal.GetLastWin32Error();
                if (error != ERROR_INSUFFICIENT_BUFFER || capacity >= 32768)
                {
                    return string.Empty;
                }

                capacity = Math.Min(capacity * 4, 32768);
            }

            return string.Empty;
        }
        catch
        {
            return string.Empty;
        }
        finally
        {
            if (process != IntPtr.Zero)
            {
                _ = CloseHandle(process);
            }
        }
    }

    /// <summary>
    /// 进程是否因权限不足而无法以 PROCESS_QUERY_LIMITED_INFORMATION 打开（常见于提权目标）。
    /// 仅用于在超时时给出“可能以管理员身份运行”的提示。
    /// </summary>
    public static bool IsProcessAccessDenied(uint processId)
    {
        if (processId == 0)
        {
            return false;
        }

        var process = IntPtr.Zero;
        try
        {
            process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
            if (process == IntPtr.Zero)
            {
                return Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED;
            }

            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (process != IntPtr.Zero)
            {
                _ = CloseHandle(process);
            }
        }
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        try
        {
            var buffer = new StringBuilder(256);
            var length = GetClassNameW(hwnd, buffer, buffer.Capacity);
            return length > 0 ? buffer.ToString(0, length) : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }
}
