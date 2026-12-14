using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace WindowCenter.Probe;

/// <summary>
/// --target 子进程模式：普通可见、可调整大小的 WinForms 顶层 Form。
/// 显示后把外矩形强制为请求的 x/y/width/height，原子写出 PID/HWND，随后等待父进程发 WM_CLOSE。
/// </summary>
internal static class TargetHost
{
    public static int Run(TargetOptions options)
    {
        var exitCode = 0;
        Form? form = null;

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            try
            {
                Console.Error.WriteLine("target ThreadException: " + e.Exception);
            }
            catch
            {
            }

            exitCode = 3;
            try
            {
                form?.Close();
            }
            catch
            {
            }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try
            {
                Console.Error.WriteLine("target UnhandledException: " + e.ExceptionObject);
            }
            catch
            {
            }

            Environment.Exit(3);
        };

        try
        {
            form = new TargetForm
            {
                Name = "WindowCenterProbeTarget",
                Text = $"WindowCenter Probe Target (PID {Environment.ProcessId})",
                AutoScaleMode = AutoScaleMode.None,
                StartPosition = FormStartPosition.Manual,
                FormBorderStyle = FormBorderStyle.Sizable,
                ShowInTaskbar = true,
                MinimizeBox = true,
                MaximizeBox = true,
                Location = new Point(options.X, options.Y),
                Size = new Size(options.Width, options.Height),
                MinimumSize = Size.Empty,
                MaximumSize = Size.Empty,
                BackColor = Color.FromArgb(238, 240, 244),
                NoActivate = options.NoActivate,
            };

            form.Shown += (_, _) =>
            {
                try
                {
                    // Form.Size 包含非客户区；再用 SetWindowPos 精确固定“外矩形”=请求值。
                    if (!ProbeNative.SetWindowPos(
                            form.Handle,
                            IntPtr.Zero,
                            options.X,
                            options.Y,
                            options.Width,
                            options.Height,
                            ProbeNative.SWP_NOZORDER | ProbeNative.SWP_NOACTIVATE))
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "SetWindowPos failed in target Shown");
                    }

                    // 显示后立即用探针自己的 P/Invoke 记录初始外矩形/DWM 可见矩形。
                    // 即使父进程的自动协调器在 ready 文件被轮询到之前就把窗口居中，这份几何仍是
                    // 真正的“移动前”初值（协调器有约 120ms 稳定检查，远大于此处的微秒级采样）。
                    var initialSnapshot = ProbeNative.Snapshot(form.Handle, "target in Shown");

                    // 用 BeginInvoke 在本次显示消息处理完后原子写出 ready 文件。
                    form.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            WriteReady(options.ReadyPath, Environment.ProcessId, form.Handle.ToInt64(), initialSnapshot);
                        }
                        catch (Exception ex)
                        {
                            Console.Error.WriteLine("target ready write failed: " + ex);
                            exitCode = 4;
                            form.Close();
                        }
                    }));
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("target Shown failed: " + ex);
                    exitCode = 3;
                    form.Close();
                }
            };

            Application.Run(form);
            return exitCode;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("target fatal: " + ex);
            return exitCode != 0 ? exitCode : 3;
        }
        finally
        {
            try
            {
                form?.Dispose();
            }
            catch
            {
            }
        }
    }

    /// <summary>可选地不抢前台的顶层窗体：供拾取器验证在点选期间创建目标窗口。</summary>
    private sealed class TargetForm : Form
    {
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool NoActivate { get; set; }

        protected override bool ShowWithoutActivation => NoActivate;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                if (NoActivate)
                {
                    cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                }

                return cp;
            }
        }
    }

    private static void WriteReady(string readyPath, int pid, long hwnd, WindowSnapshot initialSnapshot)
    {
        var fullPath = Path.GetFullPath(readyPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["pid"] = pid,
            ["hwnd"] = hwnd,
            ["hwndHex"] = Hex.Of(hwnd),
            ["outerRect"] = initialSnapshot.Outer.ToJson(),
            ["visibleRect"] = initialSnapshot.Visible.ToJson(),
        });
        var tempPath = fullPath + ".tmp-" + Environment.ProcessId.ToString() + "-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(tempPath, json + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tempPath, fullPath, overwrite: true);
    }
}
