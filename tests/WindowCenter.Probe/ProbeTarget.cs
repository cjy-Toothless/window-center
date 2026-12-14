using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace WindowCenter.Probe;

/// <summary>
/// 父驱动进程持有的 --target 子进程。子进程是独立进程（PID 不同），因此被测
/// WindowNative 不会把它当作 IsOwnProcess 排除。探针永远负责把它关闭。
/// </summary>
internal sealed class ProbeTarget : IDisposable
{
    private const int MaxLogLength = 16384;

    private readonly Process _process;
    private readonly StringBuilder _stdout;
    private readonly StringBuilder _stderr;
    private readonly object _logLock;
    private Dictionary<string, object?>? _closeRecord;
    private bool _disposed;

    private ProbeTarget(
        Process process,
        int pid,
        long hwnd,
        RectI requestedRect,
        WindowSnapshot initialSnapshot,
        RectI readyOuter,
        RectI readyVisible,
        string imageName,
        StringBuilder stdout,
        StringBuilder stderr,
        object logLock)
    {
        _process = process;
        _stdout = stdout;
        _stderr = stderr;
        _logLock = logLock;
        Pid = pid;
        Hwnd = hwnd;
        Handle = new IntPtr(hwnd);
        RequestedRect = requestedRect;
        InitialSnapshot = initialSnapshot;
        ReadyOuter = readyOuter;
        ReadyVisible = readyVisible;
        ImageName = imageName;
    }

    public int Pid { get; }

    public long Hwnd { get; }

    public IntPtr Handle { get; }

    public RectI RequestedRect { get; }

    /// <summary>父进程在读到 ready 后立刻观察到的快照；自动协调器可能已抢先把它居中。</summary>
    public WindowSnapshot InitialSnapshot { get; }

    /// <summary>目标在 Shown 中固定初始外矩形后、写 ready 前，用探针自己的 P/Invoke 捕获的移动前外矩形。</summary>
    public RectI ReadyOuter { get; }

    /// <summary>目标在 Shown 中捕获的移动前 DWM 扩展边框（可见矩形）。</summary>
    public RectI ReadyVisible { get; }

    public Dictionary<string, object?> ReadyGeometryJson() => new()
    {
        ["outerRect"] = ReadyOuter.ToJson(),
        ["visibleRect"] = ReadyVisible.ToJson(),
        ["note"] = "由 --target 子进程在 Shown 中固定初始外矩形后、写 ready 前，用探针独立 P/Invoke 捕获",
    };

    public Process Process => _process;

    public string ImageName { get; }

    public static async Task<ProbeTarget> StartAsync(string tempDir, RectI rect, int readyTimeoutMs = 10000)
    {
        var executable = Environment.ProcessPath;
        if (string.IsNullOrEmpty(executable) || !File.Exists(executable))
        {
            throw new ProbeEnvironmentException("无法确定探针自身可执行文件路径（Environment.ProcessPath）。");
        }

        var exeName = Path.GetFileName(executable);
        if (!string.Equals(exeName, "WindowCenter.Probe.exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new ProbeEnvironmentException(
                $"请直接运行构建产物 WindowCenter.Probe.exe 来启动 --target 子进程（当前宿主映像为 {exeName}）。");
        }

        Directory.CreateDirectory(tempDir);
        var readyPath = Path.Combine(tempDir, $"ready-{Guid.NewGuid():N}.json");
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        startInfo.ArgumentList.Add("--target");
        startInfo.ArgumentList.Add("--x");
        startInfo.ArgumentList.Add(rect.X.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--y");
        startInfo.ArgumentList.Add(rect.Y.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--width");
        startInfo.ArgumentList.Add(rect.Width.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--height");
        startInfo.ArgumentList.Add(rect.Height.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--ready");
        startInfo.ArgumentList.Add(readyPath);

        var process = new Process { StartInfo = startInfo };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var logLock = new object();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                return;
            }

            lock (logLock)
            {
                if (stdout.Length < MaxLogLength)
                {
                    stdout.AppendLine(e.Data);
                }
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                return;
            }

            lock (logLock)
            {
                if (stderr.Length < MaxLogLength)
                {
                    stderr.AppendLine(e.Data);
                }
            }
        };

        ProbeTarget? target = null;
        try
        {
            if (!process.Start())
            {
                throw new ProbeEnvironmentException("无法启动 --target 子进程。");
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            var deadline = Stopwatch.StartNew();
            long hwnd = 0;
            var readyOuter = default(RectI);
            var readyVisible = default(RectI);
            while (true)
            {
                if (File.Exists(readyPath))
                {
                    string? text = null;
                    try
                    {
                        text = File.ReadAllText(readyPath);

                        // ready 文件由目标先写临时文件再原子改名，读到完整内容后解析即可。
                        if (text.Length > 0)
                        {
                            using var document = JsonDocument.Parse(text);
                            var root = document.RootElement;
                            var readyPid = root.GetProperty("pid").GetInt32();
                            var readyHwnd = root.GetProperty("hwnd").GetInt64();
                            if (readyPid != process.Id)
                            {
                                throw new ProbeEnvironmentException(
                                    $"ready 文件 PID={readyPid} 与目标进程 PID={process.Id} 不一致。");
                            }

                            if (readyHwnd == 0)
                            {
                                throw new ProbeEnvironmentException("ready 文件中的 HWND 为空。");
                            }

                            var readyHandle = new IntPtr(readyHwnd);
                            if (!ProbeNative.IsWindow(readyHandle))
                            {
                                throw new ProbeEnvironmentException(
                                    $"ready 文件中的 HWND {Hex.Of(readyHwnd)} 已无效。");
                            }

                            ProbeNative.GetWindowThreadProcessId(readyHandle, out var ownerPid);
                            if (ownerPid != process.Id)
                            {
                                throw new ProbeEnvironmentException(
                                    $"HWND {Hex.Of(readyHwnd)} 属于 PID={ownerPid}，不是目标进程 PID={process.Id}。");
                            }

                            readyOuter = ReadReadyRect(root, "outerRect");
                            readyVisible = ReadReadyRect(root, "visibleRect");
                            hwnd = readyHwnd;
                            break;
                        }
                    }
                    catch (JsonException)
                    {
                        // 理论上不会读到半成品（临时文件 + Move）；若遇到则继续等待。
                    }
                    catch (IOException)
                    {
                        // 目标正在改名，稍后重试。
                    }
                }

                if (process.HasExited)
                {
                    string logs;
                    lock (logLock)
                    {
                        logs = $"exitCode={TryGetExitCode(process)} stdout={Trim(stdout)} stderr={Trim(stderr)}";
                    }

                    throw new ProbeEnvironmentException(
                        $"目标进程在写入 ready 之前退出（{logs}）。");
                }

                if (deadline.ElapsedMilliseconds >= readyTimeoutMs)
                {
                    throw new ProbeEnvironmentException(
                        $"等待目标进程 ready 超时（{readyTimeoutMs}ms）。{DescribeLogs(stdout, stderr, logLock)}");
                }

                await Task.Delay(25);
            }

            var snapshot = ProbeNative.Snapshot(new IntPtr(hwnd), "target");

            target = new ProbeTarget(
                process,
                process.Id,
                hwnd,
                rect,
                snapshot,
                readyOuter,
                readyVisible,
                exeName,
                stdout,
                stderr,
                logLock);
            return target;
        }
        catch
        {
            if (target is null)
            {
                try
                {
                    if (process.Id != 0 && !process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                        process.WaitForExit(3000);
                    }
                }
                catch
                {
                }

                process.Dispose();
            }

            throw;
        }
    }

    private static RectI ReadReadyRect(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var element))
        {
            throw new ProbeEnvironmentException($"ready 文件缺少 {propertyName}（--target 子进程未报告初始几何）。");
        }

        var rect = new RectI(
            element.GetProperty("x").GetInt32(),
            element.GetProperty("y").GetInt32(),
            element.GetProperty("width").GetInt32(),
            element.GetProperty("height").GetInt32());
        if (!rect.HasArea)
        {
            throw new ProbeEnvironmentException($"ready 文件中的 {propertyName} 无有效面积：{rect}。");
        }

        return rect;
    }

    private static string TryGetExitCode(Process process)
    {
        try
        {
            return process.ExitCode.ToString(CultureInfo.InvariantCulture);
        }
        catch
        {
            return "<unknown>";
        }
    }

    private static string Trim(StringBuilder builder)
    {
        var text = builder.ToString().Trim();
        return text.Length > 2000 ? text[..2000] + "…" : text;
    }

    private static string DescribeLogs(StringBuilder stdout, StringBuilder stderr, object logLock)
    {
        lock (logLock)
        {
            return $"stdout={Trim(stdout)} stderr={Trim(stderr)}";
        }
    }

    /// <summary>向目标窗口 PostMessage(WM_CLOSE)；超时后强制终止。幂等，可重复调用。</summary>
    public async Task<Dictionary<string, object?>> CloseAsync(int gracefulTimeoutMs = 4000)
    {
        if (_closeRecord is not null)
        {
            return _closeRecord;
        }

        var watch = Stopwatch.StartNew();
        var wmClosePosted = false;
        var gracefullyExited = false;
        var forcedKill = false;
        var alreadyExited = _process.HasExited;
        var exitCode = (int?)null;

        if (!alreadyExited)
        {
            try
            {
                wmClosePosted = ProbeNative.PostMessageW(Handle, ProbeNative.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            }
            catch
            {
                wmClosePosted = false;
            }

            if (await WaitForExitAsync(gracefulTimeoutMs))
            {
                gracefullyExited = true;
            }
            else
            {
                try
                {
                    if (!_process.HasExited)
                    {
                        _process.Kill(entireProcessTree: true);
                        forcedKill = true;
                    }
                }
                catch
                {
                }

                if (await WaitForExitAsync(3000))
                {
                    gracefullyExited = false;
                }
            }
        }
        else
        {
            gracefullyExited = true;
        }

        if (_process.HasExited)
        {
            try
            {
                exitCode = _process.ExitCode;
            }
            catch
            {
            }

            // 参数为 0 的 WaitForExit 确保异步 stdout/stderr 读取回调处理完毕。
            try
            {
                _process.WaitForExit();
            }
            catch
            {
            }
        }

        var windowGone = false;
        try
        {
            windowGone = !ProbeNative.IsWindow(Handle);
        }
        catch
        {
        }

        string stdoutText;
        string stderrText;
        lock (_logLock)
        {
            stdoutText = Trim(_stdout);
            stderrText = Trim(_stderr);
        }

        _closeRecord = new Dictionary<string, object?>
        {
            ["pid"] = Pid,
            ["hwnd"] = Hwnd,
            ["hwndHex"] = Hex.Of(Hwnd),
            ["alreadyExited"] = alreadyExited,
            ["wmClosePosted"] = wmClosePosted,
            ["gracefullyExited"] = gracefullyExited,
            ["forcedKill"] = forcedKill,
            ["exitCode"] = exitCode,
            ["windowGone"] = windowGone,
            ["elapsedMs"] = Math.Round(watch.Elapsed.TotalMilliseconds, 3),
            ["stdout"] = stdoutText,
            ["stderr"] = stderrText,
        };
        return _closeRecord;
    }

    private async Task<bool> WaitForExitAsync(int timeoutMs)
    {
        try
        {
            if (_process.HasExited)
            {
                return true;
            }

            using var cts = new CancellationTokenSource(timeoutMs);
            await _process.WaitForExitAsync(cts.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return _process.HasExited;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            if (!_process.HasExited)
            {
                try
                {
                    ProbeNative.PostMessageW(Handle, ProbeNative.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                }
                catch
                {
                }

                if (!_process.WaitForExit(800))
                {
                    _process.Kill(entireProcessTree: true);
                    _process.WaitForExit(3000);
                }
            }
        }
        catch
        {
        }

        _process.Dispose();
    }
}
