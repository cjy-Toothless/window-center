using System.Text;

namespace WindowCenter.Core;

/// <summary>
/// 管理员重启时的命令行构造。内部标记 <see cref="ElevatedSwitch"/> 与 <see cref="WaitForParentSwitch"/>
/// 只由本工具追加；其余原始参数（如 --settings、--data-dir）原样保留。
/// </summary>
public static class ElevationLaunchArguments
{
    public const string ElevatedSwitch = "--elevated";
    public const string WaitForParentSwitch = "--wait-for-pid";
    public const string SettingsSwitch = "--settings";

    /// <summary>
    /// 生成重新启动参数：去掉旧的内部标记及其值，保留其他参数（顺序不变），
    /// 需要时补 --settings，最后追加 --elevated 与 --wait-for-pid &lt;父进程 PID&gt;。
    /// </summary>
    public static IReadOnlyList<string> BuildForRestart(IEnumerable<string> originalArgs, int parentProcessId, bool includeSettings)
    {
        ArgumentNullException.ThrowIfNull(originalArgs);
        if (parentProcessId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(parentProcessId), "父进程 PID 必须为正整数。");
        }

        var result = new List<string>();
        var hasSettings = false;
        using var enumerator = originalArgs.GetEnumerator();
        while (enumerator.MoveNext())
        {
            var arg = enumerator.Current;
            if (string.Equals(arg, ElevatedSwitch, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(arg, WaitForParentSwitch, StringComparison.OrdinalIgnoreCase))
            {
                // 跳过旧标记后面的 PID 值；没有值也视为结束，避免误留一个裸参数。
                if (enumerator.MoveNext())
                {
                    // 只吞掉紧随其后的值。
                }

                continue;
            }

            if (string.Equals(arg, SettingsSwitch, StringComparison.OrdinalIgnoreCase))
            {
                hasSettings = true;
            }

            if (arg is not null)
            {
                result.Add(arg);
            }
        }

        if (includeSettings && !hasSettings)
        {
            result.Add(SettingsSwitch);
        }

        result.Add(ElevatedSwitch);
        result.Add(WaitForParentSwitch);
        result.Add(parentProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return result;
    }

    /// <summary>
    /// 按 Win32 命令行规则把参数拼成 ShellExecuteEx 的 lpParameters：
    /// 含空白或引号时整体加双引号；反斜杠只在双引号前或参数结尾按规则翻倍转义。
    /// </summary>
    public static string ToParameterString(IEnumerable<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var builder = new StringBuilder();
        var first = true;
        foreach (var arg in args)
        {
            if (!first)
            {
                builder.Append(' ');
            }

            first = false;
            AppendArgument(builder, arg ?? string.Empty);
        }

        return builder.ToString();
    }

    private static void AppendArgument(StringBuilder builder, string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '\n', '\r', '"']) < 0)
        {
            builder.Append(arg);
            return;
        }

        builder.Append('"');
        var backslashes = 0;
        for (var i = 0; i < arg.Length; i++)
        {
            var ch = arg[i];
            if (ch == '\\')
            {
                backslashes++;
                continue;
            }

            if (ch == '"')
            {
                builder.Append('\\', (backslashes * 2) + 1);
                builder.Append('"');
                backslashes = 0;
                continue;
            }

            if (backslashes > 0)
            {
                builder.Append('\\', backslashes);
                backslashes = 0;
            }

            builder.Append(ch);
        }

        if (backslashes > 0)
        {
            builder.Append('\\', backslashes * 2);
        }

        builder.Append('"');
    }
}
