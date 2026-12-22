namespace WindowCenter.Core;

/// <summary>
/// 采集层提交给纯逻辑核心的窗口快照描述。只包含决策所需信息，不含窗口标题等隐私内容。
/// </summary>
public sealed record WindowDescriptor
{
    public IntPtr Handle { get; init; }

    public int ProcessId { get; init; }

    /// <summary>进程映像名（可带或不带 .exe，也可为完整路径）。</summary>
    public string ProcessName { get; init; } = string.Empty;

    public string ClassName { get; init; } = string.Empty;

    /// <summary>是否为顶层窗口（WS_CHILD 未设置等）。</summary>
    public bool IsTopLevel { get; init; }

    /// <summary>Win32 WS_VISIBLE 标志；最小化窗口通常仍为 true。</summary>
    public bool IsVisible { get; init; }

    public bool IsMinimized { get; init; }

    public bool IsMaximized { get; init; }

    /// <summary>DWM 隐藏/虚拟桌面 cloaked 状态。</summary>
    public bool IsCloaked { get; init; }

    public bool IsToolWindow { get; init; }

    public bool IsNoActivate { get; init; }

    /// <summary>WS_EX_TOPMOST：窗口始终位于同一层级其他非置顶窗口之上。</summary>
    public bool IsTopMost { get; init; }

    /// <summary>WS_EX_APPWINDOW：强制窗口出现在任务栏。</summary>
    public bool IsAppWindow { get; init; }

    /// <summary>WS_SYSMENU：窗口带系统菜单；普通应用主窗口通常具有此样式。</summary>
    public bool HasSystemMenu { get; init; }

    /// <summary>属于本工具进程（包含本工具自己的窗口）。</summary>
    public bool IsOwnProcess { get; init; }

    /// <summary>Shell 表面（桌面、任务栏、WorkerW 等）。</summary>
    public bool IsShellSurface { get; init; }

    /// <summary>
    /// 紧贴任务栏通知区域的瞬态菜单或浮层（系统及应用的托盘右键菜单、托盘浮层等）。
    /// 由采集层按窗口样式、可见矩形和实时通知区域位置识别，默认不参与任何居中。
    /// </summary>
    public bool IsNotificationAreaPopup { get; init; }

    /// <summary>GetWindowRect 返回的真实外矩形（含不可见边框）。</summary>
    public RectInt OuterBounds { get; init; }

    /// <summary>DWM 可见边框矩形（不含阴影/不可见调整边框）。</summary>
    public RectInt VisibleBounds { get; init; }
}

public enum WindowCenteringPolicy
{
    /// <summary>自动居中：通用排除之外还跳过工具窗口与不可激活窗口。</summary>
    Automatic,

    /// <summary>手动居中：只应用通用排除，允许工具窗口与不可激活窗口；可显式放行一个自身窗口句柄。</summary>
    Manual,
}

public enum WindowEligibilityReason
{
    Eligible = 0,
    InvalidHandle,
    NotTopLevel,
    NotVisible,
    Minimized,
    Maximized,
    Cloaked,
    OwnProcess,
    ShellSurface,
    NotificationAreaPopup,
    InvalidBounds,
    ExcludedApplication,
    ToolWindow,
    NoActivate,
}

public readonly record struct WindowEligibility(WindowEligibilityReason Reason)
{
    public bool IsEligible => Reason == WindowEligibilityReason.Eligible;
}

/// <summary>
/// 窗口资格判定。手动与自动策略共享通用排除；程序名排除集合在两个策略下都生效。
/// </summary>
public sealed class WindowEligibilityEvaluator
{
    public WindowEligibilityEvaluator(
        ExcludedProgramSet? excludedPrograms = null,
        WindowCenteringPolicy policy = WindowCenteringPolicy.Automatic,
        IntPtr allowedManualOwnWindowHandle = default)
    {
        if (!Enum.IsDefined(policy))
        {
            throw new ArgumentOutOfRangeException(nameof(policy), "未知的居中策略。");
        }

        ExcludedPrograms = excludedPrograms ?? new ExcludedProgramSet();
        Policy = policy;
        AllowedManualOwnWindowHandle = allowedManualOwnWindowHandle;
    }

    /// <summary>实时使用的排除集合；外部增删会立即影响后续判定。</summary>
    public ExcludedProgramSet ExcludedPrograms { get; }

    public WindowCenteringPolicy Policy { get; }

    /// <summary>
    /// 手动策略下唯一允许的本进程顶层窗口句柄；零表示不允许任何自身窗口。
    /// 自动策略总是忽略这个值，避免放行设置窗口、点选遮罩或其他自有窗口。
    /// </summary>
    public IntPtr AllowedManualOwnWindowHandle { get; }

    public WindowEligibility Evaluate(WindowDescriptor window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (window.Handle == IntPtr.Zero)
        {
            return new WindowEligibility(WindowEligibilityReason.InvalidHandle);
        }

        if (!window.IsTopLevel)
        {
            return new WindowEligibility(WindowEligibilityReason.NotTopLevel);
        }

        if (!window.IsVisible)
        {
            return new WindowEligibility(WindowEligibilityReason.NotVisible);
        }

        if (window.IsMinimized)
        {
            return new WindowEligibility(WindowEligibilityReason.Minimized);
        }

        if (window.IsMaximized)
        {
            return new WindowEligibility(WindowEligibilityReason.Maximized);
        }

        if (window.IsOwnProcess && !IsAllowedManualOwnWindow(window))
        {
            return new WindowEligibility(WindowEligibilityReason.OwnProcess);
        }

        if (window.IsShellSurface)
        {
            return new WindowEligibility(WindowEligibilityReason.ShellSurface);
        }

        // 通知区域弹窗没有统一窗口类或进程：在自动策略中它们通常还带工具窗口/不可激活样式，
        // 但手动策略会放行那些样式，因此必须在策略分支之前统一排除，避免把托盘右键菜单拉走。
        if (window.IsNotificationAreaPopup)
        {
            return new WindowEligibility(WindowEligibilityReason.NotificationAreaPopup);
        }

        // 以下策略性排除是“硬性不合格”，优先于 cloaked / 无效面积这类可等待窗口成形的软状态。
        // 这样自动引擎不会因为新窗口短暂 cloaked 或面积暂为 0，而把一个工具窗口/排除应用
        // 误放进待办，之后状态改变又被补触发。
        if (ExcludedPrograms.Contains(window.ProcessName))
        {
            return new WindowEligibility(WindowEligibilityReason.ExcludedApplication);
        }

        if (Policy == WindowCenteringPolicy.Automatic && window.IsToolWindow)
        {
            return new WindowEligibility(WindowEligibilityReason.ToolWindow);
        }

        if (Policy == WindowCenteringPolicy.Automatic && window.IsNoActivate)
        {
            return new WindowEligibility(WindowEligibilityReason.NoActivate);
        }

        if (window.IsCloaked)
        {
            return new WindowEligibility(WindowEligibilityReason.Cloaked);
        }

        if (!window.OuterBounds.HasArea || !window.VisibleBounds.HasArea)
        {
            return new WindowEligibility(WindowEligibilityReason.InvalidBounds);
        }

        return new WindowEligibility(WindowEligibilityReason.Eligible);
    }

    private bool IsAllowedManualOwnWindow(WindowDescriptor window) =>
        Policy == WindowCenteringPolicy.Manual &&
        AllowedManualOwnWindowHandle != IntPtr.Zero &&
        window.Handle == AllowedManualOwnWindowHandle;

    public bool IsEligible(WindowDescriptor window) => Evaluate(window).IsEligible;
}
