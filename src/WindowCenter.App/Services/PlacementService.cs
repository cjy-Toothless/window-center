using System.ComponentModel;
using System.Runtime.InteropServices;
using WindowCenter.App.Infrastructure;
using WindowCenter.App.Native;
using WindowCenter.Core;

namespace WindowCenter.App.Services;

/// <summary>一次居中请求的终态。</summary>
public enum PlacementStatus
{
    /// <summary>窗口已经满足 1px 容差，没有写入。</summary>
    AlreadyCentered,

    /// <summary>已调用 SetWindowPos 并用实际 DWM 可见边界核验居中。</summary>
    Moved,

    /// <summary>SetWindowPos 返回访问被拒绝（目标可能以管理员身份运行）。</summary>
    AccessDenied,

    /// <summary>没有目标：句柄为空或窗口已销毁。</summary>
    NoTarget,

    /// <summary>未通过对应策略的资格判定。</summary>
    NotEligible,

    /// <summary>显示器热插拔、工作区变化或布局失效导致取消。</summary>
    LayoutChanged,

    /// <summary>调用方取消、被更新的手动请求取消自动操作，或操作已被取代。</summary>
    Cancelled,

    /// <summary>有界核验超时（包括 DPI 调整后迟迟不稳定）。</summary>
    TimedOut,

    /// <summary>已请求移动但未生效，或窗口在移动过程中变为不可放置状态。</summary>
    NotApplied,

    /// <summary>其他 Win32 失败或内部异常（不向外抛出）。</summary>
    Failed,

    /// <summary>自动操作因手动优先或同一窗口已有操作而跳过；不视为错误。</summary>
    Skipped,
}

/// <summary>结构化的居中结果，带可直接展示的中文消息。</summary>
public sealed record PlacementResult
{
    public PlacementStatus Status { get; init; }

    /// <summary>可读的中文结果说明（错误时说明原因）。</summary>
    public string Message { get; init; } = string.Empty;

    public IntPtr WindowHandle { get; init; }

    public WindowEligibilityReason? EligibilityReason { get; init; }

    /// <summary>本次实际采用（或已居中时对应当前位置）的居中计算。</summary>
    public CenterResult? Center { get; init; }

    public RectInt? WorkArea { get; init; }

    public RectInt? ObservedOuterBounds { get; init; }

    public RectInt? ObservedVisibleBounds { get; init; }

    /// <summary>调用 SetWindowPos 的总次数（含失败与 DPI 补正）。</summary>
    public int SetWindowPosAttempts { get; init; }

    /// <summary>首次移动之外的补正次数；最多 1 次。</summary>
    public int CorrectionAttempts { get; init; }

    public int Win32ErrorCode { get; init; }

    public bool Succeeded => Status is PlacementStatus.AlreadyCentered or PlacementStatus.Moved;

    public bool Moved => Status == PlacementStatus.Moved;

    public bool WasSkipped => Status == PlacementStatus.Skipped;

    public bool WasAccessDenied => Status == PlacementStatus.AccessDenied;
}

/// <summary>
/// 手动居中服务。所有窗口调用都在构造时所在的 UI 线程执行；可从任意线程调用
/// <see cref="CenterAsync"/>，内部会先切回 UI 线程再访问窗口。
/// 同一窗口的操作串行化：手动请求优先于自动操作并会取消该窗口的自动待办，
/// 但自动操作永远不会取消或阻塞手动请求；重复的手动请求按顺序执行并在已居中时不写入。
/// </summary>
public sealed class PlacementService
{
    private const int VerificationTimeoutMs = 700;
    private const int PollIntervalMs = 35;
    private const int LayoutStabilityMs = 100;
    private const int LayoutSettleTimeoutMs = 800;

    private const string CancelledMessage = "居中操作已取消。";
    private const string MovedMessage = "窗口已移动并核验居中。";
    private const string MovedWithCorrectionMessage = "窗口已移动并核验居中（已完成一次跨显示器 DPI 补正）。";
    private const string AccessDeniedMessage =
        "无法移动目标窗口：访问被拒绝。目标窗口可能以管理员身份运行，请以相同权限运行本工具后重试。";

    private readonly UiThreadDispatcher _ui;
    private readonly Dictionary<IntPtr, WindowOperation> _operations = new();
    private readonly Dictionary<IntPtr, int> _manualIntentCounts = new();
    private ExcludedProgramSet _excludedPrograms;

    /// <param name="uiSynchronizationContext">UI 同步上下文；为空时使用当前上下文或惰性创建 WinForms 上下文。</param>
    /// <param name="excludedPrograms">手动策略同样遵守的排除程序集合；之后可用 <see cref="SetExcludedPrograms"/> 替换。</param>
    public PlacementService(
        SynchronizationContext? uiSynchronizationContext = null,
        ExcludedProgramSet? excludedPrograms = null)
    {
        _ui = new UiThreadDispatcher(uiSynchronizationContext);
        _excludedPrograms = excludedPrograms ?? new ExcludedProgramSet();
    }

    public bool IsOnUiThread => _ui.IsCurrent;

    /// <summary>当前手动策略使用的排除程序集合。实时修改只影响之后的判定。</summary>
    public ExcludedProgramSet ExcludedPrograms => Volatile.Read(ref _excludedPrograms);

    /// <summary>
    /// 手动居中请求在 UI 线程开始、实际等待/取得窗口操作之前触发。
    /// 协调器订阅它来撤销该窗口待办的自动移动；订阅者异常会被隔离。
    /// </summary>
    public event Action<IntPtr>? ManualMoveRequested;

    /// <summary>原子替换手动策略的排除程序集合。非法项抛出 ArgumentException 且不改变原集合。</summary>
    public void SetExcludedPrograms(IEnumerable<string> programs)
    {
        ArgumentNullException.ThrowIfNull(programs);
        var replacement = ExcludedProgramSet.From(programs);
        Interlocked.Exchange(ref _excludedPrograms, replacement);
    }

    /// <summary>手动居中指定窗口；只在通过手动策略时执行，异常与取消都以结果返回。</summary>
    public Task<PlacementResult> CenterAsync(IntPtr hwnd, CancellationToken cancellationToken = default)
        => CenterAsync(hwnd, IntPtr.Zero, cancellationToken);

    /// <summary>
    /// 手动居中指定窗口，并可选地只放行一个自身窗口句柄。仅当调用方已确认用户开启了手动居中自身窗口，
    /// 且句柄确为本工具设置窗口时才传入；零保持排除全部自身窗口，自动居中路径从不传入句柄。
    /// </summary>
    public async Task<PlacementResult> CenterAsync(
        IntPtr hwnd,
        IntPtr allowedManualOwnWindowHandle,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (!_ui.IsCurrent)
            {
                await _ui.SwitchToUiAsync();
            }

            _ui.EnsureContextOnCurrentThread();
            cancellationToken.ThrowIfCancellationRequested();

            if (hwnd == IntPtr.Zero)
            {
                return CreateResult(PlacementStatus.NoTarget, hwnd, "没有可居中的目标窗口。");
            }

            return await CenterManualOnUiAsync(hwnd, allowedManualOwnWindowHandle, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return CreateResult(PlacementStatus.Cancelled, hwnd, CancelledMessage);
        }
        catch (Exception ex)
        {
            return CreateFailed(hwnd, ex);
        }
    }

    /// <summary>手动居中当前前台窗口（相当于先取 GetForegroundWindow 再调用 <see cref="CenterAsync"/>）。</summary>
    public async Task<PlacementResult> CenterForegroundAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (!_ui.IsCurrent)
            {
                await _ui.SwitchToUiAsync();
            }

            _ui.EnsureContextOnCurrentThread();
            cancellationToken.ThrowIfCancellationRequested();
            var foreground = WindowNative.GetForegroundWindowHandle();
            return await CenterAsync(foreground, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return CreateResult(PlacementStatus.Cancelled, IntPtr.Zero, CancelledMessage);
        }
        catch (Exception ex)
        {
            return CreateFailed(IntPtr.Zero, ex);
        }
    }

    /// <summary>
    /// 仅供 <see cref="AutomaticCenterCoordinator"/> 调用：自动居中单个已到期的窗口。
    /// 若同一窗口已有手动/自动操作或存在手动意图，直接返回 Skipped；绝不取消手动操作。
    /// </summary>
    internal async Task<PlacementResult> CenterAutomaticallyAsync(
        IntPtr hwnd,
        ExcludedProgramSet excludedPrograms,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (!_ui.IsCurrent)
            {
                await _ui.SwitchToUiAsync();
            }

            _ui.EnsureContextOnCurrentThread();
            cancellationToken.ThrowIfCancellationRequested();

            if (hwnd == IntPtr.Zero)
            {
                return CreateResult(PlacementStatus.NoTarget, hwnd, "没有可居中的目标窗口。");
            }

            if (_operations.ContainsKey(hwnd) || GetManualIntentCount(hwnd) > 0)
            {
                return CreateResult(
                    PlacementStatus.Skipped,
                    hwnd,
                    "该窗口正在执行其他居中操作（手动优先），已跳过本次自动居中。");
            }

            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var operation = new WindowOperation(isManual: false, linkedCts);
            _operations[hwnd] = operation;
            try
            {
                return await ExecutePlacementOnUiAsync(
                    hwnd,
                    excludedPrograms ?? new ExcludedProgramSet(),
                    WindowCenteringPolicy.Automatic,
                    IntPtr.Zero,
                    operation.Cts.Token);
            }
            finally
            {
                if (_operations.TryGetValue(hwnd, out var current) && ReferenceEquals(current, operation))
                {
                    _operations.Remove(hwnd);
                }

                operation.Cts.Dispose();
                operation.Completion.TrySetResult(true);
            }
        }
        catch (OperationCanceledException)
        {
            return CreateResult(PlacementStatus.Cancelled, hwnd, CancelledMessage);
        }
        catch (Exception ex)
        {
            return CreateFailed(hwnd, ex);
        }
    }

    private async Task<PlacementResult> CenterManualOnUiAsync(
        IntPtr hwnd,
        IntPtr allowedManualOwnWindowHandle,
        CancellationToken cancellationToken)
    {
        IncrementManualIntent(hwnd);
        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        WindowOperation? operation = null;
        try
        {
            NotifyManualMoveRequested(hwnd);

            // 串行化同一窗口：对自动操作，手动请求将其取消并等待收尾；对已有的手动操作，
            // 只等待它完成，不取消它，因此手动调用不会因自动待办被取消。
            while (_operations.TryGetValue(hwnd, out var existing))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!existing.IsManual)
                {
                    existing.Cts.Cancel();
                }

                await existing.Completion.Task.WaitAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            operation = new WindowOperation(isManual: true, linkedCts);
            _operations[hwnd] = operation;
            var excluded = Volatile.Read(ref _excludedPrograms);
            return await ExecutePlacementOnUiAsync(
                hwnd,
                excluded,
                WindowCenteringPolicy.Manual,
                allowedManualOwnWindowHandle,
                operation.Cts.Token);
        }
        finally
        {
            if (operation is not null)
            {
                if (_operations.TryGetValue(hwnd, out var current) && ReferenceEquals(current, operation))
                {
                    _operations.Remove(hwnd);
                }

                operation.Cts.Dispose();
                operation.Completion.TrySetResult(true);
            }
            else
            {
                linkedCts.Dispose();
            }

            DecrementManualIntent(hwnd);
        }
    }

    private async Task<PlacementResult> ExecutePlacementOnUiAsync(
        IntPtr hwnd,
        ExcludedProgramSet excludedPrograms,
        WindowCenteringPolicy policy,
        IntPtr allowedManualOwnWindowHandle,
        CancellationToken cancellationToken)
    {
        var evaluator = new WindowEligibilityEvaluator(excludedPrograms, policy, allowedManualOwnWindowHandle);

        if (!WindowNative.TryDescribe(hwnd, out var initial))
        {
            return CreateResult(PlacementStatus.NoTarget, hwnd, "目标窗口已关闭或不存在。");
        }

        var initialEligibility = evaluator.Evaluate(initial);
        if (!initialEligibility.IsEligible)
        {
            return CreateNotEligible(hwnd, initial, initialEligibility.Reason);
        }

        if (!WindowNative.TryGetWorkAreaAtCursor(out var monitor) || !monitor.HasValidWorkArea)
        {
            return CreateResult(
                PlacementStatus.LayoutChanged,
                hwnd,
                "无法读取鼠标所在显示器的工作区，已取消居中。",
                observed: initial);
        }

        if (!CenteringCalculator.TryCalculate(monitor.WorkArea, initial.OuterBounds, initial.VisibleBounds, out var initialCenter))
        {
            return CreateResult(
                PlacementStatus.NotEligible,
                hwnd,
                "目标窗口当前没有有效的可见边界，无法计算居中位置。",
                WindowEligibilityReason.InvalidBounds,
                observed: initial);
        }

        if (initialCenter.IsAlreadyCentered)
        {
            return CreateResult(
                PlacementStatus.AlreadyCentered,
                hwnd,
                "窗口已经居中，无需移动。",
                center: initialCenter,
                workArea: monitor.WorkArea,
                observed: initial);
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 真正执行移动前再取一次最新状态；目标工作区仍是执行开始时鼠标所在显示器的工作区。
        if (!WindowNative.TryDescribe(hwnd, out var beforeMove))
        {
            return CreateResult(PlacementStatus.NoTarget, hwnd, "目标窗口已关闭或不存在。");
        }

        var beforeEligibility = evaluator.Evaluate(beforeMove);
        if (!beforeEligibility.IsEligible)
        {
            return CreateNotEligible(hwnd, beforeMove, beforeEligibility.Reason);
        }

        if (!CenteringCalculator.TryCalculate(monitor.WorkArea, beforeMove.OuterBounds, beforeMove.VisibleBounds, out var firstCenter))
        {
            return CreateResult(
                PlacementStatus.NotEligible,
                hwnd,
                "目标窗口当前没有有效的可见边界，无法计算居中位置。",
                WindowEligibilityReason.InvalidBounds,
                observed: beforeMove);
        }

        if (firstCenter.IsAlreadyCentered)
        {
            return CreateResult(
                PlacementStatus.AlreadyCentered,
                hwnd,
                "窗口已经居中，无需移动。",
                center: firstCenter,
                workArea: monitor.WorkArea,
                observed: beforeMove);
        }

        if (!WindowNative.IsMonitorLayoutUnchanged(monitor, out _))
        {
            return CreateResult(
                PlacementStatus.LayoutChanged,
                hwnd,
                "显示器或工作区布局已变化，已取消本次居中。",
                center: firstCenter,
                workArea: monitor.WorkArea,
                observed: beforeMove);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var baselineDpi = WindowNative.GetWindowDpi(hwnd);
        var baselineOuter = beforeMove.OuterBounds;
        var baselineVisible = beforeMove.VisibleBounds;
        var appliedCenter = firstCenter;
        WindowDescriptor observed = beforeMove;
        var attempts = 1;
        var corrections = 0;

        if (!TrySetWindowPosition(hwnd, firstCenter, out var moveError))
        {
            return CreateMoveFailure(
                hwnd,
                moveError,
                appliedCenter,
                monitor.WorkArea,
                observed,
                attempts,
                corrections);
        }

        var verifyDeadline = Environment.TickCount64 + VerificationTimeoutMs;
        var layoutChangeObserved = false;
        var correctionIssued = false;
        long layoutSettleDeadline = 0;
        var hasLayoutSample = false;
        var layoutStable = false;
        long layoutStableSince = 0;
        var sampleOuter = default(RectInt);
        var sampleVisible = default(RectInt);
        var sampleDpi = 0u;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!WindowNative.IsMonitorLayoutUnchanged(monitor, out _))
            {
                return CreateResult(
                    PlacementStatus.LayoutChanged,
                    hwnd,
                    "显示器或工作区布局已变化，已取消本次居中。",
                    center: appliedCenter,
                    workArea: monitor.WorkArea,
                    observed: observed,
                    attempts: attempts,
                    corrections: corrections);
            }

            if (!WindowNative.TryDescribe(hwnd, out var current))
            {
                return CreateResult(
                    PlacementStatus.NoTarget,
                    hwnd,
                    "目标窗口在居中过程中已关闭。",
                    center: appliedCenter,
                    workArea: monitor.WorkArea,
                    attempts: attempts,
                    corrections: corrections);
            }

            observed = current;
            var currentEligibility = evaluator.Evaluate(current);
            if (!currentEligibility.IsEligible)
            {
                return CreateResult(
                    PlacementStatus.NotApplied,
                    hwnd,
                    $"窗口在居中过程中变为不可放置状态：{DescribeEligibility(currentEligibility.Reason)}",
                    currentEligibility.Reason,
                    center: appliedCenter,
                    workArea: monitor.WorkArea,
                    observed: observed,
                    attempts: attempts,
                    corrections: corrections);
            }

            var now = Environment.TickCount64;
            var currentDpi = WindowNative.GetWindowDpi(hwnd);
            var sizeChanged =
                current.OuterBounds.Width != baselineOuter.Width ||
                current.OuterBounds.Height != baselineOuter.Height ||
                current.VisibleBounds.Width != baselineVisible.Width ||
                current.VisibleBounds.Height != baselineVisible.Height;
            var layoutChanged = currentDpi != baselineDpi || sizeChanged;

            if (!CenteringCalculator.TryCalculate(
                    monitor.WorkArea,
                    current.OuterBounds,
                    current.VisibleBounds,
                    out var currentCenter))
            {
                return CreateResult(
                    PlacementStatus.NotApplied,
                    hwnd,
                    "窗口当前边界无效，无法核验居中。",
                    WindowEligibilityReason.InvalidBounds,
                    center: appliedCenter,
                    workArea: monitor.WorkArea,
                    observed: observed,
                    attempts: attempts,
                    corrections: corrections);
            }

            if (!layoutChanged)
            {
                if (currentCenter.IsAlreadyCentered)
                {
                    return CreateResult(
                        PlacementStatus.Moved,
                        hwnd,
                        corrections > 0 ? MovedWithCorrectionMessage : MovedMessage,
                        center: appliedCenter,
                        workArea: monitor.WorkArea,
                        observed: observed,
                        attempts: attempts,
                        corrections: corrections);
                }

                if (now >= verifyDeadline)
                {
                    var unchanged =
                        current.OuterBounds == baselineOuter &&
                        current.VisibleBounds == baselineVisible;
                    if (unchanged)
                    {
                        var hint = WindowNative.IsProcessAccessDenied((uint)current.ProcessId)
                            ? " 目标进程可能以管理员身份运行，请以相同权限运行本工具后重试。"
                            : string.Empty;
                        return CreateResult(
                            PlacementStatus.NotApplied,
                            hwnd,
                            "已请求移动窗口，但窗口位置没有生效。窗口可能无响应或权限不足（例如以管理员身份运行）。" + hint,
                            center: appliedCenter,
                            workArea: monitor.WorkArea,
                            observed: observed,
                            attempts: attempts,
                            corrections: corrections);
                    }

                    return CreateResult(
                        PlacementStatus.TimedOut,
                        hwnd,
                        "窗口未在限定时间内到达居中位置。",
                        center: appliedCenter,
                        workArea: monitor.WorkArea,
                        observed: observed,
                        attempts: attempts,
                        corrections: corrections);
                }
            }
            else
            {
                // 跨显示器 DPI 改变或窗口被 DPI 重排：等边界连续稳定满 LayoutStabilityMs，
                // 再用同一目标工作区补正一次；期间不追随后续应用自己的移动。
                if (!layoutChangeObserved)
                {
                    layoutChangeObserved = true;
                    layoutSettleDeadline = now + LayoutSettleTimeoutMs;
                    hasLayoutSample = false;
                    layoutStable = false;
                }

                if (!hasLayoutSample ||
                    sampleOuter != current.OuterBounds ||
                    sampleVisible != current.VisibleBounds ||
                    sampleDpi != currentDpi)
                {
                    sampleOuter = current.OuterBounds;
                    sampleVisible = current.VisibleBounds;
                    sampleDpi = currentDpi;
                    layoutStableSince = now;
                    hasLayoutSample = true;
                    layoutStable = false;
                }
                else if (!layoutStable && now - layoutStableSince >= LayoutStabilityMs)
                {
                    layoutStable = true;
                }

                if (layoutStable)
                {
                    if (currentCenter.IsAlreadyCentered)
                    {
                        return CreateResult(
                            PlacementStatus.Moved,
                            hwnd,
                            corrections > 0 ? MovedWithCorrectionMessage : MovedMessage,
                            center: appliedCenter,
                            workArea: monitor.WorkArea,
                            observed: observed,
                            attempts: attempts,
                            corrections: corrections);
                    }

                    if (!correctionIssued)
                    {
                        if (!WindowNative.IsMonitorLayoutUnchanged(monitor, out _))
                        {
                            return CreateResult(
                                PlacementStatus.LayoutChanged,
                                hwnd,
                                "显示器或工作区布局已变化，已取消本次居中。",
                                center: appliedCenter,
                                workArea: monitor.WorkArea,
                                observed: observed,
                                attempts: attempts,
                                corrections: corrections);
                        }

                        cancellationToken.ThrowIfCancellationRequested();

                        // 最多额外一次 SetWindowPos：基于稳定后的新边界重新计算目标，工作区不变。
                        appliedCenter = currentCenter;
                        baselineOuter = current.OuterBounds;
                        baselineVisible = current.VisibleBounds;
                        baselineDpi = currentDpi;
                        attempts++;
                        corrections++;
                        correctionIssued = true;
                        if (!TrySetWindowPosition(hwnd, appliedCenter, out var correctionError))
                        {
                            return CreateMoveFailure(
                                hwnd,
                                correctionError,
                                appliedCenter,
                                monitor.WorkArea,
                                observed,
                                attempts,
                                corrections);
                        }

                        verifyDeadline = Environment.TickCount64 + VerificationTimeoutMs;
                        layoutChangeObserved = false;
                        hasLayoutSample = false;
                        layoutStable = false;
                        layoutSettleDeadline = 0;
                    }
                    else
                    {
                        return CreateResult(
                            PlacementStatus.TimedOut,
                            hwnd,
                            "窗口在跨显示器 DPI 调整后未能通过一次补正达到居中位置。",
                            center: appliedCenter,
                            workArea: monitor.WorkArea,
                            observed: observed,
                            attempts: attempts,
                            corrections: corrections);
                    }
                }
                else if (now > layoutSettleDeadline)
                {
                    return CreateResult(
                        PlacementStatus.TimedOut,
                        hwnd,
                        "窗口在跨显示器 DPI 调整后未在限定时间内稳定，未完成居中。",
                        center: appliedCenter,
                        workArea: monitor.WorkArea,
                        observed: observed,
                        attempts: attempts,
                        corrections: corrections);
                }
            }

            await DelayOnUiAsync(PollIntervalMs, cancellationToken);
        }
    }

    private async Task DelayOnUiAsync(int milliseconds, CancellationToken cancellationToken)
    {
        await Task.Delay(milliseconds, cancellationToken);
        if (!_ui.IsCurrent)
        {
            await _ui.SwitchToUiAsync();
        }

        _ui.EnsureContextOnCurrentThread();
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static bool TrySetWindowPosition(IntPtr hwnd, CenterResult center, out int errorCode)
    {
        errorCode = 0;
        var target = center.TargetOuterBounds;
        if (NativeMethods.SetWindowPos(
                hwnd,
                IntPtr.Zero,
                target.X,
                target.Y,
                0,
                0,
                NativeMethods.PlacementMoveFlags))
        {
            return true;
        }

        errorCode = Marshal.GetLastWin32Error();
        return false;
    }

    private static PlacementResult CreateMoveFailure(
        IntPtr hwnd,
        int errorCode,
        CenterResult appliedCenter,
        RectInt workArea,
        WindowDescriptor observed,
        int attempts,
        int corrections)
    {
        if (errorCode == NativeMethods.ERROR_ACCESS_DENIED)
        {
            return CreateResult(
                PlacementStatus.AccessDenied,
                hwnd,
                AccessDeniedMessage,
                center: appliedCenter,
                workArea: workArea,
                observed: observed,
                attempts: attempts,
                corrections: corrections,
                win32ErrorCode: errorCode);
        }

        var systemMessage = new Win32Exception(errorCode).Message;
        return CreateResult(
            PlacementStatus.Failed,
            hwnd,
            $"移动窗口失败（Win32 错误 {errorCode}）：{systemMessage}",
            center: appliedCenter,
            workArea: workArea,
            observed: observed,
            attempts: attempts,
            corrections: corrections,
            win32ErrorCode: errorCode);
    }

    private static PlacementResult CreateNotEligible(
        IntPtr hwnd,
        WindowDescriptor observed,
        WindowEligibilityReason reason)
    {
        return CreateResult(
            PlacementStatus.NotEligible,
            hwnd,
            "无法居中：" + DescribeEligibility(reason),
            reason,
            observed: observed);
    }

    private static PlacementResult CreateFailed(IntPtr hwnd, Exception exception)
    {
        var message = exception is InvalidOperationException or UnauthorizedAccessException
            ? "居中操作失败：" + exception.Message
            : $"居中操作发生内部错误（{exception.GetType().Name}）。";
        return CreateResult(PlacementStatus.Failed, hwnd, message);
    }

    private static PlacementResult CreateResult(
        PlacementStatus status,
        IntPtr hwnd,
        string message,
        WindowEligibilityReason? reason = null,
        CenterResult? center = null,
        RectInt? workArea = null,
        WindowDescriptor? observed = null,
        int attempts = 0,
        int corrections = 0,
        int win32ErrorCode = 0)
    {
        return new PlacementResult
        {
            Status = status,
            WindowHandle = hwnd,
            Message = message,
            EligibilityReason = reason,
            Center = center,
            WorkArea = workArea,
            ObservedOuterBounds = observed?.OuterBounds,
            ObservedVisibleBounds = observed?.VisibleBounds,
            SetWindowPosAttempts = attempts,
            CorrectionAttempts = corrections,
            Win32ErrorCode = win32ErrorCode,
        };
    }

    private static string DescribeEligibility(WindowEligibilityReason reason)
    {
        return reason switch
        {
            WindowEligibilityReason.InvalidHandle => "目标窗口无效或已关闭。",
            WindowEligibilityReason.NotTopLevel => "目标不是顶层窗口，不能居中。",
            WindowEligibilityReason.NotVisible => "目标窗口当前不可见。",
            WindowEligibilityReason.Minimized => "目标窗口已最小化，不会还原它。",
            WindowEligibilityReason.Maximized => "目标窗口已最大化，不会还原它。",
            WindowEligibilityReason.Cloaked => "目标窗口处于隐藏或其他虚拟桌面（cloaked）状态。",
            WindowEligibilityReason.OwnProcess => "目标窗口属于本工具自身。",
            WindowEligibilityReason.ShellSurface => "目标是任务栏、桌面或系统提示等 Shell 表面。",
            WindowEligibilityReason.NotificationAreaPopup => "目标是任务栏通知区域的弹出菜单或浮层，默认不参与居中。",
            WindowEligibilityReason.InvalidBounds => "目标窗口当前没有有效的可见边界。",
            WindowEligibilityReason.ExcludedApplication => "目标程序在排除列表中。",
            WindowEligibilityReason.ToolWindow => "目标工具窗口不参与自动居中。",
            WindowEligibilityReason.NoActivate => "目标窗口不接收激活，不参与自动居中。",
            _ => "目标窗口不符合居中条件。",
        };
    }

    private void IncrementManualIntent(IntPtr hwnd)
    {
        _manualIntentCounts.TryGetValue(hwnd, out var count);
        _manualIntentCounts[hwnd] = count + 1;
    }

    private void DecrementManualIntent(IntPtr hwnd)
    {
        if (!_manualIntentCounts.TryGetValue(hwnd, out var count))
        {
            return;
        }

        if (count <= 1)
        {
            _manualIntentCounts.Remove(hwnd);
        }
        else
        {
            _manualIntentCounts[hwnd] = count - 1;
        }
    }

    private int GetManualIntentCount(IntPtr hwnd)
    {
        return _manualIntentCounts.TryGetValue(hwnd, out var count) ? count : 0;
    }

    private void NotifyManualMoveRequested(IntPtr hwnd)
    {
        var handlers = ManualMoveRequested;
        if (handlers is null)
        {
            return;
        }

        foreach (Action<IntPtr> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(hwnd);
            }
            catch
            {
                // 订阅者（例如协调器）的错误不得影响手动居中。
            }
        }
    }

    private sealed class WindowOperation
    {
        public WindowOperation(bool isManual, CancellationTokenSource cts)
        {
            IsManual = isManual;
            Cts = cts;
        }

        public bool IsManual { get; }

        public CancellationTokenSource Cts { get; }

        public TaskCompletionSource<bool> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
