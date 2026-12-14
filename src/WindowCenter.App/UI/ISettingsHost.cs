using WindowCenter.Core;

namespace WindowCenter.App.UI;

/// <summary>内联反馈的语义色调；HighContrast 下均使用系统颜色，只靠图标与文字区分。</summary>
public enum FeedbackTone
{
    Neutral,
    Success,
    Warning,
    Error,
}

/// <summary>
/// 设置窗体与宿主（托盘/后台）之间的唯一契约。UI 不直接访问 Win32 服务或存储：
/// 每次改动都先组成完整的新 <see cref="WindowCenterSettings"/>，再调用 <see cref="Apply"/>。
/// </summary>
public interface ISettingsHost
{
    /// <summary>当前实际生效的设置快照；UI 显示、回滚与 <c>RefreshFromHost</c> 均读取它。</summary>
    WindowCenterSettings CurrentSettings { get; }

    /// <summary>
    /// 校验并原子应用一轮设置（注册热键、启动项、自动居中状态、持久化）。
    /// 不应抛出异常；若意外抛出，UI 会捕获、回滚到 <see cref="CurrentSettings"/> 并内联提示。
    /// </summary>
    SettingsApplyResult Apply(WindowCenterSettings updated);

    /// <summary>当前进程是否运行在已提升的管理员令牌下。</summary>
    bool IsElevated { get; }

    /// <summary>当前账户能否自行提升为管理员（已提升，或拥有已过滤的管理员令牌）。</summary>
    bool CanElevate { get; }
}

/// <summary>一次 Apply 的结果：是否成功、实际生效设置、供 UI 内联显示的中文消息。</summary>
public sealed record SettingsApplyResult
{
    public bool Succeeded { get; init; }

    /// <summary>成功时为实际生效值；失败时为仍然生效的旧值（或宿主规范化后的回滚值）。</summary>
    public WindowCenterSettings Settings { get; init; } = WindowCenterSettings.Default;

    public string? Message { get; init; }

    /// <summary>可选：指出失败字段，例如 nameof(WindowCenterSettings.Hotkey)；UI 用于把提示放在对应控件旁。</summary>
    public string? FailedProperty { get; init; }

    public static SettingsApplyResult Success(WindowCenterSettings settings, string? message = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new SettingsApplyResult { Succeeded = true, Settings = settings, Message = message };
    }

    public static SettingsApplyResult Failure(WindowCenterSettings effectiveSettings, string message, string? failedProperty = null)
    {
        ArgumentNullException.ThrowIfNull(effectiveSettings);
        return new SettingsApplyResult
        {
            Succeeded = false,
            Settings = effectiveSettings,
            Message = string.IsNullOrWhiteSpace(message) ? "设置未生效，请稍后重试。" : message,
            FailedProperty = failedProperty,
        };
    }
}
