using System.Diagnostics;
using WindowCenter.App.Services;
using WindowCenter.Core;

namespace WindowCenter.Probe;

internal sealed class AutoEventRecord
{
    public int Seq { get; set; }

    public string Event { get; set; } = "AutoMoveFinished";

    public long Hwnd { get; set; }

    public string HwndHex { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public bool Succeeded { get; set; }

    public bool Moved { get; set; }

    public string Message { get; set; } = string.Empty;

    public int SetWindowPosAttempts { get; set; }

    public int CorrectionAttempts { get; set; }

    public int Win32ErrorCode { get; set; }

    public string? EligibilityReason { get; set; }

    public double AtMs { get; set; }

    public Dictionary<string, object?>? Center { get; set; }

    public Dictionary<string, object?>? Result { get; set; }
}

internal sealed class AutoEventMonitor
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private int _lastSeq;

    public List<AutoEventRecord> Events { get; } = new();

    public List<Dictionary<string, object?>> Errors { get; } = new();

    public int LastSeq => _lastSeq;

    public double NowMs => _clock.Elapsed.TotalMilliseconds;

    public void OnAutoMoveFinished(PlacementResult result)
    {
        _lastSeq++;
        Events.Add(new AutoEventRecord
        {
            Seq = _lastSeq,
            Event = "AutoMoveFinished",
            Hwnd = result.WindowHandle.ToInt64(),
            HwndHex = Hex.Of(result.WindowHandle),
            Status = result.Status.ToString(),
            Succeeded = result.Succeeded,
            Moved = result.Moved,
            Message = result.Message,
            SetWindowPosAttempts = result.SetWindowPosAttempts,
            CorrectionAttempts = result.CorrectionAttempts,
            Win32ErrorCode = result.Win32ErrorCode,
            EligibilityReason = result.EligibilityReason?.ToString(),
            AtMs = Math.Round(NowMs, 3),
            Center = result.Center is { } c
                ? new Dictionary<string, object?>
                {
                    ["workArea"] = TestSupport.CoreRect(c.WorkArea),
                    ["outerBounds"] = TestSupport.CoreRect(c.OuterBounds),
                    ["visibleBounds"] = TestSupport.CoreRect(c.VisibleBounds),
                    ["targetOuterBounds"] = TestSupport.CoreRect(c.TargetOuterBounds),
                    ["targetVisibleBounds"] = TestSupport.CoreRect(c.TargetVisibleBounds),
                    ["isAlreadyCentered"] = c.IsAlreadyCentered,
                }
                : null,
            Result = TestSupport.ResultToJson(result),
        });
    }

    public void OnError(string message)
    {
        Errors.Add(new Dictionary<string, object?>
        {
            ["event"] = "ErrorOccurred",
            ["atMs"] = Math.Round(NowMs, 3),
            ["message"] = message,
        });
    }

    public AutoEventRecord? FirstFor(long hwnd, int seqExclusive)
    {
        foreach (var record in Events)
        {
            if (record.Hwnd == hwnd && record.Seq > seqExclusive)
            {
                return record;
            }
        }

        return null;
    }

    public List<AutoEventRecord> For(long hwnd) => Events.FindAll(record => record.Hwnd == hwnd);
}

internal sealed record AutoWaitResult(
    AutoEventRecord? Event,
    WindowSnapshot Snapshot,
    double WaitedMs,
    bool Centered);

internal static class AutoCommand
{
    private const int AutoCenterTimeoutMs = 5000;
    private const int MaintenanceWaitMs = 2700; // > MaintenanceIntervalMs(2000) + 余量
    private const int ExclusionWaitMs = 1800; // ~1.5s，覆盖 WinEvent SHOW 唤醒 + 稳定 + 移动窗口期

    public static async Task<int> RunAsync(CliOptions cli, ProbeReport report, string tempDir)
    {
        var checks = new CheckContext(report);
        var targets = new List<ProbeTarget>();
        var monitor = new AutoEventMonitor();
        PlacementService? placement = null;
        AutomaticCenterCoordinator? coordinator = null;

        try
        {
            var processImage = Path.GetFileName(Environment.ProcessPath ?? string.Empty);
            var isExpectedImage = string.Equals(processImage, "WindowCenter.Probe.exe", StringComparison.OrdinalIgnoreCase);
            checks.Add(
                "auto.probe.isExpectedExeName",
                isExpectedImage,
                "WindowCenter.Probe.exe",
                processImage);
            TestSupport.EnsureEnvironment(
                isExpectedImage,
                $"自动排除验证要求直接运行 WindowCenter.Probe.exe（当前宿主映像是 {processImage}），否则 --target 子进程的映像名不同。");

            var uiContext = SynchronizationContext.Current;
            TestSupport.EnsureEnvironment(uiContext is not null, "驱动 UI 线程没有 WinForms 同步上下文。");
            placement = new PlacementService(uiContext);
            TestSupport.EnsureEnvironment(placement.IsOnUiThread, "PlacementService 不在驱动 UI 线程上。");
            coordinator = new AutomaticCenterCoordinator(placement);
            report.Data["coordinator"] = new Dictionary<string, object?>
            {
                ["maintenanceIntervalMs"] = AutomaticCenterCoordinator.MaintenanceIntervalMs,
                ["stabilityCheckIntervalMs"] = AutomaticCenterCoordinator.StabilityCheckIntervalMs,
                ["maxQueuedAutomaticMoves"] = AutomaticCenterCoordinator.MaxQueuedAutomaticMoves,
                ["maxConcurrentAutomaticMoves"] = AutomaticCenterCoordinator.MaxConcurrentAutomaticMoves,
                ["engineStabilityDelayMs"] = coordinator.Engine.StabilityDelayMs,
                ["engineMaxWaitMs"] = coordinator.Engine.MaxWaitMs,
                ["engineMissingWindowGraceMs"] = coordinator.Engine.MissingWindowGraceMs,
                ["placementIsOnUiThread"] = placement.IsOnUiThread,
                ["coordinatorUsesSharedPlacement"] = ReferenceEquals(coordinator.Placement, placement),
                ["note"] = "仅使用进程内默认 AutomaticCenterEngine/PlacementService；未读取或写入用户设置/注册表。",
            };

            coordinator.AutoMoveFinished += (_, args) => monitor.OnAutoMoveFinished(args.Result);
            coordinator.ErrorOccurred += (_, args) => monitor.OnError(args.Message);

            var cursor = ProbeNative.ReadCursorContext();
            var work = cursor.WorkArea;
            report.Data["cursorBeforeEnable"] = cursor.ToJson();
            report.Data["workArea"] = work.ToJson();
            var width = ProbeGeometry.ChooseWindowWidth(work);
            var height = ProbeGeometry.ChooseWindowHeight(work);
            var nearRect = ProbeGeometry.PickOffCenter(work, width, height, nearTopLeft: true);
            var farRect = ProbeGeometry.PickOffCenter(work, width, height, nearTopLeft: false);
            report.Data["plannedRects"] = new Dictionary<string, object?>
            {
                ["nearTopLeft"] = nearRect.ToJson(),
                ["farBottomRight"] = farRect.ToJson(),
            };

            // ---------------- Step 0: Enable 前已存在的偏置窗口不被追溯 ----------------
            var pre = await ProbeTarget.StartAsync(tempDir, nearRect);
            targets.Add(pre);
            var preInitial = ProbeNative.Snapshot(pre.Handle, "pre-existing target");
            TestSupport.EnsurePlaceableTarget(preInitial, "pre-existing target");
            EnsureNotCentered(work, preInitial, "pre-existing target before Enable");
            var cursorAfterPreStart = ProbeNative.ReadCursorContext();
            TestSupport.EnsureEnvironment(
                cursorAfterPreStart.WorkArea == work,
                $"预置目标启动后鼠标所在工作区变化：{TestSupport.RectText(work)} -> {TestSupport.RectText(cursorAfterPreStart.WorkArea)}。");
            checks.Add(
                "auto.preexisting.startedOffCenterBeforeEnable",
                true,
                "off-center, visible, independent process",
                $"outer={TestSupport.RectText(preInitial.Outer)}, deviation=({ProbeGeometry.MeasureDeviation(work, preInitial.Outer, preInitial.Visible).VisibleDx},{ProbeGeometry.MeasureDeviation(work, preInitial.Outer, preInitial.Visible).VisibleDy})");

            var enableWatch = Stopwatch.StartNew();
            var enableResult = coordinator.Enable();
            enableWatch.Stop();
            report.Data["enable"] = new Dictionary<string, object?>
            {
                ["enabled"] = enableResult.Enabled,
                ["baselineEstablished"] = enableResult.BaselineEstablished,
                ["error"] = enableResult.Error,
                ["win32ErrorCode"] = enableResult.Win32ErrorCode,
                ["elapsedMs"] = Math.Round(enableWatch.Elapsed.TotalMilliseconds, 3),
                ["isEnabled"] = coordinator.IsEnabled,
                ["isPaused"] = coordinator.IsPaused,
                ["engineIsEnabled"] = coordinator.Engine.IsEnabled,
                ["engineTrackedWindowCount"] = coordinator.Engine.TrackedWindowCount,
                ["coordinatorExcludedPrograms"] = coordinator.ExcludedPrograms.ToArray(),
                ["placementExcludedPrograms"] = placement.ExcludedPrograms.Items.ToArray(),
            };
            checks.Add(
                "auto.enable.succeeded",
                enableResult.Enabled && enableResult.BaselineEstablished && enableResult.Error is null,
                "Enabled=true, BaselineEstablished=true, Error=null",
                $"Enabled={enableResult.Enabled}, BaselineEstablished={enableResult.BaselineEstablished}, Error={enableResult.Error ?? "<null>"}, Win32ErrorCode={enableResult.Win32ErrorCode}",
                $"elapsedMs={enableWatch.Elapsed.TotalMilliseconds:0.###}");
            checks.Add(
                "auto.enable.isEnabled",
                coordinator.IsEnabled && coordinator.Engine.IsEnabled,
                "coordinator.IsEnabled=true, engine.IsEnabled=true",
                $"coordinator.IsEnabled={coordinator.IsEnabled}, engine.IsEnabled={coordinator.Engine.IsEnabled}");
            checks.Add(
                "auto.enable.startsWithoutExclusions",
                coordinator.ExcludedPrograms.Count == 0 && placement.ExcludedPrograms.Count == 0,
                "empty in-memory exclusion lists",
                $"coordinator=[{string.Join(",", coordinator.ExcludedPrograms)}], placement=[{string.Join(",", placement.ExcludedPrograms.Items)}]");
            if (!enableResult.Enabled || enableResult.Error is not null || !coordinator.IsEnabled)
            {
                Console.WriteLine("[FAIL] auto.enable 未成功，后续自动步骤无法执行。");
                return 1;
            }

            var seqAfterEnable = monitor.LastSeq;
            await Task.Delay(MaintenanceWaitMs);
            var preAfterEnable = ProbeNative.Snapshot(pre.Handle, "pre-existing target");
            var preAfterDeviation = ProbeGeometry.MeasureDeviation(work, preAfterEnable.Outer, preAfterEnable.Visible);
            checks.Add(
                "auto.preexisting.geometryNotChangedByEnable",
                SameGeometry(preInitial, preAfterEnable),
                $"outer={TestSupport.RectText(preInitial.Outer)}, visible={TestSupport.RectText(preInitial.Visible)}",
                $"outer={TestSupport.RectText(preAfterEnable.Outer)}, visible={TestSupport.RectText(preAfterEnable.Visible)}");
            checks.Add(
                "auto.preexisting.noAutoMoveEventRetroactively",
                monitor.FirstFor(pre.Hwnd, seqAfterEnable) is null,
                "0 AutoMoveFinished events for pre-existing handle",
                $"{monitor.For(pre.Hwnd).Count} events for handle");
            checks.Add(
                "auto.preexisting.stillOffCenterAfterMaintenance",
                !preAfterDeviation.Centered,
                "not centered",
                $"visibleDx={preAfterDeviation.VisibleDx}, visibleDy={preAfterDeviation.VisibleDy}, centered={preAfterDeviation.Centered}");
            report.Data["preexisting"] = new Dictionary<string, object?>
            {
                ["pid"] = pre.Pid,
                ["hwnd"] = pre.Hwnd,
                ["hwndHex"] = Hex.Of(pre.Hwnd),
                ["waitMs"] = MaintenanceWaitMs,
                ["initialSnapshot"] = preInitial.ToJson(),
                ["afterEnableWaitSnapshot"] = preAfterEnable.ToJson(),
                ["initialDeviation"] = ProbeGeometry.MeasureDeviation(work, preInitial.Outer, preInitial.Visible).ToJson(),
                ["afterWaitDeviation"] = preAfterDeviation.ToJson(),
                ["eventsForHandle"] = monitor.For(pre.Hwnd),
            };
            var preClose = await pre.CloseAsync();
            checks.Add(
                "auto.preexisting.closeGraceful",
                IsGracefulClose(preClose),
                "exitCode=0, forcedKill=false, windowGone=true",
                TestSupport.DescribeClose(preClose));

            // ---------------- Step 1: 新窗口出现 -> 自动居中（事件 + 真实位置） ----------------
            var seqBeforeNewTarget = monitor.LastSeq;
            var newStartWatch = Stopwatch.StartNew();
            var newTarget = await ProbeTarget.StartAsync(tempDir, nearRect);
            targets.Add(newTarget);
            var newReadyElapsedMs = newStartWatch.Elapsed.TotalMilliseconds;

            // 自动协调器可能在父进程读到 ready 之前就已把新窗口居中（这是被测行为，事件仍会到达）。
            // “移动前”几何取目标在 Shown 中固定外矩形后、写 ready 前用探针 P/Invoke 捕获的值；
            // 父进程读到 ready 后立刻观察到的快照另存为 parentObservedAfterReady，仅作旁证。
            var newReadyOuter = newTarget.ReadyOuter;
            var newReadyVisible = newTarget.ReadyVisible;
            var newParentObserved = ProbeNative.Snapshot(newTarget.Handle, "new target");
            TestSupport.EnsurePlaceableTarget(newParentObserved, "new auto target");
            var newReadyDeviation = ProbeGeometry.MeasureDeviation(work, newReadyOuter, newReadyVisible);
            checks.Add(
                "auto.newTarget.initialGeometryMatchesRequest",
                newReadyOuter == nearRect,
                TestSupport.RectText(nearRect),
                TestSupport.RectText(newReadyOuter) + $" visible={TestSupport.RectText(newReadyVisible)}");
            var newReadyNotCentered = checks.Add(
                "auto.newTarget.initialOffCenterBeforeAutoMove",
                !newReadyDeviation.Centered,
                "visible deviation outside ±1 before the automatic move",
                $"visibleDx={newReadyDeviation.VisibleDx}, visibleDy={newReadyDeviation.VisibleDy}, centered={newReadyDeviation.Centered}");
            TestSupport.EnsureEnvironment(
                newReadyNotCentered,
                "目标在写 ready 之前的初始几何已居中，探针无法验证自动居中移动。");

            var waitNew = await WaitForAutoCenterAsync(monitor, newTarget, work, seqBeforeNewTarget, AutoCenterTimeoutMs);
            var afterAuto = waitNew.Snapshot;
            checks.Add(
                "auto.newTarget.autoMoveFinishedEventReceived",
                waitNew.Event is not null,
                $"AutoMoveFinished for handle within {AutoCenterTimeoutMs}ms",
                waitNew.Event is null ? $"timeout after {waitNew.WaitedMs:0.###}ms" : $"seq={waitNew.Event.Seq}, atMs={waitNew.Event.AtMs:0.###}, status={waitNew.Event.Status}");
            checks.Add(
                "auto.newTarget.resultStatusMoved",
                waitNew.Event is not null && waitNew.Event.Status == "Moved" && waitNew.Event.Succeeded && waitNew.Event.Moved,
                "Moved / Succeeded=true / Moved=true",
                waitNew.Event is null ? "<no event>" : $"{waitNew.Event.Status} / Succeeded={waitNew.Event.Succeeded} / {waitNew.Event.Message}");
            checks.Add(
                "auto.newTarget.centeredWithin5s",
                waitNew.Centered,
                "visible position aligned within ±1px within 5000ms",
                $"waited={waitNew.WaitedMs:0.###}ms centered={waitNew.Centered}");
            TestSupport.VerifyCenteredGeometry(checks, "auto.newTarget", work, newReadyOuter, newReadyVisible, afterAuto);
            var newTargetData = new Dictionary<string, object?>
            {
                ["pid"] = newTarget.Pid,
                ["hwnd"] = newTarget.Hwnd,
                ["hwndHex"] = Hex.Of(newTarget.Hwnd),
                ["readyAfterStartRequestMs"] = Math.Round(newReadyElapsedMs, 3),
                ["initialGeometryCapturedAtReady"] = newTarget.ReadyGeometryJson(),
                ["initialDeviationCapturedAtReady"] = newReadyDeviation.ToJson(),
                ["parentObservedAfterReady"] = newParentObserved.ToJson(),
                ["parentObservedAfterReadyWasAlreadyCentered"] = ProbeGeometry.MeasureDeviation(work, newParentObserved.Outer, newParentObserved.Visible).Centered,
                ["afterAutoCenterSnapshot"] = afterAuto.ToJson(),
                ["geometry"] = TestSupport.GeometryReport(work, newReadyOuter, newReadyVisible, afterAuto),
                ["wait"] = new Dictionary<string, object?>
                {
                    ["waitedMs"] = Math.Round(waitNew.WaitedMs, 3),
                    ["centered"] = waitNew.Centered,
                    ["event"] = waitNew.Event,
                },
            };
            report.Data["newTarget"] = newTargetData;

            // ---------------- Step 2: 探针手动挪到另一明显不正中的位置 -> 低频核对不追回 ----------------
            var manualMoveOk = ProbeNative.TrySetWindowPosition(newTarget.Handle, farRect.X, farRect.Y, out var manualMoveError);
            checks.Add(
                "auto.manualDisplacement.setWindowPosSucceeded",
                manualMoveOk,
                "true",
                manualMoveOk ? "true" : $"false win32Error={manualMoveError}");
            TestSupport.EnsureEnvironment(manualMoveOk, $"探针 SetWindowPos 无法移动目标窗口（Win32 错误 {manualMoveError}）。");
            var displaced = ProbeNative.Snapshot(newTarget.Handle, "manually displaced target");
            var displacedDeviation = ProbeGeometry.MeasureDeviation(work, displaced.Outer, displaced.Visible);
            checks.Add(
                "auto.manualDisplacement.positionApplied",
                displaced.Outer.X == farRect.X && displaced.Outer.Y == farRect.Y,
                $"outerLocation=({farRect.X},{farRect.Y})",
                $"outerLocation=({displaced.Outer.X},{displaced.Outer.Y}), outer={TestSupport.RectText(displaced.Outer)}");
            checks.Add(
                "auto.manualDisplacement.isOffCenter",
                !displacedDeviation.Centered,
                "not centered",
                $"visibleDx={displacedDeviation.VisibleDx}, visibleDy={displacedDeviation.VisibleDy}, centered={displacedDeviation.Centered}");
            var seqBeforeManualWait = monitor.LastSeq;
            var manualEventCountBeforeWait = monitor.For(newTarget.Hwnd).Count;
            await Task.Delay(MaintenanceWaitMs);
            var afterManualWait = ProbeNative.Snapshot(newTarget.Handle, "target after maintenance wait");
            checks.Add(
                "auto.manualDisplacement.notPulledBackAfterMaintenanceCheck",
                SameGeometry(displaced, afterManualWait),
                $"outer={TestSupport.RectText(displaced.Outer)}, visible={TestSupport.RectText(displaced.Visible)}",
                $"outer={TestSupport.RectText(afterManualWait.Outer)}, visible={TestSupport.RectText(afterManualWait.Visible)}",
                $"waitMs={MaintenanceWaitMs} (> MaintenanceIntervalMs={AutomaticCenterCoordinator.MaintenanceIntervalMs})");
            checks.Add(
                "auto.manualDisplacement.noAutoMoveEventAfterManualMove",
                monitor.FirstFor(newTarget.Hwnd, seqBeforeManualWait) is null,
                "0 new AutoMoveFinished events for target",
                $"{manualEventCountBeforeWait} -> {monitor.For(newTarget.Hwnd).Count} events for target");
            report.Data["manualDisplacement"] = new Dictionary<string, object?>
            {
                ["targetRect"] = farRect.ToJson(),
                ["displacedSnapshot"] = displaced.ToJson(),
                ["afterMaintenanceWaitSnapshot"] = afterManualWait.ToJson(),
                ["waitMs"] = MaintenanceWaitMs,
                ["deviationAfterPlacement"] = displacedDeviation.ToJson(),
                ["deviationAfterWait"] = ProbeGeometry.MeasureDeviation(work, afterManualWait.Outer, afterManualWait.Visible).ToJson(),
            };

            // ---------------- Step 3: 最小化再还原 -> 不重新触发移动 ----------------
            ProbeNative.ShowWindow(newTarget.Handle, ProbeNative.SW_MINIMIZE);
            var becameIconic = await TestSupport.WaitUntilAsync(() => ProbeNative.IsIconic(newTarget.Handle), 2500);
            checks.Add(
                "auto.minimizeRestore.minimized",
                becameIconic,
                "IsIconic=true",
                $"IsIconic={ProbeNative.IsIconic(newTarget.Handle)}");
            TestSupport.EnsureEnvironment(becameIconic, "ShowWindow(SW_MINIMIZE) 后目标未进入最小化状态。");
            await Task.Delay(350);
            var seqBeforeRestore = monitor.LastSeq;
            var restoreEventCountBefore = monitor.For(newTarget.Hwnd).Count;
            ProbeNative.ShowWindow(newTarget.Handle, ProbeNative.SW_RESTORE);
            var restored = await TestSupport.WaitUntilAsync(
                () => !ProbeNative.IsIconic(newTarget.Handle) && !ProbeNative.IsZoomed(newTarget.Handle) && ProbeNative.IsWindowVisible(newTarget.Handle),
                3000);
            checks.Add(
                "auto.minimizeRestore.restored",
                restored,
                "IsIconic=false, IsZoomed=false, WS_VISIBLE=true",
                $"IsIconic={ProbeNative.IsIconic(newTarget.Handle)}, IsZoomed={ProbeNative.IsZoomed(newTarget.Handle)}, IsWindowVisible={ProbeNative.IsWindowVisible(newTarget.Handle)}");
            TestSupport.EnsureEnvironment(restored, "ShowWindow(SW_RESTORE) 后目标未还原为正常可见窗口。");
            var justRestored = ProbeNative.Snapshot(newTarget.Handle, "restored target");
            await Task.Delay(MaintenanceWaitMs);
            var afterRestoreWait = ProbeNative.Snapshot(newTarget.Handle, "target after restore wait");
            var afterRestoreDeviation = ProbeGeometry.MeasureDeviation(work, afterRestoreWait.Outer, afterRestoreWait.Visible);
            checks.Add(
                "auto.minimizeRestore.staysAtManualPosition",
                afterRestoreWait.Outer == displaced.Outer && afterRestoreWait.Visible == displaced.Visible,
                $"outer={TestSupport.RectText(displaced.Outer)}, visible={TestSupport.RectText(displaced.Visible)}",
                $"justRestored outer={TestSupport.RectText(justRestored.Outer)} visible={TestSupport.RectText(justRestored.Visible)}; afterWait outer={TestSupport.RectText(afterRestoreWait.Outer)} visible={TestSupport.RectText(afterRestoreWait.Visible)}");
            checks.Add(
                "auto.minimizeRestore.noAutoMoveEventAfterRestore",
                monitor.FirstFor(newTarget.Hwnd, seqBeforeRestore) is null,
                "0 new AutoMoveFinished events after restore",
                $"{restoreEventCountBefore} -> {monitor.For(newTarget.Hwnd).Count} events for target");
            checks.Add(
                "auto.minimizeRestore.stillOffCenterAfterRestore",
                !afterRestoreDeviation.Centered,
                "not centered",
                $"visibleDx={afterRestoreDeviation.VisibleDx}, visibleDy={afterRestoreDeviation.VisibleDy}, centered={afterRestoreDeviation.Centered}");
            report.Data["minimizeRestore"] = new Dictionary<string, object?>
            {
                ["waitAfterRestoreMs"] = MaintenanceWaitMs,
                ["justRestoredSnapshot"] = justRestored.ToJson(),
                ["afterRestoreWaitSnapshot"] = afterRestoreWait.ToJson(),
                ["deviationAfterWait"] = afterRestoreDeviation.ToJson(),
            };

            // ---------------- Step 4: 隐藏 -> 重新显示（WS_VISIBLE false->true）-> 再次自动居中 ----------------
            ProbeNative.ShowWindow(newTarget.Handle, ProbeNative.SW_HIDE);
            var hidden = await TestSupport.WaitUntilAsync(() => !ProbeNative.IsWindowVisible(newTarget.Handle), 2500);
            checks.Add(
                "auto.hideShow.hidden",
                hidden,
                "IsWindowVisible=false",
                $"IsWindowVisible={ProbeNative.IsWindowVisible(newTarget.Handle)}");
            TestSupport.EnsureEnvironment(hidden, "ShowWindow(SW_HIDE) 未能隐藏目标窗口。");
            // 留出时间让协调器处理 EVENT_OBJECT_HIDE 并在引擎中记录 IsVisible=false。
            await Task.Delay(500);
            var hiddenSnapshot = ProbeNative.Snapshot(newTarget.Handle, "hidden target");
            var seqBeforeShow = monitor.LastSeq;
            var showEventCountBefore = monitor.For(newTarget.Hwnd).Count;
            ProbeNative.ShowWindow(newTarget.Handle, ProbeNative.SW_SHOWNA);
            var shownAgain = await TestSupport.WaitUntilAsync(() => ProbeNative.IsWindowVisible(newTarget.Handle), 2500);
            checks.Add(
                "auto.hideShow.shownAgain",
                shownAgain,
                "IsWindowVisible=true",
                $"IsWindowVisible={ProbeNative.IsWindowVisible(newTarget.Handle)}");
            TestSupport.EnsureEnvironment(shownAgain, "ShowWindow(SW_SHOWNA) 未能重新显示目标窗口。");
            var waitShow = await WaitForAutoCenterAsync(monitor, newTarget, work, seqBeforeShow, AutoCenterTimeoutMs);
            var afterShow = waitShow.Snapshot;
            checks.Add(
                "auto.hideShow.autoMoveFinishedEventReceived",
                waitShow.Event is not null,
                $"new AutoMoveFinished for handle within {AutoCenterTimeoutMs}ms after re-show",
                waitShow.Event is null ? $"timeout after {waitShow.WaitedMs:0.###}ms" : $"seq={waitShow.Event.Seq}, atMs={waitShow.Event.AtMs:0.###}, status={waitShow.Event.Status}");
            checks.Add(
                "auto.hideShow.resultStatusMoved",
                waitShow.Event is not null && waitShow.Event.Status == "Moved" && waitShow.Event.Succeeded && waitShow.Event.Moved,
                "Moved / Succeeded=true / Moved=true",
                waitShow.Event is null ? "<no event>" : $"{waitShow.Event.Status} / Succeeded={waitShow.Event.Succeeded} / {waitShow.Event.Message}");
            checks.Add(
                "auto.hideShow.centeredWithin5sAfterReshow",
                waitShow.Centered,
                "visible position aligned within ±1px within 5000ms after re-show",
                $"waited={waitShow.WaitedMs:0.###}ms centered={waitShow.Centered}");
            TestSupport.VerifyCenteredGeometry(checks, "auto.hideShow", work, displaced.Outer, displaced.Visible, afterShow);
            report.Data["hideShow"] = new Dictionary<string, object?>
            {
                ["hiddenSnapshot"] = hiddenSnapshot.ToJson(),
                ["showEventCountBefore"] = showEventCountBefore,
                ["afterShowSnapshot"] = afterShow.ToJson(),
                ["geometry"] = TestSupport.GeometryReport(work, displaced.Outer, displaced.Visible, afterShow),
                ["wait"] = new Dictionary<string, object?>
                {
                    ["waitedMs"] = Math.Round(waitShow.WaitedMs, 3),
                    ["centered"] = waitShow.Centered,
                    ["event"] = waitShow.Event,
                },
            };

            // ---------------- Step 5: 临时排除名单（仅进程内，不写设置/注册表）----------------
            coordinator.SetExcludedPrograms(new[] { "windowcenter.probe.exe" });
            var excludedNow = coordinator.ExcludedPrograms.ToArray();
            checks.Add(
                "auto.exclusion.coordinatorExcludedProgramSet",
                excludedNow.Length == 1 && excludedNow[0] == "windowcenter.probe.exe",
                "[\"windowcenter.probe.exe\"]",
                "[" + string.Join(",", excludedNow) + "]");
            checks.Add(
                "auto.exclusion.placementExcludedProgramSynced",
                placement.ExcludedPrograms.Contains("windowcenter.probe.exe"),
                "placement.ExcludedPrograms.Contains(\"windowcenter.probe.exe\")=true",
                $"placement.ExcludedPrograms=[{string.Join(",", placement.ExcludedPrograms.Items)}]");
            checks.Add(
                "auto.exclusion.stillEnabledAfterTemporaryBaseline",
                coordinator.IsEnabled && coordinator.Engine.IsEnabled && !coordinator.IsPaused,
                "coordinator.IsEnabled=true, engine.IsEnabled=true, IsPaused=false",
                $"coordinator.IsEnabled={coordinator.IsEnabled}, engine.IsEnabled={coordinator.Engine.IsEnabled}, IsPaused={coordinator.IsPaused}");

            var seqBeforeExcludedTarget = monitor.LastSeq;
            var exTarget = await ProbeTarget.StartAsync(tempDir, nearRect);
            targets.Add(exTarget);
            var exInitial = ProbeNative.Snapshot(exTarget.Handle, "excluded target");
            TestSupport.EnsurePlaceableTarget(exInitial, "excluded target");
            EnsureNotCentered(work, exInitial, "excluded target initial");
            await Task.Delay(ExclusionWaitMs);
            var exAfterWait = ProbeNative.Snapshot(exTarget.Handle, "excluded target after wait");
            var exDeviationWait = ProbeGeometry.MeasureDeviation(work, exAfterWait.Outer, exAfterWait.Visible);
            checks.Add(
                "auto.exclusion.newTargetNotMoved",
                SameGeometry(exInitial, exAfterWait),
                $"outer={TestSupport.RectText(exInitial.Outer)}, visible={TestSupport.RectText(exInitial.Visible)}",
                $"outer={TestSupport.RectText(exAfterWait.Outer)}, visible={TestSupport.RectText(exAfterWait.Visible)}",
                $"waitMs={ExclusionWaitMs}");
            checks.Add(
                "auto.exclusion.noAutoMoveEventForExcludedTarget",
                monitor.FirstFor(exTarget.Hwnd, seqBeforeExcludedTarget) is null,
                "0 AutoMoveFinished events for excluded handle",
                $"{monitor.For(exTarget.Hwnd).Count} events for handle");
            checks.Add(
                "auto.exclusion.excludedTargetStillOffCenter",
                !exDeviationWait.Centered,
                "not centered",
                $"visibleDx={exDeviationWait.VisibleDx}, visibleDy={exDeviationWait.VisibleDy}, centered={exDeviationWait.Centered}");

            var manualExcluded = await placement.CenterAsync(exTarget.Handle);
            var exAfterManual = ProbeNative.Snapshot(exTarget.Handle, "excluded target after manual CenterAsync");
            var exDeviationManual = ProbeGeometry.MeasureDeviation(work, exAfterManual.Outer, exAfterManual.Visible);
            checks.Add(
                "auto.exclusion.manualCenter.statusNotEligible",
                manualExcluded.Status == PlacementStatus.NotEligible,
                "NotEligible",
                manualExcluded.Status.ToString(),
                manualExcluded.Message);
            checks.Add(
                "auto.exclusion.manualCenter.reasonExcludedApplication",
                manualExcluded.EligibilityReason == WindowEligibilityReason.ExcludedApplication,
                "ExcludedApplication",
                manualExcluded.EligibilityReason?.ToString() ?? "<null>");
            checks.Add(
                "auto.exclusion.manualCenter.noWrites",
                manualExcluded.SetWindowPosAttempts == 0 && manualExcluded.CorrectionAttempts == 0,
                "setWindowPosAttempts=0, correctionAttempts=0",
                $"setWindowPosAttempts={manualExcluded.SetWindowPosAttempts}, correctionAttempts={manualExcluded.CorrectionAttempts}");
            checks.Add(
                "auto.exclusion.manualCenter.geometryUnchanged",
                SameGeometry(exAfterWait, exAfterManual),
                $"outer={TestSupport.RectText(exAfterWait.Outer)}, visible={TestSupport.RectText(exAfterWait.Visible)}",
                $"outer={TestSupport.RectText(exAfterManual.Outer)}, visible={TestSupport.RectText(exAfterManual.Visible)}");
            checks.Add(
                "auto.exclusion.manualCenter.stillOffCenter",
                !exDeviationManual.Centered,
                "not centered",
                $"visibleDx={exDeviationManual.VisibleDx}, visibleDy={exDeviationManual.VisibleDy}, centered={exDeviationManual.Centered}");
            report.Data["exclusion"] = new Dictionary<string, object?>
            {
                ["temporaryExcludedPrograms"] = excludedNow,
                ["waitMs"] = ExclusionWaitMs,
                ["targetPid"] = exTarget.Pid,
                ["targetHwnd"] = exTarget.Hwnd,
                ["initialSnapshot"] = exInitial.ToJson(),
                ["afterWaitSnapshot"] = exAfterWait.ToJson(),
                ["afterManualCallSnapshot"] = exAfterManual.ToJson(),
                ["manualResult"] = TestSupport.ResultToJson(manualExcluded),
                ["eventsForHandle"] = monitor.For(exTarget.Hwnd),
            };
            var exClose = await exTarget.CloseAsync();
            checks.Add(
                "auto.exclusion.closeGraceful",
                IsGracefulClose(exClose),
                "exitCode=0, forcedKill=false, windowGone=true",
                TestSupport.DescribeClose(exClose));

            // ---------------- Step 6: 清空临时排除并 Disable -> 新窗口不被移动 ----------------
            coordinator.SetExcludedPrograms(Array.Empty<string>());
            checks.Add(
                "auto.disable.exclusionsClearedInMemory",
                coordinator.ExcludedPrograms.Count == 0 && placement.ExcludedPrograms.Count == 0,
                "empty exclusion lists",
                $"coordinator=[{string.Join(",", coordinator.ExcludedPrograms)}], placement=[{string.Join(",", placement.ExcludedPrograms.Items)}]");
            coordinator.Disable();
            checks.Add(
                "auto.disable.disabled",
                !coordinator.IsEnabled && !coordinator.Engine.IsEnabled,
                "coordinator.IsEnabled=false, engine.IsEnabled=false",
                $"coordinator.IsEnabled={coordinator.IsEnabled}, engine.IsEnabled={coordinator.Engine.IsEnabled}, IsPaused={coordinator.IsPaused}");
            var seqBeforeDisabledTarget = monitor.LastSeq;
            var disTarget = await ProbeTarget.StartAsync(tempDir, nearRect);
            targets.Add(disTarget);
            var disInitial = ProbeNative.Snapshot(disTarget.Handle, "post-disable target");
            TestSupport.EnsurePlaceableTarget(disInitial, "post-disable target");
            EnsureNotCentered(work, disInitial, "post-disable target initial");
            await Task.Delay(2300);
            var disAfterWait = ProbeNative.Snapshot(disTarget.Handle, "post-disable target after wait");
            var disDeviation = ProbeGeometry.MeasureDeviation(work, disAfterWait.Outer, disAfterWait.Visible);
            checks.Add(
                "auto.disable.newWindowNotMoved",
                SameGeometry(disInitial, disAfterWait),
                $"outer={TestSupport.RectText(disInitial.Outer)}, visible={TestSupport.RectText(disInitial.Visible)}",
                $"outer={TestSupport.RectText(disAfterWait.Outer)}, visible={TestSupport.RectText(disAfterWait.Visible)}",
                "waitMs=2300 (> MaintenanceIntervalMs=2000)");
            checks.Add(
                "auto.disable.noAutoMoveEventForNewWindow",
                monitor.FirstFor(disTarget.Hwnd, seqBeforeDisabledTarget) is null,
                "0 AutoMoveFinished events for post-disable handle",
                $"{monitor.For(disTarget.Hwnd).Count} events for handle");
            checks.Add(
                "auto.disable.newWindowStillOffCenter",
                !disDeviation.Centered,
                "not centered",
                $"visibleDx={disDeviation.VisibleDx}, visibleDy={disDeviation.VisibleDy}, centered={disDeviation.Centered}");
            report.Data["disable"] = new Dictionary<string, object?>
            {
                ["waitMs"] = 2300,
                ["targetPid"] = disTarget.Pid,
                ["targetHwnd"] = disTarget.Hwnd,
                ["initialSnapshot"] = disInitial.ToJson(),
                ["afterWaitSnapshot"] = disAfterWait.ToJson(),
                ["eventsForHandle"] = monitor.For(disTarget.Hwnd),
            };
            var disClose = await disTarget.CloseAsync();
            checks.Add(
                "auto.disable.closeGraceful",
                IsGracefulClose(disClose),
                "exitCode=0, forcedKill=false, windowGone=true",
                TestSupport.DescribeClose(disClose));

            // ---------------- 汇总行为约束 ----------------
            var newTargetEvents = monitor.For(newTarget.Hwnd);
            checks.Add(
                "auto.newTarget.totalAutoMoveEventsIsTwo",
                newTargetEvents.Count == 2,
                "2 events (initial appearance + re-show after hide)",
                $"{newTargetEvents.Count} events: [{string.Join(", ", newTargetEvents.ConvertAll(e => $"seq={e.Seq}:{e.Status}@{e.AtMs:0.#}ms"))}]");
            checks.Add(
                "auto.coordinatorErrors.none",
                monitor.Errors.Count == 0,
                "0 ErrorOccurred events",
                $"{monitor.Errors.Count} errors",
                coordinator.LastError is null ? null : "LastError=" + coordinator.LastError);
            checks.Add(
                "auto.coordinator.noLastError",
                coordinator.LastError is null,
                "LastError=null",
                coordinator.LastError ?? "<null>");

            report.Data["newTargetEvents"] = newTargetEvents;
            return checks.AllPassed ? 0 : 1;
        }
        finally
        {
            await TestSupport.CloseAllAsync(targets, report);
            try
            {
                coordinator?.Dispose();
            }
            catch
            {
                // Dispose 的错误不覆盖主测试结果；记录在报告里。
                report.Data["disposeError"] = "coordinator.Dispose threw";
            }

            report.Data["events"] = monitor.Events;
            report.Data["coordinatorErrors"] = monitor.Errors;
            report.Data["autoResult"] = new Dictionary<string, object?>
            {
                ["totalAutoMoveEvents"] = monitor.Events.Count,
                ["eventsForEachHandle"] = BuildEventCountMap(monitor.Events),
                ["coordinatorErrors"] = monitor.Errors.Count,
            };
        }
    }

    private static Dictionary<string, object?> BuildEventCountMap(List<AutoEventRecord> events)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var group in events.GroupBy(static e => e.HwndHex))
        {
            map[group.Key] = group.Count();
        }

        return map;
    }

    private static bool SameGeometry(WindowSnapshot left, WindowSnapshot right) =>
        left.Outer == right.Outer && left.Visible == right.Visible;

    private static bool IsGracefulClose(Dictionary<string, object?> close) =>
        close.TryGetValue("exitCode", out var value) && value is int exitCode && exitCode == 0 &&
        Equals(close["forcedKill"], false) && Equals(close["windowGone"], true);

    private static void EnsureNotCentered(RectI work, WindowSnapshot snapshot, string label)
    {
        var deviation = ProbeGeometry.MeasureDeviation(work, snapshot.Outer, snapshot.Visible);
        TestSupport.EnsureEnvironment(
            !deviation.Centered,
            $"{label} 已处于居中位置，探针无法用该位置验证移动行为。outer={TestSupport.RectText(snapshot.Outer)} visible={TestSupport.RectText(snapshot.Visible)} work={TestSupport.RectText(work)}。");
    }

    /// <summary>
    /// 在 UI 线程上非阻塞轮询（await Task.Delay，让出 WinForms 消息循环）：
    /// 等待该窗口在指定序号之后出现 AutoMoveFinished（任何终态），或等到超时。
    /// 不依赖阻塞的 Thread.Sleep，也不捕获任何子进程管道。
    /// </summary>
    private static async Task<AutoWaitResult> WaitForAutoCenterAsync(
        AutoEventMonitor monitor,
        ProbeTarget target,
        RectI work,
        int seqExclusive,
        int timeoutMs)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var record = monitor.FirstFor(target.Hwnd, seqExclusive);
            if (record is not null)
            {
                var snapshotAfterEvent = ProbeNative.Snapshot(target.Handle, "target after AutoMoveFinished");
                var deviationAfterEvent = ProbeGeometry.MeasureDeviation(work, snapshotAfterEvent.Outer, snapshotAfterEvent.Visible);
                return new AutoWaitResult(record, snapshotAfterEvent, watch.Elapsed.TotalMilliseconds, deviationAfterEvent.Centered);
            }

            if (watch.ElapsedMilliseconds >= timeoutMs)
            {
                var snapshotAtTimeout = ProbeNative.Snapshot(target.Handle, "target at wait timeout");
                var deviationAtTimeout = ProbeGeometry.MeasureDeviation(work, snapshotAtTimeout.Outer, snapshotAtTimeout.Visible);
                return new AutoWaitResult(null, snapshotAtTimeout, watch.Elapsed.TotalMilliseconds, deviationAtTimeout.Centered);
            }

            await Task.Delay(40);
        }
    }
}
