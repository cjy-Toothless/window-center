using System.ComponentModel;
using WindowCenter.App.Infrastructure;
using WindowCenter.App.Native;
using WindowCenter.App.Services;
using WindowCenter.App.UI;
using WindowCenter.Core;

namespace WindowCenter.App;

/// <summary>
/// 托盘宿主：持有用户设置，把设置窗口的请求原子地应用到热键、自动协调器、开机启动和磁盘，
/// 并把手动/自动居中的结果反馈到托盘。所有状态变更都在 UI 线程执行。
/// </summary>
internal sealed class TrayApplicationContext : ApplicationContext, ISettingsHost
{
    private SettingsStore _store = null!;
    private DiagnosticLog _log = null!;
    private ThemeManager _theme = null!;
    private AppAssets _assets = null!;
    private HotkeyService _hotkeys = null!;
    private StartupRegistration _startup = null!;
    private PlacementService _placement = null!;
    private AutomaticCenterCoordinator _auto = null!;
    private NotifyIcon _notifyIcon = null!;
    private ContextMenuStrip _menu = null!;
    private ToolStripMenuItem _centerItem = null!;
    private ToolStripMenuItem _autoItem = null!;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly string? _instanceWarning;
    private readonly LaunchOptions _options;
    private readonly string? _prelaunchNotice;

    private WindowCenterSettings _settings = WindowCenterSettings.Default;
    private SettingsForm? _settingsForm;
    private string? _startupNotice;
    private IntPtr _trayForegroundWindow;
    private bool _exiting;
    private bool _disposed;
    private bool _initialized;
    private bool _isElevated;
    private bool _canElevate;

    public TrayApplicationContext(string? instanceWarning, LaunchOptions options, string? prelaunchNotice = null)
    {
        _instanceWarning = instanceWarning;
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _prelaunchNotice = prelaunchNotice;
        // 托盘宿主没有主窗体。等服务在消息循环真正启动后再创建，
        // 让 WinForms 自己安装可靠的 UI 同步上下文，自动居中的 await 才能在 UI 线程恢复。
        Application.Idle += InitializeWhenIdle;
    }

    private void InitializeWhenIdle(object? sender, EventArgs e)
    {
        Application.Idle -= InitializeWhenIdle;
        if (_exiting || _disposed)
        {
            return;
        }

        InitializeHost();
        _initialized = true;
        if (_options.OpenSettings)
        {
            ShowSettings();
        }
    }

    private void InitializeHost()
    {
        _store = _options.DataDirectory is null
            ? new SettingsStore()
            : new SettingsStore(Path.Combine(_options.DataDirectory, "settings.json"));
        _log = _options.LogDirectory is null
            ? new DiagnosticLog()
            : new DiagnosticLog(_options.LogDirectory);
        _isElevated = ProcessElevation.IsCurrentProcessElevated;
        _canElevate = ProcessElevation.CanElevate;
        var load = _store.Load();
        _settings = load.Settings;
        var notices = new List<string>();
        if (!string.IsNullOrWhiteSpace(_prelaunchNotice))
        {
            notices.Add(_prelaunchNotice);
        }
        if (!string.IsNullOrWhiteSpace(_instanceWarning))
        {
            notices.Add(_instanceWarning);
            _log.Warn("单实例保护未完全生效。");
        }

        if (!string.IsNullOrWhiteSpace(load.Warning))
        {
            notices.Add(load.Warning);
            _log.Warn("读取设置时出现问题，已使用安全设置继续运行。");
        }
        else if (load.RestoredDefaults)
        {
            notices.Add(load.BackupPath is null
                ? "设置文件异常，已恢复默认值。"
                : $"设置文件异常，已恢复默认值；原文件已备份到：{load.BackupPath}");
            _log.Warn("设置文件无效，已备份并恢复默认值。");
        }

        if (_settings.RunAsAdministrator && !_canElevate)
        {
            _settings = _settings with { RunAsAdministrator = false };
            var saveAdmin = _store.Save(_settings);
            notices.Add("当前账户不是管理员，“以管理员身份运行”已关闭。");
            _log.Warn("当前账户不是管理员，已关闭管理员启动偏好。");
            if (!saveAdmin.Succeeded)
            {
                notices.Add("更新设置文件失败：" + saveAdmin.Error);
            }
        }

        _theme = new ThemeManager();
        _assets = new AppAssets();
        _hotkeys = new HotkeyService();
        _startup = new StartupRegistration();

        var hotkeyResult = _hotkeys.Register(_settings.Hotkey);
        if (!hotkeyResult.Succeeded)
        {
            notices.Add(hotkeyResult.Error ?? "快捷键注册失败，可在设置中更换。");
            _log.Warn($"初始快捷键注册失败，Win32={hotkeyResult.Win32ErrorCode}。");
        }

        if (_settings.RunAtLogin)
        {
            var startupResult = _startup.Apply(true);
            if (!startupResult.Succeeded)
            {
                _settings = _settings with { RunAtLogin = false };
                var save = _store.Save(_settings);
                notices.Add(startupResult.Message + " 本次运行已按未启用开机启动处理。");
                _log.Warn($"修正开机启动项失败，Win32={startupResult.Win32ErrorCode}。");
                if (!save.Succeeded)
                {
                    notices.Add("更新设置文件失败：" + save.Error);
                }
            }
        }

        _placement = new PlacementService();
        _auto = new AutomaticCenterCoordinator(_placement);
        _auto.AutoMoveFailed += OnAutoMoveFailed;
        _auto.ErrorOccurred += OnAutoError;

        try
        {
            _auto.SetExcludedPrograms(_settings.ExcludedPrograms);
        }
        catch (Exception ex)
        {
            _log.Error("应用排除程序列表失败。", ex);
            notices.Add("排除程序列表未能生效，请重新保存设置。");
        }

        if (_settings.AutoCenterEnabled)
        {
            var enable = _auto.Enable(_settings.ExcludedPrograms);
            if (!enable.Succeeded)
            {
                _settings = _settings with { AutoCenterEnabled = false };
                var save = _store.Save(_settings);
                notices.Add($"自动居中未能启动，本次已保持关闭：{enable.Error}");
                _log.Warn($"启动自动居中失败，Win32={enable.Win32ErrorCode}。");
                if (!save.Succeeded)
                {
                    notices.Add("更新设置文件失败：" + save.Error);
                }
            }
        }

        _startupNotice = notices.Count == 0 ? null : string.Join("\n", notices);

        _menu = ThemeMenuFactory.CreateMenu(_theme.Palette);
        _centerItem = ThemeMenuFactory.CreateItem(_theme.Palette, "居中当前窗口", OnCenterMenuClicked);
        _autoItem = ThemeMenuFactory.CreateToggleItem(
            _theme.Palette,
            "自动居中",
            _settings.AutoCenterEnabled,
            OnAutoMenuClicked);
        _autoItem.CheckOnClick = false;
        var settingsItem = ThemeMenuFactory.CreateItem(_theme.Palette, "设置…", OnSettingsMenuClicked);
        var exitItem = ThemeMenuFactory.CreateItem(_theme.Palette, "退出", OnExitMenuClicked);
        _menu.Items.AddRange(new ToolStripItem[]
        {
            _centerItem,
            new ToolStripSeparator(),
            _autoItem,
            settingsItem,
            new ToolStripSeparator(),
            exitItem,
        });

        _notifyIcon = new NotifyIcon
        {
            Icon = _assets.TrayIcon,
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _notifyIcon.MouseDown += OnTrayMouseDown;
        _notifyIcon.MouseClick += OnTrayMouseClick;
        _hotkeys.HotkeyPressed += OnHotkeyPressed;
        _theme.ThemeChanged += OnThemeChanged;

        SyncTrayPresentation();
        _log.Info(_isElevated ? "窗口居中已启动（管理员权限）。" : "窗口居中已启动。");
        if (!string.IsNullOrWhiteSpace(_prelaunchNotice))
        {
            Notify(_prelaunchNotice, ToolTipIcon.Warning);
        }
    }

    public WindowCenterSettings CurrentSettings => _settings;

    public bool IsElevated => _isElevated;

    public bool CanElevate => _canElevate;

    /// <summary>
    /// 原子应用一组设置：先尝试注册新热键、写入开机启动和切换自动状态，再保存；
    /// 任一步失败都恢复旧状态并向设置界面返回仍生效的旧设置。
    /// </summary>
    public SettingsApplyResult Apply(WindowCenterSettings updated)
    {
        if (_exiting || _disposed)
        {
            return SettingsApplyResult.Failure(_settings, "程序正在退出，设置未保存。");
        }

        if (updated is null)
        {
            return SettingsApplyResult.Failure(_settings, "没有可应用的设置。");
        }

        WindowCenterSettings requested;
        try
        {
            requested = updated.Normalize();
        }
        catch (ArgumentException ex)
        {
            return SettingsApplyResult.Failure(_settings, "设置值无效：" + ex.Message);
        }

        var old = _settings;

        // 非提升状态下启用管理员启动：保存偏好后请求提升重启；失败时把设置回滚为旧值并继续以普通权限运行。
        if (requested.RunAsAdministrator && !old.RunAsAdministrator && !_isElevated)
        {
            if (!_canElevate)
            {
                return SettingsApplyResult.Failure(
                    old,
                    "当前账户不是管理员，无法启用“以管理员身份运行”。",
                    nameof(WindowCenterSettings.RunAsAdministrator));
            }

            var saveForElevation = _store.Save(requested);
            if (!saveForElevation.Succeeded)
            {
                return SettingsApplyResult.Failure(
                    old,
                    saveForElevation.Error ?? "保存设置失败。",
                    nameof(WindowCenterSettings.RunAsAdministrator));
            }

            var executablePath = Environment.ProcessPath;
            ElevationLaunchResult restart;
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                restart = new ElevationLaunchResult(false, 0, "无法确定当前程序路径。");
            }
            else
            {
                var includeSettings = _options.OpenSettings || _settingsForm is { Visible: true };
                var restartArgs = ElevationLaunchArguments.BuildForRestart(_options.OriginalArgs, Environment.ProcessId, includeSettings);
                var parameters = ElevationLaunchArguments.ToParameterString(restartArgs);
                restart = ProcessElevation.TryStartElevated(executablePath, parameters, Path.GetDirectoryName(executablePath));
            }

            if (!restart.Succeeded)
            {
                var revert = _store.Save(old);
                _log.Warn($"请求以管理员身份重新启动失败，Win32={restart.Win32ErrorCode}。");
                var message = restart.Message + " 已保持普通权限运行。";
                if (!revert.Succeeded)
                {
                    message += "（恢复原设置失败：" + revert.Error + "）";
                }

                return SettingsApplyResult.Failure(old, message, nameof(WindowCenterSettings.RunAsAdministrator));
            }

            _settings = saveForElevation.SavedSettings ?? requested;
            _log.Info("正在以管理员身份重新启动。");
            ScheduleExitForElevationRestart();
            return SettingsApplyResult.Success(_settings, "正在以管理员身份重新启动…");
        }

        var hotkeyChanged = !requested.Hotkey.Equals(old.Hotkey) || !_hotkeys.IsRegistered;
        var loginChanged = requested.RunAtLogin != old.RunAtLogin;
        var exclusionsChanged = !SequenceEqual(requested.ExcludedPrograms, old.ExcludedPrograms);
        var autoChanged = requested.AutoCenterEnabled != old.AutoCenterEnabled;
        var elevationChanged = requested.RunAsAdministrator != old.RunAsAdministrator;
        var manualSelfCenteringChanged = requested.AllowManualSelfCentering != old.AllowManualSelfCentering;
        var runtimeChanged = exclusionsChanged || autoChanged;
        if (!hotkeyChanged && !loginChanged && !runtimeChanged && !elevationChanged && !manualSelfCenteringChanged)
        {
            return SettingsApplyResult.Success(old);
        }

        var property = hotkeyChanged
            ? nameof(WindowCenterSettings.Hotkey)
            : loginChanged
                ? nameof(WindowCenterSettings.RunAtLogin)
                : autoChanged
                    ? nameof(WindowCenterSettings.AutoCenterEnabled)
                    : exclusionsChanged
                        ? nameof(WindowCenterSettings.ExcludedPrograms)
                        : elevationChanged
                            ? nameof(WindowCenterSettings.RunAsAdministrator)
                            : nameof(WindowCenterSettings.AllowManualSelfCentering);

        var hotkeyApplied = false;
        var loginApplied = false;
        var runtimeApplied = false;

        if (hotkeyChanged)
        {
            var hotkeyResult = _hotkeys.Register(requested.Hotkey);
            if (!hotkeyResult.Succeeded)
            {
                return SettingsApplyResult.Failure(
                    old,
                    hotkeyResult.Error ?? "快捷键注册失败，请换一个组合。",
                    nameof(WindowCenterSettings.Hotkey));
            }

            hotkeyApplied = true;
        }

        if (loginChanged)
        {
            var loginResult = _startup.Apply(requested.RunAtLogin);
            if (!loginResult.Succeeded)
            {
                RollBackHotkey(old, hotkeyApplied);
                return SettingsApplyResult.Failure(old, loginResult.Message, property);
            }

            loginApplied = true;
        }

        if (runtimeChanged)
        {
            try
            {
                ApplyRuntime(requested);
                runtimeApplied = true;
            }
            catch (Exception ex)
            {
                _log.Error("应用自动居中设置失败。", ex);
                // ApplyRuntime 可能已经改了一半（例如先停用、后启用失败），按实际尝试回滚。
                RollBackRuntime(old, runtimeChanged);
                RollBackLogin(old, loginApplied);
                RollBackHotkey(old, hotkeyApplied);
                return SettingsApplyResult.Failure(old, ex.Message, property);
            }
        }

        var save = _store.Save(requested);
        if (!save.Succeeded)
        {
            RollBackRuntime(old, runtimeApplied);
            RollBackLogin(old, loginApplied);
            RollBackHotkey(old, hotkeyApplied);
            _log.Warn("保存设置失败。");
            return SettingsApplyResult.Failure(old, save.Error ?? "设置文件写入失败。", property);
        }

        _settings = save.SavedSettings ?? requested;
        SyncTrayPresentation();
        return SettingsApplyResult.Success(_settings);
    }

    private void ApplyRuntime(WindowCenterSettings requested)
    {
        if (!requested.AutoCenterEnabled)
        {
            _auto.Disable();
        }

        _auto.SetExcludedPrograms(requested.ExcludedPrograms);
        if (requested.AutoCenterEnabled && !_auto.IsEnabled)
        {
            var result = _auto.Enable(requested.ExcludedPrograms);
            if (!result.Succeeded)
            {
                throw new InvalidOperationException(result.Error ?? "无法启动自动居中。");
            }
        }
    }

    private void RollBackRuntime(WindowCenterSettings old, bool wasApplied)
    {
        if (!wasApplied)
        {
            return;
        }

        try
        {
            ApplyRuntime(old);
        }
        catch (Exception ex)
        {
            _log.Error("恢复先前的自动居中设置失败。", ex);
        }
    }

    private void RollBackLogin(WindowCenterSettings old, bool wasApplied)
    {
        if (!wasApplied)
        {
            return;
        }

        var result = _startup.Apply(old.RunAtLogin);
        if (!result.Succeeded)
        {
            _log.Warn($"恢复先前的开机启动状态失败，Win32={result.Win32ErrorCode}。");
        }
    }

    private void RollBackHotkey(WindowCenterSettings old, bool wasApplied)
    {
        if (!wasApplied)
        {
            return;
        }

        var result = _hotkeys.Register(old.Hotkey);
        if (!result.Succeeded)
        {
            _log.Warn("恢复先前的全局快捷键失败。");
        }
    }

    /// <summary>
    /// 在本次设置调用返回、消息循环重新获得控制后才退出，让新的提升实例接管（子进程会等待本进程退出）。
    /// </summary>
    private void ScheduleExitForElevationRestart()
    {
        void Exit()
        {
            if (_exiting || _disposed)
            {
                return;
            }

            _exiting = true;
            try
            {
                _lifetimeCts.Cancel();
            }
            catch
            {
            }

            ExitThread();
        }

        var context = SynchronizationContext.Current;
        if (context is not null)
        {
            context.Post(_ => Exit(), null);
            return;
        }

        Application.Idle += ExitOnNextIdle;
        void ExitOnNextIdle(object? sender, EventArgs e)
        {
            Application.Idle -= ExitOnNextIdle;
            Exit();
        }
    }

    private static bool SequenceEqual(IReadOnlyList<string>? left, IReadOnlyList<string>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null || left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i], right[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private void SyncTrayPresentation()
    {
        if (_disposed)
        {
            return;
        }

        _autoItem.Checked = _settings.AutoCenterEnabled;
        _centerItem.ShortcutKeyDisplayString = _hotkeys.IsRegistered
            ? _settings.Hotkey.ToString()
            : "热键不可用";

        var mode = _settings.AutoCenterEnabled ? "自动开" : "仅手动";
        var hotkey = _hotkeys.IsRegistered ? _settings.Hotkey.ToString() : "热键不可用";
        var tip = $"窗口居中 · {mode} · {hotkey}";
        _notifyIcon.Text = tip.Length > 63 ? tip[..63] : tip;
    }

    private void OnHotkeyPressed(object? sender, HotkeyPressedEventArgs e)
    {
        if (_exiting)
        {
            return;
        }

        var foreground = WindowNative.GetForegroundWindowHandle();
        _ = CenterManuallyAsync(foreground);
    }

    private void OnTrayMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right)
        {
            _trayForegroundWindow = WindowNative.GetForegroundWindowHandle();
        }
    }

    private void OnTrayMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            ShowSettings();
        }
    }

    private void OnCenterMenuClicked(object? sender, EventArgs e)
    {
        var target = _trayForegroundWindow;
        _trayForegroundWindow = IntPtr.Zero;
        if (target == IntPtr.Zero)
        {
            target = WindowNative.GetForegroundWindowHandle();
        }

        _ = CenterManuallyAsync(target);
    }

    private void OnAutoMenuClicked(object? sender, EventArgs e)
    {
        var requested = _settings with { AutoCenterEnabled = !_settings.AutoCenterEnabled };
        var result = Apply(requested);
        _autoItem.Checked = _settings.AutoCenterEnabled;
        if (!result.Succeeded)
        {
            Notify(result.Message ?? "自动居中设置未能生效。", ToolTipIcon.Warning);
        }
        else
        {
            _settingsForm?.RefreshFromHost();
        }
    }

    private void OnSettingsMenuClicked(object? sender, EventArgs e) => ShowSettings();

    private void OnExitMenuClicked(object? sender, EventArgs e)
    {
        _exiting = true;
        try
        {
            _lifetimeCts.Cancel();
        }
        catch
        {
        }

        ExitThread();
    }

    private void OnAutoMoveFailed(object? sender, AutoMoveResultEventArgs e)
    {
        if (_exiting)
        {
            return;
        }

        _log.Warn(
            $"自动居中未生效：句柄=0x{e.Result.WindowHandle.ToInt64():X}，状态={e.Status}，" +
            $"Win32={e.Result.Win32ErrorCode}，说明={e.Result.Message}");
        if (_settingsForm is { Visible: true, IsDisposed: false })
        {
            _settingsForm.NotifyHostMessage(
                "最近一次自动居中未能生效。目标可能暂时无响应，或具有更高权限。",
                FeedbackTone.Warning);
        }
    }

    private void OnAutoError(object? sender, CoordinatorErrorEventArgs e)
    {
        if (_exiting)
        {
            return;
        }

        _log.Warn("自动居中运行期出现问题。");
        if (_settingsForm is { Visible: true, IsDisposed: false })
        {
            _settingsForm.NotifyHostMessage(e.Message, FeedbackTone.Warning);
        }
    }

    private async Task CenterManuallyAsync(IntPtr handle)
    {
        if (_exiting)
        {
            return;
        }

        PlacementResult result;
        try
        {
            // 仅当偏好开启时授权当前设置窗体句柄；点选遮罩、提示等其它自身窗口永远不在授权范围。
            var allowedOwnWindowHandle = _settings.AllowManualSelfCentering
                ? GetSettingsWindowHandle()
                : IntPtr.Zero;
            result = await _placement.CenterAsync(handle, allowedOwnWindowHandle, _lifetimeCts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            _log.Error("手动居中发生未预期异常。", ex);
            if (!_exiting)
            {
                Notify("居中失败，请稍后重试。", ToolTipIcon.Error);
            }

            return;
        }

        if (_exiting)
        {
            return;
        }

        switch (result.Status)
        {
            case PlacementStatus.Moved:
                _log.Info("手动居中完成。");
                break;
            case PlacementStatus.AlreadyCentered:
                _log.Info("手动居中：窗口原本已经居中。");
                break;
            case PlacementStatus.Cancelled:
                if (!_lifetimeCts.IsCancellationRequested)
                {
                    Notify("居中操作被取消。", ToolTipIcon.Info);
                }

                break;
            default:
                _log.Warn($"手动居中未完成：状态={result.Status}，Win32={result.Win32ErrorCode}。");
                Notify(
                    string.IsNullOrWhiteSpace(result.Message) ? "当前窗口未能居中。" : result.Message,
                    ToolTipIcon.Warning);
                break;
        }
    }

    private void ShowSettings()
    {
        if (_exiting || _disposed)
        {
            return;
        }

        try
        {
            if (_settingsForm is null || _settingsForm.IsDisposed)
            {
                _settingsForm = new SettingsForm(this, _theme, _startupNotice);
                _startupNotice = null;
            }

            _settingsForm.ShowSettings();
        }
        catch (Exception ex)
        {
            _log.Error("打开设置窗口失败。", ex);
            Notify("无法打开设置窗口：" + ex.Message, ToolTipIcon.Error);
        }
    }

    private IntPtr GetSettingsWindowHandle()
    {
        var form = _settingsForm;
        if (form is null || form.IsDisposed)
        {
            return IntPtr.Zero;
        }

        try
        {
            return form.IsHandleCreated ? form.Handle : IntPtr.Zero;
        }
        catch (ObjectDisposedException)
        {
            return IntPtr.Zero;
        }
    }

    private void OnThemeChanged(object? sender, ThemeChangedEventArgs e)
    {
        if (_exiting || _disposed)
        {
            return;
        }

        try
        {
            ThemeMenuFactory.ApplyTheme(_menu, e.Palette);
        }
        catch (Exception ex)
        {
            _log.Error("更新托盘菜单主题失败。", ex);
        }
    }

    private void Notify(string message, ToolTipIcon icon)
    {
        if (_exiting || _disposed || string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        try
        {
            _notifyIcon.BalloonTipTitle = "窗口居中";
            _notifyIcon.BalloonTipText = message.Length > 500 ? message[..500] : message;
            _notifyIcon.BalloonTipIcon = icon;
            _notifyIcon.ShowBalloonTip(4500);
        }
        catch (Exception ex)
        {
            _log.Warn("无法显示托盘通知。");
            _log.Error("显示托盘通知异常。", ex);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            _disposed = true;
            _exiting = true;
            if (disposing)
            {
                Application.Idle -= InitializeWhenIdle;
                try
                {
                    _lifetimeCts.Cancel();
                }
                catch
                {
                }

                if (_initialized)
                {
                    try
                    {
                        _notifyIcon.Visible = false;
                    }
                    catch
                    {
                    }

                    _hotkeys.HotkeyPressed -= OnHotkeyPressed;
                    _theme.ThemeChanged -= OnThemeChanged;
                    _auto.AutoMoveFailed -= OnAutoMoveFailed;
                    _auto.ErrorOccurred -= OnAutoError;

                    try
                    {
                        _settingsForm?.Dispose();
                    }
                    catch
                    {
                    }

                    try
                    {
                        _auto.Dispose();
                    }
                    catch
                    {
                    }

                    try
                    {
                        _hotkeys.Dispose();
                    }
                    catch
                    {
                    }

                    try
                    {
                        _notifyIcon.Dispose();
                    }
                    catch
                    {
                    }

                    try
                    {
                        _menu.Dispose();
                    }
                    catch
                    {
                    }

                    try
                    {
                        _theme.Dispose();
                    }
                    catch
                    {
                    }

                    try
                    {
                        _assets.Dispose();
                    }
                    catch
                    {
                    }

                    _log.Info("窗口居中已退出。");
                    _log.Dispose();
                }

                _lifetimeCts.Dispose();
            }
        }

        base.Dispose(disposing);
    }
}
