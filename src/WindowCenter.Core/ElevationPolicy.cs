namespace WindowCenter.Core;

/// <summary>启动或保存“以管理员身份运行”偏好后应执行的动作。</summary>
public enum ElevationAction
{
    /// <summary>不需要额外动作。</summary>
    None = 0,

    /// <summary>重新以管理员身份启动，并退出当前进程。</summary>
    RelaunchElevated,

    /// <summary>当前账户无法提升，关闭该偏好。</summary>
    DisablePreference,
}

/// <summary>
/// 纯逻辑的启动提升判定。只在用户启用了偏好、当前未提升且账户可提升时请求提升；
/// 标准账户不可提升，直接关闭偏好，避免 runas 弹出其他账户的凭据框后以别人的配置文件运行。
/// </summary>
public static class ElevationPolicy
{
    public static ElevationAction Decide(bool runAsAdministrator, bool isElevated, bool canElevate)
    {
        if (!runAsAdministrator || isElevated)
        {
            return ElevationAction.None;
        }

        return canElevate ? ElevationAction.RelaunchElevated : ElevationAction.DisablePreference;
    }
}
