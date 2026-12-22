namespace WindowCenter.Core;

/// <summary>
/// 任务栏通知区域（TrayNotifyWnd）的物理像素矩形及其 DPI。
/// 由采集层从 Shell_TrayWnd / Shell_SecondaryTrayWnd 读取，纯逻辑层不调用 Win32。
/// </summary>
public readonly record struct NotificationAreaRegion(RectInt Bounds, int Dpi)
{
    public bool IsUsable => Bounds.HasArea && Dpi > 0;
}

/// <summary>
/// 识别紧贴任务栏通知区域弹出的瞬态菜单或浮层。
/// 托盘右键菜单没有统一窗口类：系统网络/音量/电池使用 explorer.exe 的 Xaml_WindowedPopupClass，
/// 应用可能使用 #32768、Chromium 菜单窗口、自绘工具窗等。它们共有的可观测特征是：
/// 工具窗口/不可激活样式，或置顶且不带应用窗口与系统菜单的弹出样式；并且沿任务栏方向
/// 位于通知区域内、垂直/水平紧邻任务栏。普通应用主窗口即使被拖到右下角，也不具备
/// 这些瞬态样式，因此不会被误判。
/// </summary>
public static class NotificationAreaPopupDetector
{
    /// <summary>弹窗与通知区域之间允许的最大间隙（逻辑像素），覆盖系统浮层的圆角/阴影留白。</summary>
    public const int DefaultAnchorToleranceDips = 24;

    /// <summary>
    /// 是否带有关联托盘弹出菜单的可观测样式。除经典的工具窗口/不可激活浮层外，
    /// QQ 等 Chromium/Electron 托盘菜单会临时把普通浏览器窗口改为置顶、去掉应用窗口与
    /// 系统菜单标志的弹出形态。仅附加置顶标志但保留应用窗口或系统菜单标志的普通窗口不在此列。
    /// </summary>
    public static bool HasTransientPopupStyle(WindowDescriptor window)
    {
        ArgumentNullException.ThrowIfNull(window);
        return window.IsToolWindow ||
               window.IsNoActivate ||
               (window.IsTopMost && !window.IsAppWindow && !window.HasSystemMenu);
    }

    /// <summary>将逻辑像素容差按 DPI 向上取整为物理像素。</summary>
    public static int GetAnchorTolerancePixels(int dpi, int toleranceDips = DefaultAnchorToleranceDips)
    {
        if (dpi <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dpi), "DPI 必须为正数。");
        }

        if (toleranceDips < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(toleranceDips), "锚定容差不能为负数。");
        }

        var pixels = ((long)toleranceDips * dpi + 95) / 96;
        return pixels > int.MaxValue ? int.MaxValue : (int)pixels;
    }

    /// <summary>
    /// 判断窗口是否为一个锚定到指定通知区域的瞬态弹窗。
    /// 横向任务栏（底部或顶部）要求窗口中心落在通知区域的横向范围内，且窗口与任务栏在纵向上
    /// 相交或间隙不超过容差；纵向任务栏（左侧或右侧）对称处理。
    /// 仅看可见矩形，不使用窗口标题或进程名。
    /// </summary>
    public static bool Matches(
        WindowDescriptor window,
        NotificationAreaRegion region,
        int anchorToleranceDips = DefaultAnchorToleranceDips)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (anchorToleranceDips < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(anchorToleranceDips), "锚定容差不能为负数。");
        }

        if (!region.IsUsable ||
            !window.IsTopLevel ||
            !window.IsVisible ||
            window.IsCloaked ||
            !HasTransientPopupStyle(window))
        {
            return false;
        }

        var bounds = window.VisibleBounds;
        if (!bounds.HasArea)
        {
            return false;
        }

        var tray = region.Bounds;
        var tolerance = GetAnchorTolerancePixels(region.Dpi, anchorToleranceDips);
        var left = (long)bounds.X;
        var top = (long)bounds.Y;
        var right = left + bounds.Width;
        var bottom = top + bounds.Height;
        var trayLeft = (long)tray.X;
        var trayTop = (long)tray.Y;
        var trayRight = trayLeft + tray.Width;
        var trayBottom = trayTop + tray.Height;

        if (tray.Width >= tray.Height)
        {
            var centerX2 = left + right;
            return centerX2 >= trayLeft * 2 &&
                   centerX2 <= trayRight * 2 &&
                   bottom >= trayTop - tolerance &&
                   top <= trayBottom + tolerance;
        }

        var centerY2 = top + bottom;
        return centerY2 >= trayTop * 2 &&
               centerY2 <= trayBottom * 2 &&
               right >= trayLeft - tolerance &&
               left <= trayRight + tolerance;
    }

    /// <summary>窗口是否匹配任一任务栏通知区域；无可用区域时返回 false。</summary>
    public static bool MatchesAny(
        WindowDescriptor window,
        IReadOnlyList<NotificationAreaRegion> regions,
        int anchorToleranceDips = DefaultAnchorToleranceDips)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(regions);
        if (anchorToleranceDips < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(anchorToleranceDips), "锚定容差不能为负数。");
        }

        for (var i = 0; i < regions.Count; i++)
        {
            if (Matches(window, regions[i], anchorToleranceDips))
            {
                return true;
            }
        }

        return false;
    }
}
