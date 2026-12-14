using WindowCenter.App.Infrastructure;
using WindowCenter.Core;

namespace WindowCenter.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        if (!LaunchOptions.TryParse(args, out var options, out var optionError))
        {
            MessageBox.Show(
                optionError ?? "命令行参数无效。",
                "窗口居中",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return 2;
        }

        // 管理员重启出来的子进程先等父进程退出，避免两者在单实例互斥器上竞争。
        if (options.ElevatedMarker && options.WaitForParentPid is int parentProcessId)
        {
            ProcessElevation.WaitForProcessExit(parentProcessId, 10000);
        }

        // 已有实例（含提升权限的实例）时直接提示，不先触发一次无谓的 UAC 请求。
        if (!options.ElevatedMarker && SingleInstanceGuard.IsInstanceRunning())
        {
            ShowAlreadyRunning();
            return 0;
        }

        if (TryPrepareElevation(options, out var prelaunchNotice))
        {
            // 已请求以管理员身份重新启动；本进程立即退出，由子进程继续运行。
            return 0;
        }

        using var guard = new SingleInstanceGuard();
        if (!guard.IsPrimary)
        {
            ShowAlreadyRunning();
            return 0;
        }

        try
        {
            using var context = new TrayApplicationContext(guard.Error, options, prelaunchNotice);
            Application.Run(context);
        }
        catch (Exception ex)
        {
            using var fallbackLog = options.LogDirectory is null
                ? new DiagnosticLog()
                : new DiagnosticLog(options.LogDirectory);
            fallbackLog.Error("主程序遇到无法恢复的错误。", ex);
            MessageBox.Show(
                "窗口居中遇到无法恢复的错误，已停止运行。\n\n" + ex.Message,
                "窗口居中",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return 1;
        }

        return 0;
    }

    /// <summary>
    /// 按“以管理员身份运行”偏好准备本次启动。返回 true 表示已成功启动提升后的子进程，
    /// 当前进程应退出；返回 false 时继续以当前权限运行，notice 可能包含需要告知用户的原因。
    /// </summary>
    private static bool TryPrepareElevation(LaunchOptions options, out string? notice)
    {
        notice = null;
        if (options.ElevatedMarker || ProcessElevation.IsCurrentProcessElevated)
        {
            return false;
        }

        bool preferred;
        try
        {
            preferred = new SettingsStore(options.SettingsFilePath).TryPeekRunAsAdministrator();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException and not AccessViolationException)
        {
            preferred = false;
        }

        var action = ElevationPolicy.Decide(preferred, isElevated: false, ProcessElevation.CanElevate);
        switch (action)
        {
            case ElevationAction.DisablePreference:
                notice = "当前账户不是管理员，无法以管理员身份启动；已关闭该选项。";
                return false;

            case ElevationAction.RelaunchElevated:
                break;

            default:
                return false;
        }

        var executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            notice = "无法确定当前程序路径，本次未能以管理员身份启动，已按普通权限运行。";
            return false;
        }

        var restartArgs = ElevationLaunchArguments.BuildForRestart(options.OriginalArgs, Environment.ProcessId, options.OpenSettings);
        var parameters = ElevationLaunchArguments.ToParameterString(restartArgs);
        var launch = ProcessElevation.TryStartElevated(executablePath, parameters, Path.GetDirectoryName(executablePath));
        if (launch.Succeeded)
        {
            return true;
        }

        notice = "本次未能以管理员身份启动（" + launch.Message.TrimEnd('。') + "），已按普通权限运行。";
        return false;
    }

    private static void ShowAlreadyRunning()
    {
        MessageBox.Show(
            "窗口居中已在系统托盘中运行。\n请从任务栏通知区域打开它的设置。",
            "窗口居中",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }
}
