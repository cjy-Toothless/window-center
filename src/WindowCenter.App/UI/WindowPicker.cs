using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Microsoft.Win32;
using WindowCenter.App.Native;
using WindowCenter.Core;

namespace WindowCenter.App.UI;

/// <summary>屏幕点选的最终结果。</summary>
public enum WindowPickStatus
{
    /// <summary>选中了一个尚未排除的程序，<see cref="WindowPickCompletedEventArgs.ProgramName"/> 为规范化名称。</summary>
    Picked,

    /// <summary>选中的程序已经在排除名单中。</summary>
    AlreadyExcluded,

    /// <summary>用户取消（右键、Esc、失去前台、锁屏等）。</summary>
    Cancelled,

    /// <summary>拾取器自身出错，无法继续。</summary>
    Failed,
}

/// <summary>拾取器完成事件参数。</summary>
public sealed class WindowPickCompletedEventArgs : EventArgs
{
    public WindowPickCompletedEventArgs(WindowPickStatus status, string? programName, string? message)
    {
        Status = status;
        ProgramName = programName;
        Message = message;
    }

    public WindowPickStatus Status { get; }

    public string? ProgramName { get; }

    public string? Message { get; }
}

/// <summary>
/// 屏幕点选拾取器：一个轻量变暗的全屏 Catcher 接收鼠标与 Esc，一个只画 3px 描边的 Frame 标出当前窗口，
/// 一个顶部 Hint 面板显示进程名与操作说明。不安装全局输入钩子、不注入输入、不读取窗口标题。
/// 三个窗口都是本进程的置顶工具窗口，创建与销毁都在 UI 线程；析构前调用 <see cref="Dispose"/>。
/// </summary>
public sealed class WindowPicker : IDisposable
{
    private const string InstructionTitle = "将鼠标移到要排除的窗口上";
    private const string InstructionDetail = "点击加入排除 · 右键或 Esc 取消";
    private const int ResolveIntervalMilliseconds = 32;

    private readonly ExcludedProgramSet _excluded;
    private readonly PickerCatcherForm _catcher;
    private readonly PickerFrameForm _frame;
    private readonly PickerHintForm _hint;

    private PointInt _cursorPoint;
    private Screen? _hintScreen;
    private long _lastResolveTick;
    private WindowPickOutcome _outcome = WindowPickOutcome.NoWindow;
    private string _programName = string.Empty;
    private bool _shown;
    private bool _hintShown;
    private bool _finishing;
    private bool _disposed;

    public WindowPicker(ThemePalette palette, IEnumerable<string>? excludedPrograms = null)
    {
        ArgumentNullException.ThrowIfNull(palette);
        _excluded = new ExcludedProgramSet();
        if (excludedPrograms is not null)
        {
            foreach (var item in excludedPrograms)
            {
                _excluded.TryAdd(item, out _, out _);
            }
        }

        _catcher = new PickerCatcherForm(palette);
        _frame = new PickerFrameForm(palette);
        _hint = new PickerHintForm(palette);

        _catcher.MouseMove += OnCatcherMouseMove;
        _catcher.MouseDown += OnCatcherMouseDown;
        _catcher.KeyDown += OnCatcherKeyDown;
        _catcher.Deactivate += OnCatcherDeactivate;
        _catcher.FormClosing += OnCatcherFormClosing;
        _hint.MouseMove += OnHintMouseMove;
        _hint.MouseDown += OnHintMouseDown;
    }

    /// <summary>拾取完成（选中、已存在、取消或失败）时在 UI 线程触发一次。</summary>
    public event EventHandler<WindowPickCompletedEventArgs>? Completed;

    /// <summary>
    /// 进入点选态。windowToHide 在 Catcher 已激活后才隐藏（通常是设置窗口），避免前台短暂落到其他进程。
    /// 重复调用无效果；调用方在 <see cref="Completed"/> 后负责 <see cref="Dispose"/>。
    /// </summary>
    public void ShowPicker(Form? windowToHide = null)
    {
        if (_disposed || _shown)
        {
            return;
        }

        _shown = true;
        try
        {
            var virtualScreen = SystemInformation.VirtualScreen;
            _catcher.Bounds = virtualScreen;
            _hint.InitializePosition();
            _frame.PrepareHandle();

            // 先隐藏调用方窗口（通常是设置窗口），再显示并激活 Catcher。
            // 反过来做时，隐藏设置窗口会让 WinForms/系统立刻把前台交给别的窗口，刚激活的 Catcher 随即收到 Deactivate。
            if (windowToHide is { Visible: true, IsDisposed: false })
            {
                windowToHide.Hide();
            }

            _catcher.Show();
            _catcher.Activate();
            _catcher.Focus();

            _hintShown = true;
            _hint.ShowWithoutActivating();

            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

            var cursor = ReadCursorPoint(virtualScreen);
            _cursorPoint = cursor;
            PlaceHintIfNeeded(cursor);
            Resolve(cursor, force: true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException and not AccessViolationException)
        {
            Finish(WindowPickStatus.Failed, null, "无法开始屏幕选择：" + ex.Message);
        }
    }

    /// <summary>取消点选并恢复调用方窗口；可重复调用。</summary>
    public void Cancel() => Finish(WindowPickStatus.Cancelled, null, null);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        }
        catch
        {
        }

        _catcher.Dispose();
        _frame.Dispose();
        _hint.Dispose();
    }

    // ————————————————————————— 鼠标 / 键盘 —————————————————————————

    private void OnCatcherMouseMove(object? sender, MouseEventArgs e)
    {
        if (_finishing || _disposed)
        {
            return;
        }

        try
        {
            var point = ToPointInt(_catcher.PointToScreen(e.Location));
            HandlePointerMove(point, force: false);
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            Finish(WindowPickStatus.Failed, null, "屏幕选择遇到问题：" + ex.Message);
        }
    }

    private void OnHintMouseMove(object? sender, MouseEventArgs e)
    {
        if (_finishing || _disposed)
        {
            return;
        }

        try
        {
            HandlePointerMove(ToPointInt(_hint.PointToScreen(e.Location)), force: true);
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            Finish(WindowPickStatus.Failed, null, "屏幕选择遇到问题：" + ex.Message);
        }
    }

    private void OnHintMouseDown(object? sender, MouseEventArgs e)
    {
        // Hint 是不激活的说明面板，点击不选中任何窗口；左键保持点选态，右键取消。
        if (e.Button == MouseButtons.Right)
        {
            Finish(WindowPickStatus.Cancelled, null, null);
        }
    }

    private void OnCatcherMouseDown(object? sender, MouseEventArgs e)
    {
        if (_finishing || _disposed)
        {
            return;
        }

        try
        {
            if (e.Button == MouseButtons.Right)
            {
                Finish(WindowPickStatus.Cancelled, null, null);
                return;
            }

            if (e.Button != MouseButtons.Left)
            {
                return;
            }

            var point = ToPointInt(_catcher.PointToScreen(e.Location));
            Resolve(point, force: true);
            switch (_outcome)
            {
                case WindowPickOutcome.Eligible:
                    Finish(WindowPickStatus.Picked, _programName, null);
                    break;
                case WindowPickOutcome.AlreadyExcluded:
                    Finish(WindowPickStatus.AlreadyExcluded, _programName, null);
                    break;
                default:
                    // 系统界面、无法读取程序名等：Hint 已显示原因，保持点选态让用户继续选。
                    break;
            }
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            Finish(WindowPickStatus.Failed, null, "屏幕选择遇到问题：" + ex.Message);
        }
    }

    private void OnCatcherKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape && !_finishing)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            Finish(WindowPickStatus.Cancelled, null, null);
        }
    }

    private void OnCatcherDeactivate(object? sender, EventArgs e)
    {
        if (_finishing || _disposed || !_shown)
        {
            return;
        }

        // Alt+Tab、UAC、Win 键、点击了位于拾取器之上的其它置顶窗口：不再持有前台，结束点选。
        Finish(WindowPickStatus.Cancelled, null, null);
    }

    private void OnCatcherFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_finishing || _disposed)
        {
            return;
        }

        if (e.CloseReason == CloseReason.UserClosing || e.CloseReason == CloseReason.TaskManagerClosing || e.CloseReason == CloseReason.WindowsShutDown)
        {
            e.Cancel = true;
            Finish(WindowPickStatus.Cancelled, null, null);
        }
    }

    // ————————————————————————— 解析与呈现 —————————————————————————

    private void HandlePointerMove(PointInt point, bool force)
    {
        _cursorPoint = point;
        PlaceHintIfNeeded(point);
        Resolve(point, force);
    }

    private void PlaceHintIfNeeded(PointInt point)
    {
        Screen screen;
        try
        {
            screen = Screen.FromPoint(new Point(point.X, point.Y));
        }
        catch (InvalidOperationException)
        {
            return;
        }

        if (!ReferenceEquals(screen, _hintScreen))
        {
            _hintScreen = screen;
            _hint.PlaceFor(point);
        }
    }

    private void Resolve(PointInt point, bool force)
    {
        if (_finishing || _disposed)
        {
            return;
        }

        if (_hintShown && _hint.Bounds.Contains(point.X, point.Y))
        {
            _outcome = WindowPickOutcome.NoWindow;
            _programName = string.Empty;
            _frame.HideTarget();
            _hint.SetState(InstructionTitle, InstructionDetail, FeedbackTone.Neutral);
            _lastResolveTick = Environment.TickCount64;
            return;
        }

        var now = Environment.TickCount64;
        if (!force && now - _lastResolveTick < ResolveIntervalMilliseconds)
        {
            return;
        }

        _lastResolveTick = now;

        var maskWindow = _catcher.IsHandleCreated ? _catcher.Handle : IntPtr.Zero;
        WindowDescriptor? descriptor = WindowNative.TryGetWindowUnderPoint(point, maskWindow, out var found) ? found : null;
        var evaluation = WindowPickPolicy.Evaluate(descriptor, _excluded);
        _outcome = evaluation.Outcome;
        _programName = evaluation.ProgramName;

        var title = InstructionTitle;
        var detail = InstructionDetail;
        var tone = FeedbackTone.Neutral;
        var showFrame = false;

        switch (evaluation.Outcome)
        {
            case WindowPickOutcome.Eligible:
                title = $"点击加入排除：{evaluation.ProgramName}";
                showFrame = true;
                break;

            case WindowPickOutcome.AlreadyExcluded:
                title = $"“{evaluation.ProgramName}”已在排除名单中";
                detail = "点击关闭选择";
                tone = FeedbackTone.Warning;
                showFrame = true;
                break;

            case WindowPickOutcome.ShellSurface:
                title = "系统界面不能加入排除名单";
                detail = "请对准普通应用窗口";
                tone = FeedbackTone.Warning;
                break;

            case WindowPickOutcome.OwnProcess:
                title = "不能排除窗口居中自身";
                detail = "请对准其他应用窗口";
                tone = FeedbackTone.Warning;
                break;

            case WindowPickOutcome.UnreadableProcess:
                title = "无法读取该窗口的程序名";
                detail = "它可能以管理员身份运行，请试试其他窗口";
                tone = FeedbackTone.Warning;
                showFrame = true;
                break;

            case WindowPickOutcome.InvalidProgram:
                title = "该窗口的程序名无效，无法排除";
                detail = "请试试其他窗口";
                tone = FeedbackTone.Warning;
                showFrame = true;
                break;
        }

        if (showFrame && descriptor is not null)
        {
            var bounds = descriptor.VisibleBounds.HasArea ? descriptor.VisibleBounds : descriptor.OuterBounds;
            if (bounds.HasArea)
            {
                var dpi = WindowNative.GetWindowDpi(descriptor.Handle);
                var thickness = Math.Max(2, (int)Math.Round(3f * (dpi == 0 ? 96u : dpi) / 96f));
                _frame.SetTarget(bounds, thickness);
            }
            else
            {
                _frame.HideTarget();
            }
        }
        else
        {
            _frame.HideTarget();
        }

        _hint.SetState(title, detail, tone);
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff
            or SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.ConsoleDisconnect)
        {
            PostToUi(() => Finish(WindowPickStatus.Cancelled, null, null));
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        PostToUi(() =>
        {
            if (_finishing || _disposed || !_shown)
            {
                return;
            }

            try
            {
                _catcher.Bounds = SystemInformation.VirtualScreen;
                _hintScreen = null;
                PlaceHintIfNeeded(_cursorPoint);
                Resolve(_cursorPoint, force: true);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                Finish(WindowPickStatus.Failed, null, "显示设置变化后无法继续屏幕选择：" + ex.Message);
            }
        });
    }

    private void PostToUi(Action action)
    {
        try
        {
            if (_disposed || _catcher.IsDisposed)
            {
                return;
            }

            if (_catcher.InvokeRequired)
            {
                _catcher.BeginInvoke(action);
            }
            else
            {
                action();
            }
        }
        catch
        {
        }
    }

    private void Finish(WindowPickStatus status, string? programName, string? message)
    {
        if (_finishing || _disposed)
        {
            return;
        }

        _finishing = true;
        try
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        }
        catch
        {
        }

        // 先同步隐藏三个窗口，让调用方在 Completed 中立即恢复设置窗口时不再被遮罩挡住。
        try
        {
            _frame.HideTarget();
            _hintShown = false;
            _hint.HideWindow();
            _catcher.Hide();
        }
        catch
        {
        }

        var args = new WindowPickCompletedEventArgs(status, programName, message);

        // 不在 Catcher 自己的鼠标/键盘消息处理栈里触发调用方回调（调用方通常会立即 Dispose 本对象）。
        try
        {
            if (!_catcher.IsDisposed && _catcher.IsHandleCreated)
            {
                _catcher.BeginInvoke(new Action(() => RaiseCompleted(args)));
                return;
            }
        }
        catch
        {
        }

        RaiseCompleted(args);
    }

    private void RaiseCompleted(WindowPickCompletedEventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            Completed?.Invoke(this, args);
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            // 调用方回调异常不能逃到消息循环；记录到调试输出而不是弹框。
            System.Diagnostics.Debug.WriteLine("WindowPicker.Completed handler failed: " + ex);
        }
    }

    private static PointInt ReadCursorPoint(Rectangle fallback)
    {
        if (WindowNative.TryGetCursorPosition(out var point))
        {
            return point;
        }

        return new PointInt(fallback.Left + (fallback.Width / 2), fallback.Top + (fallback.Height / 2));
    }

    private static PointInt ToPointInt(Point point) => new(point.X, point.Y);

    private static bool IsRecoverable(Exception ex) =>
        ex is not OutOfMemoryException and not StackOverflowException and not AccessViolationException;

    // ————————————————————————— 三个置顶窗口 —————————————————————————

    /// <summary>全屏轻微变暗的输入接收窗；接收鼠标移动/点击与 Esc，激活后失去前台即取消。</summary>
    private sealed class PickerCatcherForm : Form
    {
        public PickerCatcherForm(ThemePalette palette)
        {
            AutoScaleMode = AutoScaleMode.None;
            Name = "WindowPickerCatcher";
            Text = "选择要排除的窗口";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            ControlBox = false;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowIcon = false;
            BackColor = Color.Black;
            Opacity = palette.IsHighContrast ? 0.012d : 0.20d;
            Cursor = Cursors.Cross;
            KeyPreview = true;
            AccessibleName = "选择要排除的窗口";
            AccessibleDescription = "移动鼠标，点击要加入排除名单的窗口；右键或 Esc 取消。";
            AccessibleRole = AccessibleRole.Dialog;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= unchecked((int)NativeMethods.WS_EX_TOOLWINDOW);
                return cp;
            }
        }
    }

    /// <summary>只画四边强调色环的点击穿透置顶窗；尺寸等于目标可见矩形。</summary>
    private sealed class PickerFrameForm : Form
    {
        public PickerFrameForm(ThemePalette palette)
        {
            AutoScaleMode = AutoScaleMode.None;
            Name = "WindowPickerFrame";
            Text = "要排除的窗口";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            ControlBox = false;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowIcon = false;
            TabStop = false;
            BackColor = palette.IsHighContrast ? SystemColors.Highlight : palette.Accent;
            AccessibleName = string.Empty;
            AccessibleRole = AccessibleRole.Graphic;
            SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= unchecked((int)(NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TRANSPARENT));
                return cp;
            }
        }

        public void SetTarget(RectInt bounds, int thickness)
        {
            if (_bounds == bounds && _thickness == thickness)
            {
                EnsureShown();
                return;
            }

            _bounds = bounds;
            _thickness = thickness;
            var width = Math.Max(1, bounds.Width);
            var height = Math.Max(1, bounds.Height);
            var t = Math.Max(1, Math.Min(thickness, Math.Min(width, height) / 2));
            Bounds = new Rectangle(bounds.X, bounds.Y, width, height);

            var ring = new Region(new Rectangle(0, 0, width, t));
            ring.Union(new Rectangle(0, height - t, width, t));
            ring.Union(new Rectangle(0, 0, t, height));
            ring.Union(new Rectangle(width - t, 0, t, height));
            var old = _appliedRegion;
            _appliedRegion = ring;
            Region = ring;
            old?.Dispose();

            EnsureShown();
        }

        public void HideTarget()
        {
            if (_bounds != default(RectInt))
            {
                _bounds = default;
                _thickness = 0;
            }

            if (_nativeShown)
            {
                // 不反复 Hide()/Show()：WinForms 的 Show() 会让刚激活的 Catcher 失去前台。
                // 换成空 Region，窗口继续存在但不绘制任何像素；Positioned 状态由 _bounds 判定。
                var empty = new Region(new Rectangle(0, 0, 0, 0));
                var old = _appliedRegion;
                _appliedRegion = empty;
                Region = empty;
                old?.Dispose();
            }
        }

        private void EnsureShown()
        {
            if (_nativeShown)
            {
                return;
            }

            _nativeShown = true;
            _ = Handle;
            NativeMethods.ShowWindow(Handle, NativeMethods.SW_SHOWNOACTIVATE);
        }

        public void PrepareHandle() => _ = Handle;

        private RectInt _bounds;
        private int _thickness;
        private bool _nativeShown;
        private Region? _appliedRegion;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                var region = _appliedRegion;
                _appliedRegion = null;
                Region = null;
                region?.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    /// <summary>顶部说明面板：不激活、接收点击但不选中窗口（左键无效、右键取消），自绘圆角与准星图标。</summary>
    private sealed class PickerHintForm : Form
    {
        private const float LogicalWidth = 420f;
        private const float LogicalHeight = 62f;

        private readonly ThemePalette _palette;
        private readonly bool _highContrast;
        private Region? _region;
        private string _title = InstructionTitle;
        private string _detail = InstructionDetail;
        private FeedbackTone _tone = FeedbackTone.Neutral;
        private PointInt _cursorPoint;
        private bool _nativeShown;

        public PickerHintForm(ThemePalette palette)
        {
            _palette = palette;
            _highContrast = palette.IsHighContrast;
            AutoScaleMode = AutoScaleMode.None;
            Name = "WindowPickerHint";
            Text = "屏幕选择提示";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            ControlBox = false;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowIcon = false;
            Cursor = Cursors.Cross;
            TabStop = false;
            BackColor = palette.Surface;
            AccessibleRole = AccessibleRole.StaticText;
            SetStyle(
                ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw | ControlStyles.Opaque,
                true);
            Size = new Size(240, 46);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= unchecked((int)(NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE));
                return cp;
            }
        }

        public void InitializePosition()
        {
            if (!IsHandleCreated)
            {
                _ = Handle;
            }

            Size = new Size(UiDrawing.Si(this, 420), UiDrawing.Si(this, 62));
            ApplyRegion();
        }

        /// <summary>用 Win32 ShowWindow(SW_SHOWNOACTIVATE) 显示：不激活、不抢 Cater 的前台。</summary>
        public void ShowWithoutActivating()
        {
            _nativeShown = true;
            _ = Handle;
            NativeMethods.ShowWindow(Handle, NativeMethods.SW_SHOWNOACTIVATE);
        }

        public void HideWindow()
        {
            if (!_nativeShown)
            {
                return;
            }

            _nativeShown = false;
            if (IsHandleCreated)
            {
                NativeMethods.ShowWindow(Handle, NativeMethods.SW_HIDE);
            }
        }

        public void PlaceFor(PointInt cursor)
        {
            _cursorPoint = cursor;
            if (!IsHandleCreated)
            {
                _ = Handle;
            }

            ApplyBounds();
        }

        public void SetState(string title, string detail, FeedbackTone tone)
        {
            if (string.Equals(_title, title, StringComparison.Ordinal)
                && string.Equals(_detail, detail, StringComparison.Ordinal)
                && _tone == tone)
            {
                return;
            }

            _title = title;
            _detail = detail;
            _tone = tone;
            AccessibleName = title + "。" + detail;
            Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Size = new Size(UiDrawing.Si(this, 420), UiDrawing.Si(this, 62));
            ApplyRegion();
            ApplyBounds();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            Size = new Size(UiDrawing.Si(this, 420), UiDrawing.Si(this, 62));
            ApplyRegion();
            ApplyBounds();
        }

        private void ApplyBounds()
        {
            Screen screen;
            try
            {
                screen = Screen.FromPoint(new Point(_cursorPoint.X, _cursorPoint.Y));
            }
            catch (InvalidOperationException)
            {
                return;
            }

            var work = screen.WorkingArea;
            var scale = UiDrawing.Dpi(this) / 96f;
            var width = Math.Max(1, (int)Math.Round(LogicalWidth * scale));
            var height = Math.Max(1, (int)Math.Round(LogicalHeight * scale));
            if (Size.Width != width || Size.Height != height)
            {
                Size = new Size(width, height);
                ApplyRegion();
            }

            var x = work.Left + Math.Max(0, (work.Width - width) / 2);
            var y = work.Top + (int)Math.Round(24f * scale);
            x = Math.Min(Math.Max(x, work.Left), Math.Max(work.Left, work.Right - width));
            y = Math.Min(Math.Max(y, work.Top), Math.Max(work.Top, work.Bottom - height));
            var target = new Rectangle(x, y, width, height);
            if (Bounds != target)
            {
                Bounds = target;
            }
        }

        private void ApplyRegion()
        {
            var width = Math.Max(1, ClientSize.Width);
            var height = Math.Max(1, ClientSize.Height);
            Region next;
            if (_highContrast)
            {
                next = new Region(new Rectangle(0, 0, width, height));
            }
            else
            {
                var radius = UiDrawing.S(this, 10f);
                using var path = UiDrawing.CreateRoundedRectangle(new RectangleF(0f, 0f, width, height), radius);
                next = new Region(path);
            }

            var old = _region;
            _region = next;
            Region = next;
            old?.Dispose();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(_palette.Surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            var scale = UiDrawing.Dpi(this) / 96f;
            int Px(float logical) => (int)Math.Round(logical * scale);
            var width = Math.Max(1, ClientSize.Width);
            var height = Math.Max(1, ClientSize.Height);
            var bounds = new RectangleF(0.5f, 0.5f, Math.Max(0f, width - 1f), Math.Max(0f, height - 1f));

            if (_highContrast)
            {
                using (var fill = new SolidBrush(_palette.Surface))
                {
                    g.FillRectangle(fill, 0f, 0f, width, height);
                }

                UiDrawing.DrawSquareBorder(g, new RectangleF(0f, 0f, width, height), _palette.CardBorder, Math.Max(2f, 2f * scale));
            }
            else
            {
                UiDrawing.FillRounded(g, bounds, UiDrawing.S(this, 10f), _palette.Surface);
                UiDrawing.DrawRounded(g, bounds, UiDrawing.S(this, 10f), _palette.CardBorder, Math.Max(1f, 1f * scale));
            }

            var glyphSize = Px(22f);
            var glyphTop = (height - glyphSize) / 2f + Px(1f);
            var glyphRect = new RectangleF(Px(18f), glyphTop, glyphSize, glyphSize);
            UiDrawing.DrawGlyph(
                g,
                UiGlyph.Pick,
                glyphRect,
                _highContrast ? _palette.TextPrimary : _palette.AccentText,
                Math.Max(1.4f, 1.75f * scale));

            var textLeft = Px(18f + 22f + 12f);
            var textWidth = Math.Max(10, width - textLeft - Px(16f));
            var titleColor = _palette.IsHighContrast
                ? _palette.TextPrimary
                : _tone switch
                {
                    FeedbackTone.Warning => _palette.Warning,
                    FeedbackTone.Error => _palette.Danger,
                    FeedbackTone.Success => _palette.Success,
                    _ => _palette.TextPrimary,
                };
            const TextFormatFlags lineFlags =
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;

            TextRenderer.DrawText(g, _title, UiFonts.BodyStrong, new Rectangle(textLeft, Px(10f), textWidth, Px(24f)), titleColor, lineFlags);
            TextRenderer.DrawText(g, _detail, UiFonts.Caption, new Rectangle(textLeft, Px(33f), textWidth, Px(19f)), _palette.TextSecondary, lineFlags);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                var region = _region;
                _region = null;
                Region = null;
                region?.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
