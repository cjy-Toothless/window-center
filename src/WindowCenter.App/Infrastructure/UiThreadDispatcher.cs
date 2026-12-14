using System.Windows.Forms;

namespace WindowCenter.App.Infrastructure;

/// <summary>
/// 服务内部使用的 UI 线程调度器。构造时记录 UI 线程与可用的同步上下文；
/// 若 WinForms 消息循环尚未安装上下文，在 UI 线程首次使用时惰性创建并安装。
/// </summary>
internal sealed class UiThreadDispatcher
{
    private readonly int _threadId;
    private SynchronizationContext? _context;

    public UiThreadDispatcher(SynchronizationContext? context = null)
    {
        _threadId = Environment.CurrentManagedThreadId;
        _context = context ?? SynchronizationContext.Current;
    }

    public bool IsCurrent => Environment.CurrentManagedThreadId == _threadId;

    /// <summary>只允许在 UI 线程调用；确保默认 await 捕获到 UI 同步上下文。</summary>
    public void EnsureContextOnCurrentThread()
    {
        if (!IsCurrent)
        {
            throw new InvalidOperationException("当前不在 UI 线程上，不能执行窗口调用。");
        }

        var context = _context;
        if (context is null || SynchronizationContext.Current is null)
        {
            var current = SynchronizationContext.Current;
            if (current is null)
            {
                current = context ?? new WindowsFormsSynchronizationContext();
                SynchronizationContext.SetSynchronizationContext(current);
            }

            if (context is null)
            {
                _context = current;
            }
        }
    }

    /// <summary>
    /// 从任意线程切回 UI 线程。调用方保持默认 await 同步上下文捕获；
    /// 完成源不带 RunContinuationsAsynchronously，使无同步上下文的调用方在线程内联恢复。
    /// </summary>
    public Task SwitchToUiAsync()
    {
        if (IsCurrent)
        {
            return Task.CompletedTask;
        }

        var context = Volatile.Read(ref _context);
        if (context is null)
        {
            return Task.FromException(new InvalidOperationException(
                "尚未在 UI 线程初始化同步上下文，无法把调用切回 UI 线程。"));
        }

        var completion = new TaskCompletionSource<object?>(TaskCreationOptions.None);
        try
        {
            context.Post(
                static state => ((TaskCompletionSource<object?>)state!).TrySetResult(null),
                completion);
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }

        return completion.Task;
    }

    /// <summary>把动作异步投递到 UI 线程；动作及投递中的异常被隔离。</summary>
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var context = Volatile.Read(ref _context);
        if (context is null)
        {
            if (!IsCurrent)
            {
                throw new InvalidOperationException("UI 同步上下文尚未初始化，无法投递 UI 动作。");
            }

            EnsureContextOnCurrentThread();
            context = _context;
        }

        if (context is null)
        {
            throw new InvalidOperationException("无法取得 UI 同步上下文。");
        }

        context.Post(
            static state =>
            {
                try
                {
                    ((Action)state!)();
                }
                catch
                {
                    // UI 回调异常不得拖垮宿主。
                }
            },
            action);
    }
}
