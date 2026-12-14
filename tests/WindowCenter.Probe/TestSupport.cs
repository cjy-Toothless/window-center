using System.Diagnostics;
using System.Globalization;
using System.Windows.Forms;
using WindowCenter.App.Services;
using WindowCenter.Core;

namespace WindowCenter.Probe;

internal static class TestSupport
{
    public static void EnsureEnvironment(bool condition, string message)
    {
        if (!condition)
        {
            throw new ProbeEnvironmentException(message);
        }
    }

    public static Dictionary<string, object?> CoreRect(RectInt rect) => new()
    {
        ["x"] = rect.X,
        ["y"] = rect.Y,
        ["width"] = rect.Width,
        ["height"] = rect.Height,
        ["left"] = rect.Left,
        ["top"] = rect.Top,
        ["right"] = rect.Right,
        ["bottom"] = rect.Bottom,
    };

    public static Dictionary<string, object?> ResultToJson(PlacementResult result)
    {
        Dictionary<string, object?>? center = null;
        if (result.Center is { } c)
        {
            center = new Dictionary<string, object?>
            {
                ["workArea"] = CoreRect(c.WorkArea),
                ["outerBounds"] = CoreRect(c.OuterBounds),
                ["visibleBounds"] = CoreRect(c.VisibleBounds),
                ["targetOuterBounds"] = CoreRect(c.TargetOuterBounds),
                ["targetVisibleBounds"] = CoreRect(c.TargetVisibleBounds),
                ["isAlreadyCentered"] = c.IsAlreadyCentered,
            };
        }

        return new Dictionary<string, object?>
        {
            ["status"] = result.Status.ToString(),
            ["message"] = result.Message,
            ["hwnd"] = result.WindowHandle.ToInt64(),
            ["hwndHex"] = Hex.Of(result.WindowHandle),
            ["eligibilityReason"] = result.EligibilityReason?.ToString(),
            ["center"] = center,
            ["workArea"] = result.WorkArea is { } w ? CoreRect(w) : null,
            ["observedOuterBounds"] = result.ObservedOuterBounds is { } o ? CoreRect(o) : null,
            ["observedVisibleBounds"] = result.ObservedVisibleBounds is { } v ? CoreRect(v) : null,
            ["setWindowPosAttempts"] = result.SetWindowPosAttempts,
            ["correctionAttempts"] = result.CorrectionAttempts,
            ["win32ErrorCode"] = result.Win32ErrorCode,
            ["succeeded"] = result.Succeeded,
            ["moved"] = result.Moved,
        };
    }

    public static bool CoreRectEqual(RectInt core, RectI probe) =>
        core.X == probe.X && core.Y == probe.Y && core.Width == probe.Width && core.Height == probe.Height;

    public static string RectText(RectI rect) => $"({rect.X},{rect.Y},{rect.Width},{rect.Height})";

    public static string RectText(RectI? rect) => rect is { } r ? RectText(r) : "<null>";

    /// <summary>目标窗口应处于可被自动/手动居中的普通可见顶层窗体状态。</summary>
    public static void EnsurePlaceableTarget(WindowSnapshot snapshot, string label)
    {
        EnsureEnvironment(snapshot.IsVisible, $"{label} 未显示（WS_VISIBLE=false）。");
        EnsureEnvironment(!snapshot.IsIconic, $"{label} 处于最小化状态。");
        EnsureEnvironment(!snapshot.IsZoomed, $"{label} 处于最大化状态。");
        EnsureEnvironment(!snapshot.IsCloaked, $"{label} 被 DWM cloak，无法作为可见目标。");
        EnsureEnvironment(snapshot.ProcessId != (uint)Environment.ProcessId, $"{label} 与驱动进程 PID 相同，不是独立进程窗口。");
        EnsureEnvironment(snapshot.Outer.HasArea && snapshot.Visible.HasArea, $"{label} 的矩形无有效面积。");
    }

    /// <summary>
    /// 用探针独立期望几何核验一次“运动后居中”：外/可见尺寸保持不变、可见位置对齐期望（≤1px）、
    /// 外矩形左上角也对齐按原内缩量换算的期望外位置（≤1px）。
    /// </summary>
    public static bool VerifyCenteredGeometry(
        CheckContext checks,
        string prefix,
        RectI work,
        RectI beforeOuter,
        RectI beforeVisible,
        WindowSnapshot after)
    {
        var deviation = ProbeGeometry.MeasureAgainst(work, beforeOuter, beforeVisible, after.Outer, after.Visible);
        var expected = deviation.Expected;
        var outerUnchanged = after.Outer.Width == beforeOuter.Width && after.Outer.Height == beforeOuter.Height;
        var visibleUnchanged = after.Visible.Width == beforeVisible.Width && after.Visible.Height == beforeVisible.Height;
        var visibleAligned = Math.Abs(deviation.VisibleDx) <= 1 && Math.Abs(deviation.VisibleDy) <= 1;
        var outerAligned = Math.Abs(deviation.OuterDx) <= 1 && Math.Abs(deviation.OuterDy) <= 1;

        var all = true;
        all &= checks.Add(
            $"{prefix}.outerSizeUnchanged",
            outerUnchanged,
            $"{beforeOuter.Width}x{beforeOuter.Height}",
            $"{after.Outer.Width}x{after.Outer.Height}");
        all &= checks.Add(
            $"{prefix}.visibleSizeUnchanged",
            visibleUnchanged,
            $"{beforeVisible.Width}x{beforeVisible.Height}",
            $"{after.Visible.Width}x{after.Visible.Height}");
        all &= checks.Add(
            $"{prefix}.visiblePositionAlignedWithin1px",
            visibleAligned,
            $"targetVisible=({expected.TargetVisible.X},{expected.TargetVisible.Y}) ±1",
            $"actualVisible=({after.Visible.X},{after.Visible.Y}) dx={deviation.VisibleDx} dy={deviation.VisibleDy}");
        all &= checks.Add(
            $"{prefix}.outerPositionAlignedWithin1px",
            outerAligned,
            $"targetOuter=({expected.TargetOuter.X},{expected.TargetOuter.Y}) ±1",
            $"actualOuter=({after.Outer.X},{after.Outer.Y}) dx={deviation.OuterDx} dy={deviation.OuterDy}");
        return all;
    }

    public static Dictionary<string, object?> GeometryReport(
        RectI work,
        RectI beforeOuter,
        RectI beforeVisible,
        WindowSnapshot after)
    {
        var deviation = ProbeGeometry.MeasureAgainst(work, beforeOuter, beforeVisible, after.Outer, after.Visible);
        return new Dictionary<string, object?>
        {
            ["workArea"] = work.ToJson(),
            ["beforeOuterRect"] = beforeOuter.ToJson(),
            ["beforeVisibleRect"] = beforeVisible.ToJson(),
            ["afterOuterRect"] = after.Outer.ToJson(),
            ["afterVisibleRect"] = after.Visible.ToJson(),
            ["outerSizeUnchanged"] = after.Outer.Width == beforeOuter.Width && after.Outer.Height == beforeOuter.Height,
            ["visibleSizeUnchanged"] = after.Visible.Width == beforeVisible.Width && after.Visible.Height == beforeVisible.Height,
            ["independentExpected"] = new Dictionary<string, object?>
            {
                ["targetOuterBounds"] = deviation.Expected.TargetOuter.ToJson(),
                ["targetVisibleBounds"] = deviation.Expected.TargetVisible.ToJson(),
            },
            ["deviation"] = deviation.ToJson(),
        };
    }

    public static async Task CloseAllAsync(List<ProbeTarget> targets, ProbeReport report)
    {
        var records = new List<Dictionary<string, object?>>();
        foreach (var target in targets)
        {
            try
            {
                records.Add(await target.CloseAsync());
            }
            catch (Exception ex)
            {
                records.Add(new Dictionary<string, object?>
                {
                    ["pid"] = target.Pid,
                    ["hwnd"] = target.Hwnd,
                    ["hwndHex"] = Hex.Of(target.Hwnd),
                    ["error"] = ex.GetType().Name + ": " + ex.Message,
                });
            }
        }

        report.Data["targetsClosed"] = records;
    }

    public static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs, int pollMs = 30)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            if (condition())
            {
                return true;
            }

            if (watch.ElapsedMilliseconds >= timeoutMs)
            {
                return false;
            }

            await Task.Delay(pollMs);
        }
    }

    public static string FormatMs(double milliseconds) => milliseconds.ToString("0.###", CultureInfo.InvariantCulture) + "ms";

    public static string DescribeClose(Dictionary<string, object?> close)
    {
        return $"exitCode={close["exitCode"]}, forcedKill={close["forcedKill"]}, wmClosePosted={close["wmClosePosted"]}, windowGone={close["windowGone"]}";
    }
}
