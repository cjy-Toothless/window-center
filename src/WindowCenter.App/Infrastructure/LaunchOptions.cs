using System.Globalization;
using WindowCenter.Core;

namespace WindowCenter.App.Infrastructure;

/// <summary>
/// 命令行参数：--settings 打开设置；--data-dir 指定本次运行的数据目录；--elevated 与 --wait-for-pid
/// 是本工具请求管理员重启时追加的内部标记。未知参数原样保留，重启时一并传回。
/// </summary>
public sealed record LaunchOptions(
    bool OpenSettings,
    bool ElevatedMarker,
    int? WaitForParentPid,
    string? DataDirectory,
    string[] OriginalArgs)
{
    public string SettingsFilePath => DataDirectory is null
        ? SettingsStore.GetDefaultFilePath()
        : Path.Combine(DataDirectory, "settings.json");

    public string? LogDirectory => DataDirectory is null ? null : Path.Combine(DataDirectory, "logs");

    public static bool TryParse(string[] args, out LaunchOptions options, out string? error)
    {
        var input = args ?? Array.Empty<string>();
        options = new LaunchOptions(false, false, null, null, input);
        error = null;
        var openSettings = false;
        var elevated = false;
        int? waitForPid = null;
        string? dataDir = null;

        for (var i = 0; i < input.Length; i++)
        {
            var arg = input[i];
            if (string.Equals(arg, "--settings", StringComparison.OrdinalIgnoreCase))
            {
                openSettings = true;
            }
            else if (string.Equals(arg, "--elevated", StringComparison.OrdinalIgnoreCase))
            {
                elevated = true;
            }
            else if (string.Equals(arg, "--wait-for-pid", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= input.Length || !int.TryParse(input[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid <= 0)
                {
                    error = "--wait-for-pid 需要一个正整数 PID。";
                    return false;
                }

                waitForPid = pid;
                i++;
            }
            else if (string.Equals(arg, "--data-dir", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= input.Length || string.IsNullOrWhiteSpace(input[i + 1]))
                {
                    error = "--data-dir 需要一个目录路径。";
                    return false;
                }

                try
                {
                    dataDir = Path.GetFullPath(input[i + 1]);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    error = "--data-dir 路径无效：" + ex.Message;
                    return false;
                }

                i++;
            }
        }

        options = new LaunchOptions(openSettings, elevated, waitForPid, dataDir, input);
        return true;
    }
}
