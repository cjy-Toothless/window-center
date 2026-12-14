using System.Runtime.InteropServices;
using Microsoft.Win32;
using WindowCenter.App.Infrastructure;
using WindowCenter.App.Native;
using WindowCenter.Core;
using WinFormsTimer = System.Windows.Forms.Timer;

namespace WindowCenter.App.Services;

/// <summary>自动居中单次移动尝试的结果事件参数（始终在 UI 线程触发）。</summary>
public sealed class AutoMoveResultEventArgs : EventArgs
{
    public AutoMoveResultEventArgs(PlacementResult result)
    {
        Result = result;
    }

    public PlacementResult Result { get; }

    public PlacementStatus Status => Result.Status;

    public bool Succeeded => Result.Succeeded;

    public bool Moved => Result.Moved;
}

/// <summary>协调器运行期错误（例如恢复时无法安装钩子）；不包含窗口标题等隐私内容。</summary>
public sealed class CoordinatorErrorEventArgs : EventArgs
{
    public CoordinatorErrorEventArgs(string message)
    {
        Message = message;
    }

    public string Message { get; }
}

/// <summary><see cref="AutomaticCenterCoordinator.Enable()"/> 的结构化结果。</summary>
public sealed record AutomaticCenterEnableResult(
    bool Enabled,
    bool BaselineEstablished,
    string? Error,
    int Win32ErrorCode = 0)
{
    public bool Succeeded => Error is null;
}

/// <summary>
/// 自动居中协调器。负责事件唤醒 + 约 2 秒低频核对、约 35ms 的稳定检查计时器、
/// 有界自动移动队列、会话/电源/显示设置处理；不弹窗、不直接写日志，只通过事件报告。
/// 构造、Enable/ApplySettings/Disable/SetExcludedPrograms/ResetBaseline/Dispose 应在 UI 线程调用。
/// Enable 是同步的：安装钩子后、返回前用当前全部顶层窗口建立基线，已有窗口不会被追溯触发；
/// 重复 Enable 会取消旧待办、重装钩子并用新的完整快照重建基线（幂等，不会重复订阅或泄漏钩子）。
/// </summary>
public sealed class AutomaticCenterCoordinator : IDisposable
{
    public const int MaintenanceIntervalMs = 2000;
    public const int StabilityCheckIntervalMs = 35;
    public const int MaxQueuedAutomaticMoves = 32;
    public const int MaxConcurrentAutomaticMoves = 1;

    private readonly UiThreadDispatcher _ui;
    private readonly AutomaticCenterEngine _engine;
    private readonly PlacementService _placement;
    private readonly WinFormsTimer _maintenanceTimer;
    private readonly WinFormsTimer _stabilityTimer;
    private readonly NativeMethods.WinEventDelegate _winEventCallback;
    private readonly Queue<IntPtr> _moveQueue = new();
    private readonly HashSet<IntPtr> _queuedHandles = new();
    private readonly Dictionary<IntPtr, ActiveMove> _activeMoves = new();

    private CancellationTokenSource _autoScopeCts = new();
    private BroadcastMessageWindow? _broadcastWindow;
    private IntPtr _destroyShowHideHook;
    private IntPtr _cloakHook;
    private bool _systemEventsSubscribed;
    private bool _enabled;
    private bool _paused;
    private bool _disposed;
    private bool _isLocked;
    private bool _isSuspended;
    private bool _observationRequested;
    private bool _observationScheduled;
    private bool _pumpingMoves;
    private long _scopeGeneration;

    /// <param name="placementService">与手动居中共享的 PlacementService；为空时创建并暴露一个。</param>
    /// <param name="engine">Core 自动居中状态机；为空时使用默认参数。</param>
    public AutomaticCenterCoordinator(
        PlacementService? placementService = null,
        AutomaticCenterEngine? engine = null)
    {
        _ui = new UiThreadDispatcher();
        _placement = placementService ?? new PlacementService();
        _engine = engine ?? new AutomaticCenterEngine();

        // 统一初始排除集合：宿主若预先给 engine 设置了集合则以 engine 为准；
        // 若只预先配置了 PlacementService 的手动集合，则保留它并同步给 engine。
        if (_engine.ExcludedPrograms.Count == 0 && _placement.ExcludedPrograms.Count > 0)
        {
            _engine.ExcludedPrograms = ExcludedProgramSet.From(_placement.ExcludedPrograms.Items);
        }
        else
        {
            _placement.SetExcludedPrograms(_engine.ExcludedPrograms);
        }

        _winEventCallback = OnWinEvent;
        _maintenanceTimer = new WinFormsTimer { Interval = MaintenanceIntervalMs };
        _maintenanceTimer.Tick += OnMaintenanceTick;
        _stabilityTimer = new WinFormsTimer { Interval = StabilityCheckIntervalMs };
        _stabilityTimer.Tick += OnStabilityTick;
        _placement.ManualMoveRequested += OnPlacementManualMoveRequested;
    }

    public PlacementService Placement => _placement;

    public AutomaticCenterEngine Engine => _engine;

    /// <summary>当前自动居中是否处于启用状态（可能因会话锁定/睡眠而暂停，见 IsPaused）。</summary>
    public bool IsEnabled => _enabled;

    /// <summary>是否因会话锁定/断开或系统睡眠而暂停并卸下了钩子与计时器。</summary>
    public bool IsPaused => _paused;

    /// <summary>最近一次运行期错误的中文说明；没有时为 null。</summary>
    public string? LastError { get; private set; }

    /// <summary>当前自动策略使用的规范化排除程序名列表。</summary>
    public IReadOnlyList<string> ExcludedPrograms => _engine.ExcludedPrograms.Items;

    /// <summary>
    /// 每次实际执行的自动移动尝试结束时触发一次（UI 线程）。Cancelled/Skipped 不上报，
    /// 避免手动优先或暂停/显示变化取消时刷屏；失败详情见 Result。
    /// </summary>
    public event EventHandler<AutoMoveResultEventArgs>? AutoMoveFinished;

    /// <summary>AutoMoveFinished 中 Succeeded=false 的子集；宿主可只订阅它记录失败。</summary>
    public event EventHandler<AutoMoveResultEventArgs>? AutoMoveFailed;

    /// <summary>运行期错误（如恢复时钩子安装失败）；处理器异常被隔离，不弹窗。</summary>
    public event EventHandler<CoordinatorErrorEventArgs>? ErrorOccurred;

    /// <summary>
    /// 用当前排除集合启用自动居中：同步安装钩子并建立基线后返回。
    /// 已启用时再次调用会取消旧待办并用最新窗口重建基线，不会叠加计时器或事件订阅。
    /// </summary>
    public AutomaticCenterEnableResult Enable()
    {
        return EnableCore(exclusions: null);
    }

    /// <summary>
    /// 用指定排除程序列表启用自动居中（先规范化；非法列表返回失败且不改变现有状态）。
    /// 同步建立基线；重复 Enable 行为同 <see cref="Enable()"/>。
    /// </summary>
    public AutomaticCenterEnableResult Enable(IEnumerable<string> excludedPrograms)
    {
        ArgumentNullException.ThrowIfNull(excludedPrograms);
        ExcludedProgramSet set;
        try
        {
            set = ExcludedProgramSet.From(excludedPrograms);
        }
        catch (ArgumentException ex)
        {
            return new AutomaticCenterEnableResult(false, false, "排除程序列表无效：" + ex.Message);
        }

        return EnableCore(set);
    }

    /// <summary>
    /// 用设置中的排除程序列表启用自动居中。始终启用（是否启用由宿主根据 settings.AutoCenterEnabled
    /// 决定）；若要自动按该开关启用/关闭，请用 <see cref="ApplySettings"/>。
    /// </summary>
    public AutomaticCenterEnableResult Enable(WindowCenterSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Enable(settings.ExcludedPrograms ?? Array.Empty<string>());
    }

    /// <summary>
    /// 按设置应用：AutoCenterEnabled=true 时等价于 Enable(settings)；false 时等价于 Disable()
    /// 并返回 Enabled=false 的成功结果。
    /// </summary>
    public AutomaticCenterEnableResult ApplySettings(WindowCenterSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.AutoCenterEnabled)
        {
            Disable();
            return new AutomaticCenterEnableResult(false, false, null);
        }

        return Enable(settings);
    }

    /// <summary>
    /// 关闭自动居中：清空待办、取消并停止自动移动、停表、卸载 WinEvent 钩子、退订 SystemEvents
    /// 并销毁隐藏广播窗口。可重复调用；在非 UI 线程调用时投递到 UI 线程执行。
    /// </summary>
    public void Disable()
    {
        if (_disposed)
        {
            return;
        }

        if (!_ui.IsCurrent)
        {
            try
            {
                _ui.Post(DisableOnUiThread);
            }
            catch
            {
            }

            return;
        }

        DisableOnUiThread();
    }

    /// <summary>
    /// 替换自动策略的排除程序集合（规范化、去重、排序）。若集合实际变化且已启用且未暂停，
    /// 立即取消旧待办并重建基线；当前已有窗口不追溯触发。排除列表同时同步到共享 PlacementService
    /// 的手动策略（可随后再单独修改 Placement.ExcludedPrograms）。必须在 UI 线程调用。
    /// </summary>
    public void SetExcludedPrograms(IEnumerable<string> programs)
    {
        ArgumentNullException.ThrowIfNull(programs);
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(AutomaticCenterCoordinator));
        }

        if (!_ui.IsCurrent)
        {
            throw new InvalidOperationException("SetExcludedPrograms 必须在 UI 线程调用。");
        }

        var replacement = ExcludedProgramSet.From(programs);
        var current = _engine.ExcludedPrograms.Items;
        var unchanged = current.Count == replacement.Count &&
                        current.SequenceEqual(replacement.Items, StringComparer.Ordinal);
        _engine.ExcludedPrograms = replacement;
        _placement.SetExcludedPrograms(replacement);
        if (!unchanged && _enabled && !_paused)
        {
            try
            {
                ResetBaselineCore();
            }
            catch (Exception ex)
            {
                LastError = "重置自动居中基线失败：" + ex.Message;
            }
        }
    }

    /// <summary>
    /// 立即取消旧待办与自动移动，并用当前全部窗口重建基线（不追溯已有窗口）。
    /// 已关闭或暂停时无操作；必须在 UI 线程调用。
    /// </summary>
    public void ResetBaseline()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(AutomaticCenterCoordinator));
        }

        if (!_ui.IsCurrent)
        {
            throw new InvalidOperationException("ResetBaseline 必须在 UI 线程调用。");
        }

        if (!_enabled || _paused)
        {
            return;
        }

        try
        {
            ResetBaselineCore();
        }
        catch (Exception ex)
        {
            LastError = "重置自动居中基线失败：" + ex.Message;
        }
    }

    /// <summary>
    /// 释放钩子、计时器、自动移动取消源、SystemEvents 订阅与隐藏广播窗口。可重复调用；
    /// 之后不能再次 Enable。会先撤下所有事件，不触发宿主回调。
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _placement.ManualMoveRequested -= OnPlacementManualMoveRequested;
        }
        catch
        {
        }

        try
        {
            StopAllTimers();
        }
        catch
        {
        }

        try
        {
            CancelAllAutomaticWork();
        }
        catch
        {
        }

        try
        {
            _engine.Disable();
        }
        catch
        {
        }

        try
        {
            DetachWinEventHooks();
        }
        catch
        {
        }

        try
        {
            UnsubscribeSystemEvents();
        }
        catch
        {
        }

        try
        {
            DisposeBroadcastWindow();
        }
        catch
        {
        }

        try
        {
            _maintenanceTimer.Tick -= OnMaintenanceTick;
            _maintenanceTimer.Dispose();
        }
        catch
        {
        }

        try
        {
            _stabilityTimer.Tick -= OnStabilityTick;
            _stabilityTimer.Dispose();
        }
        catch
        {
        }

        try
        {
            _autoScopeCts.Dispose();
        }
        catch
        {
        }

        AutoMoveFinished = null;
        AutoMoveFailed = null;
        ErrorOccurred = null;
    }

    private AutomaticCenterEnableResult EnableCore(ExcludedProgramSet? exclusions)
    {
        if (_disposed)
        {
            return new AutomaticCenterEnableResult(false, false, "自动居中协调器已释放。");
        }

        try
        {
            if (!_ui.IsCurrent)
            {
                return new AutomaticCenterEnableResult(false, false, "必须在 UI 线程上启用自动居中。");
            }

            _ui.EnsureContextOnCurrentThread();
            LastError = null;

            // 重复 Enable / 重新启用：先撤下旧会话的钩子、计时器与待办，随后用最新快照重建基线。
            DetachWinEventHooks();
            StopAllTimers();
            CancelAllAutomaticWork();
            try
            {
                _engine.Disable();
            }
            catch
            {
            }

            _observationRequested = false;
            _paused = false;
            _isLocked = false;
            _isSuspended = false;

            if (exclusions is not null)
            {
                _engine.ExcludedPrograms = exclusions;
                _placement.SetExcludedPrograms(exclusions);
            }

            SubscribeSystemEvents();
            EnsureBroadcastWindow();
            if (!InstallWinEventHooks(out var hookError, out var hookErrorCode))
            {
                CleanupAfterEnableFailure();
                return new AutomaticCenterEnableResult(false, false, hookError, hookErrorCode);
            }

            _enabled = true;

            // 同步基线：安装钩子后、本方法返回前枚举当前全部顶层窗口并交给引擎 Enable。
            // OUTOFCONTEXT 钩子事件只会在消息循环继续后投递，因此不会被追溯触发。
            ResetBaselineCore();
            if (!_maintenanceTimer.Enabled)
            {
                _maintenanceTimer.Start();
            }

            UpdateStabilityTimer();
            return new AutomaticCenterEnableResult(true, true, null);
        }
        catch (Exception ex)
        {
            try
            {
                CleanupAfterEnableFailure();
            }
            catch
            {
            }

            return new AutomaticCenterEnableResult(false, false, "启用自动居中失败：" + ex.Message);
        }
    }

    private void DisableOnUiThread()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _enabled = false;
            _paused = false;
            _isLocked = false;
            _isSuspended = false;
            _observationRequested = false;
            StopAllTimers();
            CancelAllAutomaticWork();
            try
            {
                _engine.Disable();
            }
            catch
            {
            }

            DetachWinEventHooks();
            UnsubscribeSystemEvents();
            DisposeBroadcastWindow();
        }
        catch (Exception ex)
        {
            LastError = "关闭自动居中时发生错误：" + ex.Message;
        }
    }

    private void CleanupAfterEnableFailure()
    {
        _enabled = false;
        _paused = false;
        _isLocked = false;
        _isSuspended = false;
        _observationRequested = false;
        StopAllTimers();
        CancelAllAutomaticWork();
        try
        {
            _engine.Disable();
        }
        catch
        {
        }

        DetachWinEventHooks();
        UnsubscribeSystemEvents();
        DisposeBroadcastWindow();
    }

    /// <summary>取消旧待办/自动移动并用当前完整快照重建基线；要求已启用且未暂停。</summary>
    private void ResetBaselineCore()
    {
        if (_disposed || !_enabled || _paused)
        {
            return;
        }

        CancelAllAutomaticWork();
        _observationRequested = false;
        var snapshot = WindowNative.EnumerateTopLevelWindows();
        _engine.Enable(snapshot, Environment.TickCount64);
        UpdateStabilityTimer();
    }

    private void OnMaintenanceTick(object? sender, EventArgs e)
    {
        try
        {
            if (_disposed || !_enabled || _paused)
            {
                return;
            }

            ObserveNow();
        }
        catch (Exception ex)
        {
            LastError = "自动居中定期核对失败：" + ex.Message;
        }
    }

    private void OnStabilityTick(object? sender, EventArgs e)
    {
        try
        {
            if (_disposed || !_enabled || _paused)
            {
                return;
            }

            ObserveNow();
        }
        catch (Exception ex)
        {
            LastError = "自动居中稳定检查失败：" + ex.Message;
        }
    }

    /// <summary>取新快照调用 Core Observe，把 Ready 窗口排入有界队列并更新稳定检查计时器。</summary>
    private void ObserveNow()
    {
        if (_disposed || !_enabled || _paused)
        {
            return;
        }

        var snapshot = WindowNative.EnumerateTopLevelWindows();
        var ready = _engine.Observe(snapshot, Environment.TickCount64, SnapshotCompleteness.Complete);
        for (var i = 0; i < ready.Count; i++)
        {
            EnqueueMove(ready[i]);
        }

        UpdateStabilityTimer();
        PumpMoveQueue();
    }

    private void ProcessScheduledObservation()
    {
        _observationScheduled = false;
        if (_disposed || !_enabled || _paused || !_observationRequested)
        {
            return;
        }

        _observationRequested = false;
        try
        {
            ObserveNow();
        }
        catch (Exception ex)
        {
            LastError = "自动居中观察失败：" + ex.Message;
        }
    }

    private void EnqueueMove(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        // 同一窗口不重复排队、不并发移动；超出有界容量时丢弃最新请求。
        if (_activeMoves.ContainsKey(hwnd) || _queuedHandles.Contains(hwnd))
        {
            return;
        }

        if (_moveQueue.Count >= MaxQueuedAutomaticMoves)
        {
            return;
        }

        _moveQueue.Enqueue(hwnd);
        _queuedHandles.Add(hwnd);
    }

    private void PumpMoveQueue()
    {
        if (_disposed || !_enabled || _paused || _pumpingMoves)
        {
            return;
        }

        _pumpingMoves = true;
        try
        {
            while (_activeMoves.Count < MaxConcurrentAutomaticMoves && _moveQueue.Count > 0)
            {
                var hwnd = _moveQueue.Dequeue();
                _queuedHandles.Remove(hwnd);
                if (_activeMoves.ContainsKey(hwnd))
                {
                    continue;
                }

                StartAutomaticMove(hwnd);
            }
        }
        finally
        {
            _pumpingMoves = false;
        }
    }

    private void StartAutomaticMove(IntPtr hwnd)
    {
        CancellationTokenSource linked;
        try
        {
            linked = CancellationTokenSource.CreateLinkedTokenSource(_autoScopeCts.Token);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        var state = new ActiveMove(hwnd, linked, _scopeGeneration);
        _activeMoves[hwnd] = state;
        state.Task = RunAutomaticMoveAsync(state);
    }

    private async Task RunAutomaticMoveAsync(ActiveMove state)
    {
        PlacementResult result;
        try
        {
            result = await _placement.CenterAutomaticallyAsync(
                state.Handle,
                _engine.ExcludedPrograms,
                state.Cts.Token);
        }
        catch (Exception ex)
        {
            result = new PlacementResult
            {
                Status = PlacementStatus.Failed,
                WindowHandle = state.Handle,
                Message = "自动居中发生内部错误：" + ex.Message,
            };
        }

        try
        {
            if (!_disposed &&
                _enabled &&
                !_paused &&
                state.Generation == _scopeGeneration &&
                result.Status is not (PlacementStatus.Skipped or PlacementStatus.Cancelled))
            {
                var args = new AutoMoveResultEventArgs(result);
                RaiseSafely(AutoMoveFinished, args);
                if (!result.Succeeded)
                {
                    RaiseSafely(AutoMoveFailed, args);
                }
            }
        }
        catch
        {
            // 事件派发失败不得拖垮协调器。
        }
        finally
        {
            try
            {
                state.Cts.Dispose();
            }
            catch
            {
            }

            if (_activeMoves.TryGetValue(state.Handle, out var current) && ReferenceEquals(current, state))
            {
                _activeMoves.Remove(state.Handle);
            }

            if (!_disposed)
            {
                try
                {
                    PumpMoveQueue();
                }
                catch
                {
                }

                try
                {
                    UpdateStabilityTimer();
                }
                catch
                {
                }
            }
        }
    }

    private void OnPlacementManualMoveRequested(IntPtr hwnd)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            // ManualMoveRequested 在 PlacementService 的 UI 线程触发；再投递一次保证在协调器 UI 线程执行。
            _ui.Post(() => HandleManualMoveRequested(hwnd));
        }
        catch
        {
        }
    }

    private void HandleManualMoveRequested(IntPtr hwnd)
    {
        try
        {
            if (_disposed || !_enabled || _paused)
            {
                return;
            }

            RemoveQueuedMove(hwnd);
            if (_activeMoves.TryGetValue(hwnd, out var active))
            {
                try
                {
                    active.Cts.Cancel();
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }

    private void RemoveQueuedMove(IntPtr hwnd)
    {
        if (!_queuedHandles.Remove(hwnd))
        {
            return;
        }

        var count = _moveQueue.Count;
        for (var i = 0; i < count; i++)
        {
            var item = _moveQueue.Dequeue();
            if (item != hwnd)
            {
                _moveQueue.Enqueue(item);
            }
        }
    }

    private void UpdateStabilityTimer()
    {
        try
        {
            var shouldRun = !_disposed && _enabled && !_paused && _engine.IsEnabled && _engine.PendingCount > 0;
            if (shouldRun)
            {
                if (!_stabilityTimer.Enabled)
                {
                    _stabilityTimer.Start();
                }
            }
            else if (_stabilityTimer.Enabled)
            {
                _stabilityTimer.Stop();
            }
        }
        catch
        {
            try
            {
                _stabilityTimer.Stop();
            }
            catch
            {
            }
        }
    }

    private void StopAllTimers()
    {
        try
        {
            _maintenanceTimer.Stop();
        }
        catch
        {
        }

        try
        {
            _stabilityTimer.Stop();
        }
        catch
        {
        }
    }

    private void CancelAllAutomaticWork()
    {
        _scopeGeneration++;
        var oldScope = _autoScopeCts;
        _autoScopeCts = new CancellationTokenSource();
        try
        {
            oldScope.Cancel();
        }
        catch
        {
        }
        finally
        {
            try
            {
                oldScope.Dispose();
            }
            catch
            {
            }
        }

        _moveQueue.Clear();
        _queuedHandles.Clear();
        if (_activeMoves.Count == 0)
        {
            return;
        }

        foreach (var active in _activeMoves.Values)
        {
            try
            {
                active.Cts.Cancel();
            }
            catch
            {
            }
        }

        _activeMoves.Clear();
    }

    private void RequestObservation()
    {
        if (_disposed || !_enabled || _paused)
        {
            return;
        }

        _observationRequested = true;
        if (_observationScheduled)
        {
            return;
        }

        _observationScheduled = true;
        try
        {
            _ui.Post(ProcessScheduledObservation);
        }
        catch
        {
            _observationScheduled = false;
        }
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        try
        {
            if (_disposed || !_enabled || _paused)
            {
                return;
            }

            if (hwnd == IntPtr.Zero || idObject != NativeMethods.OBJID_WINDOW || idChild != NativeMethods.CHILDID_SELF)
            {
                return;
            }

            var relevant = eventType is
                NativeMethods.EVENT_OBJECT_DESTROY or
                NativeMethods.EVENT_OBJECT_SHOW or
                NativeMethods.EVENT_OBJECT_HIDE or
                NativeMethods.EVENT_OBJECT_CLOAKED or
                NativeMethods.EVENT_OBJECT_UNCLOAKED;
            if (!relevant)
            {
                return;
            }

            // 显示/隐藏/cloak 只关心顶层窗口；销毁事件在句柄已失效时仍请求完整快照，
            // 由引擎的缺失保活与句柄身份检查处理，不在这里访问可能已释放的资源。
            if (eventType == NativeMethods.EVENT_OBJECT_DESTROY)
            {
                if (!WindowNative.IsTopLevelWindowOrGone(hwnd))
                {
                    return;
                }
            }
            else if (!WindowNative.IsTopLevelWindow(hwnd))
            {
                return;
            }

            RequestObservation();
        }
        catch
        {
            // WinEvent 回调异常必须被吞掉，不得影响其他应用的窗口事件投递。
        }
    }

    private bool InstallWinEventHooks(out string error, out int errorCode)
    {
        error = string.Empty;
        errorCode = 0;
        DetachWinEventHooks();
        try
        {
            var flags = NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS;
            _destroyShowHideHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_OBJECT_DESTROY,
                NativeMethods.EVENT_OBJECT_HIDE,
                IntPtr.Zero,
                _winEventCallback,
                0,
                0,
                flags);
            if (_destroyShowHideHook == IntPtr.Zero)
            {
                errorCode = Marshal.GetLastWin32Error();
                error = $"无法安装窗口显示/隐藏/销毁事件钩子（Win32 错误 {errorCode}）。";
                DetachWinEventHooks();
                return false;
            }

            _cloakHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_OBJECT_CLOAKED,
                NativeMethods.EVENT_OBJECT_UNCLOAKED,
                IntPtr.Zero,
                _winEventCallback,
                0,
                0,
                flags);
            if (_cloakHook == IntPtr.Zero)
            {
                errorCode = Marshal.GetLastWin32Error();
                error = $"无法安装窗口 cloaked/uncloaked 事件钩子（Win32 错误 {errorCode}）。";
                DetachWinEventHooks();
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            DetachWinEventHooks();
            error = "安装窗口事件钩子失败：" + ex.Message;
            return false;
        }
    }

    private void DetachWinEventHooks()
    {
        if (_destroyShowHideHook != IntPtr.Zero)
        {
            var hook = _destroyShowHideHook;
            _destroyShowHideHook = IntPtr.Zero;
            try
            {
                _ = NativeMethods.UnhookWinEvent(hook);
            }
            catch
            {
            }
        }

        if (_cloakHook != IntPtr.Zero)
        {
            var hook = _cloakHook;
            _cloakHook = IntPtr.Zero;
            try
            {
                _ = NativeMethods.UnhookWinEvent(hook);
            }
            catch
            {
            }
        }

    }

    private void SubscribeSystemEvents()
    {
        if (_systemEventsSubscribed)
        {
            return;
        }

        _systemEventsSubscribed = true;
        try
        {
            SystemEvents.SessionSwitch += OnSystemSessionSwitch;
            SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;
            SystemEvents.DisplaySettingsChanged += OnSystemDisplaySettingsChanged;
        }
        catch
        {
            // 任一步失败都撤掉已经挂上的订阅，避免残留处理器引用协调器。
            UnsubscribeSystemEvents();
            throw;
        }
    }

    private void UnsubscribeSystemEvents()
    {
        if (!_systemEventsSubscribed)
        {
            return;
        }

        _systemEventsSubscribed = false;
        try
        {
            SystemEvents.SessionSwitch -= OnSystemSessionSwitch;
        }
        catch
        {
        }

        try
        {
            SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged;
        }
        catch
        {
        }

        try
        {
            SystemEvents.DisplaySettingsChanged -= OnSystemDisplaySettingsChanged;
        }
        catch
        {
        }
    }

    private void OnSystemSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        var reason = e.Reason;
        PostSystemEvent(() => HandleSessionSwitch(reason));
    }

    private void OnSystemPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        var mode = e.Mode;
        PostSystemEvent(() => HandlePowerModeChanged(mode));
    }

    private void OnSystemDisplaySettingsChanged(object? sender, EventArgs e)
    {
        PostSystemEvent(HandleDisplayOrWorkAreaChanged);
    }

    /// <summary>SystemEvents 可能在工作线程触发：统一投递到协调器 UI 线程再处理。</summary>
    private void PostSystemEvent(Action action)
    {
        try
        {
            _ui.Post(() =>
            {
                if (_disposed)
                {
                    return;
                }

                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    LastError = "处理系统事件失败：" + ex.Message;
                }
            });
        }
        catch
        {
            // 上下文尚未初始化或已销毁：忽略系统事件，不允许异常外泄。
        }
    }

    private void HandleSessionSwitch(SessionSwitchReason reason)
    {
        if (_disposed || !_enabled)
        {
            return;
        }

        switch (reason)
        {
            case SessionSwitchReason.SessionLock:
            case SessionSwitchReason.ConsoleDisconnect:
            case SessionSwitchReason.RemoteDisconnect:
            case SessionSwitchReason.SessionLogoff:
                _isLocked = true;
                PauseCore();
                break;

            case SessionSwitchReason.SessionUnlock:
            case SessionSwitchReason.ConsoleConnect:
            case SessionSwitchReason.RemoteConnect:
            case SessionSwitchReason.SessionLogon:
                _isLocked = false;
                TryResumeCore();
                break;
        }
    }

    private void HandlePowerModeChanged(PowerModes mode)
    {
        if (_disposed || !_enabled)
        {
            return;
        }

        switch (mode)
        {
            case PowerModes.Suspend:
                _isSuspended = true;
                PauseCore();
                break;

            case PowerModes.Resume:
                _isSuspended = false;
                TryResumeCore();
                break;
        }
    }

    private void PauseCore()
    {
        if (_disposed || !_enabled || _paused)
        {
            return;
        }

        // 暂停期间卸下 WinEvent 钩子、停止计时器、取消自动移动并清空待办；
        // 保留 SystemEvents 订阅与广播窗口，以便接收解锁/恢复/显示变化。
        _paused = true;
        _observationRequested = false;
        try
        {
            StopAllTimers();
        }
        catch
        {
        }

        try
        {
            CancelAllAutomaticWork();
        }
        catch
        {
        }

        try
        {
            _engine.Disable();
        }
        catch
        {
        }

        DetachWinEventHooks();
    }

    private void TryResumeCore()
    {
        if (_disposed || !_enabled || !_paused || _isLocked || _isSuspended)
        {
            return;
        }

        if (!InstallWinEventHooks(out var error, out var errorCode))
        {
            LastError = error;
            ReportError(error);
            return;
        }

        _paused = false;
        try
        {
            // 恢复/解锁：从当前完整快照重新建立基线，绝不使用暂停前的坐标或待办。
            ResetBaselineCore();
            if (!_maintenanceTimer.Enabled)
            {
                _maintenanceTimer.Start();
            }

            UpdateStabilityTimer();
            LastError = null;
        }
        catch (Exception ex)
        {
            LastError = "恢复自动居中失败：" + ex.Message;
            ReportError(LastError);
        }
    }

    private void HandleDisplayOrWorkAreaChanged()
    {
        if (_disposed || !_enabled || _paused)
        {
            return;
        }

        try
        {
            // 显示设置/工作区变化：取消旧坐标下的待办与进行中自动移动，并用新快照重建基线。
            ResetBaselineCore();
        }
        catch (Exception ex)
        {
            LastError = "处理显示/工作区变化失败：" + ex.Message;
        }
    }

    private void EnsureBroadcastWindow()
    {
        if (_broadcastWindow is not null)
        {
            return;
        }

        var window = new BroadcastMessageWindow();
        window.WorkAreaChanged += OnWorkAreaChanged;
        _broadcastWindow = window;
    }

    private void DisposeBroadcastWindow()
    {
        var window = _broadcastWindow;
        _broadcastWindow = null;
        if (window is null)
        {
            return;
        }

        try
        {
            window.WorkAreaChanged -= OnWorkAreaChanged;
        }
        catch
        {
        }

        try
        {
            window.Dispose();
        }
        catch
        {
        }
    }

    private void OnWorkAreaChanged()
    {
        try
        {
            HandleDisplayOrWorkAreaChanged();
        }
        catch (Exception ex)
        {
            LastError = "处理工作区变化失败：" + ex.Message;
        }
    }

    private void ReportError(string message)
    {
        var handlers = ErrorOccurred;
        if (handlers is null)
        {
            return;
        }

        var args = new CoordinatorErrorEventArgs(message);
        foreach (EventHandler<CoordinatorErrorEventArgs> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, args);
            }
            catch
            {
            }
        }
    }

    private void RaiseSafely(EventHandler<AutoMoveResultEventArgs>? handlers, AutoMoveResultEventArgs args)
    {
        if (handlers is null)
        {
            return;
        }

        foreach (EventHandler<AutoMoveResultEventArgs> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, args);
            }
            catch
            {
                // 宿主日志/UI 回调异常不得中断自动居中。
            }
        }
    }

    private sealed class ActiveMove
    {
        public ActiveMove(IntPtr handle, CancellationTokenSource cts, long generation)
        {
            Handle = handle;
            Cts = cts;
            Generation = generation;
        }

        public IntPtr Handle { get; }

        public CancellationTokenSource Cts { get; }

        public long Generation { get; }

        public Task? Task { get; set; }
    }
}
