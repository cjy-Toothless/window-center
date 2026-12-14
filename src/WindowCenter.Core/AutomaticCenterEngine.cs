namespace WindowCenter.Core;

/// <summary>快照完整性。用于避免把观察列表的短暂遗漏误当成窗口销毁。</summary>
public enum SnapshotCompleteness
{
    /// <summary>快照包含当前所有相关窗口；缺失的句柄进入保活宽限期。</summary>
    Complete,

    /// <summary>快照只是部分列表（例如事件触发的增量刷新）；缺失句柄不推进销毁计时。</summary>
    Partial,
}

/// <summary>
/// 自动居中纯逻辑状态机，不创建计时器、不读取系统时间、不执行任何 Win32 调用。
/// 外层（App）负责按单调毫秒时钟轮询/事件唤醒，把同一份快照喂给 <see cref="Observe"/>，
/// 对返回的句柄调用 <see cref="CenteringCalculator"/> 并用 SetWindowPos 移动窗口。
///
/// 触发语义：
/// 1. “出现”只由 WS_VISIBLE 的上升沿定义：新发现的句柄首次观察时已可见，或已跟踪窗口从
///    IsVisible=false 变为 true。一次出现最多产生一次输出。
/// 2. 同一已跟踪窗口在 IsVisible 保持 true 时，从最小化/最大化还原、cloak/uncloak、
///    重复观察都不会开启新的出现。若旧出现仍未输出：最小化/最大化等硬性不合格会取消它；
///    cloak 只暂停稳定计时并保留待办（见第 3 点）。只有先隐藏（IsVisible=false）再重新可见
///    才会重新触发。
/// 3. 新出现时若硬性资格不满足（工具窗口、不可激活、排除应用、最小化、最大化、
///    非顶层、本进程、Shell 表面），本次出现立即被消费，之后仅这些状态改变不会补触发。
///    只有“暂时 cloaked（例如 WinUI/UWP 窗口刚 Show 时的 DWM 隐藏）”与“矩形暂无有效面积”
///    被视为窗口仍在成形：保留待办，等待取消隐藏且尺寸有效并稳定，直到总等待预算耗尽。
///    待办期间暂时 cloaked 不清除待办，但 cloaked 期间不计稳定时长（取消隐藏后重新计时）。
/// 4. 出现后在总等待预算 <see cref="MaxWaitMs"/> 内，外矩形与可见矩形连续保持不变满
///    <see cref="StabilityDelayMs"/> 才输出。某一稳定段若无法在预算内累计满稳定时长，
///    或窗口一直 cloaked / 矩形一直无效，则超时跳过并消费本次出现。
/// 5. 隐藏（IsVisible=false）、硬性不合资格、销毁或 <see cref="Disable"/> 都会取消待办；
///    暂时 cloaked 或矩形暂时无效只会暂停稳定计时，超过预算仍不合格才消费。销毁的判定见保活说明。
///
/// 观察列表遗漏与销毁：默认把快照当作完整快照。完整快照中暂未出现的已跟踪窗口只标记缺失，
/// 在 <see cref="MissingWindowGraceMs"/> 内保留全部状态（包括待办与稳定计时），重新出现时
/// 继续原有状态；连续缺失满宽限期才真正清理。对于本来就只包含部分窗口的快照，调用方必须
/// 传入 <see cref="SnapshotCompleteness.Partial"/>，此时缺失句柄完全不推进清理。
/// </summary>
public sealed class AutomaticCenterEngine
{
    public const int DefaultStabilityDelayMs = 120;
    public const int DefaultMaxWaitMs = 800;
    public const int DefaultMissingWindowGraceMs = 300;

    private readonly Dictionary<IntPtr, TrackedWindow> _windows = new();
    private readonly List<IntPtr> _output = new();
    private readonly HashSet<IntPtr> _presentThisCall = new();
    private WindowEligibilityEvaluator _eligibility;
    private ExcludedProgramSet _excludedPrograms;

    public AutomaticCenterEngine(
        ExcludedProgramSet? excludedPrograms = null,
        int stabilityDelayMs = DefaultStabilityDelayMs,
        int maxWaitMs = DefaultMaxWaitMs,
        int missingGraceMs = DefaultMissingWindowGraceMs)
    {
        if (stabilityDelayMs < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(stabilityDelayMs), "稳定时长不能为负数。");
        }

        if (maxWaitMs < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxWaitMs), "总等待时长不能为负数。");
        }

        if (missingGraceMs < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(missingGraceMs), "缺失保活时长不能为负数。");
        }

        if (maxWaitMs < stabilityDelayMs)
        {
            throw new ArgumentOutOfRangeException(nameof(maxWaitMs), "总等待时长不能小于稳定时长。");
        }

        _excludedPrograms = excludedPrograms ?? new ExcludedProgramSet();
        _eligibility = new WindowEligibilityEvaluator(_excludedPrograms, WindowCenteringPolicy.Automatic);
        StabilityDelayMs = stabilityDelayMs;
        MaxWaitMs = maxWaitMs;
        MissingWindowGraceMs = missingGraceMs;
    }

    public int StabilityDelayMs { get; }

    public int MaxWaitMs { get; }

    public int MissingWindowGraceMs { get; }

    public bool IsEnabled { get; private set; }

    /// <summary>当前仍在跟踪的窗口数（含处于缺失宽限期的窗口）。</summary>
    public int TrackedWindowCount => _windows.Count;

    /// <summary>当前有尚未输出且未被取消的“出现”的窗口数。</summary>
    public int PendingCount
    {
        get
        {
            var count = 0;
            foreach (var state in _windows.Values)
            {
                if (state.Pending is not null)
                {
                    count++;
                }
            }

            return count;
        }
    }

    /// <summary>
    /// 替换排除程序集合。旧集合上后续的修改不再影响本引擎；新集合上的修改实时生效。
    /// 替换不会追溯触发任何出现。
    /// </summary>
    public ExcludedProgramSet ExcludedPrograms
    {
        get => _excludedPrograms;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _excludedPrograms = value;
            _eligibility = new WindowEligibilityEvaluator(value, WindowCenteringPolicy.Automatic);
        }
    }

    /// <summary>
    /// 开启自动居中并建立基线：当前已有窗口无论可见、最小化或隐藏都只被记录，
    /// 不追溯触发。已有隐藏窗口之后变为 WS_VISIBLE 才会触发；已有可见窗口需先隐藏再显示。
    /// 再次调用会丢弃旧状态并重新建立基线。nowMs 为单调毫秒时钟。
    /// </summary>
    public void Enable(IEnumerable<WindowDescriptor> existingWindows, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(existingWindows);

        _windows.Clear();
        IsEnabled = true;

        foreach (var window in existingWindows)
        {
            if (window is null || window.Handle == IntPtr.Zero || _windows.ContainsKey(window.Handle))
            {
                continue;
            }

            _windows.Add(window.Handle, TrackedWindow.CreateBaseline(window));
        }
    }

    /// <summary>关闭自动居中：清空所有待办与跟踪状态，之后 Observe 返回空列表。</summary>
    public void Disable()
    {
        IsEnabled = false;
        _windows.Clear();
    }

    /// <summary>
    /// 明确的销毁通知（例如外层收到 WM_DESTROY 时）：立即取消待办并清理该句柄。
    /// 返回是否确实清理了一个已跟踪窗口。之后同一 HWND 再出现按新窗口处理。
    /// </summary>
    public bool RemoveWindow(IntPtr handle)
    {
        return _windows.Remove(handle);
    }

    /// <summary>
    /// 观察一轮快照，返回本轮达到稳定条件、可以移动的句柄，按快照中首次出现的顺序排列。
    /// 每个句柄在每轮最多返回一次；同一句柄在快照中重复出现时只处理第一项。
    /// nowMs 必须单调不减（外层使用同一毫秒时钟）。
    /// </summary>
    public IReadOnlyList<IntPtr> Observe(
        IReadOnlyList<WindowDescriptor> snapshot,
        long nowMs,
        SnapshotCompleteness completeness = SnapshotCompleteness.Complete)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (!Enum.IsDefined(completeness))
        {
            throw new ArgumentOutOfRangeException(nameof(completeness), "未知的快照完整性。");
        }

        _output.Clear();
        _presentThisCall.Clear();

        if (!IsEnabled)
        {
            return Array.Empty<IntPtr>();
        }

        foreach (var window in snapshot)
        {
            if (window is null || window.Handle == IntPtr.Zero || !_presentThisCall.Add(window.Handle))
            {
                continue;
            }

            TrackedWindow? state = null;
            if (_windows.TryGetValue(window.Handle, out var existing))
            {
                if (existing.HasSameIdentity(window))
                {
                    state = existing;
                }
                else
                {
                    // 句柄被复用：旧窗口视为已销毁，取消其待办，本项按全新窗口处理。
                    _windows.Remove(window.Handle);
                }
            }

            if (state is null)
            {
                state = TrackedWindow.CreateNew(window);
                _windows.Add(window.Handle, state);

                if (window.IsVisible)
                {
                    TryOpenOccurrence(state, window, nowMs);
                }
            }
            else
            {
                state.MissingSinceMs = null;

                if (!state.IsVisible && window.IsVisible)
                {
                    // 隐藏后的重新显示：开启一次新的出现。
                    state.Pending = null;
                    TryOpenOccurrence(state, window, nowMs);
                }
                else if (state.IsVisible && !window.IsVisible)
                {
                    // 隐藏：立即取消待办并消费本次出现。
                    state.Pending = null;
                }

                // 最小化还原、最大化还原、cloak/uncloak 以及重复观察都不改变 IsVisible，
                // 因此不会走到 TryOpenOccurrence。
                state.IsVisible = window.IsVisible;
            }

            if (state.IsVisible)
            {
                ProcessPending(state, window, nowMs);
            }
        }

        if (completeness == SnapshotCompleteness.Complete)
        {
            CleanupMissingWindows(nowMs);
        }

        return _output.Count == 0 ? Array.Empty<IntPtr>() : _output.ToArray();
    }

    private void TryOpenOccurrence(TrackedWindow state, WindowDescriptor window, long nowMs)
    {
        var eligibility = _eligibility.Evaluate(window);

        // 硬性不合资格（工具/不可激活/排除应用/最小化/最大化/非顶层/本进程/Shell）
        // 时本次出现直接消费；暂时 cloaked（WinUI/UWP 刚 Show 时常见）与矩形暂时无效
        // 允许继续等待窗口成形，但总等待预算仍然从出现时刻开始计算。
        if (eligibility.IsEligible ||
            eligibility.Reason is WindowEligibilityReason.InvalidBounds or WindowEligibilityReason.Cloaked)
        {
            state.Pending = new PendingOccurrence(nowMs);
        }
    }

    private void ProcessPending(TrackedWindow state, WindowDescriptor window, long nowMs)
    {
        var pending = state.Pending;
        if (pending is null)
        {
            return;
        }

        var eligibility = _eligibility.Evaluate(window);

        if (eligibility.Reason is WindowEligibilityReason.InvalidBounds or WindowEligibilityReason.Cloaked)
        {
            // 暂时 cloaked 或还没有有效面积：不能算稳定，之前的稳定段作废；
            // 保留本次出现直到超出总等待预算。取消隐藏/恢复有效后重新累计稳定时长。
            pending.HasStableGeometry = false;

            if (nowMs > AddSaturated(pending.StartedAtMs, MaxWaitMs))
            {
                state.Pending = null;
            }

            return;
        }

        if (!eligibility.IsEligible)
        {
            // 可见期间变为工具窗口/不可激活/被排除/最小化/最大化等硬性不合格：消费本次出现。
            state.Pending = null;
            return;
        }

        if (!pending.HasStableGeometry ||
            pending.StableOuter != window.OuterBounds ||
            pending.StableVisible != window.VisibleBounds)
        {
            pending.HasStableGeometry = true;
            pending.StableOuter = window.OuterBounds;
            pending.StableVisible = window.VisibleBounds;
            pending.StableSinceMs = nowMs;
        }

        var deadline = AddSaturated(pending.StartedAtMs, MaxWaitMs);
        var dueAt = AddSaturated(pending.StableSinceMs, StabilityDelayMs);

        if (nowMs > deadline)
        {
            // 稳定段若始于足够早的时刻（能在预算内累计满稳定时长），即使本次轮询较晚也输出；
            // 否则本次出现已在预算内失去达标可能，跳过并且不再触发。
            if (dueAt <= deadline)
            {
                state.Pending = null;
                _output.Add(state.Handle);
            }
            else
            {
                state.Pending = null;
            }

            return;
        }

        if (nowMs >= dueAt)
        {
            state.Pending = null;
            _output.Add(state.Handle);
        }
    }

    private void CleanupMissingWindows(long nowMs)
    {
        List<IntPtr>? toRemove = null;

        foreach (var (handle, state) in _windows)
        {
            if (_presentThisCall.Contains(handle))
            {
                continue;
            }

            state.MissingSinceMs ??= nowMs;

            if (nowMs - state.MissingSinceMs.Value >= MissingWindowGraceMs)
            {
                toRemove ??= new List<IntPtr>();
                toRemove.Add(handle);
            }
        }

        if (toRemove is not null)
        {
            foreach (var handle in toRemove)
            {
                // 真正销毁：移除记录同时取消待办。
                _windows.Remove(handle);
            }
        }
    }

    private static long AddSaturated(long left, long right)
    {
        try
        {
            return checked(left + right);
        }
        catch (OverflowException)
        {
            return right >= 0 ? long.MaxValue : long.MinValue;
        }
    }

    private sealed class TrackedWindow
    {
        public IntPtr Handle { get; init; }

        public int ProcessId { get; init; }

        public string ClassName { get; init; } = string.Empty;

        public bool IsVisible { get; set; }

        public PendingOccurrence? Pending { get; set; }

        public long? MissingSinceMs { get; set; }

        public bool HasSameIdentity(WindowDescriptor window)
        {
            return ProcessId == window.ProcessId &&
                   string.Equals(ClassName, window.ClassName ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        public static TrackedWindow CreateBaseline(WindowDescriptor window)
        {
            return new TrackedWindow
            {
                Handle = window.Handle,
                ProcessId = window.ProcessId,
                ClassName = window.ClassName ?? string.Empty,
                IsVisible = window.IsVisible,
                Pending = null,
                MissingSinceMs = null,
            };
        }

        public static TrackedWindow CreateNew(WindowDescriptor window)
        {
            return new TrackedWindow
            {
                Handle = window.Handle,
                ProcessId = window.ProcessId,
                ClassName = window.ClassName ?? string.Empty,
                IsVisible = window.IsVisible,
                Pending = null,
                MissingSinceMs = null,
            };
        }
    }

    private sealed class PendingOccurrence
    {
        public PendingOccurrence(long nowMs)
        {
            StartedAtMs = nowMs;
        }

        public long StartedAtMs { get; }

        public bool HasStableGeometry { get; set; }

        public RectInt StableOuter { get; set; }

        public RectInt StableVisible { get; set; }

        public long StableSinceMs { get; set; }
    }
}
