namespace WindowCenter.Core;

/// <summary>屏幕点选窗口时，该窗口能否被加入按程序名排除的名单。</summary>
public enum WindowPickOutcome
{
    /// <summary>可加入；<see cref="WindowPickEvaluation.ProgramName"/> 为规范化后的程序名。</summary>
    Eligible = 0,

    /// <summary>鼠标下没有可描述的窗口。</summary>
    NoWindow,

    /// <summary>窗口属于本工具自身，不能排除自己。</summary>
    OwnProcess,

    /// <summary>桌面、任务栏、通知区域弹窗等系统表面始终不被居中，不能作为排除项。</summary>
    ShellSurface,

    /// <summary>读不到进程映像名，通常表示目标以更高权限运行。</summary>
    UnreadableProcess,

    /// <summary>读到了映像名，但不是合法的程序名。</summary>
    InvalidProgram,

    /// <summary>该程序已经在排除集合中。</summary>
    AlreadyExcluded,
}

/// <summary>一次点选判定：结果与规范化后的程序名（不可用时为空字符串）。</summary>
public readonly record struct WindowPickEvaluation(WindowPickOutcome Outcome, string ProgramName)
{
    public bool IsEligible => Outcome == WindowPickOutcome.Eligible;
}

/// <summary>
/// 纯逻辑的点选判定：只看窗口描述、进程名与现有排除集合，不访问 Win32 或 UI。
/// 判定顺序固定，保证同一窗口在不同调用点得到相同的提示与结果。
/// </summary>
public static class WindowPickPolicy
{
    public static WindowPickEvaluation Evaluate(WindowDescriptor? window, ExcludedProgramSet excludedPrograms)
    {
        ArgumentNullException.ThrowIfNull(excludedPrograms);

        if (window is null)
        {
            return new WindowPickEvaluation(WindowPickOutcome.NoWindow, string.Empty);
        }

        if (window.IsOwnProcess)
        {
            return new WindowPickEvaluation(WindowPickOutcome.OwnProcess, string.Empty);
        }

        if (window.IsShellSurface || window.IsNotificationAreaPopup)
        {
            return new WindowPickEvaluation(WindowPickOutcome.ShellSurface, string.Empty);
        }

        if (!ExcludedProgramSet.TryNormalize(window.ProcessName, out var normalized, out _))
        {
            var outcome = string.IsNullOrWhiteSpace(window.ProcessName)
                ? WindowPickOutcome.UnreadableProcess
                : WindowPickOutcome.InvalidProgram;
            return new WindowPickEvaluation(outcome, string.Empty);
        }

        if (excludedPrograms.Contains(normalized))
        {
            return new WindowPickEvaluation(WindowPickOutcome.AlreadyExcluded, normalized);
        }

        return new WindowPickEvaluation(WindowPickOutcome.Eligible, normalized);
    }
}
