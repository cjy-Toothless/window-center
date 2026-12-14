using WindowCenter.App.Infrastructure;
using WindowCenter.Core;

namespace WindowCenter.Probe;

/// <summary>只读报告当前进程的令牌提升状态，并核对管理员重启参数构造器的关键样例。</summary>
internal static class ElevationCommand
{
    public static int Run(CliOptions cli, ProbeReport report)
    {
        var checks = new CheckContext(report);
        var elevated = ProcessElevation.IsCurrentProcessElevated;
        var type = ProcessElevation.ElevationType;
        var canElevate = ProcessElevation.CanElevate;

        report.Data["isElevated"] = elevated;
        report.Data["elevationType"] = type;
        report.Data["canElevate"] = canElevate;
        report.Data["processPath"] = Environment.ProcessPath;

        checks.Add(
            "令牌提升类型是已知值（1=Default，2=Full，3=Limited）",
            type is 1 or 2 or 3,
            "1|2|3",
            type);
        checks.Add(
            "CanElevate 与令牌状态一致（已提升或 Limited）",
            canElevate == (elevated || type == 3),
            elevated || type == 3,
            canElevate);

        var preserved = ElevationLaunchArguments.BuildForRestart(
            ["--settings", "--data-dir", @"C:\Temp Data\wc", "--elevated", "--wait-for-pid", "123"],
            456,
            includeSettings: false);
        checks.Add(
            "重启参数去除旧内部标记并保留 --settings/--data-dir",
            preserved.SequenceEqual(["--settings", "--data-dir", @"C:\Temp Data\wc", "--elevated", "--wait-for-pid", "456"]),
            "--settings|--data-dir|C:\\Temp Data\\wc|--elevated|--wait-for-pid|456",
            string.Join("|", preserved));

        var addedSettings = ElevationLaunchArguments.BuildForRestart(["--data-dir", @"D:\wc"], 42, includeSettings: true);
        checks.Add(
            "includeSettings 时补 --settings 且 PID 使用当前值",
            addedSettings.SequenceEqual(["--data-dir", @"D:\wc", "--settings", "--elevated", "--wait-for-pid", "42"]),
            "--data-dir|D:\\wc|--settings|--elevated|--wait-for-pid|42",
            string.Join("|", addedSettings));

        var commandLine = ElevationLaunchArguments.ToParameterString(["--data-dir", @"C:\Temp Data\wc", "--settings"]);
        checks.Add(
            "含空格参数按 Win32 规则加引号",
            commandLine == "--data-dir \"C:\\Temp Data\\wc\" --settings",
            "--data-dir \"C:\\Temp Data\\wc\" --settings",
            commandLine);

        return checks.AllPassed ? 0 : 1;
    }
}
