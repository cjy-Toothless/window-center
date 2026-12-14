using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows.Forms;

namespace WindowCenter.Probe;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }
        catch
        {
            // 无控制台宿主时忽略编码设置失败。
        }

        try
        {
            var cli = Cli.Parse(args);
            if (cli.HelpRequested)
            {
                Console.WriteLine(Cli.Usage);
                return 0;
            }

            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            if (cli.IsTarget)
            {
                return TargetHost.Run(cli.Target!);
            }

            return DriverHost.Run(cli);
        }
        catch (CliUsageException ex)
        {
            Console.Error.WriteLine("用法错误: " + ex.Message);
            Console.Error.WriteLine();
            Console.Error.WriteLine(Cli.Usage);
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("探针启动失败: " + ex);
            return 2;
        }
    }
}

/// <summary>驱动进程：在当前 STA 线程的隐藏 Form 消息循环中运行 async 测试。</summary>
internal static class DriverHost
{
    public static int Run(CliOptions cli)
    {
        var exitCode = 2;
        using var hidden = new Form
        {
            Name = "WindowCenterProbeDriver",
            Text = "WindowCenter.Probe hidden driver",
            ShowInTaskbar = false,
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-32000, -32000),
            Size = new Size(1, 1),
        };

        // 创建句柄（从不 Show，隐藏顶层 Form），并显式安装 WinForms 同步上下文。
        _ = hidden.Handle;
        var sync = new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(sync);

        var context = new ApplicationContext();
        sync.Post(
            async _ =>
            {
                try
                {
                    exitCode = await ExecuteAsync(cli);
                }
                catch (CliUsageException ex)
                {
                    Console.Error.WriteLine("用法错误: " + ex.Message);
                    Console.Error.WriteLine(Cli.Usage);
                    exitCode = 2;
                }
                catch (ProbeEnvironmentException ex)
                {
                    Console.Error.WriteLine("[ENV] " + ex.Message);
                    exitCode = 2;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("[ERROR] " + ex);
                    exitCode = 2;
                }
                finally
                {
                    Application.ExitThread();
                }
            },
            null);

        Application.Run(context);
        GC.KeepAlive(hidden);
        return exitCode;
    }

    private static async Task<int> ExecuteAsync(CliOptions cli)
    {
        var mode = cli.Mode;
        var outPath = cli.OutPath ?? ReportPaths.DefaultOutPath(mode);
        var outDir = Path.GetDirectoryName(outPath);
        if (string.IsNullOrEmpty(outDir))
        {
            outDir = Environment.CurrentDirectory;
        }

        Directory.CreateDirectory(outDir);
        var tempDir = Path.Combine(outDir, $"tmp-{mode}-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        var report = new ProbeReport
        {
            Mode = mode,
            StartedAtUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
        };
        report.Data["probeProcessId"] = Environment.ProcessId;
        report.Data["probeImagePath"] = Environment.ProcessPath;
        report.Data["probeIs64Bit"] = Environment.Is64BitProcess;
        report.Data["outPath"] = outPath;

        var total = Stopwatch.StartNew();
        var exitCode = 2;
        try
        {
            exitCode = mode switch
            {
                "placement" => await PlacementCommand.RunAsync(cli, report, tempDir),
                "oversized" => await PlacementCommand.RunOversizedAsync(cli, report, tempDir),
                "auto" => await AutoCommand.RunAsync(cli, report, tempDir),
                "inspect" => await InspectCommand.RunAsync(cli, report, tempDir),
                "input" => InputCommand.Run(cli, report),
                "capture" => CaptureCommand.Run(cli, report),
                "elevation" => ElevationCommand.Run(cli, report),
                _ => throw new CliUsageException($"未知模式：{mode}"),
            };
        }
        catch (ProbeEnvironmentException ex)
        {
            report.Error = ex.Message;
            exitCode = 2;
            Console.WriteLine("[ENV] " + ex.Message);
        }
        catch (CliUsageException ex)
        {
            report.Error = "用法错误: " + ex.Message;
            exitCode = 2;
            Console.WriteLine("[USAGE] " + ex.Message);
        }
        catch (Exception ex)
        {
            report.Error = ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace;
            exitCode = 2;
            Console.WriteLine("[ERROR] " + ex);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch
            {
                // 临时目录清理失败不影响报告输出。
            }
        }

        report.ExitCode = exitCode;
        report.Passed = exitCode == 0;
        report.FinishedAtUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        report.DurationMs = Math.Round(total.Elapsed.TotalMilliseconds, 3);

        try
        {
            ReportWriter.Write(report, outPath);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("写入 JSON 报告失败: " + ex.Message);
            return 2;
        }

        return exitCode;
    }
}
