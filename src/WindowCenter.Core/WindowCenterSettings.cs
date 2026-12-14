namespace WindowCenter.Core;

/// <summary>
/// 应用设置。所有字段都有安全默认值：版本 1、自动居中关闭、快捷键 Ctrl+Alt+C、
/// 排除程序为空、登录启动关闭、管理员启动关闭、手动居中自身窗口关闭。不包含窗口标题等隐私数据。
/// </summary>
public sealed record WindowCenterSettings
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    public bool AutoCenterEnabled { get; init; }

    public HotkeyGesture Hotkey { get; init; } = HotkeyGesture.Default;

    /// <summary>规范化后的排除程序名（小写并带 .exe）。</summary>
    public IReadOnlyList<string> ExcludedPrograms { get; init; } = Array.Empty<string>();

    public bool RunAtLogin { get; init; }

    /// <summary>启动时是否请求以管理员身份运行；默认关闭，仅影响本程序的启动方式。</summary>
    public bool RunAsAdministrator { get; init; }

    /// <summary>手动热键或托盘是否可居中本工具的设置窗口；默认关闭，不影响自动居中。</summary>
    public bool AllowManualSelfCentering { get; init; }

    public static WindowCenterSettings Default => new();

    /// <summary>
    /// 返回规范化后的新设置对象：版本归一到当前版本，排除项规范化、去重、排序，
    /// 快捷键必须是合法值。非法排除项或无效快捷键抛出 <see cref="ArgumentException"/>。
    /// </summary>
    public WindowCenterSettings Normalize()
    {
        var excluded = new ExcludedProgramSet();
        if (ExcludedPrograms is not null)
        {
            excluded.AddRange(ExcludedPrograms);
        }

        if (!Hotkey.IsValid)
        {
            throw new ArgumentException("快捷键值无效。", nameof(Hotkey));
        }

        return new WindowCenterSettings
        {
            Version = CurrentVersion,
            AutoCenterEnabled = AutoCenterEnabled,
            Hotkey = Hotkey,
            ExcludedPrograms = excluded.Items,
            RunAtLogin = RunAtLogin,
            RunAsAdministrator = RunAsAdministrator,
            AllowManualSelfCentering = AllowManualSelfCentering,
        };
    }

    public bool Equals(WindowCenterSettings? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return Version == other.Version &&
               AutoCenterEnabled == other.AutoCenterEnabled &&
               Hotkey.Equals(other.Hotkey) &&
               RunAtLogin == other.RunAtLogin &&
               RunAsAdministrator == other.RunAsAdministrator &&
               AllowManualSelfCentering == other.AllowManualSelfCentering &&
               ExcludedSequenceEquals(ExcludedPrograms, other.ExcludedPrograms);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Version);
        hash.Add(AutoCenterEnabled);
        hash.Add(Hotkey);
        hash.Add(RunAtLogin);
        hash.Add(RunAsAdministrator);
        hash.Add(AllowManualSelfCentering);

        if (ExcludedPrograms is not null)
        {
            foreach (var program in ExcludedPrograms)
            {
                hash.Add(program, StringComparer.Ordinal);
            }
        }

        return hash.ToHashCode();
    }

    private static bool ExcludedSequenceEquals(IReadOnlyList<string>? left, IReadOnlyList<string>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null || left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i], right[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}

public enum SettingsLoadStatus
{
    /// <summary>成功读取到合法 JSON（缺失字段已用默认值补齐）。</summary>
    Loaded,

    /// <summary>文件尚不存在，使用默认设置；这不是错误恢复。</summary>
    MissingFile,

    /// <summary>原文件内容/字段非法；已尝试备份并回退默认值。</summary>
    RecoveredFromInvalidFile,

    /// <summary>读取设置时发生 I/O 等错误；返回默认值，不覆盖原文件。</summary>
    FallbackAfterError,
}

/// <summary>
/// 设置加载结果。RestoredDefaults 为 true 表示发生了异常回退（文件损坏/字段非法/读取失败），
/// UI 应结合 BackupPath 与 Warning 提示用户；首次无文件时 RestoredDefaults 为 false。
/// </summary>
public sealed record SettingsLoadResult(
    WindowCenterSettings Settings,
    SettingsLoadStatus Status,
    string? BackupPath,
    string? Warning)
{
    public bool RestoredDefaults =>
        Status is SettingsLoadStatus.RecoveredFromInvalidFile or SettingsLoadStatus.FallbackAfterError;
}

/// <summary>保存结果。失败时 Succeeded=false、Error 给出原因、SavedSettings=null。</summary>
public sealed record SettingsSaveResult(
    bool Succeeded,
    string FilePath,
    string? Error,
    WindowCenterSettings? SavedSettings = null);
