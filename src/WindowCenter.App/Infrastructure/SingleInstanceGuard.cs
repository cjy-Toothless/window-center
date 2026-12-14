using System.Diagnostics;

namespace WindowCenter.App.Infrastructure;

/// <summary>
/// 当前 Windows 会话内的单实例互斥器。默认名位于 Local\ 命名空间并带会话 ID；
/// 构造后一直持有句柄直到 Dispose。第二个实例会得到 IsPrimary=false 且 Error=null。
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    public const string DefaultNamePrefix = @"Local\WindowCenter.SingleInstance";

    private Mutex? _mutex;
    private bool _ownsMutex;
    private bool _disposed;

    /// <param name="mutexName">自定义名称；不带命名空间前缀时会自动加 Local\，确保按会话隔离。</param>
    public SingleInstanceGuard(string? mutexName = null)
    {
        MutexName = NormalizeMutexName(mutexName);
        try
        {
            var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
            if (createdNew)
            {
                _mutex = mutex;
                _ownsMutex = true;
                IsPrimary = true;
            }
            else
            {
                _mutex = mutex;
                _ownsMutex = false;
                IsPrimary = false;
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            // 已存在但当前权限打不开：通常意味着不同权限级别的实例已持有它。
            IsPrimary = false;
            Error = "无法访问单实例互斥器，可能已有其他实例在运行：" + ex.Message;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 创建失败时采用失败开放策略，避免因互斥器问题阻止主程序启动。
            IsPrimary = true;
            Error = "无法创建单实例互斥器，本次运行不启用单实例限制：" + ex.Message;
        }
    }

    public string MutexName { get; }

    /// <summary>是否为本会话的主实例。创建互斥器本身失败时为 true（失败开放）且 Error 非空。</summary>
    public bool IsPrimary { get; }

    public bool IsAnotherInstanceRunning => !IsPrimary;

    /// <summary>创建/打开互斥器时的中文错误说明；正常取得主实例或发现重复实例时为 null。</summary>
    public string? Error { get; }

    public bool IsDisposed => _disposed;

    /// <summary>
    /// 只读探测会话内是否已有实例，不创建也不持有互斥器。访问被拒（通常是已有一个提升权限的实例）
    /// 按“已存在”处理；其他异常按“未发现”处理，交给随后真正的构造流程。
    /// </summary>
    public static bool IsInstanceRunning(string? mutexName = null)
    {
        var name = NormalizeMutexName(mutexName);
        try
        {
            using var existing = Mutex.OpenExisting(name);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    /// <summary>释放互斥器。主实例会先尝试 ReleaseMutex，再关闭句柄；可重复调用。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var mutex = _mutex;
        _mutex = null;
        if (mutex is null)
        {
            return;
        }

        try
        {
            if (_ownsMutex)
            {
                try
                {
                    mutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                    // Dispose 发生在非持有线程：直接关闭句柄，不向外抛出。
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }
        finally
        {
            _ownsMutex = false;
            try
            {
                mutex.Dispose();
            }
            catch
            {
            }
        }
    }

    private static string NormalizeMutexName(string? customName)
    {
        if (!string.IsNullOrWhiteSpace(customName))
        {
            var trimmed = customName.Trim();
            if (trimmed.StartsWith(@"Local\", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith(@"Global\", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }

            return @"Local\" + trimmed;
        }

        try
        {
            var sessionId = Process.GetCurrentProcess().SessionId;
            return $"{DefaultNamePrefix}.{sessionId}";
        }
        catch
        {
            return DefaultNamePrefix;
        }
    }
}
