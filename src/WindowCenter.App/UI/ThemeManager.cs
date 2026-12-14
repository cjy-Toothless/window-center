using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WindowCenter.App.UI;

/// <summary>主题切换事件参数；托盘菜单渲染器与窗体都应使用这次事件给出的 Palette。</summary>
public sealed class ThemeChangedEventArgs : EventArgs
{
    public ThemeChangedEventArgs(ThemePalette palette, ThemeKind kind, bool animationsEnabled)
    {
        Palette = palette;
        Kind = kind;
        AnimationsEnabled = animationsEnabled;
    }

    public ThemePalette Palette { get; }

    public ThemeKind Kind { get; }

    public bool AnimationsEnabled { get; }
}

/// <summary>
/// 跟随系统外观的主题服务：浅/深色、高对比度、强调色、动画与透明效果偏好。
/// 实例事件而非静态事件；<see cref="Dispose"/> 会退订 SystemEvents 并解除所有窗口钩子。
/// 用 <see cref="Attach"/> 挂接窗体后自动处理句柄重建、DWM 深色标题栏/圆角/backdrop 请求与切换刷新。
/// </summary>
public sealed class ThemeManager : IDisposable
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;
    private const int DwmwaSystemBackdropType = 38;
    private const int DwmswbNone = 1;
    private const int DwmswbMainWindow = 2;
    private const int DwmwpDoNotRound = 1;
    private const int DwmwpRound = 2;
    private const int ColorDefault = unchecked((int)0xFFFFFFFF);

    private const int WmSettingChange = 0x001A;
    private const int WmThemeChanged = 0x031A;
    private const int WmSysColorChange = 0x0015;
    private const int WmDwmCompositionChanged = 0x031E;
    private const int WmDwmColorizationColorChanged = 0x0320;

    private readonly List<WindowHook> _hooks = new();
    private readonly SystemEventsHandler _systemEvents;
    private SystemState _state = SystemState.Initial;
    private bool _disposed;
    private bool _refreshing;

    public ThemeManager()
    {
        _systemEvents = new SystemEventsHandler(this);
        Refresh();
    }

    public ThemePalette Palette => _state.Palette;

    public ThemeKind Kind => _state.Kind;

    public bool IsDark => _state.Kind == ThemeKind.Dark;

    public bool IsHighContrast => _state.Kind == ThemeKind.HighContrast;

    /// <summary>系统允许动画且不处于高对比度。</summary>
    public bool AnimationsEnabled => _state.AnimationsEnabled;

    /// <summary>系统“透明效果”偏好（注册表 EnableTransparency）是否开启。</summary>
    public bool TransparencyEnabled => _state.TransparencyEnabled;

    /// <summary>是否为 Windows 11 且合成可用、非远程会话；是否真正使用 Mica 还取决于 TransparencyEnabled。</summary>
    public bool IsMicaSupported => _state.MicaSupported;

    /// <summary>原始系统强调色（未做对比度校正）。</summary>
    public Color SystemAccentColor => _state.RawAccent;

    /// <summary>最近一次向窗口应用时 DWMWA_SYSTEMBACKDROP_TYPE 是否被系统接受为 Mica。仅表示属性状态，不代表客户区已绘制材质。</summary>
    public bool IsBackdropRequestAccepted { get; private set; }

    /// <summary>系统浅/深色、高对比度、强调色、动画/透明偏好或配色发生变化时触发；实例事件，随实例释放。</summary>
    public event EventHandler<ThemeChangedEventArgs>? ThemeChanged;

    /// <summary>重新读取系统外观；只有实际变化才触发 <see cref="ThemeChanged"/>。可重入安全。</summary>
    public void Refresh()
    {
        if (_disposed || _refreshing)
        {
            return;
        }

        _refreshing = true;
        try
        {
            var next = ReadSystemState();
            var changed = !_state.Equals(next);
            _state = next;

            // 即使配色没变也重新应用 DWM 属性，覆盖刚创建的句柄。
            foreach (var hook in _hooks.ToArray())
            {
                hook.Apply();
            }

            if (changed)
            {
                ThemeChanged?.Invoke(this, new ThemeChangedEventArgs(next.Palette, next.Kind, next.AnimationsEnabled));
            }
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>挂接窗体：接管其 DWM 外观，在句柄重建后重新应用；窗体释放时自动解除。</summary>
    public void Attach(Form form)
    {
        ArgumentNullException.ThrowIfNull(form);
        ObjectDisposedException.ThrowIf(_disposed, this);

        foreach (var existing in _hooks)
        {
            if (ReferenceEquals(existing.Form, form))
            {
                return;
            }
        }

        var hook = new WindowHook(this, form);
        _hooks.Add(hook);
        hook.Attach();
    }

    /// <summary>解除窗体钩子并取消所有订阅；窗体本身不受影响。</summary>
    public void Detach(Form form)
    {
        if (form is null)
        {
            return;
        }

        for (var i = _hooks.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_hooks[i].Form, form))
            {
                var hook = _hooks[i];
                _hooks.RemoveAt(i);
                hook.Detach();
            }
        }
    }

    /// <summary>立即对窗体应用当前 DWM 属性（若尚未 Attach，仅做一次性应用）。</summary>
    public void ApplyWindowTheme(Form form)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (_disposed)
        {
            return;
        }

        foreach (var hook in _hooks)
        {
            if (ReferenceEquals(hook.Form, form))
            {
                hook.Apply();
                return;
            }
        }

        if (form.IsHandleCreated && !form.IsDisposed)
        {
            ApplyToHandle(form.Handle);
        }
    }

    /// <summary>退订系统事件并解除全部窗口钩子；可重复调用。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _systemEvents.Dispose();
        foreach (var hook in _hooks.ToArray())
        {
            hook.Detach();
        }

        _hooks.Clear();
        ThemeChanged = null;
    }

    internal void RemoveHook(WindowHook hook)
    {
        _hooks.Remove(hook);
    }

    private void ApplyToHandle(IntPtr handle)
    {
        if (handle == IntPtr.Zero || _disposed)
        {
            return;
        }

        var state = _state;
        if (state.HighContrast)
        {
            // 高对比度：完全不覆盖系统标题栏/边框/圆角配色，让系统主题保证可读性。
            IsBackdropRequestAccepted = false;
            return;
        }

        try
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            {
                var dark = state.Dark ? 1 : 0;
                var attribute = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18985)
                    ? DwmwaUseImmersiveDarkMode
                    : DwmwaUseImmersiveDarkModeBefore20H1;
                UiNativeMethods.DwmSetWindowAttribute(handle, attribute, ref dark, sizeof(int));
            }

            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                var corner = DwmwpRound;
                UiNativeMethods.DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref corner, sizeof(int));

                var wantsMica = state.MicaSupported && state.TransparencyEnabled;
                var backdrop = wantsMica ? DwmswbMainWindow : DwmswbNone;
                var hr = UiNativeMethods.DwmSetWindowAttribute(handle, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
                var readBack = UiNativeMethods.DwmGetWindowAttribute(handle, DwmwaSystemBackdropType, out var actual, sizeof(int));
                IsBackdropRequestAccepted = wantsMica && hr == 0 && readBack == 0 && actual == DwmswbMainWindow;

                if (wantsMica)
                {
                    // 让系统接管标题栏材质；不覆盖标题栏颜色，以便 Mica 能按系统壁纸着色。
                    var reset = ColorDefault;
                    UiNativeMethods.DwmSetWindowAttribute(handle, DwmwaCaptionColor, ref reset, sizeof(int));
                    UiNativeMethods.DwmSetWindowAttribute(handle, DwmwaTextColor, ref reset, sizeof(int));
                    UiNativeMethods.DwmSetWindowAttribute(handle, DwmwaBorderColor, ref reset, sizeof(int));
                }
                else
                {
                    // 纯色回退：让系统标题栏与客户区使用同一底色和文字色。
                    var caption = unchecked((int)ThemeColorMath.ToColorRef(state.Palette.WindowBackdrop));
                    var text = unchecked((int)ThemeColorMath.ToColorRef(state.Palette.TextPrimary));
                    var border = unchecked((int)ThemeColorMath.ToColorRef(state.Palette.CardBorder));
                    UiNativeMethods.DwmSetWindowAttribute(handle, DwmwaCaptionColor, ref caption, sizeof(int));
                    UiNativeMethods.DwmSetWindowAttribute(handle, DwmwaTextColor, ref text, sizeof(int));
                    UiNativeMethods.DwmSetWindowAttribute(handle, DwmwaBorderColor, ref border, sizeof(int));
                }
            }
            else
            {
                IsBackdropRequestAccepted = false;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ExternalException)
        {
            // Win10 或精简环境可能缺少某些 DWM 属性：外观退回系统默认即可，不影响功能。
            IsBackdropRequestAccepted = false;
        }
    }

    private static SystemState ReadSystemState()
    {
        var highContrast = SystemInformation.HighContrast;
        var dark = false;
        var transparency = false;
        var accent = ThemePalette.DefaultAccent;

        try
        {
            using var personalize = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", writable: false);
            if (personalize is not null)
            {
                dark = ReadDword(personalize, "AppsUseLightTheme", 1) == 0;
                transparency = ReadDword(personalize, "EnableTransparency", 0) != 0;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // 读取失败时用安全默认值（浅色、纯色）。
        }

        try
        {
            using var dwm = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM", writable: false);
            if (dwm?.GetValue("AccentColor") is { } raw)
            {
                if (raw is int signed)
                {
                    accent = ColorFromColorRef(unchecked((uint)signed));
                }
                else if (raw is byte[] { Length: >= 3 } bytes)
                {
                    accent = ColorFromColorRef(BitConverter.ToUInt32(bytes, 0));
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            accent = ThemePalette.DefaultAccent;
        }

        var animations = false;
        try
        {
            if (UiNativeMethods.SystemParametersInfo(0x1042, 0, out var enabled, 0))
            {
                animations = enabled != 0;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            animations = false;
        }

        var composition = false;
        try
        {
            composition = UiNativeMethods.DwmIsCompositionEnabled(out var isEnabled) == 0 && isEnabled;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            composition = false;
        }

        var remote = SystemInformation.TerminalServerSession;
        var win11 = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        var micaSupported = win11 && composition && !remote && !highContrast;
        var kind = highContrast ? ThemeKind.HighContrast : dark ? ThemeKind.Dark : ThemeKind.Light;
        var palette = ThemePalette.Create(kind, accent);

        return new SystemState(
            palette,
            kind,
            dark && !highContrast,
            highContrast,
            animations && !highContrast,
            transparency,
            micaSupported,
            composition,
            accent);
    }

    private static int ReadDword(RegistryKey key, string name, int fallback)
    {
        var value = key.GetValue(name);
        return value switch
        {
            int number => number,
            long big => unchecked((int)big),
            byte[] { Length: >= 1 } bytes => bytes[0],
            _ => fallback,
        };
    }

    private static Color ColorFromColorRef(uint colorRef) =>
        Color.FromArgb(255, (int)(colorRef & 0xFF), (int)((colorRef >> 8) & 0xFF), (int)((colorRef >> 16) & 0xFF));

    private sealed record SystemState(
        ThemePalette Palette,
        ThemeKind Kind,
        bool Dark,
        bool HighContrast,
        bool AnimationsEnabled,
        bool TransparencyEnabled,
        bool MicaSupported,
        bool CompositionEnabled,
        Color RawAccent)
    {
        public static SystemState Initial { get; } = new(
            ThemePalette.CreateLight(),
            ThemeKind.Light,
            false,
            false,
            true,
            false,
            false,
            false,
            ThemePalette.DefaultAccent);
    }

    private sealed class SystemEventsHandler : IDisposable
    {
        private readonly ThemeManager _owner;
        private bool _disposed;

        public SystemEventsHandler(ThemeManager owner)
        {
            _owner = owner;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }

        private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                _owner.Refresh();
            }
            catch (ObjectDisposedException)
            {
                // 窗口在事件排队期间被释放：忽略。
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        }
    }

    internal sealed class WindowHook
    {
        private readonly ThemeManager _manager;
        private readonly NativeWindow _native;
        private bool _attached;

        public WindowHook(ThemeManager manager, Form form)
        {
            _manager = manager;
            Form = form;
            _native = new MessageWindow(manager);
        }

        public Form Form { get; }

        public void Attach()
        {
            if (_attached)
            {
                return;
            }

            _attached = true;
            Form.HandleCreated += OnHandleCreated;
            Form.HandleDestroyed += OnHandleDestroyed;
            Form.Disposed += OnFormDisposed;
            if (Form.IsHandleCreated)
            {
                HookNative();
                Apply();
            }
        }

        public void Apply()
        {
            if (!_attached || Form.IsDisposed || !Form.IsHandleCreated)
            {
                return;
            }

            _manager.ApplyToHandle(Form.Handle);
        }

        public void Detach()
        {
            if (!_attached)
            {
                return;
            }

            _attached = false;
            Form.HandleCreated -= OnHandleCreated;
            Form.HandleDestroyed -= OnHandleDestroyed;
            Form.Disposed -= OnFormDisposed;
            ReleaseNative();
        }

        private void HookNative()
        {
            if (_native.Handle == IntPtr.Zero && Form.IsHandleCreated && !Form.IsDisposed)
            {
                _native.AssignHandle(Form.Handle);
            }
        }

        private void ReleaseNative()
        {
            if (_native.Handle != IntPtr.Zero)
            {
                try
                {
                    _native.ReleaseHandle();
                }
                catch (InvalidOperationException)
                {
                    // 句柄已被系统销毁：没有可释放的钩子。
                }
            }
        }

        private void OnHandleCreated(object? sender, EventArgs e)
        {
            if (!_attached || Form.IsDisposed)
            {
                return;
            }

            HookNative();
            Apply();
            if (!_manager._disposed)
            {
                _manager.Refresh();
            }
        }

        private void OnHandleDestroyed(object? sender, EventArgs e)
        {
            ReleaseNative();
        }

        private void OnFormDisposed(object? sender, EventArgs e)
        {
            Detach();
            _manager.RemoveHook(this);
        }
    }

    internal sealed class MessageWindow : NativeWindow
    {
        private readonly ThemeManager _manager;

        public MessageWindow(ThemeManager manager)
        {
            _manager = manager;
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);

            if (m.Msg is WmSettingChange or WmThemeChanged or WmSysColorChange or WmDwmCompositionChanged or WmDwmColorizationColorChanged)
            {
                try
                {
                    _manager.Refresh();
                }
                catch (ObjectDisposedException)
                {
                    // 正在销毁的窗口：忽略排队消息。
                }
            }
        }
    }
}

/// <summary>本 UI 目录专用的 P/Invoke；不依赖 App 中其它角色的 Win32 封装。</summary>
internal static class UiNativeMethods
{
    [DllImport("dwmapi.dll", PreserveSig = true)]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    public static extern int DwmIsCompositionEnabled(out bool enabled);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SystemParametersInfo(uint action, uint param, out int value, uint winIni);

    [DllImport("user32.dll")]
    public static extern bool DestroyIcon(IntPtr handle);

    [DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    public static extern int SetWindowTheme(IntPtr hwnd, string? subAppName, string? subIdList);
}
