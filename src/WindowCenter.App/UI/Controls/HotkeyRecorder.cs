using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using WindowCenter.Core;

namespace WindowCenter.App.UI;

/// <summary>快捷键提交事件参数；Gesture 一定是通过 Core 校验的合法值。</summary>
public sealed class HotkeyGestureEventArgs : EventArgs
{
    public HotkeyGestureEventArgs(HotkeyGesture gesture)
    {
        Gesture = gesture;
    }

    public HotkeyGesture Gesture { get; }
}

/// <summary>
/// 快捷键录入框：空闲时以键帽形式显示当前组合，点击（或聚焦后按 Enter/Space）进入录入。
/// 录入期间捕获 Ctrl/Alt/Shift + A–Z / 0–9 / F1–F24；Esc 取消；只按修饰键或非法主键时在框内下方给出内联提示，
/// 继续等待输入。最终提交的 HotkeyGesture 一律由 Core 的 HotkeyGesture.TryCreate 校验。
/// 注册冲突与持久化失败由宿主 Apply 判定，窗体回滚后通过 <see cref="SetStatus"/> 内联显示。
/// </summary>
public sealed class HotkeyRecorder : Control, IThemedControl
{
    private const float BoxLogicalHeight = 40f;
    private const float HintLogicalHeight = 20f;
    private const float HintGapLogical = 4f;

    private HotkeyGesture _gesture = HotkeyGesture.Default;
    private ThemePalette _palette = ThemePalette.CreateLight();
    private bool _recording;
    private bool _hover;
    private string? _statusText;
    private FeedbackTone _statusTone = FeedbackTone.Neutral;
    private HotkeyModifiers _pendingModifiers;
    private string? _recordingError;

    public HotkeyRecorder()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Opaque |
            ControlStyles.Selectable,
            true);
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PushButton;
        Size = new Size(420, 64);
    }

    /// <summary>录入成功（提交给宿主之前）触发；手势已通过 Core 校验。</summary>
    public event EventHandler<HotkeyGestureEventArgs>? GestureSubmitted;

    /// <summary>当前显示的合法快捷键；录入过程中设置会被忽略。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public HotkeyGesture Gesture
    {
        get => _gesture;
        set
        {
            if (_recording)
            {
                return;
            }

            _gesture = value;
            Invalidate();
        }
    }

    public bool IsRecording => _recording;

    /// <summary>当前内联提示文字（校验错误、宿主注册反馈或中性引导）。</summary>
    public string? StatusText => _recording ? _recordingError : _statusText;

    public FeedbackTone StatusTone => _recording ? (_recordingError is not null ? FeedbackTone.Error : FeedbackTone.Neutral) : _statusTone;

    public ThemePalette Palette => _palette;

    public void ApplyTheme(ThemePalette palette, bool animationsEnabled)
    {
        ArgumentNullException.ThrowIfNull(palette);
        _palette = palette;
        BackColor = palette.Surface;
        Invalidate();
    }

    /// <summary>开始录入新组合；清空之前的校验提示，把键盘焦点移到本控件。</summary>
    public void BeginRecording()
    {
        if (_recording || !Enabled || IsDisposed)
        {
            return;
        }

        if (IsHandleCreated && Visible && !Focused)
        {
            var form = FindForm();
            if (form is not null && !form.ContainsFocus)
            {
                form.Activate();
            }

            Focus();
            if (!Focused)
            {
                // 无法取得键盘焦点时不进入“录入了却收不到键”的假状态（例如非交互桌面/UIA 调用时窗口尚未激活）。
                return;
            }
        }

        _recording = true;
        _pendingModifiers = HotkeyModifiers.None;
        _recordingError = null;
        if (IsHandleCreated)
        {
            Invalidate();
        }
    }

    /// <summary>取消录入（Esc 或失去焦点时调用）；不提交任何手势。</summary>
    public void CancelRecording()
    {
        if (!_recording)
        {
            return;
        }

        _recording = false;
        _pendingModifiers = HotkeyModifiers.None;
        _recordingError = null;
        if (IsHandleCreated && !IsDisposed)
        {
            Invalidate();
        }
    }

    /// <summary>更新空闲状态下的内联提示（宿主成功/冲突反馈）；null 或空白恢复默认引导。</summary>
    public void SetStatus(string? text, FeedbackTone tone = FeedbackTone.Neutral)
    {
        _statusText = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        _statusTone = tone;
        if (!_recording && IsHandleCreated && !IsDisposed)
        {
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs mevent)
    {
        base.OnMouseUp(mevent);
        if (mevent.Button == MouseButtons.Left)
        {
            BeginRecording();
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        // 焦点离开时退出录入，避免把按键悄悄吞给别的窗口。
        CancelRecording();
        Invalidate();
        base.OnLostFocus(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        if (!Enabled)
        {
            CancelRecording();
        }

        _hover = false;
        base.OnEnabledChanged(e);
        Invalidate();
    }

    protected override bool IsInputKey(Keys keyData) => _recording || base.IsInputKey(keyData);

    protected override bool IsInputChar(char charCode) => _recording || base.IsInputChar(charCode);

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_recording)
        {
            if (HandleRecordingKey(keyData))
            {
                return true;
            }
        }
        else if (Focused && Enabled && keyData is Keys.Enter or Keys.Space)
        {
            // 在消息预处理阶段就消费 Enter/Space，避免被窗体的默认按钮抢走。
            BeginRecording();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!_recording)
        {
            if (e.KeyCode is Keys.Enter or Keys.Space)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                BeginRecording();
                return;
            }

            base.OnKeyDown(e);
            return;
        }

        // 正常路径由 ProcessCmdKey 消费；这里作为备用，保证键盘录入在任何消息路径下都可用。
        if (HandleRecordingKey(e.KeyData))
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        if (_recording)
        {
            e.Handled = true;
            return;
        }

        base.OnKeyPress(e);
    }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        var g = pevent.Graphics;
        g.Clear(_palette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var scale = UiDrawing.Dpi(this) / 96f;
        var width = Math.Max(1, ClientSize.Width);
        var height = Math.Max(1, ClientSize.Height);
        var highContrast = _palette.IsHighContrast;
        var enabled = Enabled;
        var boxHeight = Math.Min(height, BoxLogicalHeight * scale);
        var box = new RectangleF(0.5f, 0.5f, Math.Max(0f, width - 1f), Math.Max(0f, boxHeight - 1f));

        var hasError = _recording ? _recordingError is not null : _statusTone == FeedbackTone.Error && _statusText is not null;
        Color background;
        Color borderColor;
        float borderThickness;

        if (highContrast)
        {
            background = _palette.InputBackground;
            borderColor = _palette.InputBorder;
            borderThickness = Math.Max(2f, (_recording || Focused ? 3f : 2f) * scale);
        }
        else
        {
            background = enabled ? _palette.InputBackground : _palette.SurfaceSecondary;
            borderColor = !enabled
                ? _palette.TextDisabled
                : hasError
                    ? _palette.Danger
                    : _recording || Focused
                        ? _palette.FocusRing
                        : _hover ? _palette.InputBorderHover : _palette.InputBorder;
            borderThickness = Math.Max(1f, (_recording || Focused || hasError ? 1.7f : 1f) * scale);
        }

        if (highContrast)
        {
            using (var fill = new SolidBrush(background))
            {
                g.FillRectangle(fill, new RectangleF(0f, 0f, width, boxHeight));
            }

            UiDrawing.DrawSquareBorder(g, new RectangleF(0f, 0f, width, boxHeight), borderColor, borderThickness);
            if (Focused)
            {
                using var ring = new Pen(_palette.FocusRing, Math.Max(1.5f, 1.5f * scale)) { DashStyle = DashStyle.Dot };
                var inset = 3.2f * scale;
                g.DrawRectangle(ring, inset, inset, Math.Max(0f, width - (inset * 2f) - 1f), Math.Max(0f, boxHeight - (inset * 2f) - 1f));
            }
        }
        else
        {
            var radius = UiDrawing.S(this, 5f);
            UiDrawing.FillRounded(g, box, radius, background);
            UiDrawing.DrawRounded(g, box, radius, borderColor, borderThickness);
        }

        var contentLeft = box.X + (13f * scale);
        var rightHintWidth = 80f * scale;
        var contentRight = box.Right - rightHintWidth;

        if (_recording)
        {
            if (_pendingModifiers != HotkeyModifiers.None)
            {
                var pending = BuildPendingText(_pendingModifiers);
                var endX = DrawKeycaps(g, pending.Split('+'), contentLeft, box.Top + (box.Height / 2f), scale, accent: true, enabled: true);
                var dotsRect = Rectangle.Round(new RectangleF(endX + (4f * scale), box.Top, 32f * scale, box.Height));
                UiDrawing.DrawText(g, "…", UiFonts.Key, _palette.TextSecondary, dotsRect);
            }
            else
            {
                var promptRect = Rectangle.Round(new RectangleF(contentLeft, box.Top, Math.Max(0f, contentRight - contentLeft), box.Height));
                UiDrawing.DrawText(
                    g,
                    "请按下新的快捷键…",
                    UiFonts.RowTitle,
                    enabled ? _palette.AccentText : _palette.TextDisabled,
                    promptRect);
            }

            var cancelRect = Rectangle.Round(new RectangleF(box.Right - rightHintWidth - (12f * scale), box.Top, rightHintWidth, box.Height));
            TextRenderer.DrawText(
                g,
                "Esc 取消",
                UiFonts.Caption,
                cancelRect,
                highContrast ? _palette.TextPrimary : _palette.TextTertiary,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }
        else
        {
            var tokens = _gesture.IsValid ? _gesture.ToString().Split('+') : new[] { "未设置" };
            DrawKeycaps(g, tokens, contentLeft, box.Top + (box.Height / 2f), scale, accent: false, enabled: enabled);

            var hintRect = Rectangle.Round(new RectangleF(box.Right - rightHintWidth - (12f * scale), box.Top, rightHintWidth, box.Height));
            var editHint = enabled ? "点击修改" : "已停用";
            TextRenderer.DrawText(
                g,
                editHint,
                UiFonts.Caption,
                hintRect,
                enabled ? (highContrast ? _palette.TextPrimary : _palette.TextTertiary) : _palette.TextDisabled,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }

        // 框下方内联提示行（固定预留高度，出现错误/反馈时布局不跳动）。
        var hintTop = boxHeight + (HintGapLogical * scale);
        var hintHeight = Math.Max(0f, height - hintTop);
        if (hintHeight < scale)
        {
            return;
        }

        string hintText;
        Color hintColor;
        UiGlyph? glyph = null;

        if (_recording)
        {
            if (_recordingError is not null)
            {
                hintText = _recordingError;
                hintColor = highContrast ? _palette.TextPrimary : _palette.Danger;
                glyph = UiGlyph.Error;
            }
            else if (_pendingModifiers != HotkeyModifiers.None)
            {
                hintText = "再按一个普通键（A–Z、0–9 或 F1–F24）；Esc 取消。";
                hintColor = highContrast ? _palette.TextPrimary : _palette.AccentText;
                glyph = UiGlyph.Info;
            }
            else
            {
                hintText = "正在录入：按下新组合（需含 Ctrl 或 Alt），按 Esc 取消。";
                hintColor = highContrast ? _palette.TextPrimary : _palette.AccentText;
                glyph = UiGlyph.Info;
            }
        }
        else if (_statusText is not null)
        {
            hintText = _statusText;
            (hintColor, glyph) = _statusTone switch
            {
                FeedbackTone.Success => (_palette.Success, UiGlyph.Check),
                FeedbackTone.Warning => (_palette.Warning, UiGlyph.Warning),
                FeedbackTone.Error => (_palette.Danger, UiGlyph.Error),
                _ => (_palette.TextTertiary, UiGlyph.Info),
            };
            if (highContrast)
            {
                hintColor = _palette.TextPrimary;
            }
        }
        else
        {
            hintText = "点击后录入新组合；按 Esc 取消。";
            hintColor = _palette.TextTertiary;
        }

        var hintX = box.X + (2f * scale);
        if (glyph is { } icon)
        {
            var glyphSize = 14f * scale;
            var glyphTop = hintTop + ((hintHeight - glyphSize) / 2f);
            UiDrawing.DrawGlyph(g, icon, new RectangleF(hintX, glyphTop, glyphSize, glyphSize), hintColor, Math.Max(1.3f, 1.35f * scale));
            hintX += glyphSize + (5f * scale);
        }

        var lineRect = Rectangle.Round(new RectangleF(hintX, hintTop, Math.Max(0f, width - hintX - (2f * scale)), hintHeight));
        UiDrawing.DrawText(g, hintText, UiFonts.Caption, hintColor, lineRect);
    }

    /// <summary>处理一次按键；返回 true 表示本控件消费了该消息。</summary>
    private bool HandleRecordingKey(Keys keyData)
    {
        if (!_recording)
        {
            return false;
        }

        var keyCode = keyData & Keys.KeyCode;
        var modifiers = keyData & Keys.Modifiers;

        if (keyCode == Keys.Escape)
        {
            CancelRecording();
            return true;
        }

        var pending = HotkeyModifiers.None;
        if ((modifiers & Keys.Control) != 0)
        {
            pending |= HotkeyModifiers.Control;
        }

        if ((modifiers & Keys.Alt) != 0)
        {
            pending |= HotkeyModifiers.Alt;
        }

        if ((modifiers & Keys.Shift) != 0)
        {
            pending |= HotkeyModifiers.Shift;
        }

        if (IsModifierKey(keyCode))
        {
            _pendingModifiers = pending;
            _recordingError = null;
            Invalidate();
            return true;
        }

        if (!TryMapKey(keyCode, out var mappedKey))
        {
            _recordingError = "仅支持 A–Z、0–9 或 F1–F24 作为主键，请重新按下。";
            Invalidate();
            return true;
        }

        if (!HotkeyGesture.TryCreate(pending, mappedKey, out var gesture, out var error))
        {
            _recordingError = string.IsNullOrWhiteSpace(error) ? "快捷键必须包含 Ctrl 或 Alt。" : error;
            Invalidate();
            return true;
        }

        _recording = false;
        _pendingModifiers = HotkeyModifiers.None;
        _recordingError = null;
        _gesture = gesture;
        _statusText = null;
        _statusTone = FeedbackTone.Neutral;
        Invalidate();
        GestureSubmitted?.Invoke(this, new HotkeyGestureEventArgs(gesture));
        return true;
    }

    private static bool IsModifierKey(Keys keyCode) =>
        keyCode is Keys.ControlKey or Keys.LControlKey or Keys.RControlKey
            or Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey
            or Keys.Menu or Keys.LMenu or Keys.RMenu;

    private static bool TryMapKey(Keys keyCode, out HotkeyKey key)
    {
        key = default;
        if (keyCode is >= Keys.A and <= Keys.Z)
        {
            key = (HotkeyKey)((int)HotkeyKey.A + (keyCode - Keys.A));
            return true;
        }

        if (keyCode is >= Keys.D0 and <= Keys.D9)
        {
            key = (HotkeyKey)((int)HotkeyKey.Digit0 + (keyCode - Keys.D0));
            return true;
        }

        if (keyCode is >= Keys.NumPad0 and <= Keys.NumPad9)
        {
            key = (HotkeyKey)((int)HotkeyKey.Digit0 + (keyCode - Keys.NumPad0));
            return true;
        }

        if (keyCode is >= Keys.F1 and <= Keys.F24)
        {
            key = (HotkeyKey)((int)HotkeyKey.F1 + (keyCode - Keys.F1));
            return true;
        }

        return false;
    }

    private static string BuildPendingText(HotkeyModifiers modifiers)
    {
        var parts = new List<string>(3);
        if ((modifiers & HotkeyModifiers.Control) != 0)
        {
            parts.Add("Ctrl");
        }

        if ((modifiers & HotkeyModifiers.Alt) != 0)
        {
            parts.Add("Alt");
        }

        if ((modifiers & HotkeyModifiers.Shift) != 0)
        {
            parts.Add("Shift");
        }

        return string.Join("+", parts);
    }

    private float DrawKeycaps(Graphics g, string[] tokens, float startX, float centerY, float scale, bool accent, bool enabled)
    {
        var highContrast = _palette.IsHighContrast;
        var font = UiFonts.Key;
        var keyHeight = 24f * scale;
        var padX = 8f * scale;
        var spacing = 6f * scale;
        var plusGap = 4f * scale;
        var radius = highContrast ? 0f : 4f * scale;
        var x = startX;

        var fillColor = highContrast
            ? _palette.WindowBackdrop
            : accent ? _palette.AccentSoft : _palette.SurfaceSecondary;
        var borderColor = highContrast
            ? _palette.TextPrimary
            : accent ? _palette.FocusRing : _palette.CardBorder;
        var textColor = highContrast
            ? _palette.TextPrimary
            : !enabled ? _palette.TextDisabled : accent ? _palette.OnAccentSoft : _palette.TextPrimary;
        var plusColor = highContrast ? _palette.TextPrimary : _palette.TextSecondary;

        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (i > 0)
            {
                var plusWidth = MeasurePlusWidth(g, font);
                var plusRect = Rectangle.Round(new RectangleF(x + plusGap, centerY - (keyHeight / 2f), plusWidth + (2f * scale), keyHeight));
                TextRenderer.DrawText(
                    g,
                    "+",
                    UiFonts.Body,
                    plusRect,
                    plusColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                x += (plusWidth + (plusGap * 2f) + spacing) - spacing;
            }

            var measured = TextRenderer.MeasureText(token, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            var chipWidth = measured.Width + (padX * 2f);
            var chip = new RectangleF(x, centerY - (keyHeight / 2f), chipWidth, keyHeight);
            if (highContrast)
            {
                var rounded = Rectangle.Round(chip);
                using (var fill = new SolidBrush(fillColor))
                {
                    g.FillRectangle(fill, rounded);
                }

                UiDrawing.DrawSquareBorder(g, chip, borderColor, Math.Max(1f, 1.2f * scale));
            }
            else
            {
                UiDrawing.FillRounded(g, chip, radius, fillColor);
                UiDrawing.DrawRounded(g, chip, radius, borderColor, Math.Max(1f, 1f * scale));
            }

            var textRect = Rectangle.Round(chip);
            TextRenderer.DrawText(
                g,
                token,
                font,
                textRect,
                textColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            x += chipWidth + spacing;
        }

        return x - spacing;

        static int MeasurePlusWidth(Graphics graphics, Font plusFont)
        {
            var measured = TextRenderer.MeasureText(graphics, "+", UiFonts.Body, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            return Math.Max(measured.Width, (int)Math.Ceiling(plusFont.Size * graphics.DpiY / 72f * 0.6f));
        }
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new HotkeyRecorderAccessibleObject(this);

    private sealed class HotkeyRecorderAccessibleObject : ControlAccessibleObject
    {
        private readonly HotkeyRecorder _owner;

        public HotkeyRecorderAccessibleObject(HotkeyRecorder owner)
            : base(owner)
        {
            _owner = owner;
        }

        public override string? DefaultAction => _owner.IsRecording ? "取消录入" : "更改快捷键";

        public override string? Description => string.IsNullOrWhiteSpace(_owner.AccessibleDescription)
            ? $"当前快捷键 {_owner.Gesture}。{_owner.StatusText ?? "按下可录入新组合。"}"
            : _owner.AccessibleDescription;

        public override void DoDefaultAction()
        {
            if (_owner.IsRecording)
            {
                _owner.CancelRecording();
            }
            else
            {
                _owner.BeginRecording();
            }
        }
    }
}
