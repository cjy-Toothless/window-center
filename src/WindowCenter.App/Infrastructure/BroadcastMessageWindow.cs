using System.ComponentModel;
using System.Runtime.InteropServices;
using WindowCenter.App.Native;

namespace WindowCenter.App.Infrastructure;

/// <summary>
/// 隐藏的顶层广播窗口，只用于接收 WM_SETTINGCHANGE(SPI_SETWORKAREA) 等工作区变化通知。
/// 必须在 UI 线程创建与释放；事件在 UI 线程触发且异常被隔离。
/// </summary>
internal sealed class BroadcastMessageWindow : NativeWindow, IDisposable
{
    private bool _disposed;

    public BroadcastMessageWindow()
    {
        var module = NativeMethods.GetModuleHandleW(null);
        var hwnd = NativeMethods.CreateWindowExW(
            0,
            "STATIC",
            "WindowCenter.WorkAreaListener",
            (uint)NativeMethods.WS_POPUP,
            0,
            0,
            0,
            0,
            IntPtr.Zero,
            IntPtr.Zero,
            module,
            IntPtr.Zero);
        if (hwnd == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            throw new Win32Exception(error, "无法创建系统事件广播窗口。");
        }

        AssignHandle(hwnd);
    }

    /// <summary>WM_SETTINGCHANGE 的 wParam 为 SPI_SETWORKAREA 时在 UI 线程触发。</summary>
    public event Action? WorkAreaChanged;

    protected override void WndProc(ref Message m)
    {
        if (!_disposed &&
            m.Msg == (int)NativeMethods.WM_SETTINGCHANGE &&
            m.WParam.ToInt64() == NativeMethods.SPI_SETWORKAREA)
        {
            try
            {
                WorkAreaChanged?.Invoke();
            }
            catch
            {
                // 事件订阅者异常不得影响系统广播窗口过程。
            }
        }

        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        WorkAreaChanged = null;
        var handle = Handle;
        try
        {
            if (handle != IntPtr.Zero)
            {
                _ = NativeMethods.DestroyWindow(handle);
            }
        }
        catch
        {
        }
        finally
        {
            try
            {
                ReleaseHandle();
            }
            catch
            {
            }
        }
    }
}
