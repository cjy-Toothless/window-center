using System.Diagnostics;
using WindowCenter.App.Services;

namespace WindowCenter.Probe;

internal static class PlacementCommand
{
    public static Task<int> RunAsync(CliOptions cli, ProbeReport report, string tempDir) =>
        RunCoreAsync(report, tempDir, oversized: false);

    public static Task<int> RunOversizedAsync(CliOptions cli, ProbeReport report, string tempDir) =>
        RunCoreAsync(report, tempDir, oversized: true);

    private static async Task<int> RunCoreAsync(ProbeReport report, string tempDir, bool oversized)
    {
        var checks = new CheckContext(report);
        var targets = new List<ProbeTarget>();
        try
        {
            var cursor = ProbeNative.ReadCursorContext();
            var work = cursor.WorkArea;
            report.Data["oversizedMode"] = oversized;
            report.Data["cursorBefore"] = cursor.ToJson();
            report.Data["workArea"] = work.ToJson();

            int width;
            int height;
            RectI initialRect;
            if (oversized)
            {
                width = work.Width + 260;
                height = work.Height + 180;
                initialRect = new RectI(work.X + 40, work.Y + 30, width, height);
            }
            else
            {
                width = ProbeGeometry.ChooseWindowWidth(work);
                height = ProbeGeometry.ChooseWindowHeight(work);
                initialRect = ProbeGeometry.PickOffCenter(work, width, height, nearTopLeft: true);
            }

            report.Data["requestedInitialRect"] = initialRect.ToJson();

            var service = new PlacementService(SynchronizationContext.Current);
            var isOnUiThread = service.IsOnUiThread;
            report.Data["serviceIsOnUiThread"] = isOnUiThread;
            TestSupport.EnsureEnvironment(isOnUiThread, "PlacementService 不在驱动 UI 线程上。");

            var target = await ProbeTarget.StartAsync(tempDir, initialRect);
            targets.Add(target);
            var initial = ProbeNative.Snapshot(target.Handle, "target");
            TestSupport.EnsurePlaceableTarget(initial, "placement target");
            report.Data["target"] = new Dictionary<string, object?>
            {
                ["pid"] = target.Pid,
                ["hwnd"] = target.Hwnd,
                ["hwndHex"] = Hex.Of(target.Hwnd),
                ["imageName"] = target.ImageName,
                ["driverProcessId"] = Environment.ProcessId,
                ["requestedInitialRect"] = initialRect.ToJson(),
                ["initialSnapshot"] = initial.ToJson(),
            };

            checks.Add(
                "placement.target.isIndependentProcess",
                target.Pid != Environment.ProcessId && initial.ProcessId == (uint)target.Pid,
                $"pid != driverPid({Environment.ProcessId})",
                $"pid={target.Pid}, windowPid={initial.ProcessId}");
            if (!oversized)
            {
                checks.Add(
                    "placement.target.initialGeometryMatchesRequest",
                    initial.Outer == initialRect,
                    TestSupport.RectText(initialRect),
                    TestSupport.RectText(initial.Outer) + $" visible={TestSupport.RectText(initial.Visible)}");
            }
            else
            {
                var exceeds = initial.Outer.Width > work.Width && initial.Outer.Height > work.Height;
                checks.Add(
                    "oversized.targetExceedsWorkAreaOnBothAxes",
                    exceeds,
                    $"outerWidth>{work.Width} && outerHeight>{work.Height}",
                    $"outer={TestSupport.RectText(initial.Outer)} work={TestSupport.RectText(work)}");
                var clamped = initial.Outer.Width != initialRect.Width || initial.Outer.Height != initialRect.Height;
                report.Data["oversizedRequestedRect"] = initialRect.ToJson();
                report.Data["oversizedActualInitialOuterRect"] = initial.Outer.ToJson();
                report.Data["oversizedRequestClampedByOs"] = clamped;
                Console.WriteLine(
                    $"[INFO] oversized requested={TestSupport.RectText(initialRect)} actualInitialOuter={TestSupport.RectText(initial.Outer)} " +
                    $"clampedByOsOrForm={clamped} (普通 Sizable Form，未破坏样式)");
                if (!exceeds)
                {
                    report.Error = "系统或 WinForms Form 将普通 Sizable 目标窗口限制在工作区大小以内，无法实机覆盖超大窗口场景（未强行破坏窗口样式）。";
                    Console.WriteLine("[ENV] " + report.Error);
                    return 2;
                }
            }

            var initialDeviation = ProbeGeometry.MeasureDeviation(work, initial.Outer, initial.Visible);
            var initialNotCentered = checks.Add(
                "placement.initial.isOffCenter",
                !initialDeviation.Centered,
                $"visibleDx/dy outside ±1 (initial deviation dx={initialDeviation.VisibleDx}, dy={initialDeviation.VisibleDy})",
                $"centered={initialDeviation.Centered}");
            TestSupport.EnsureEnvironment(initialNotCentered, "探针无法把目标放到一个明显偏离工作区中心的位置（初始位置已居中）。");

            report.Data["before"] = new Dictionary<string, object?>
            {
                ["workArea"] = work.ToJson(),
                ["outerRect"] = initial.Outer.ToJson(),
                ["visibleRect"] = initial.Visible.ToJson(),
                ["independentExpected"] = ProbeGeometry.ComputeExpected(work, initial.Outer, initial.Visible).ToJsonDictionary(),
            };

            // 真正调用前（目标已显示稳定后）再读一次鼠标工作区并记录前台句柄；不强制设置前台。
            var cursorAtCall = ProbeNative.ReadCursorContext();
            report.Data["cursorAtCall"] = cursorAtCall.ToJson();
            TestSupport.EnsureEnvironment(
                cursorAtCall.WorkArea == work,
                $"目标启动后鼠标所在显示器工作区发生变化：before={TestSupport.RectText(work)} atCall={TestSupport.RectText(cursorAtCall.WorkArea)}。");
            var foregroundBefore = ProbeNative.GetForegroundWindow();

            var stopwatchFirst = Stopwatch.StartNew();
            var first = await service.CenterAsync(target.Handle);
            stopwatchFirst.Stop();
            var afterFirst = ProbeNative.Snapshot(target.Handle, "target");
            var foregroundAfterFirst = ProbeNative.GetForegroundWindow();

            var stopwatchSecond = Stopwatch.StartNew();
            var second = await service.CenterAsync(target.Handle);
            stopwatchSecond.Stop();
            var afterSecond = ProbeNative.Snapshot(target.Handle, "target");
            var foregroundAfterSecond = ProbeNative.GetForegroundWindow();

            report.Data["foreground"] = new Dictionary<string, object?>
            {
                ["before"] = foregroundBefore.ToInt64(),
                ["beforeHex"] = Hex.Of(foregroundBefore),
                ["afterFirst"] = foregroundAfterFirst.ToInt64(),
                ["afterFirstHex"] = Hex.Of(foregroundAfterFirst),
                ["afterSecond"] = foregroundAfterSecond.ToInt64(),
                ["afterSecondHex"] = Hex.Of(foregroundAfterSecond),
                ["wasTarget"] = foregroundBefore == target.Handle,
                ["preservedAfterFirst"] = foregroundBefore == foregroundAfterFirst,
                ["preservedAfterSecond"] = foregroundAfterFirst == foregroundAfterSecond,
            };

            report.Data["firstCall"] = new Dictionary<string, object?>
            {
                ["elapsedMs"] = Math.Round(stopwatchFirst.Elapsed.TotalMilliseconds, 3),
                ["result"] = TestSupport.ResultToJson(first),
                ["after"] = afterFirst.ToJson(),
                ["geometry"] = TestSupport.GeometryReport(work, initial.Outer, initial.Visible, afterFirst),
                ["reportedWorkAreaMatchesIndependent"] = first.WorkArea is { } reportedWork && TestSupport.CoreRectEqual(reportedWork, work),
                ["reportedCenterMatchesIndependentTarget"] = first.Center is { } reportedCenter &&
                    TestSupport.CoreRectEqual(reportedCenter.TargetOuterBounds, initialDeviation.Expected.TargetOuter),
            };
            report.Data["secondCall"] = new Dictionary<string, object?>
            {
                ["elapsedMs"] = Math.Round(stopwatchSecond.Elapsed.TotalMilliseconds, 3),
                ["result"] = TestSupport.ResultToJson(second),
                ["after"] = afterSecond.ToJson(),
                ["geometryRelativeToFirst"] = TestSupport.GeometryReport(work, afterFirst.Outer, afterFirst.Visible, afterSecond),
            };

            // 第一次调用：Moved + 独立 DWM 可见矩形对齐 + 尺寸不变 + 前台不变。
            checks.Add("placement.firstCall.statusMoved", first.Status == PlacementStatus.Moved, "Moved", first.Status.ToString(), first.Message);
            checks.Add("placement.firstCall.handleMatches", first.WindowHandle == target.Handle, Hex.Of(target.Handle), Hex.Of(first.WindowHandle));
            checks.Add("placement.firstCall.attemptsRecorded", first.SetWindowPosAttempts >= 1, ">=1", first.SetWindowPosAttempts, $"correctionAttempts={first.CorrectionAttempts}, win32ErrorCode={first.Win32ErrorCode}");
            TestSupport.VerifyCenteredGeometry(checks, "placement.firstCall", work, initial.Outer, initial.Visible, afterFirst);
            checks.Add(
                "placement.firstCall.foregroundUnchanged",
                foregroundBefore == foregroundAfterFirst,
                Hex.Of(foregroundBefore),
                Hex.Of(foregroundAfterFirst));

            // 立即第二次调用：AlreadyCentered 且没有发起任何 SetWindowPos。
            checks.Add("placement.secondCall.statusAlreadyCentered", second.Status == PlacementStatus.AlreadyCentered, "AlreadyCentered", second.Status.ToString(), second.Message);
            checks.Add(
                "placement.secondCall.noWrites",
                second.SetWindowPosAttempts == 0 && second.CorrectionAttempts == 0,
                "setWindowPosAttempts=0, correctionAttempts=0",
                $"setWindowPosAttempts={second.SetWindowPosAttempts}, correctionAttempts={second.CorrectionAttempts}");
            checks.Add(
                "placement.secondCall.geometryUnchanged",
                afterSecond.Outer == afterFirst.Outer && afterSecond.Visible == afterFirst.Visible,
                $"outer={TestSupport.RectText(afterFirst.Outer)} visible={TestSupport.RectText(afterFirst.Visible)}",
                $"outer={TestSupport.RectText(afterSecond.Outer)} visible={TestSupport.RectText(afterSecond.Visible)}");
            var secondDeviation = ProbeGeometry.MeasureDeviation(work, afterSecond.Outer, afterSecond.Visible);
            checks.Add(
                "placement.secondCall.stillCenteredWithin1px",
                secondDeviation.Centered,
                "visible deviation within ±1",
                $"dx={secondDeviation.VisibleDx}, dy={secondDeviation.VisibleDy}");
            checks.Add(
                "placement.secondCall.foregroundUnchanged",
                foregroundAfterFirst == foregroundAfterSecond,
                Hex.Of(foregroundAfterFirst),
                Hex.Of(foregroundAfterSecond));

            Console.WriteLine(
                $"SUMMARY workArea={TestSupport.RectText(work)} outerBefore={TestSupport.RectText(initial.Outer)} outerAfter={TestSupport.RectText(afterFirst.Outer)} " +
                $"visibleBefore={TestSupport.RectText(initial.Visible)} visibleAfter={TestSupport.RectText(afterFirst.Visible)} " +
                $"expectedVisible={TestSupport.RectText(initialDeviation.Expected.TargetVisible)} expectedOuter={TestSupport.RectText(initialDeviation.Expected.TargetOuter)} " +
                $"attempts={first.SetWindowPosAttempts} corrections={first.CorrectionAttempts} elapsedMs={stopwatchFirst.Elapsed.TotalMilliseconds:0.###} foregroundPreserved={foregroundBefore == foregroundAfterFirst}");

            var close = await target.CloseAsync();
            checks.Add(
                "placement.target.closeGraceful",
                close["exitCode"] is int exitCode && exitCode == 0 && Equals(close["forcedKill"], false) && Equals(close["windowGone"], true),
                "exitCode=0, forcedKill=false, windowGone=true",
                TestSupport.DescribeClose(close));

            return checks.AllPassed ? 0 : 1;
        }
        finally
        {
            await TestSupport.CloseAllAsync(targets, report);
        }
    }
}
