using System.Runtime.InteropServices;
using WindowCenter.App.Native;
using WindowCenter.Core;

namespace WindowCenter.App.Services;

/// <summary>全局快捷键被触发时的事件参数（在 UI 线程触发）。</summary>
public sealed class HotkeyPressedEventArgs : EventArgs
{
    public HotkeyPressedEventArgs(HotkeyGesture gesture)
    {
        Gesture = gesture;
    }

    public HotkeyGesture Gesture { get; }
}

/// <summary>注册/更新/注销快捷键的结构化结果。</summary>
public sealed record HotkeyRegistrationResult(
    bool Succeeded,
    HotkeyGesture? ActiveGesture,
    string? Error,
    int Win32ErrorCode = 0);

/// <summary>
/// 基于隐藏 NativeWindow 的全局快捷键服务，只处理 WM_HOTKEY，不拦截普通键盘输入。
/// 构造及所有公开方法应在创建窗口的 UI 线程调用（Register/Unregister 会检查线程）。
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private const int HotkeyIdA = 0x5743;
    private const int HotkeyIdB = 0x5744;

    private readonly int _uiThreadId;
    private HotkeyNativeWindow? _window;
    private bool _registered;
    private bool _disposed;
    private int _activeId;
    private HotkeyGesture? _activeGesture;

    public HotkeyService()
    {
        _uiThreadId = Environment.CurrentManagedThreadId;
    }

    /// <summary>当前实际注册成功的组合；未注册时为 null。</summary>
    public HotkeyGesture? CurrentGesture => _registered ? _activeGesture : null;

    public bool IsRegistered => _registered;

    /// <summary>全局快捷键被按下。处理器在 UI 线程调用，处理器异常不会影响消息循环。</summary>
    public event EventHandler<HotkeyPressedEventArgs>? HotkeyPressed;

    /// <summary>
    /// 注册或更新快捷键。先以备用 ID 实际注册新组合，成功后再注销旧组合；
    /// 新组合失败（例如被其他程序占用）时保留旧注册。与当前值相同直接成功，不重复调用 Win32。
    /// 失败返回中文原因，不抛出异常。
    /// </summary>
    public HotkeyRegistrationResult Register(HotkeyGesture gesture)
    {
        if (_disposed)
        {
            return Failure("快捷键服务已释放。", _activeGesture);
        }

        if (Environment.CurrentManagedThreadId != _uiThreadId)
        {
            return Failure("必须在 UI 线程上注册全局快捷键。", CurrentGesture);
        }

        if (!gesture.IsValid)
        {
            return Failure("快捷键值无效：必须包含 Ctrl 或 Alt，且按键为 A-Z、0-9 或 F1-F24。", CurrentGesture);
        }

        var virtualKey = ToVirtualKey(gesture.Key);
        if (virtualKey == 0)
        {
            return Failure("快捷键的按键不受支持。", CurrentGesture);
        }

        if (_registered && _activeGesture.HasValue && _activeGesture.Value.Equals(gesture))
        {
            return new HotkeyRegistrationResult(true, _activeGesture, null);
        }

        if (!TryEnsureWindow(out var windowError))
        {
            return Failure(windowError, CurrentGesture);
        }

        var handle = _window!.Handle;
        var newId = _registered
            ? (_activeId == HotkeyIdA ? HotkeyIdB : HotkeyIdA)
            : HotkeyIdA;
        var modifiers = ToWin32Modifiers(gesture.Modifiers);

        if (!NativeMethods.RegisterHotKey(handle, newId, modifiers, virtualKey))
        {
            var error = Marshal.GetLastWin32Error();
            return Failure(DescribeRegisterError(gesture, error), CurrentGesture, error);
        }

        if (_registered)
        {
            var oldId = _activeId;
            if (!NativeMethods.UnregisterHotKey(handle, oldId))
            {
                var error = Marshal.GetLastWin32Error();
                // 回滚刚注册的新组合，保持旧组合仍可用。
                _ = NativeMethods.UnregisterHotKey(handle, newId);
                return Failure(
                    $"切换快捷键失败：无法注销旧组合“{_activeGesture}”（Win32 错误 {error}），已保留旧组合。",
                    CurrentGesture,
                    error);
            }
        }

        _activeId = newId;
        _activeGesture = gesture;
        _registered = true;
        return new HotkeyRegistrationResult(true, gesture, null);
    }

    /// <summary>注销当前快捷键；没有注册时幂等成功。失败时保留原注册并返回中文原因。</summary>
    public HotkeyRegistrationResult Unregister()
    {
        if (_disposed)
        {
            return Failure("快捷键服务已释放。", null);
        }

        if (Environment.CurrentManagedThreadId != _uiThreadId)
        {
            return Failure("必须在 UI 线程上注销全局快捷键。", CurrentGesture);
        }

        if (!_registered)
        {
            return new HotkeyRegistrationResult(true, null, null);
        }

        var handle = _window?.Handle ?? IntPtr.Zero;
        if (handle != IntPtr.Zero && !NativeMethods.UnregisterHotKey(handle, _activeId))
        {
            var error = Marshal.GetLastWin32Error();
            return Failure(
                $"注销快捷键“{_activeGesture}”失败（Win32 错误 {error}）。",
                CurrentGesture,
                error);
        }

        _registered = false;
        _activeGesture = null;
        _activeId = 0;
        return new HotkeyRegistrationResult(true, null, null);
    }

    /// <summary>注销快捷键、销毁隐藏消息窗口并释放其句柄；可重复调用。应在 UI 线程调用。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var handle = _window?.Handle ?? IntPtr.Zero;
        if (_registered && handle != IntPtr.Zero)
        {
            try
            {
                _ = NativeMethods.UnregisterHotKey(handle, _activeId);
            }
            catch
            {
                // Dispose 不得向外抛出。
            }
        }

        _registered = false;
        _activeGesture = null;
        _activeId = 0;

        try
        {
            _window?.Destroy();
        }
        catch
        {
            // 非 UI 线程或窗口已销毁时不得拖垮宿主。
        }
        finally
        {
            _window = null;
        }
    }

    private bool TryEnsureWindow(out string error)
    {
        error = string.Empty;
        if (_window is not null && _window.Handle != IntPtr.Zero)
        {
            return true;
        }

        try
        {
            _window?.Destroy();
        }
        catch
        {
        }
        finally
        {
            _window = null;
        }

        try
        {
            _window = new HotkeyNativeWindow(this);
            if (_window.Handle == IntPtr.Zero)
            {
                _window = null;
                error = "无法创建快捷键消息窗口：窗口句柄为空。";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            _window = null;
            error = "无法创建快捷键消息窗口：" + ex.Message;
            return false;
        }
    }

    private bool HandleHotkeyMessage(long wParam)
    {
        if (!_registered || !_activeGesture.HasValue || wParam != _activeId)
        {
            return false;
        }

        var handlers = HotkeyPressed;
        if (handlers is not null)
        {
            var args = new HotkeyPressedEventArgs(_activeGesture.Value);
            foreach (EventHandler<HotkeyPressedEventArgs> handler in handlers.GetInvocationList())
            {
                try
                {
                    handler(this, args);
                }
                catch
                {
                    // 宿主处理器异常不得使隐藏窗口 WndProc 崩溃。
                }
            }
        }

        return true;
    }

    private static uint ToWin32Modifiers(HotkeyModifiers modifiers)
    {
        uint result = NativeMethods.MOD_NOREPEAT;
        if ((modifiers & HotkeyModifiers.Control) != 0)
        {
            result |= NativeMethods.MOD_CONTROL;
        }

        if ((modifiers & HotkeyModifiers.Alt) != 0)
        {
            result |= NativeMethods.MOD_ALT;
        }

        if ((modifiers & HotkeyModifiers.Shift) != 0)
        {
            result |= NativeMethods.MOD_SHIFT;
        }

        return result;
    }

    private static uint ToVirtualKey(HotkeyKey key)
    {
        if (key >= HotkeyKey.A && key <= HotkeyKey.Z)
        {
            return (uint)('A' + ((int)key - (int)HotkeyKey.A));
        }

        if (key >= HotkeyKey.Digit0 && key <= HotkeyKey.Digit9)
        {
            return (uint)('0' + ((int)key - (int)HotkeyKey.Digit0));
        }

        if (key >= HotkeyKey.F1 && key <= HotkeyKey.F24)
        {
            return (uint)(0x70 + ((int)key - (int)HotkeyKey.F1));
        }

        return 0;
    }

    private static string DescribeRegisterError(HotkeyGesture gesture, int error)
    {
        return error switch
        {
            NativeMethods.ERROR_HOTKEY_ALREADY_REGISTERED =>
                $"快捷键“{gesture}”已被其他程序占用，请换一个组合。",
            NativeMethods.ERROR_ACCESS_DENIED =>
                $"注册快捷键“{gesture}”失败：访问被拒绝（Win32 错误 {error}）。",
            _ => $"注册快捷键“{gesture}”失败（Win32 错误 {error}）。",
        };
    }

    private static HotkeyRegistrationResult Failure(
        string message,
        HotkeyGesture? activeGesture,
        int win32ErrorCode = 0)
    {
        return new HotkeyRegistrationResult(false, activeGesture, message, win32ErrorCode);
    }

    private sealed class HotkeyNativeWindow : NativeWindow
    {
        private readonly HotkeyService _owner;

        public HotkeyNativeWindow(HotkeyService owner)
        {
            _owner = owner;
            var createParams = new CreateParams
            {
                Caption = "WindowCenter.HotkeyListener",
                Parent = NativeMethods.HWND_MESSAGE,
                Style = 0,
                ExStyle = 0,
            };
            CreateHandle(createParams);
        }

        protected override void WndProc(ref Message m)
        {
            try
            {
                if (m.Msg == (int)NativeMethods.WM_HOTKEY && _owner.HandleHotkeyMessage(m.WParam.ToInt64()))
                {
                    m.Result = IntPtr.Zero;
                    return;
                }
            }
            catch
            {
                // 不让事件订阅者或热键处理异常中断窗口过程。
            }

            base.WndProc(ref m);
        }

        public void Destroy()
        {
            if (Handle != IntPtr.Zero)
            {
                DestroyHandle();
                ReleaseHandle();
            }
        }
    }
}
