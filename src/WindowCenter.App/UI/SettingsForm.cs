using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using WindowCenter.Core;

namespace WindowCenter.App.UI;

/// <summary>
/// “窗口居中”设置窗体：约 520 逻辑像素宽的紧凑单列卡片。
/// 通过 <see cref="ISettingsHost"/> 读写设置，不直接访问 Win32 服务或存储；所有更改即时 Apply，失败回滚并内联提示。
/// 标题栏 X 与“完成”都只隐藏本窗体（<see cref="SettingsHidden"/>），不退出应用、不 Dispose；由宿主通过
/// <see cref="ShowSettings"/> / <see cref="HideSettings"/> 控制显示。关闭/释放时自动解除主题订阅与窗口钩子。
/// </summary>
public sealed class SettingsForm : Form
{
    private const float LogicalWidth = 520f;
    private const float HorizontalMargin = 24f;
    private const float CardGap = 14f;
    private const float CardPadding = 20f;
    private const string ExcludeHint = "输入程序名或完整路径，按 Enter 添加；也可点右上角“从屏幕选择”。";

    private enum ApplySource
    {
        AutoCenter,
        Hotkey,
        ExcludeAdd,
        ExcludePick,
        ExcludeRemove,
        Startup,
        AdminRights,
        ManualSelfCentering,
    }

    private readonly ISettingsHost _host;
    private readonly ThemeManager _theme;
    private readonly bool _ownsTheme;
    private readonly AppAssets _assets;

    private readonly CardPanel _behaviorCard = new() { Name = "behaviorCard" };
    private readonly CardPanel _excludedCard = new() { Name = "excludedCard" };
    private readonly CardPanel _footerCard = new() { Name = "footerCard" };
    private readonly GlyphView _behaviorGlyph = new() { Glyph = UiGlyph.Center };
    private readonly GlyphView _excludedGlyph = new() { Glyph = UiGlyph.Exclude };
    private readonly GlyphView _startupGlyph = new() { Glyph = UiGlyph.Startup };
    private readonly GlyphView _adminGlyph = new() { Glyph = UiGlyph.Admin };
    private readonly Label _behaviorTitle = new();
    private readonly Label _autoTitle = new();
    private readonly Label _autoCaption = new();
    private readonly Label _autoFeedbackLabel = new();
    private readonly Label _hotkeyTitle = new();
    private readonly Label _selfCenterTitle = new();
    private readonly Label _selfCenterCaption = new();
    private readonly Label _excludedTitle = new();
    private readonly Label _excludedCountLabel = new();
    private readonly Label _excludeFeedbackLabel = new();
    private readonly Label _startupLabel = new();
    private readonly Label _adminTitle = new();
    private readonly Label _adminCaption = new();
    private readonly Panel _behaviorDivider = new();
    private readonly Panel _selfCenterDivider = new();
    private readonly FluentSwitch _autoSwitch = new() { Name = "autoCenterSwitch" };
    private readonly FluentSwitch _selfCenterSwitch = new() { Name = "allowManualSelfCenteringSwitch" };
    private readonly FluentSwitch _startupSwitch = new() { Name = "runAtLoginSwitch" };
    private readonly FluentSwitch _adminSwitch = new() { Name = "runAsAdministratorSwitch" };
    private readonly FluentButton _resetHotkeyButton = new() { Name = "resetHotkeyButton" };
    private readonly FluentButton _addExcludeButton = new() { Name = "addExcludeButton" };
    private readonly FluentButton _pickWindowButton = new() { Name = "pickWindowButton" };
    private readonly FluentButton _doneButton = new() { Name = "doneButton" };
    private readonly HotkeyRecorder _hotkeyRecorder = new() { Name = "hotkeyRecorder" };
    private readonly ExcludedProgramList _excludedList = new() { Name = "excludedProgramsList" };
    private readonly FluentTextBox _excludeInput = new() { Name = "excludeInput" };
    private readonly FeedbackBanner _noticeBanner = new() { Name = "noticeBanner" };

    private ThemePalette _palette;
    private bool _animations;
    private WindowCenterSettings _settings = WindowCenterSettings.Default;
    private bool _syncing;
    private bool _applying;
    private bool _layingOut;
    private bool _disposed;
    private bool _cleanedUp;
    private bool _focusedOnce;
    private bool _hasBeenPositioned;
    private Bitmap? _headerLogo;
    private int _headerLogoSize;

    private bool _showAutoFeedback;
    private FeedbackTone _excludeFeedbackTone = FeedbackTone.Neutral;
    private bool _bannerVisible;
    private bool _bannerIsHostMessage;
    private WindowPicker? _picker;

    /// <summary>
    /// 创建设置窗体。themeManager 为空时窗体自建一个 ThemeManager 并在关闭时释放它；传入宿主共享实例时不会释放它。
    /// startupNotice 可用于显示设置加载回退等一次性系统消息（内联反馈条，不是消息框）。
    /// </summary>
    public SettingsForm(ISettingsHost host, ThemeManager? themeManager = null, string? startupNotice = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _assets = AppAssets.Current;
        _ownsTheme = themeManager is null;
        _theme = themeManager ?? new ThemeManager();
        _palette = _theme.Palette;
        _animations = _theme.AnimationsEnabled;

        SuspendLayout();
        AutoScaleMode = AutoScaleMode.None;
        Name = "SettingsForm";
        Text = "窗口居中设置";
        Icon = _assets.AppIcon;
        Font = UiFonts.Body;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        // 不使用系统 CenterScreen：在 150% 缩放下它与工作区坐标不一致，可能导致窗口底部越出屏幕。
        // 由 ShowSettings / OnVisibleChanged 按 Screen.WorkingArea（物理像素）居中并钳制。
        StartPosition = FormStartPosition.Manual;
        AutoSize = false;
        KeyPreview = false;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = _palette.WindowBackdrop;
        AccessibleName = "窗口居中设置";
        AccessibleDescription = "配置自动居中、快捷键和排除的应用。更改会立即保存。";

        BuildUi();
        ResumeLayout(false);
        PerformLayout();

        _theme.ThemeChanged += OnThemeChanged;
        _theme.Attach(this);

        _settings = NormalizeForDisplay(SafeCurrentSettings());
        ApplyTheme(_palette, _animations);
        ApplySettingsToUi(_settings, resetTransientFeedback: true);
        _hotkeyRecorder.SetStatus(null);

        if (!string.IsNullOrWhiteSpace(startupNotice))
        {
            ShowBanner(startupNotice, FeedbackTone.Warning, hostMessage: true);
        }

        Relayout();
    }

    /// <summary>“完成”或标题栏关闭隐藏窗体后触发；窗体仍然存活，宿主可再次 <see cref="ShowSettings"/>。</summary>
    public event EventHandler? SettingsHidden;

    /// <summary>
    /// 显示/恢复并激活设置窗体，按宿主 <see cref="ISettingsHost.CurrentSettings"/> 重新同步全部控件（不调用 Apply）。
    /// 标题栏 X 与“完成”只隐藏；应用退出应由宿主 Dispose 本窗体或调用 Application.Exit。
    /// </summary>
    public void ShowSettings(IWin32Window? owner = null)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (_picker is not null)
        {
            // 点选进行中由拾取器持有屏幕；此时不重新显示设置窗口。
            return;
        }

        var wasVisible = Visible;
        RefreshFromHost();

        if (!wasVisible)
        {
            StartPosition = FormStartPosition.Manual;
            if (!_hasBeenPositioned)
            {
                CenterInWorkArea();
            }
            else
            {
                ClampToWorkArea();
            }

            if (owner is not null)
            {
                Show(owner);
            }
            else
            {
                Show();
            }

            if (!_hasBeenPositioned)
            {
                // Show 之后尺寸包含真实非客户区，再居中一次消除边框造成的偏差。
                CenterInWorkArea();
                _hasBeenPositioned = true;
            }
            else
            {
                ClampToWorkArea();
            }
        }

        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Activate();
        BringToFront();
        if (!wasVisible || !ContainsFocus)
        {
            _autoSwitch.Focus();
        }
    }

    /// <summary>隐藏设置窗体但保留实例；触发 <see cref="SettingsHidden"/>。不退出应用、不释放资源。</summary>
    public void HideSettings()
    {
        if (IsDisposed)
        {
            return;
        }

        _hotkeyRecorder.CancelRecording();
        if (Visible)
        {
            Hide();
        }

        SettingsHidden?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 宿主在托盘切换自动居中或其它后台状态变化后调用：重新读取 CurrentSettings 刷新开关、徽标、快捷键显示、
    /// 排除列表与“恢复默认”可用性，不调用 Apply，也不清空用户正在输入的文本框。非法/过期提示会被清除。
    /// </summary>
    public void RefreshFromHost()
    {
        if (IsDisposed)
        {
            return;
        }

        _settings = NormalizeForDisplay(SafeCurrentSettings());
        ApplySettingsToUi(_settings, resetTransientFeedback: true);
        _hotkeyRecorder.SetStatus(null);
        if (_bannerVisible && !_bannerIsHostMessage)
        {
            ShowBanner(null, FeedbackTone.Neutral, hostMessage: false);
        }

        Relayout();
    }

    /// <summary>
    /// 宿主报告后台失败或需要持续显示的系统反馈（例如全局热键丢失、托盘操作失败）。显示在底部卡片的内联提示条；
    /// message 为空时清除。不弹系统消息框，不抢焦点；与普通切换/保存成功提示互不刷屏。
    /// </summary>
    public void NotifyHostMessage(string? message, FeedbackTone tone = FeedbackTone.Warning)
    {
        if (IsDisposed)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(message))
        {
            if (_bannerIsHostMessage)
            {
                ShowBanner(null, FeedbackTone.Neutral, hostMessage: false);
            }

            return;
        }

        ShowBanner(message, tone, hostMessage: true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.CompositingQuality = CompositingQuality.HighQuality;

        var scale = UiDrawing.Dpi(this) / 96f;
        int Px(float logical) => (int)Math.Round(logical * scale);

        var margin = Px(HorizontalMargin);
        var top = Px(24f);
        var logoSize = Px(56f);
        var logo = EnsureHeaderLogo(logoSize);
        g.DrawImage(logo, new Rectangle(margin, top, logoSize, logoSize));

        var textLeft = margin + logoSize + Px(16f);
        var titleRect = new Rectangle(textLeft, top - Px(1f), Math.Max(10, ClientSize.Width - textLeft - margin), Px(36f));
        TextRenderer.DrawText(
            g,
            "窗口居中",
            UiFonts.Title,
            titleRect,
            _palette.TextPrimary,
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

        var subtitleTop = top + Px(37f);
        var subtitleRect = new Rectangle(textLeft, subtitleTop, Math.Max(10, ClientSize.Width - textLeft - margin), Px(22f));
        TextRenderer.DrawText(
            g,
            "把新窗口放到你正在看的屏幕中央。",
            UiFonts.Subtitle,
            subtitleRect,
            _palette.TextSecondary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

        DrawModeBadge(g, top, logoSize, margin, scale);
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        Relayout();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Relayout();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        DisposeHeaderLogo();
        Relayout();
        if (Visible)
        {
            ClampToWorkArea();
        }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (IsDisposed || !Visible || WindowState != FormWindowState.Normal)
        {
            return;
        }

        if (!_hasBeenPositioned)
        {
            CenterInWorkArea();
            _hasBeenPositioned = true;
        }
        else
        {
            ClampToWorkArea();
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Relayout();
        if (Visible)
        {
            if (!_hasBeenPositioned)
            {
                CenterInWorkArea();
                _hasBeenPositioned = true;
            }
            else
            {
                ClampToWorkArea();
            }
        }

        if (!_focusedOnce)
        {
            _focusedOnce = true;
            _autoSwitch.Focus();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            // 标题栏 X：只隐藏，进程继续驻留托盘。
            e.Cancel = true;
            HideSettings();
            return;
        }

        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        CleanupTheme();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _disposed = true;
            var picker = _picker;
            _picker = null;
            if (picker is not null)
            {
                picker.Completed -= OnPickerCompleted;
                picker.Dispose();
            }

            CleanupTheme();
            DisposeHeaderLogo();
        }

        base.Dispose(disposing);
    }

    private void CleanupTheme()
    {
        if (_cleanedUp)
        {
            return;
        }

        _cleanedUp = true;
        _theme.ThemeChanged -= OnThemeChanged;
        if (_ownsTheme)
        {
            _theme.Dispose();
        }
        else
        {
            _theme.Detach(this);
        }
    }

    private void BuildUi()
    {
        InitializeLabel(_behaviorTitle, "behaviorTitle", "居中行为", UiFonts.CardTitle);
        InitializeLabel(_autoTitle, "autoTitle", "自动居中", UiFonts.RowTitle);
        InitializeLabel(_autoCaption, "autoCaption", "新窗口稳定出现后，自动居中到你正在看的屏幕。", UiFonts.Caption);
        InitializeLabel(_autoFeedbackLabel, "autoFeedback", string.Empty, UiFonts.Caption);
        InitializeLabel(_hotkeyTitle, "hotkeyTitle", "快捷键", UiFonts.RowTitle);
        InitializeLabel(_selfCenterTitle, "selfCenterTitle", "手动居中自身窗口", UiFonts.RowTitle);
        InitializeLabel(_selfCenterCaption, "selfCenterCaption", "开启后，热键和托盘也能居中本设置窗口。", UiFonts.Caption);
        InitializeLabel(_excludedTitle, "excludedTitle", "排除的应用", UiFonts.CardTitle);
        InitializeLabel(_excludedCountLabel, "excludedCount", "暂无排除项", UiFonts.Caption, ContentAlignment.MiddleRight);
        InitializeLabel(_excludeFeedbackLabel, "excludeFeedback", ExcludeHint, UiFonts.Caption);
        InitializeLabel(_startupLabel, "startupLabel", "登录 Windows 时启动", UiFonts.RowTitle);
        InitializeLabel(_adminTitle, "adminTitle", "以管理员身份运行", UiFonts.RowTitle);
        InitializeLabel(_adminCaption, "adminCaption", "以普通权限运行。", UiFonts.Caption);

        _autoCaption.ForeColor = _palette.TextSecondary;
        _selfCenterCaption.ForeColor = _palette.TextSecondary;
        _excludedCountLabel.ForeColor = _palette.TextSecondary;
        _excludeFeedbackLabel.ForeColor = _palette.TextTertiary;
        _adminCaption.ForeColor = _palette.TextSecondary;
        _autoFeedbackLabel.Visible = false;

        _behaviorDivider.Name = "behaviorDivider";
        _behaviorDivider.TabStop = false;
        _behaviorDivider.BackColor = _palette.Divider;
        _selfCenterDivider.Name = "selfCenterDivider";
        _selfCenterDivider.TabStop = false;
        _selfCenterDivider.BackColor = _palette.Divider;

        _autoSwitch.AccessibleName = "自动居中";
        _autoSwitch.AccessibleDescription = "开启或关闭新窗口自动居中";
        _autoSwitch.TabIndex = 0;
        _autoSwitch.Size = new Size(56, 34);

        _selfCenterSwitch.AccessibleName = "手动居中自身窗口";
        _selfCenterSwitch.AccessibleDescription = "关闭时手动热键和托盘均跳过本工具设置窗口；开启后仅手动触发可居中该窗口，自动居中仍不移动本工具";
        _selfCenterSwitch.TabIndex = 3;
        _selfCenterSwitch.Size = new Size(56, 34);

        _startupSwitch.AccessibleName = "登录 Windows 时启动";
        _startupSwitch.AccessibleDescription = "登录 Windows 后自动运行窗口居中";
        _startupSwitch.TabIndex = 1;
        _startupSwitch.Size = new Size(56, 34);

        _adminSwitch.AccessibleName = "以管理员身份运行";
        _adminSwitch.AccessibleDescription = "启动时请求管理员权限；Windows 可能显示 UAC 提示";
        _adminSwitch.TabIndex = 0;
        _adminSwitch.Size = new Size(56, 34);

        _resetHotkeyButton.Text = "恢复默认";
        _resetHotkeyButton.Kind = FluentButtonKind.Ghost;
        _resetHotkeyButton.Font = UiFonts.Button;
        _resetHotkeyButton.AccessibleName = "恢复默认快捷键";
        _resetHotkeyButton.AccessibleDescription = "将全局快捷键恢复为 Ctrl+Alt+C";
        _resetHotkeyButton.TabIndex = 2;

        _addExcludeButton.Text = "添加";
        _addExcludeButton.Kind = FluentButtonKind.Secondary;
        _addExcludeButton.Font = UiFonts.Button;
        _addExcludeButton.AccessibleName = "添加排除的程序";
        _addExcludeButton.AccessibleDescription = "把输入框中的程序加入排除列表";
        _addExcludeButton.TabIndex = 2;

        _pickWindowButton.Text = "从屏幕选择";
        _pickWindowButton.Kind = FluentButtonKind.Ghost;
        _pickWindowButton.Font = UiFonts.Button;
        _pickWindowButton.AccessibleName = "从屏幕选择要排除的窗口";
        _pickWindowButton.AccessibleDescription = "隐藏设置窗口，然后点击屏幕上的窗口把它的程序加入排除名单；右键或 Esc 取消";
        _pickWindowButton.TabIndex = 0;

        _excludedList.TabIndex = 1;
        _excludeInput.TabIndex = 2;
        _addExcludeButton.TabIndex = 3;

        _doneButton.Text = "完成";
        _doneButton.Kind = FluentButtonKind.Primary;
        _doneButton.Font = UiFonts.ButtonStrong;
        _doneButton.AccessibleName = "完成并关闭设置窗口";
        _doneButton.TabIndex = 2;

        _hotkeyRecorder.TabIndex = 1;
        _hotkeyRecorder.AccessibleName = "快捷键";
        _hotkeyRecorder.AccessibleDescription = "按下可录入新的全局快捷键；Esc 取消";
        _hotkeyRecorder.Gesture = HotkeyGesture.Default;

        _excludedList.AccessibleName = "排除的应用";
        _excludedList.AccessibleDescription = "这些程序的窗口不会自动居中；每行右侧有删除按钮";

        _excludeInput.PlaceholderText = "程序名或完整路径，例如 notepad.exe";
        _excludeInput.SetInputAccessibility("要排除的程序", "输入程序名或完整路径后按 Enter 或添加按钮");

        _noticeBanner.Visible = false;

        _behaviorCard.CornerRadius = 8f;
        _excludedCard.CornerRadius = 8f;
        _footerCard.CornerRadius = 8f;
        _excludedGlyph.Glyph = UiGlyph.Exclude;
        _startupGlyph.Glyph = UiGlyph.Startup;

        _behaviorCard.Controls.AddRange(new Control[]
        {
            _behaviorGlyph, _behaviorTitle, _autoTitle, _autoCaption, _autoSwitch, _autoFeedbackLabel,
            _behaviorDivider, _hotkeyTitle, _resetHotkeyButton, _hotkeyRecorder,
            _selfCenterDivider, _selfCenterTitle, _selfCenterCaption, _selfCenterSwitch,
        });
        _excludedCard.Controls.AddRange(new Control[]
        {
            _excludedGlyph, _excludedTitle, _excludedCountLabel, _pickWindowButton, _excludedList, _excludeInput, _addExcludeButton, _excludeFeedbackLabel,
        });
        _footerCard.Controls.AddRange(new Control[]
        {
            _noticeBanner, _adminGlyph, _adminTitle, _adminCaption, _adminSwitch, _startupGlyph, _startupLabel, _startupSwitch, _doneButton,
        });
        Controls.AddRange(new Control[] { _behaviorCard, _excludedCard, _footerCard });

        _autoSwitch.CheckedChanged += OnAutoSwitchCheckedChanged;
        _selfCenterSwitch.CheckedChanged += OnSelfCenterSwitchCheckedChanged;
        _startupSwitch.CheckedChanged += OnStartupSwitchCheckedChanged;
        _adminSwitch.CheckedChanged += OnAdminSwitchCheckedChanged;
        _hotkeyRecorder.GestureSubmitted += OnHotkeyGestureSubmitted;
        _resetHotkeyButton.Click += OnResetHotkeyClick;
        _excludeInput.SubmitRequested += OnExcludeInputSubmitRequested;
        _excludeInput.TextChanged += OnExcludeInputTextChanged;
        _addExcludeButton.Click += OnAddExcludeClick;
        _pickWindowButton.Click += OnPickWindowClick;
        _excludedList.RemoveRequested += OnExcludeRemoveRequested;
        _doneButton.Click += OnDoneClick;

        // 不设置 AcceptButton：输入框里的 Enter 用于添加排除项，快捷键框里的 Enter 用于开始录入；
        // “完成”按钮自身仍支持鼠标、Enter、Space 与 UIA Invoke。设置窗体没有确定/取消语义。
        AcceptButton = null;
        CancelButton = null;
    }

    private static void InitializeLabel(Label label, string name, string text, Font font, ContentAlignment align = ContentAlignment.MiddleLeft)
    {
        label.Name = name;
        label.Text = text;
        label.Font = font;
        label.AutoSize = false;
        label.AutoEllipsis = true;
        label.UseMnemonic = false;
        label.TabStop = false;
        label.TextAlign = align;
        label.Margin = Padding.Empty;
        label.Padding = Padding.Empty;
    }

    // ————————————————————————— 事件处理 —————————————————————————

    private void OnThemeChanged(object? sender, ThemeChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        ApplyTheme(e.Palette, e.AnimationsEnabled);
    }

    private void ApplyTheme(ThemePalette palette, bool animationsEnabled)
    {
        if (_disposed)
        {
            return;
        }

        _palette = palette;
        _animations = animationsEnabled;
        BackColor = palette.WindowBackdrop;

        foreach (var label in new[] { _behaviorTitle, _autoTitle, _hotkeyTitle, _selfCenterTitle, _excludedTitle, _startupLabel, _adminTitle })
        {
            label.BackColor = palette.Surface;
            label.ForeColor = palette.TextPrimary;
        }

        foreach (var label in new[] { _autoCaption, _selfCenterCaption, _excludedCountLabel, _adminCaption })
        {
            label.BackColor = palette.Surface;
            label.ForeColor = palette.TextSecondary;
        }

        _autoFeedbackLabel.BackColor = palette.Surface;
        _autoFeedbackLabel.ForeColor = ToneColor(FeedbackTone.Error);
        _excludeFeedbackLabel.BackColor = palette.Surface;
        _excludeFeedbackLabel.ForeColor = ToneColor(_excludeFeedbackTone);
        _behaviorDivider.BackColor = palette.Divider;
        _selfCenterDivider.BackColor = palette.Divider;

        ThemePropagation.Apply(this, palette, animationsEnabled);
        Invalidate();
    }

    private void OnAutoSwitchCheckedChanged(object? sender, EventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        if (!TryApply(_settings with { AutoCenterEnabled = _autoSwitch.Checked }, ApplySource.AutoCenter))
        {
            // TryApply 已把控件回滚到实际生效值；这里不再重复 Apply。
        }
    }

    private void OnStartupSwitchCheckedChanged(object? sender, EventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        TryApply(_settings with { RunAtLogin = _startupSwitch.Checked }, ApplySource.Startup);
    }

    private void OnSelfCenterSwitchCheckedChanged(object? sender, EventArgs e)
    {
        if (_syncing || _applying)
        {
            return;
        }

        TryApply(
            _settings with { AllowManualSelfCentering = _selfCenterSwitch.Checked },
            ApplySource.ManualSelfCentering);
    }

    private void OnAdminSwitchCheckedChanged(object? sender, EventArgs e)
    {
        if (_syncing || _applying)
        {
            return;
        }

        TryApply(_settings with { RunAsAdministrator = _adminSwitch.Checked }, ApplySource.AdminRights);
    }

    private void OnHotkeyGestureSubmitted(object? sender, HotkeyGestureEventArgs e)
    {
        if (_syncing || _applying)
        {
            return;
        }

        var updated = _settings with { Hotkey = e.Gesture };
        TryApply(updated, ApplySource.Hotkey);
    }

    private void OnResetHotkeyClick(object? sender, EventArgs e)
    {
        if (_applying)
        {
            return;
        }

        TryApply(_settings with { Hotkey = HotkeyGesture.Default }, ApplySource.Hotkey);
    }

    private void OnExcludeInputSubmitRequested(object? sender, EventArgs e) => AddExcludedProgram();

    private void OnAddExcludeClick(object? sender, EventArgs e) => AddExcludedProgram();

    private void OnExcludeInputTextChanged(object? sender, EventArgs e)
    {
        if (_syncing || _applying)
        {
            return;
        }

        if (_excludeInput.Invalid || _excludeFeedbackTone != FeedbackTone.Neutral)
        {
            _excludeInput.Invalid = false;
            SetExcludeFeedback(null, FeedbackTone.Neutral);
        }
    }

    private void OnExcludeRemoveRequested(object? sender, ExcludeRemoveEventArgs e) => RemoveExcludedProgram(e.ProgramName);

    private void OnDoneClick(object? sender, EventArgs e) => HideSettings();

    private void OnPickWindowClick(object? sender, EventArgs e)
    {
        if (_applying || _disposed || _picker is not null)
        {
            return;
        }

        WindowPicker picker;
        try
        {
            picker = new WindowPicker(_palette, _settings.ExcludedPrograms);
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            SetExcludeFeedback("无法开始屏幕选择：" + ex.Message, FeedbackTone.Error);
            return;
        }

        _picker = picker;
        picker.Completed += OnPickerCompleted;
        try
        {
            picker.ShowPicker(this);
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            _picker = null;
            picker.Completed -= OnPickerCompleted;
            picker.Dispose();
            if (!Visible && !IsDisposed)
            {
                ShowSettings();
            }

            SetExcludeFeedback("无法开始屏幕选择：" + ex.Message, FeedbackTone.Error);
        }
    }

    private void OnPickerCompleted(object? sender, WindowPickCompletedEventArgs e)
    {
        var picker = _picker;
        _picker = null;
        if (picker is not null)
        {
            picker.Completed -= OnPickerCompleted;
            picker.Dispose();
        }

        if (IsDisposed)
        {
            return;
        }

        try
        {
            ShowSettings();
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            try
            {
                Show();
                Activate();
            }
            catch
            {
            }

            MessageBox.Show(
                "无法恢复设置窗口，请从托盘重新打开设置。\n\n" + ex.Message,
                "窗口居中",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        switch (e.Status)
        {
            case WindowPickStatus.Picked:
                AddPickedProgram(e.ProgramName);
                break;

            case WindowPickStatus.AlreadyExcluded:
                SetExcludeFeedback($"“{e.ProgramName}”已在排除列表中，无需重复添加。", FeedbackTone.Warning);
                FocusExcludedList();
                break;

            case WindowPickStatus.Failed:
                SetExcludeFeedback(
                    string.IsNullOrWhiteSpace(e.Message) ? "屏幕选择未能完成，请重试。" : e.Message!,
                    FeedbackTone.Error);
                _pickWindowButton.Focus();
                break;

            default:
                _pickWindowButton.Focus();
                break;
        }
    }

    private void AddPickedProgram(string? programName)
    {
        if (_applying || IsDisposed)
        {
            return;
        }

        if (!ExcludedProgramSet.TryNormalize(programName, out var normalized, out var error))
        {
            SetExcludeFeedback(error ?? "程序名无效，无法加入排除列表。", FeedbackTone.Error);
            return;
        }

        var set = BuildExcludedSet();
        if (set.Contains(normalized))
        {
            SetExcludeFeedback($"“{normalized}”已在排除列表中，无需重复添加。", FeedbackTone.Warning);
            FocusExcludedList();
            return;
        }

        set.TryAdd(normalized, out _, out _);
        var updated = _settings with { ExcludedPrograms = set.Items };
        if (TryApply(updated, ApplySource.ExcludePick, normalized))
        {
            FocusExcludedList();
        }
    }

    private ExcludedProgramSet BuildExcludedSet()
    {
        var set = new ExcludedProgramSet();
        foreach (var item in _settings.ExcludedPrograms ?? Array.Empty<string>())
        {
            set.TryAdd(item, out _, out _);
        }

        return set;
    }

    private void FocusExcludedList()
    {
        if (!IsDisposed && _excludedList.CanFocus)
        {
            _excludedList.Focus();
        }
    }

    private static bool IsRecoverable(Exception ex) =>
        ex is not OutOfMemoryException and not StackOverflowException and not AccessViolationException;

    private void AddExcludedProgram()
    {
        if (_applying)
        {
            return;
        }

        var raw = _excludeInput.Text;
        if (!ExcludedProgramSet.TryNormalize(raw, out var normalized, out var error))
        {
            _excludeInput.Invalid = true;
            SetExcludeFeedback(error ?? "程序名无效，请输入程序名或完整路径。", FeedbackTone.Error);
            _excludeInput.FocusInput();
            return;
        }

        var set = new ExcludedProgramSet();
        foreach (var item in _settings.ExcludedPrograms ?? Array.Empty<string>())
        {
            set.TryAdd(item, out _, out _);
        }

        if (set.Contains(normalized))
        {
            _excludeInput.Invalid = false;
            SetExcludeFeedback($"“{normalized}”已在排除列表中，无需重复添加。", FeedbackTone.Warning);
            _excludeInput.FocusInput();
            _excludeInput.SelectAllText();
            return;
        }

        set.TryAdd(normalized, out _, out _);
        var updated = _settings with { ExcludedPrograms = set.Items };
        TryApply(updated, ApplySource.ExcludeAdd, normalized);
    }

    private void RemoveExcludedProgram(string programName)
    {
        if (_applying)
        {
            return;
        }

        var set = new ExcludedProgramSet();
        foreach (var item in _settings.ExcludedPrograms ?? Array.Empty<string>())
        {
            set.TryAdd(item, out _, out _);
        }

        if (!set.Remove(programName))
        {
            // 界面与宿主快照不一致（例如并行修改）：重新同步，不提交无意义的 Apply。
            RefreshFromHost();
            SetExcludeFeedback($"“{normalizedOrRaw(programName)}”已不在排除列表中。", FeedbackTone.Warning);
            return;

            static string normalizedOrRaw(string value) =>
                ExcludedProgramSet.TryNormalize(value, out var normalizedValue, out _) ? normalizedValue : value;
        }

        var updated = _settings with { ExcludedPrograms = set.Items };
        TryApply(updated, ApplySource.ExcludeRemove, programName);
    }

    private bool TryApply(WindowCenterSettings updated, ApplySource source, string? itemName = null)
    {
        if (_applying || IsDisposed)
        {
            return false;
        }

        _applying = true;
        try
        {
            SettingsApplyResult result;
            try
            {
                result = _host.Apply(updated);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException and not AccessViolationException)
            {
                result = SettingsApplyResult.Failure(SafeCurrentSettings(), "设置未能应用：" + ex.Message, null);
            }

            if (result is null)
            {
                result = SettingsApplyResult.Failure(SafeCurrentSettings(), "设置未能应用，请稍后重试。", null);
            }

            var effective = NormalizeForDisplay(result.Settings ?? SafeCurrentSettings());
            _settings = effective;

            if (result.Succeeded)
            {
                ApplySettingsToUi(effective, resetTransientFeedback: true);
                ShowSuccessFeedback(source, effective, result.Message, itemName);
                return true;
            }

            // 失败：显示实际仍生效的设置（通常是旧值），并把消息放到对应控件旁。
            ApplySettingsToUi(effective, resetTransientFeedback: true);
            ShowFailureFeedback(source, string.IsNullOrWhiteSpace(result.Message) ? "设置未生效，请稍后重试。" : result.Message!, itemName);
            return false;
        }
        finally
        {
            _applying = false;
        }
    }

    private void ShowSuccessFeedback(ApplySource source, WindowCenterSettings effective, string? message, string? itemName)
    {
        switch (source)
        {
            case ApplySource.Hotkey:
                _hotkeyRecorder.SetStatus(string.IsNullOrWhiteSpace(message) ? $"快捷键已生效：{effective.Hotkey}。" : message, FeedbackTone.Success);
                break;

            case ApplySource.ExcludeAdd:
                _syncing = true;
                try
                {
                    _excludeInput.Text = string.Empty;
                    _excludeInput.Invalid = false;
                }
                finally
                {
                    _syncing = false;
                }

                SetExcludeFeedback(string.IsNullOrWhiteSpace(message) ? $"已添加 {itemName}。" : message, FeedbackTone.Success);
                break;

            case ApplySource.ExcludePick:
                SetExcludeFeedback(string.IsNullOrWhiteSpace(message) ? $"已添加 {itemName}。" : message, FeedbackTone.Success);
                break;

            case ApplySource.ExcludeRemove:
                SetExcludeFeedback(string.IsNullOrWhiteSpace(message) ? $"已移除 {itemName}。" : message, FeedbackTone.Success);
                break;

            case ApplySource.Startup:
            case ApplySource.AdminRights:
            case ApplySource.ManualSelfCentering:
                if (_bannerVisible && !_bannerIsHostMessage)
                {
                    ShowBanner(null, FeedbackTone.Neutral, hostMessage: false);
                }

                break;

            case ApplySource.AutoCenter:
            default:
                // 开关与顶部的自动模式徽标已反映新状态，不再刷一条成功消息。
                break;
        }
    }

    private void ShowFailureFeedback(ApplySource source, string message, string? itemName)
    {
        switch (source)
        {
            case ApplySource.Hotkey:
                _hotkeyRecorder.SetStatus(message, FeedbackTone.Error);
                break;

            case ApplySource.ExcludeAdd:
                _excludeInput.Invalid = true;
                SetExcludeFeedback(message, FeedbackTone.Error);
                break;

            case ApplySource.ExcludePick:
                SetExcludeFeedback(message, FeedbackTone.Error);
                break;

            case ApplySource.ExcludeRemove:
                SetExcludeFeedback(message, FeedbackTone.Error);
                break;

            case ApplySource.Startup:
            case ApplySource.AdminRights:
            case ApplySource.ManualSelfCentering:
                ShowBanner(message, FeedbackTone.Error, hostMessage: false);
                break;

            case ApplySource.AutoCenter:
            default:
                SetAutoFeedback(message, FeedbackTone.Error);
                break;
        }
    }

    private void ApplySettingsToUi(WindowCenterSettings settings, bool resetTransientFeedback)
    {
        _settings = settings;
        var gesture = settings.Hotkey;
        var excluded = settings.ExcludedPrograms ?? Array.Empty<string>();
        var isElevated = ReadHostFlag(static host => host.IsElevated);
        var canElevate = ReadHostFlag(static host => host.CanElevate);
        var elevationCaption = ElevationCaption(settings, isElevated, canElevate);

        _syncing = true;
        try
        {
            _autoSwitch.Checked = settings.AutoCenterEnabled;
            _autoSwitch.AccessibleDescription = settings.AutoCenterEnabled ? "自动居中已开启" : "自动居中已关闭";
            _selfCenterSwitch.Checked = settings.AllowManualSelfCentering;
            _selfCenterSwitch.AccessibleDescription = settings.AllowManualSelfCentering
                ? "手动可居中本工具设置窗口已开启；自动居中仍不移动本工具"
                : "手动可居中本工具设置窗口已关闭";
            _startupSwitch.Checked = settings.RunAtLogin;
            _startupSwitch.AccessibleDescription = settings.RunAtLogin ? "登录 Windows 时启动已开启" : "登录 Windows 时启动已关闭";

            _adminSwitch.Checked = settings.RunAsAdministrator;
            _adminSwitch.Enabled = canElevate || isElevated;
            _adminSwitch.AccessibleDescription = (canElevate || isElevated)
                ? (settings.RunAsAdministrator ? "以管理员身份运行已开启" : "以管理员身份运行已关闭")
                : "当前账户不是管理员，无法以管理员身份运行";
            _adminCaption.Text = elevationCaption;
            _adminCaption.AccessibleName = elevationCaption;

            _hotkeyRecorder.Gesture = gesture;
            _hotkeyRecorder.AccessibleName = gesture.IsValid ? $"快捷键：{gesture}" : "快捷键（未设置）";
            _resetHotkeyButton.Enabled = gesture.IsValid && gesture != HotkeyGesture.Default;

            _excludedList.SetItems(excluded);
            _excludedCountLabel.Text = excluded.Count == 0 ? "暂无排除项" : $"已排除 {excluded.Count} 项";
            _excludedList.AccessibleDescription = excluded.Count == 0
                ? "排除列表为空，没有排除任何应用"
                : $"排除列表共 {excluded.Count} 项，每行右侧有删除按钮";

            AccessibleDescription = $"配置自动居中、快捷键和排除的应用。自动模式当前{(settings.AutoCenterEnabled ? "已开启" : "已关闭")}。";

            if (resetTransientFeedback)
            {
                _showAutoFeedback = false;
                _autoFeedbackLabel.Visible = false;
                _autoFeedbackLabel.Text = string.Empty;
                _excludeInput.Invalid = false;
                SetExcludeFeedback(null, FeedbackTone.Neutral);
            }
        }
        finally
        {
            _syncing = false;
        }

        Invalidate();
        Relayout();
    }

    private bool ReadHostFlag(Func<ISettingsHost, bool> read)
    {
        try
        {
            return read(_host);
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            return false;
        }
    }

    private static string ElevationCaption(WindowCenterSettings settings, bool isElevated, bool canElevate)
    {
        if (isElevated)
        {
            return settings.RunAsAdministrator
                ? "当前已以管理员身份运行。"
                : "当前仍以管理员身份运行；重启后以普通权限启动。";
        }

        if (!canElevate)
        {
            return "当前账户不是管理员，无法以管理员身份启动。";
        }

        if (!settings.RunAsAdministrator)
        {
            return "以普通权限运行。";
        }

        return settings.RunAtLogin
            ? "启动时会请求管理员权限；UAC 提示也可能出现在登录时。"
            : "启动时会请求管理员权限；Windows 可能显示 UAC 提示。";
    }

    private void SetAutoFeedback(string? message, FeedbackTone tone)
    {
        var text = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
        _showAutoFeedback = text is not null;
        _autoFeedbackLabel.Text = text ?? string.Empty;
        _autoFeedbackLabel.ForeColor = ToneColor(tone);
        _autoFeedbackLabel.Visible = _showAutoFeedback;
        _autoFeedbackLabel.AccessibleName = text ?? string.Empty;
        Relayout();
    }

    private void SetExcludeFeedback(string? message, FeedbackTone tone)
    {
        _excludeFeedbackTone = tone;
        var text = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
        _excludeFeedbackLabel.Text = text ?? ExcludeHint;
        _excludeFeedbackLabel.ForeColor = ToneColor(tone);
        _excludeFeedbackLabel.AccessibleName = text ?? string.Empty;
        if (!IsDisposed)
        {
            _excludeFeedbackLabel.Invalidate();
        }
    }

    private Color ToneColor(FeedbackTone tone) => tone switch
    {
        FeedbackTone.Success => _palette.Success,
        FeedbackTone.Warning => _palette.Warning,
        FeedbackTone.Error => _palette.Danger,
        _ => _palette.TextTertiary,
    };

    private void ShowBanner(string? message, FeedbackTone tone, bool hostMessage)
    {
        var text = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
        if (text is null)
        {
            _bannerVisible = false;
            _bannerIsHostMessage = false;
            _noticeBanner.Visible = false;
            _noticeBanner.Message = null;
            Relayout();
            return;
        }

        _bannerVisible = true;
        _bannerIsHostMessage = hostMessage;
        _noticeBanner.Message = text;
        _noticeBanner.Tone = tone;
        _noticeBanner.Visible = true;
        Relayout();
    }

    private WindowCenterSettings SafeCurrentSettings()
    {
        try
        {
            return _host.CurrentSettings ?? _settings;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException and not AccessViolationException)
        {
            return _settings;
        }
    }

    private static WindowCenterSettings NormalizeForDisplay(WindowCenterSettings settings)
    {
        var hotkey = settings.Hotkey.IsValid ? settings.Hotkey : HotkeyGesture.Default;
        var excluded = settings.ExcludedPrograms ?? Array.Empty<string>();
        if (ReferenceEquals(excluded, settings.ExcludedPrograms) && hotkey.Equals(settings.Hotkey))
        {
            return settings;
        }

        return settings with { Hotkey = hotkey, ExcludedPrograms = excluded };
    }

    // ————————————————————————— 布局 —————————————————————————

    private void Relayout()
    {
        if (_layingOut || _disposed || _behaviorCard.Parent is null)
        {
            return;
        }

        _layingOut = true;
        try
        {
            LayoutContent();
            if (Visible)
            {
                // 内容增高（排除项增加、出现提示条、DPI 改变）后保证底部仍在工作区内。
                ClampToWorkArea();
            }
        }
        finally
        {
            _layingOut = false;
        }
    }

    /// <summary>优先取光标所在显示器，取不到时回退主屏。</summary>
    private static Screen? ResolveReferenceScreen()
    {
        try
        {
            var cursorScreen = Screen.FromPoint(Cursor.Position);
            if (cursorScreen is not null)
            {
                return cursorScreen;
            }
        }
        catch (InvalidOperationException)
        {
            // 没有交互式桌面时退回主屏。
        }

        return Screen.PrimaryScreen ?? Screen.AllScreens.FirstOrDefault();
    }

    /// <summary>把整个外框（含标题栏/边框）居中到参考显示器的工作区；尺寸大于工作区时贴左上并允许系统约束。</summary>
    private void CenterInWorkArea()
    {
        var work = ResolveReferenceScreen()?.WorkingArea;
        if (work is not { } workArea || workArea.Width <= 0 || workArea.Height <= 0)
        {
            return;
        }

        var width = Width;
        var height = Height;
        var x = workArea.Left + Math.Max(0, (workArea.Width - width) / 2);
        var y = workArea.Top + Math.Max(0, (workArea.Height - height) / 2);
        x = Math.Min(Math.Max(x, workArea.Left), Math.Max(workArea.Left, workArea.Right - width));
        y = Math.Min(Math.Max(y, workArea.Top), Math.Max(workArea.Top, workArea.Bottom - height));
        Location = new Point(x, y);
    }

    /// <summary>窗口部分或全部越出所在显示器工作区时，最小移动量把它夹回工作区；已在区内则不动。</summary>
    private void ClampToWorkArea()
    {
        if (!Visible || IsDisposed || WindowState != FormWindowState.Normal)
        {
            return;
        }

        var screen = Screen.FromRectangle(Bounds) ?? ResolveReferenceScreen();
        var work = screen?.WorkingArea;
        if (work is not { } workArea || workArea.Width <= 0 || workArea.Height <= 0)
        {
            return;
        }

        var width = Math.Min(Width, workArea.Width);
        var height = Math.Min(Height, workArea.Height);
        var x = Math.Min(Math.Max(Left, workArea.Left), Math.Max(workArea.Left, workArea.Right - width));
        var y = Math.Min(Math.Max(Top, workArea.Top), Math.Max(workArea.Top, workArea.Bottom - height));
        if (x != Left || y != Top)
        {
            Location = new Point(x, y);
        }
    }

    private void LayoutContent()
    {
        var scale = UiDrawing.Dpi(this) / 96f;
        int Px(float logical) => (int)Math.Round(logical * scale);

        var clientWidth = Px(LogicalWidth);
        var margin = Px(HorizontalMargin);
        var contentWidth = Math.Max(200, clientWidth - (margin * 2));
        var y = Px(24f) + Px(56f) + Px(18f);

        var behaviorHeight = LayoutBehaviorCard(margin, y, contentWidth, scale);
        y += behaviorHeight + Px(CardGap);

        var excludedHeight = LayoutExcludedCard(margin, y, contentWidth, scale);
        y += excludedHeight + Px(CardGap);

        var footerHeight = LayoutFooterCard(margin, y, contentWidth, scale);
        y += footerHeight + Px(20f);

        var clientHeight = Math.Max(Px(300f), y);
        if (ClientSize.Width != clientWidth || ClientSize.Height != clientHeight)
        {
            ClientSize = new Size(clientWidth, clientHeight);
        }
    }

    private int LayoutBehaviorCard(int x, int cardTop, int width, float scale)
    {
        int Px(float logical) => (int)Math.Round(logical * scale);

        var innerX = Px(CardPadding);
        var innerWidth = width - (2 * Px(CardPadding));
        var headerTop = Px(16f);

        _behaviorGlyph.SetBounds(innerX, headerTop + Px(2f), Px(18f), Px(18f));
        _behaviorTitle.SetBounds(innerX + Px(26f), headerTop - Px(1f), innerWidth - Px(26f), Px(26f));

        var offset = Px(16f + 24f + 8f);

        _autoTitle.SetBounds(innerX, offset, innerWidth - Px(68f), Px(22f));
        _autoCaption.SetBounds(innerX, offset + Px(21f), innerWidth - Px(68f), Px(18f));
        _autoSwitch.Size = new Size(Px(56f), Px(34f));
        _autoSwitch.Location = new Point(width - Px(CardPadding) - _autoSwitch.Width, offset + Px(4f));
        offset += Px(42f);

        if (_showAutoFeedback)
        {
            _autoFeedbackLabel.SetBounds(innerX, offset + Px(2f), innerWidth, Px(18f));
            offset += Px(22f);
        }

        offset += Px(10f);
        var dividerHeight = Math.Max(1, Px(1f));
        _behaviorDivider.SetBounds(innerX, offset, innerWidth, dividerHeight);
        offset += dividerHeight + Px(10f);

        _hotkeyTitle.SetBounds(innerX, offset, innerWidth - Px(92f), Px(28f));
        _resetHotkeyButton.Size = new Size(Px(82f), Px(28f));
        _resetHotkeyButton.Location = new Point(width - Px(CardPadding) - _resetHotkeyButton.Width, offset);
        offset += Px(28f + 4f);

        _hotkeyRecorder.SetBounds(innerX, offset, innerWidth, Px(64f));
        offset += Px(64f);

        offset += Px(10f);
        _selfCenterDivider.SetBounds(innerX, offset, innerWidth, dividerHeight);
        offset += dividerHeight + Px(10f);
        _selfCenterTitle.SetBounds(innerX, offset, innerWidth - Px(68f), Px(22f));
        _selfCenterCaption.SetBounds(innerX, offset + Px(21f), innerWidth - Px(68f), Px(18f));
        _selfCenterSwitch.Size = new Size(Px(56f), Px(34f));
        _selfCenterSwitch.Location = new Point(width - Px(CardPadding) - _selfCenterSwitch.Width, offset + Px(4f));
        offset += Px(42f);

        var height = offset + Px(14f);
        _behaviorCard.SetBounds(x, cardTop, width, height);
        return height;
    }

    private int LayoutExcludedCard(int x, int cardTop, int width, float scale)
    {
        int Px(float logical) => (int)Math.Round(logical * scale);

        var innerX = Px(CardPadding);
        var innerWidth = width - (2 * Px(CardPadding));
        var headerTop = Px(16f);

        _excludedGlyph.SetBounds(innerX, headerTop + Px(2f), Px(18f), Px(18f));
        var pickWidth = Px(96f);
        _pickWindowButton.Size = new Size(pickWidth, Px(26f));
        _pickWindowButton.Location = new Point(width - Px(CardPadding) - Px(112f) - Px(6f) - pickWidth, headerTop - Px(1f));
        _excludedCountLabel.SetBounds(width - Px(CardPadding) - Px(112f), headerTop, Px(112f), Px(26f));
        _excludedTitle.SetBounds(
            innerX + Px(26f),
            headerTop - Px(1f),
            Math.Max(Px(60f), innerWidth - Px(26f) - Px(112f) - pickWidth - Px(10f)),
            Px(26f));

        var offset = Px(16f + 24f + 10f);
        var listHeight = (int)Math.Round(_excludedList.PreferredLogicalHeight * scale);
        _excludedList.SetBounds(innerX, offset, innerWidth, listHeight);
        offset += listHeight + Px(10f);

        var addHeight = Px(38f);
        var addButtonWidth = Px(76f);
        _excludeInput.SetBounds(innerX, offset, innerWidth - addButtonWidth - Px(8f), addHeight);
        _addExcludeButton.Size = new Size(addButtonWidth, addHeight);
        _addExcludeButton.Location = new Point(innerX + innerWidth - addButtonWidth, offset);
        offset += addHeight + Px(6f);

        _excludeFeedbackLabel.SetBounds(innerX, offset, innerWidth, Px(18f));
        offset += Px(18f);

        var height = offset + Px(14f);
        _excludedCard.SetBounds(x, cardTop, width, height);
        return height;
    }

    private int LayoutFooterCard(int x, int cardTop, int width, float scale)
    {
        int Px(float logical) => (int)Math.Round(logical * scale);

        var innerX = Px(CardPadding);
        var innerWidth = width - (2 * Px(CardPadding));
        var offset = Px(14f);

        if (_bannerVisible)
        {
            _noticeBanner.Visible = true;
            _noticeBanner.SetBounds(innerX, offset, innerWidth, Px(34f));
            var bannerHeight = _noticeBanner.MeasurePreferredHeight(innerWidth);
            _noticeBanner.SetBounds(innerX, offset, innerWidth, bannerHeight);
            offset += bannerHeight + Px(10f);
        }
        else
        {
            _noticeBanner.Visible = false;
        }

        var rowHeight = Px(40f);
        var glyphSize = Px(18f);
        var labelX = innerX + glyphSize + Px(10f);

        // 量宽取三者最大值：当前 DPI 的 Graphics 测量、Label.PreferredWidth（含其内部内边距）与静态测量；
        // 再加水平余量，避免微软雅黑 UI 在 ClearType 下把最后一个汉字挤到第二行。两行标签共用列宽，开关左对齐。
        int adminTextWidth;
        int startupTextWidth;
        using (var measureGraphics = CreateGraphics())
        {
            adminTextWidth = MeasureLabelWidth(measureGraphics, _adminTitle, Px);
            startupTextWidth = MeasureLabelWidth(measureGraphics, _startupLabel, Px);
        }

        var labelWidth = Math.Max(Px(90f), Math.Max(adminTextWidth, startupTextWidth));
        var switchX = labelX + labelWidth + Px(6f);
        var switchWidth = Px(56f);
        var switchHeight = Px(34f);

        var adminTop = offset;
        _adminGlyph.SetBounds(innerX, adminTop + ((rowHeight - glyphSize) / 2), glyphSize, glyphSize);
        _adminTitle.SetBounds(labelX, adminTop, labelWidth, rowHeight);
        _adminSwitch.Size = new Size(switchWidth, switchHeight);
        _adminSwitch.Location = new Point(switchX, adminTop + ((rowHeight - switchHeight) / 2));

        var captionTop = adminTop + Px(38f);
        var captionHeight = Px(18f);
        _adminCaption.SetBounds(labelX, captionTop, Math.Max(Px(120f), innerWidth - (labelX - innerX) - Px(8f)), captionHeight);

        var startupTop = captionTop + captionHeight + Px(10f);
        _startupGlyph.SetBounds(innerX, startupTop + ((rowHeight - glyphSize) / 2), glyphSize, glyphSize);
        _startupLabel.SetBounds(labelX, startupTop, labelWidth, rowHeight);
        _startupSwitch.Size = new Size(switchWidth, switchHeight);
        _startupSwitch.Location = new Point(switchX, startupTop + ((rowHeight - switchHeight) / 2));

        _doneButton.Size = new Size(Px(92f), Px(36f));
        _doneButton.Location = new Point(width - Px(CardPadding) - _doneButton.Width, startupTop + ((rowHeight - _doneButton.Height) / 2));

        offset = startupTop + rowHeight;
        var height = offset + Px(14f);
        _footerCard.SetBounds(x, cardTop, width, height);
        return height;
    }

    private static int MeasureLabelWidth(Graphics measureGraphics, Label label, Func<float, int> px)
    {
        var measured = TextRenderer.MeasureText(
            measureGraphics,
            label.Text,
            UiFonts.RowTitle,
            new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
        var staticMeasured = TextRenderer.MeasureText(
            label.Text,
            UiFonts.RowTitle,
            new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
        return Math.Max(Math.Max(measured, staticMeasured), label.PreferredWidth) + px(12f);
    }

    // ————————————————————————— 头部绘制 —————————————————————————

    private Bitmap EnsureHeaderLogo(int pixelSize)
    {
        if (_headerLogo is not null && _headerLogoSize == pixelSize)
        {
            return _headerLogo;
        }

        DisposeHeaderLogo();
        _headerLogo = _assets.CreateLogo(Math.Max(8, pixelSize));
        _headerLogoSize = pixelSize;
        return _headerLogo;
    }

    private void DisposeHeaderLogo()
    {
        _headerLogo?.Dispose();
        _headerLogo = null;
        _headerLogoSize = 0;
    }

    private void DrawModeBadge(Graphics g, int headerTop, int logoSize, int margin, float scale)
    {
        int Px(float logical) => (int)Math.Round(logical * scale);

        var enabled = _settings.AutoCenterEnabled;
        var text = enabled ? "自动模式已开启" : "自动模式已关闭";
        var font = UiFonts.Badge;
        var flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
        var textSize = TextRenderer.MeasureText(g, text, font, new Size(int.MaxValue, int.MaxValue), flags);
        var dot = Px(6f);
        var padX = Px(10f);
        var gap = Px(6f);
        var badgeHeight = Px(26f);
        var badgeWidth = (padX * 2) + dot + gap + textSize.Width + Px(2f);
        var badgeLeft = ClientSize.Width - margin - badgeWidth;
        var badgeTop = headerTop + ((logoSize - badgeHeight) / 2);
        var badgeRect = new RectangleF(badgeLeft + 0.5f, badgeTop + 0.5f, badgeWidth - 1f, badgeHeight - 1f);
        var highContrast = _palette.IsHighContrast;

        Color background;
        Color foreground;
        Color border;
        Color dotColor;

        if (highContrast)
        {
            background = _palette.WindowBackdrop;
            foreground = _palette.TextPrimary;
            border = _palette.TextPrimary;
            dotColor = _palette.TextPrimary;
        }
        else if (enabled)
        {
            background = _palette.AccentSoft;
            foreground = _palette.OnAccentSoft;
            border = ThemeColorMath.Mix(_palette.AccentSoft, _palette.OnAccentSoft, 0.24d);
            dotColor = _palette.OnAccentSoft;
        }
        else
        {
            background = _palette.Surface;
            foreground = _palette.TextSecondary;
            border = _palette.CardBorder;
            dotColor = _palette.TextSecondary;
        }

        var radius = highContrast ? 0f : badgeHeight / 2f;
        if (highContrast)
        {
            using var fill = new SolidBrush(background);
            g.FillRectangle(fill, badgeRect);
            UiDrawing.DrawSquareBorder(g, badgeRect, border, Math.Max(1.5f, 1.5f * scale));
        }
        else
        {
            UiDrawing.FillRounded(g, badgeRect, radius, background);
            UiDrawing.DrawRounded(g, badgeRect, radius, border, Math.Max(1f, 1f * scale));
        }

        var dotLeft = badgeLeft + padX;
        var dotTop = badgeTop + ((badgeHeight - dot) / 2f);
        if (enabled || highContrast)
        {
            using var dotBrush = new SolidBrush(dotColor);
            g.FillEllipse(dotBrush, dotLeft, dotTop, dot, dot);
        }
        else
        {
            using var dotPen = new Pen(dotColor, Math.Max(1.2f, 1.3f * scale));
            g.DrawEllipse(dotPen, dotLeft + (0.5f * scale), dotTop + (0.5f * scale), dot - (1f * scale), dot - (1f * scale));
        }

        var textRect = new Rectangle(dotLeft + dot + gap, badgeTop, textSize.Width + Px(4f), badgeHeight);
        TextRenderer.DrawText(
            g,
            text,
            font,
            textRect,
            foreground,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
    }
}
