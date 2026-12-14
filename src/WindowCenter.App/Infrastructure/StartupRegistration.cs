using System.Security;
using Microsoft.Win32;

namespace WindowCenter.App.Infrastructure;

/// <summary>当前用户 Run 注册表项中本程序启动项的只读状态。</summary>
public sealed record StartupRegistrationStatus(
    bool IsRegistered,
    bool MatchesCurrentExecutable,
    string? RegisteredCommand,
    string? Error)
{
    public bool Succeeded => Error is null;
}

/// <summary>注册或取消开机启动的结构化结果。</summary>
public sealed record StartupRegistrationResult(
    bool Succeeded,
    bool Enabled,
    string Message,
    int Win32ErrorCode = 0);

/// <summary>
/// 当前用户 HKCU\Software\Microsoft\Windows\CurrentVersion\Run 的开机启动管理。
/// 只写带双引号的 exe 路径（不加参数）；Enable/Apply(true) 会写入当前程序路径以修正移动后的旧值。
/// 构造与读取状态不会写入注册表，也不会默认开启任何启动项。所有注册表异常都转为结果返回。
/// </summary>
public sealed class StartupRegistration
{
    public const string DefaultValueName = "WindowCenter";
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private readonly string _valueName;
    private readonly string? _explicitExecutablePath;

    /// <param name="executablePath">要注册的 exe 路径；为空时使用 Environment.ProcessPath。</param>
    /// <param name="valueName">HKCU Run 下的值名，默认 “WindowCenter”。</param>
    public StartupRegistration(string? executablePath = null, string? valueName = DefaultValueName)
    {
        if (string.IsNullOrWhiteSpace(valueName))
        {
            throw new ArgumentException("启动项名称不能为空。", nameof(valueName));
        }

        _valueName = valueName.Trim();
        _explicitExecutablePath = string.IsNullOrWhiteSpace(executablePath) ? null : executablePath.Trim();
    }

    public string ValueName => _valueName;

    /// <summary>解析后的 exe 完整路径；无法确定时为 null。</summary>
    public string? ExecutablePath => ResolveExecutablePath(out _);

    /// <summary>用于写入 HKCU Run 的带引号命令；无法解析路径时为 null。</summary>
    public string? ExpectedCommand
    {
        get
        {
            var path = ResolveExecutablePath(out _);
            return path is null ? null : "\"" + path + "\"";
        }
    }

    /// <summary>读取当前注册状态，不修改注册表。读取失败时返回 Succeeded=false 与中文错误。</summary>
    public StartupRegistrationStatus GetStatus()
    {
        var path = ResolveExecutablePath(out var pathError);
        if (path is null)
        {
            return new StartupRegistrationStatus(false, false, null, pathError);
        }

        var expected = "\"" + path + "\"";
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            if (key is null)
            {
                return new StartupRegistrationStatus(false, false, null, null);
            }

            var raw = key.GetValue(_valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (raw is null)
            {
                return new StartupRegistrationStatus(false, false, null, null);
            }

            var command = raw as string;
            if (command is null)
            {
                return new StartupRegistrationStatus(true, false, null, null);
            }

            var matches = string.Equals(command, expected, StringComparison.OrdinalIgnoreCase);
            return new StartupRegistrationStatus(true, matches, command, null);
        }
        catch (Exception ex) when (IsExpectedRegistryException(ex))
        {
            return new StartupRegistrationStatus(
                false,
                false,
                null,
                "读取开机启动状态失败：" + ex.Message + PermissionHint(ex));
        }
    }

    /// <summary>
    /// 写入/修正当前用户的 Run 启动项为当前 exe 的带引号路径。始终覆盖旧值，因此程序移动后可修正。
    /// </summary>
    public StartupRegistrationResult Enable()
    {
        var path = ResolveExecutablePath(out var pathError);
        if (path is null)
        {
            return new StartupRegistrationResult(false, false, pathError ?? "无法确定当前程序的 exe 路径。");
        }

        var command = "\"" + path + "\"";
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                return new StartupRegistrationResult(false, false, "无法打开或创建当前用户的 Run 注册表项。");
            }

            key.SetValue(_valueName, command, RegistryValueKind.String);
            return new StartupRegistrationResult(true, true, "已设置开机启动，指向当前程序路径。");
        }
        catch (Exception ex) when (IsExpectedRegistryException(ex))
        {
            return new StartupRegistrationResult(
                false,
                false,
                "设置开机启动失败：" + ex.Message + PermissionHint(ex));
        }
    }

    /// <summary>从当前用户的 Run 项删除本程序启动值；不存在时幂等成功。</summary>
    public StartupRegistrationResult Disable()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                return new StartupRegistrationResult(true, false, "开机启动未启用。");
            }

            var existing = key.GetValue(_valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (existing is null)
            {
                return new StartupRegistrationResult(true, false, "开机启动未启用。");
            }

            key.DeleteValue(_valueName, throwOnMissingValue: false);
            return new StartupRegistrationResult(true, false, "已取消开机启动。");
        }
        catch (Exception ex) when (IsExpectedRegistryException(ex))
        {
            return new StartupRegistrationResult(
                false,
                false,
                "取消开机启动失败：" + ex.Message + PermissionHint(ex));
        }
    }

    /// <summary>按期望开关应用：true 写入并修正当前路径，false 删除启动项。</summary>
    public StartupRegistrationResult Apply(bool enabled)
    {
        return enabled ? Enable() : Disable();
    }

    /// <summary>把 exe 路径规范化为带双引号的命令；路径为空、含引号/控制字符或非法时为 null。</summary>
    public static string? QuoteExecutablePath(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return null;
        }

        var text = executablePath.Trim();
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
        {
            text = text[1..^1].Trim();
        }

        if (text.Length == 0 || text.IndexOf('"') >= 0)
        {
            return null;
        }

        foreach (var ch in text)
        {
            if (char.IsControl(ch))
            {
                return null;
            }
        }

        try
        {
            var fullPath = Path.GetFullPath(text);
            if (!Path.IsPathFullyQualified(fullPath) || fullPath.IndexOf('"') >= 0)
            {
                return null;
            }

            return "\"" + fullPath + "\"";
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or SecurityException)
        {
            return null;
        }
    }

    private string? ResolveExecutablePath(out string? error)
    {
        error = null;
        var raw = _explicitExecutablePath;
        if (raw is null)
        {
            try
            {
                raw = Environment.ProcessPath;
            }
            catch
            {
                raw = null;
            }
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "无法确定当前程序的 exe 路径，未修改开机启动设置。";
            return null;
        }

        var command = QuoteExecutablePath(raw);
        if (command is null)
        {
            error = "程序 exe 路径格式无效（可能包含引号或非法字符），无法注册开机启动。";
            return null;
        }

        return command[1..^1];
    }

    private static bool IsExpectedRegistryException(Exception exception)
    {
        return exception is UnauthorizedAccessException
            or SecurityException
            or IOException
            or ArgumentException
            or NotSupportedException
            or ObjectDisposedException
            or InvalidOperationException;
    }

    private static string PermissionHint(Exception exception)
    {
        return exception is UnauthorizedAccessException or SecurityException
            ? " 当前用户没有访问 HKCU Run 的权限。"
            : string.Empty;
    }
}
