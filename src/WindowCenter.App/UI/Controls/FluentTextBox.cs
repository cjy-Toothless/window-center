using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace WindowCenter.App.UI;

/// <summary>
/// 圆角输入框：外框自绘（输入底色/描边/焦点环/非法状态），内部承载真实的无边框 TextBox，
/// 保留 IME、选区、撤销、剪贴板、屏幕阅读器与 Tab 焦点。占位提示用独立 Label 叠放，颜色跟随主题且对比度 ≥ 4.5。
/// </summary>
public sealed class FluentTextBox : Control, IThemedControl
{
    private readonly TextBox _inner;
    private readonly Label _placeholder;
    private ThemePalette _palette = ThemePalette.CreateLight();
    private bool _hover;
    private bool _invalid;
    private bool _placeholderAssigned;

    public FluentTextBox()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Opaque,
            true);
        TabStop = false;
        BackColor = _palette.Surface;
        AccessibleRole = AccessibleRole.Grouping;

        _inner = new InputTextBox
        {
            BorderStyle = BorderStyle.None,
            Font = UiFonts.Body,
            BackColor = _palette.InputBackground,
            ForeColor = _palette.TextPrimary,
            TabStop = true,
            AutoSize = false,
            ShortcutsEnabled = true,
            MaxLength = 260,
            AccessibleRole = AccessibleRole.Text,
        };
        ((InputTextBox)_inner).EnterPressed += OnInnerEnterPressed;
        _placeholder = new Label
        {
            AutoSize = false,
            BackColor = _palette.InputBackground,
            ForeColor = _palette.TextTertiary,
            Font = UiFonts.Body,
            TextAlign = ContentAlignment.MiddleLeft,
            UseMnemonic = false,
            TabStop = false,
            AccessibleRole = AccessibleRole.StaticText,
            AutoEllipsis = true,
            Cursor = Cursors.IBeam,
        };

        Controls.Add(_inner);
        Controls.Add(_placeholder);
        _inner.TextChanged += OnInnerTextChanged;
        _inner.GotFocus += OnInnerFocusChanged;
        _inner.LostFocus += OnInnerFocusChanged;
        _inner.KeyDown += OnInnerKeyDown;
        _inner.MouseEnter += OnAnyMouseEnter;
        _inner.MouseLeave += OnAnyMouseLeave;
        _placeholder.MouseEnter += OnAnyMouseEnter;
        _placeholder.MouseLeave += OnAnyMouseLeave;
        _placeholder.MouseDown += OnPlaceholderMouseDown;
        UpdatePlaceholder();
    }

    /// <summary>输入合法内容后按 Enter 时触发（不包含 Shift+Enter 等组合）。</summary>
    public event EventHandler? SubmitRequested;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string PlaceholderText
    {
        get => _placeholderAssigned ? _placeholder.Text : string.Empty;
        set
        {
            _placeholder.Text = value ?? string.Empty;
            _placeholderAssigned = !string.IsNullOrEmpty(value);
            UpdatePlaceholder();
            Invalidate();
        }
    }

    /// <summary>校验失败状态：边框使用危险色；高对比度下由系统文字色 + 外框提示。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Invalid
    {
        get => _invalid;
        set
        {
            if (_invalid == value)
            {
                return;
            }

            _invalid = value;
            Invalidate();
        }
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int MaxLength
    {
        get => _inner.MaxLength;
        set => _inner.MaxLength = value;
    }

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string Text
    {
        get => _inner.Text;
        set => _inner.Text = value ?? string.Empty;
    }

    /// <summary>
    /// 给内部真实 TextBox 设置 UIA 名称与说明（屏幕阅读器聚焦到编辑框时读取的是内部控件）。
    /// </summary>
    public void SetInputAccessibility(string name, string? description = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _inner.AccessibleName = name;
        _inner.AccessibleDescription = description ?? string.Empty;
        base.AccessibleName = name;
        base.AccessibleDescription = description ?? string.Empty;
    }

    public bool IsInputFocused => _inner.Focused;

    /// <summary>把键盘焦点移入内部 TextBox。</summary>
    public void FocusInput()
    {
        _inner.Focus();
    }

    public void SelectAllText()
    {
        _inner.SelectAll();
    }

    public ThemePalette Palette => _palette;

    public void ApplyTheme(ThemePalette palette, bool animationsEnabled)
    {
        ArgumentNullException.ThrowIfNull(palette);
        _palette = palette;
        BackColor = palette.Surface;
        _inner.BackColor = palette.InputBackground;
        _inner.ForeColor = palette.TextPrimary;
        _placeholder.BackColor = palette.InputBackground;
        _placeholder.ForeColor = palette.TextTertiary;
        Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        LayoutChildren();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutChildren();
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        UpdatePlaceholder();
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        OnAnyMouseEnter(this, EventArgs.Empty);
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        OnAnyMouseLeave(this, EventArgs.Empty);
        base.OnMouseLeave(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        _inner.Focus();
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
        var bounds = new RectangleF(0.5f, 0.5f, Math.Max(0f, width - 1f), Math.Max(0f, height - 1f));
        var highContrast = _palette.IsHighContrast;
        var enabled = Enabled;
        var focused = _inner.Focused;

        Color background;
        Color borderColor;
        float borderThickness;

        if (highContrast)
        {
            background = _palette.InputBackground;
            borderColor = _invalid ? _palette.Danger : _palette.InputBorder;
            borderThickness = Math.Max(2f, (focused ? 3f : 2f) * scale);
        }
        else
        {
            background = enabled ? _palette.InputBackground : _palette.SurfaceSecondary;
            borderColor = !enabled
                ? _palette.TextDisabled
                : _invalid
                    ? _palette.Danger
                    : focused
                        ? _palette.FocusRing
                        : _hover ? _palette.InputBorderHover : _palette.InputBorder;
            borderThickness = Math.Max(1f, (focused ? 1.7f : 1f) * scale);
        }

        var radius = highContrast ? 0f : UiDrawing.S(this, 5f);
        if (highContrast)
        {
            using var fill = new SolidBrush(background);
            g.FillRectangle(fill, new RectangleF(0f, 0f, width, height));
            UiDrawing.DrawSquareBorder(g, new RectangleF(0f, 0f, width, height), borderColor, borderThickness);
        }
        else
        {
            UiDrawing.FillRounded(g, bounds, radius, background);
            UiDrawing.DrawRounded(g, bounds, radius, borderColor, borderThickness);
        }

        if (highContrast && focused)
        {
            var ringInset = 3.2f * scale;
            using var ringPen = new Pen(_palette.FocusRing, Math.Max(1.5f, 1.5f * scale)) { DashStyle = DashStyle.Dot };
            g.DrawRectangle(ringPen, ringInset, ringInset, Math.Max(0f, width - (ringInset * 2f) - 1f), Math.Max(0f, height - (ringInset * 2f) - 1f));
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.TextChanged -= OnInnerTextChanged;
            _inner.GotFocus -= OnInnerFocusChanged;
            _inner.LostFocus -= OnInnerFocusChanged;
            _inner.KeyDown -= OnInnerKeyDown;
            if (_inner is InputTextBox inputTextBox)
            {
                inputTextBox.EnterPressed -= OnInnerEnterPressed;
            }

            _inner.MouseEnter -= OnAnyMouseEnter;
            _inner.MouseLeave -= OnAnyMouseLeave;
            _placeholder.MouseEnter -= OnAnyMouseEnter;
            _placeholder.MouseLeave -= OnAnyMouseLeave;
            _placeholder.MouseDown -= OnPlaceholderMouseDown;
        }

        base.Dispose(disposing);
    }

    private void LayoutChildren()
    {
        if (_inner is null || _placeholder is null)
        {
            return;
        }

        var scale = UiDrawing.Dpi(this) / 96f;
        var horizontal = (int)Math.Round(11f * scale);
        var innerHeight = _inner.PreferredHeight;
        if (innerHeight <= 0)
        {
            innerHeight = (int)Math.Ceiling(UiFonts.Body.GetHeight(UiDrawing.Dpi(this)));
        }

        var available = Math.Max(8, ClientSize.Height - (int)Math.Round(4f * scale));
        innerHeight = Math.Min(innerHeight, available);
        var x = horizontal;
        var y = Math.Max(0, (ClientSize.Height - innerHeight) / 2);
        var w = Math.Max(8, ClientSize.Width - (horizontal * 2));
        _inner.SetBounds(x, y, w, innerHeight);
        _placeholder.SetBounds(x, _inner.Top, w, innerHeight);
    }

    private void OnInnerTextChanged(object? sender, EventArgs e)
    {
        UpdatePlaceholder();
        OnTextChanged(EventArgs.Empty);
        Invalidate();
    }

    private void OnInnerFocusChanged(object? sender, EventArgs e)
    {
        UpdatePlaceholder();
        Invalidate();
    }

    private void OnInnerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter && e.Modifiers == Keys.None)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            OnInnerEnterPressed(this, EventArgs.Empty);
        }
    }

    private void OnInnerEnterPressed(object? sender, EventArgs e)
    {
        SubmitRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnPlaceholderMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            _inner.Focus();
        }
    }

    private void OnAnyMouseEnter(object? sender, EventArgs e)
    {
        if (!_hover)
        {
            _hover = true;
            Invalidate();
        }
    }

    private void OnAnyMouseLeave(object? sender, EventArgs e)
    {
        var pointer = PointToClient(Cursor.Position);
        var stillInside = ClientRectangle.Contains(pointer);
        if (_hover != stillInside)
        {
            _hover = stillInside;
            Invalidate();
        }
    }

    private void UpdatePlaceholder()
    {
        if (_placeholder is null)
        {
            return;
        }

        var show = Enabled && _placeholderAssigned && _inner.TextLength == 0 && !_inner.Focused;
        if (_placeholder.Visible != show)
        {
            _placeholder.Visible = show;
        }

        if (show)
        {
            _placeholder.BringToFront();
        }
    }

    /// <summary>
    /// 单行 TextBox 的 Enter 在消息预处理阶段会被当作对话框键，不一定进入 KeyDown；
    /// 这里重写 ProcessCmdKey，把无修饰键的 Enter 明确转成“提交”请求，避免误触宿主窗体的默认按钮。
    /// </summary>
    private sealed class InputTextBox : TextBox
    {
        public event EventHandler? EnterPressed;

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if ((keyData & Keys.KeyCode) == Keys.Enter && (keyData & Keys.Modifiers) == Keys.None)
            {
                EnterPressed?.Invoke(this, EventArgs.Empty);
                return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
