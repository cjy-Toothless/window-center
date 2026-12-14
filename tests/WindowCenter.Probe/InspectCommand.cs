using System.Globalization;
using WindowCenter.App.Services;

namespace WindowCenter.Probe;

internal static class InspectCommand
{
    public static async Task<int> RunAsync(CliOptions cli, ProbeReport report, string tempDir)
    {
        var checks = new CheckContext(report);
        var targets = new List<ProbeTarget>();
        try
        {
            long hwndValue;
            if (cli.Spawn)
            {
                var cursorForSpawn = ProbeNative.ReadCursorContext();
                var workForSpawn = cursorForSpawn.WorkArea;
                var width = cli.Width ?? ProbeGeometry.ChooseWindowWidth(workForSpawn);
                var height = cli.Height ?? ProbeGeometry.ChooseWindowHeight(workForSpawn);
                var defaultRect = ProbeGeometry.PickOffCenter(workForSpawn, width, height, nearTopLeft: true);
                var spawnRect = new RectI(cli.X ?? defaultRect.X, cli.Y ?? defaultRect.Y, width, height);
                report.Data["spawnedRequestedRect"] = spawnRect.ToJson();
                var spawned = await ProbeTarget.StartAsync(tempDir, spawnRect);
                targets.Add(spawned);
                hwndValue = spawned.Hwnd;
                report.Data["spawnedTarget"] = new Dictionary<string, object?>
                {
                    ["pid"] = spawned.Pid,
                    ["hwnd"] = spawned.Hwnd,
                    ["hwndHex"] = Hex.Of(spawned.Hwnd),
                    ["imageName"] = spawned.ImageName,
                };
            }
            else
            {
                hwndValue = cli.Hwnd ?? throw new CliUsageException("inspect 需要 --hwnd <十进制或0x十六进制> 或 --spawn。");
            }

            var hwnd = new IntPtr(hwndValue);
            var snapshot = ProbeNative.Snapshot(hwnd, "inspect target");
            checks.Add("inspect.windowQueried", true, "valid top-level HWND with GetWindowRect + DwmGetWindowAttribute", $"hwnd={Hex.Of(hwndValue)}, pid={snapshot.ProcessId}");

            var cursor = ProbeNative.ReadCursorContext();
            var work = cursor.WorkArea;
            var deviation = ProbeGeometry.MeasureDeviation(work, snapshot.Outer, snapshot.Visible);
            var centerOffsetXpx = deviation.CenterDelta2X / 2.0;
            var centerOffsetYpx = deviation.CenterDelta2Y / 2.0;

            report.Data["window"] = snapshot.ToJson();
            report.Data["hwnd"] = hwndValue;
            report.Data["hwndHex"] = Hex.Of(hwndValue);
            report.Data["cursor"] = cursor.ToJson();
            report.Data["workArea"] = work.ToJson();
            report.Data["outerRect"] = snapshot.Outer.ToJson();
            report.Data["visibleRect"] = snapshot.Visible.ToJson();
            report.Data["expected"] = deviation.ToJson();
            report.Data["visibleCenterOffsetPx"] = new Dictionary<string, object?>
            {
                ["x"] = centerOffsetXpx,
                ["y"] = centerOffsetYpx,
                ["note"] = "DWM 可见矩形中心 - 鼠标所在显示器工作区中心（物理像素，可为 .5）",
            };
            report.Data["visibleDeviationPx"] = new Dictionary<string, object?>
            {
                ["x"] = deviation.VisibleDx,
                ["y"] = deviation.VisibleDy,
                ["note"] = "DWM 可见矩形左上角 - 独立计算的期望可见左上角（物理像素）",
            };
            report.Data["centeredWithin1px"] = deviation.Centered;

            Console.WriteLine(
                $"INSPECT hwnd={Hex.Of(hwndValue)} pid={snapshot.ProcessId} outer={TestSupport.RectText(snapshot.Outer)} " +
                $"visible={TestSupport.RectText(snapshot.Visible)} workArea={TestSupport.RectText(work)} " +
                $"cursor=({cursor.Cursor.X},{cursor.Cursor.Y}) expectedVisible={TestSupport.RectText(deviation.Expected.TargetVisible)} " +
                $"visibleDelta=({deviation.VisibleDx},{deviation.VisibleDy}) centerOffsetPx=({centerOffsetXpx.ToString("0.###", CultureInfo.InvariantCulture)},{centerOffsetYpx.ToString("0.###", CultureInfo.InvariantCulture)}) " +
                $"centered={deviation.Centered}");

            if (targets.Count > 0)
            {
                var close = await targets[0].CloseAsync();
                checks.Add(
                    "inspect.spawnedTarget.closedGracefully",
                    close["exitCode"] is int exitCode && exitCode == 0 && Equals(close["forcedKill"], false) && Equals(close["windowGone"], true),
                    "exitCode=0, forcedKill=false, windowGone=true",
                    TestSupport.DescribeClose(close));
            }

            return checks.AllPassed ? 0 : 1;
        }
        finally
        {
            await TestSupport.CloseAllAsync(targets, report);
        }
    }
}
