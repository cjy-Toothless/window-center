using System.Runtime.InteropServices;
using WindowCenter.App.Native;
using static WindowCenter.App.Native.NativeMethods;

namespace WindowCenter.App.Infrastructure;

/// <summary>请求以管理员身份重新启动自身的结果；失败时保留 Win32 错误码用于诊断。</summary>
public sealed record ElevationLaunchResult(bool Succeeded, int Win32ErrorCode, string Message);

/// <summary>
/// 当前进程的令牌提升状态，以及通过 ShellExecuteEx(runas) 重新启动自身的封装。
/// 只在用户启用了“以管理员身份运行”偏好时才会被调用；不修改 exe 清单、不绕过 UIPI。
/// 令牌状态在进程生命周期内不变，读取一次后缓存。
/// </summary>
public static class ProcessElevation
{
    private static readonly (bool Elevated, int Type) State = ReadTokenState();

    /// <summary>当前进程是否运行在已提升的管理员令牌下。</summary>
    public static bool IsCurrentProcessElevated => State.Elevated;

    /// <summary>TokenElevationType：1=Default，2=Full，3=Limited（已过滤的管理员）。</summary>
    public static int ElevationType => State.Type;

    /// <summary>
    /// 当前进程能否提升为管理员：已提升，或拥有已过滤的 Limited 管理员令牌。
    /// 标准用户为 Default 且未提升，runas 会要求输入其他账户的凭据并以那个账户的配置文件运行，因此不提供。
    /// </summary>
    public static bool CanElevate => State.Elevated || State.Type == TOKEN_ELEVATION_TYPE_LIMITED;

    /// <summary>
    /// 以 runas 动词启动指定可执行文件。返回成功仅表示新进程已创建；父进程随后应退出。
    /// 用户取消 UAC（错误 1223）或系统拒绝时返回失败，不抛出异常。
    /// </summary>
    public static ElevationLaunchResult TryStartElevated(string executablePath, string parameters, string? workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return new ElevationLaunchResult(false, 0, "无法确定当前程序路径。");
        }

        var info = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            fMask = SEE_MASK_NOCLOSEPROCESS | SEE_MASK_NOASYNC | SEE_MASK_FLAG_NO_UI,
            hwnd = IntPtr.Zero,
            lpVerb = "runas",
            lpFile = executablePath,
            lpParameters = parameters,
            lpDirectory = workingDirectory,
            nShow = SW_SHOWNORMAL,
        };

        try
        {
            if (!ShellExecuteExW(ref info))
            {
                var error = Marshal.GetLastWin32Error();
                return new ElevationLaunchResult(false, error, DescribeFailure(error));
            }

            return new ElevationLaunchResult(true, 0, "已请求以管理员身份启动。");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException and not AccessViolationException)
        {
            return new ElevationLaunchResult(false, 0, "无法以管理员身份启动：" + ex.Message);
        }
        finally
        {
            if (info.hProcess != IntPtr.Zero)
            {
                _ = CloseHandle(info.hProcess);
            }
        }
    }

    /// <summary>
    /// 等待父进程退出，最多等待 timeoutMilliseconds。等待只是避免新实例与尚未退出的父进程
    /// 在单实例互斥器上竞争；进程不存在、无法打开或超时都直接返回，不抛出异常。
    /// </summary>
    public static bool WaitForProcessExit(int processId, int timeoutMilliseconds)
    {
        if (processId <= 0 || timeoutMilliseconds <= 0)
        {
            return false;
        }

        var handle = IntPtr.Zero;
        try
        {
            handle = OpenProcess(SYNCHRONIZE, false, (uint)processId);
            if (handle == IntPtr.Zero)
            {
                return false;
            }

            return WaitForSingleObject(handle, (uint)timeoutMilliseconds) == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (handle != IntPtr.Zero)
            {
                _ = CloseHandle(handle);
            }
        }
    }

    private static string DescribeFailure(int errorCode) => errorCode switch
    {
        ERROR_CANCELLED => "管理员权限请求已取消。",
        _ => $"无法以管理员身份启动（Win32 错误 {errorCode}）。",
    };

    private static (bool Elevated, int Type) ReadTokenState()
    {
        var token = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, out token) || token == IntPtr.Zero)
            {
                return (false, TOKEN_ELEVATION_TYPE_DEFAULT);
            }

            var elevated = false;
            if (GetTokenInformation(token, TOKEN_ELEVATION_CLASS, out var elevation, sizeof(int), out _))
            {
                elevated = elevation != 0;
            }

            var type = TOKEN_ELEVATION_TYPE_DEFAULT;
            if (GetTokenInformation(token, TOKEN_ELEVATION_TYPE_CLASS, out var elevationType, sizeof(int), out _))
            {
                type = elevationType;
            }

            return (elevated, type);
        }
        catch
        {
            return (false, TOKEN_ELEVATION_TYPE_DEFAULT);
        }
        finally
        {
            if (token != IntPtr.Zero)
            {
                _ = CloseHandle(token);
            }
        }
    }
}
