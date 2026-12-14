using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace WindowCenter.App.UI;

/// <summary>Fluent 按钮的语义样式。</summary>
public enum FluentButtonKind
{
    /// <summary>强调色填充，用于唯一主操作（完成）。</summary>
    Primary,

    /// <summary>次表面填充 + 细描边。</summary>
    Secondary,

    /// <summary>无底色，仅悬停/按下出现柔和背景。</summary>
    Ghost,

    /// <summary>危险色填充，用于确认型破坏操作。</summary>
    Danger,

    /// <summary>危险色文字 + 危险柔和悬停底，用于列表内的删除。</summary>
    DangerGhost,
}

/// <summary>
/// 自绘圆角按钮：继承 Button 以保留 IButtonControl（AcceptButton）、Space/Enter 触发、UIA Invoke、焦点与 Tab。
/// 全部状态（默认/悬停/按下/禁用/键盘焦点）由语义调色板绘制，支持高对比度直角 + 系统色。
/// </summary>
public sealed class FluentButton : Button, IThemedControl
{
    private ThemePalette _palette = ThemePalette.CreateLight();
    private FluentButtonKind _kind = FluentButtonKind.Secondary;
    private bool _hover;
    private bool _pressed;
    private bool _keyboardPressed;
    private bool _mouseInside;

    public FluentButton()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Opaque |
            ControlStyles.Selectable,
            true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        UseMnemonic = false;
        AutoSize = false;
        TabStop = true;
        Cursor = Cursors.Hand;
        Font = UiFonts.Button;
        BackColor = _palette.Surface;
        ForeColor = _palette.TextPrimary;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public FluentButtonKind Kind
    {
        get => _kind;
        set
        {
            if (_kind == value)
            {
                return;
            }

            _kind = value;
            Invalidate();
        }
    }

    public ThemePalette Palette => _palette;

    public bool AnimationsEnabled { get; private set; }

    public void ApplyTheme(ThemePalette palette, bool animationsEnabled)
    {
        ArgumentNullException.ThrowIfNull(palette);
        _palette = palette;
        AnimationsEnabled = animationsEnabled;
        BackColor = palette.Surface;
        ForeColor = palette.TextPrimary;
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _mouseInside = true;
        _hover = Enabled;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _mouseInside = false;
        _hover = false;
        _pressed = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs mevent)
    {
        if (mevent.Button == MouseButtons.Left)
        {
            _pressed = true;
            Invalidate();
        }

        base.OnMouseDown(mevent);
    }

    protected override void OnMouseUp(MouseEventArgs mevent)
    {
        _pressed = false;
        Invalidate();
        base.OnMouseUp(mevent);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        if (!Enabled)
        {
            _hover = false;
            _pressed = false;
            _keyboardPressed = false;
        }
        else
        {
            _hover = _mouseInside;
        }

        base.OnEnabledChanged(e);
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        _keyboardPressed = false;
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Enabled && e.KeyCode is Keys.Space or Keys.Enter)
        {
            _keyboardPressed = true;
            Invalidate();
        }

        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (_keyboardPressed)
        {
            _keyboardPressed = false;
            Invalidate();
        }

        base.OnKeyUp(e);
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Invalidate();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        _pressed = false;
        _hover = false;
        _keyboardPressed = false;
        base.OnHandleDestroyed(e);
    }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        var g = pevent.Graphics;
        g.Clear(_palette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var scale = UiDrawing.Dpi(this) / 96f;
        var highContrast = _palette.IsHighContrast;
        var enabled = Enabled;
        var pressed = enabled && (_pressed || _keyboardPressed);
        var hover = enabled && _hover && !pressed;
        var width = Math.Max(1, ClientSize.Width);
        var height = Math.Max(1, ClientSize.Height);
        var bounds = new RectangleF(0.5f, 0.5f, Math.Max(0f, width - 1f), Math.Max(0f, height - 1f));

        Color fill;
        Color fore;
        Color border;
        var drawBorder = false;
        var borderWidth = Math.Max(1f, 1f * scale);

        switch (_kind)
        {
            case FluentButtonKind.Primary:
                if (!enabled)
                {
                    fill = highContrast ? _palette.Surface : _palette.SurfaceSecondary;
                    fore = _palette.TextDisabled;
                    border = highContrast ? _palette.TextDisabled : _palette.CardBorder;
                    drawBorder = true;
                    borderWidth = highContrast ? 2f * scale : borderWidth;
                }
                else
                {
                    fill = pressed ? _palette.AccentPressed : hover ? _palette.AccentHover : _palette.Accent;
                    fore = _palette.OnAccent;
                    border = fill;
                }

                break;

            case FluentButtonKind.Danger:
                if (!enabled)
                {
                    fill = highContrast ? _palette.Surface : _palette.SurfaceSecondary;
                    fore = _palette.TextDisabled;
                    border = highContrast ? _palette.TextDisabled : _palette.CardBorder;
                    drawBorder = true;
                    borderWidth = highContrast ? 2f * scale : borderWidth;
                }
                else
                {
                    fill = pressed ? _palette.DangerFillPressed : hover ? _palette.DangerFillHover : _palette.DangerFill;
                    fore = _palette.OnDangerFill;
                    border = fill;
                }

                break;

            case FluentButtonKind.Ghost:
                fill = highContrast ? _palette.Surface : pressed ? _palette.SurfacePressed : hover ? _palette.SurfaceHover : _palette.Surface;
                fore = enabled ? _palette.TextPrimary : _palette.TextDisabled;
                border = enabled || highContrast ? _palette.TextPrimary : _palette.TextDisabled;
                drawBorder = highContrast || !enabled && highContrast;
                if (highContrast)
                {
                    drawBorder = true;
                    borderWidth = Math.Max(1f, (pressed ? 3.2f : hover ? 2.4f : 1f) * scale);
                    if (!enabled)
                    {
                        border = _palette.TextDisabled;
                    }
                }

                break;

            case FluentButtonKind.DangerGhost:
                if (highContrast)
                {
                    fill = _palette.Surface;
                    fore = enabled ? _palette.TextPrimary : _palette.TextDisabled;
                    border = enabled ? _palette.TextPrimary : _palette.TextDisabled;
                    drawBorder = true;
                    borderWidth = Math.Max(1f, (pressed ? 3.2f : hover ? 2.4f : 1f) * scale);
                }
                else
                {
                    fill = pressed
                        ? ThemeColorMath.Mix(_palette.DangerSoft, _palette.Danger, 0.10d)
                        : hover ? _palette.DangerSoft : _palette.Surface;
                    fore = enabled ? _palette.Danger : _palette.TextDisabled;
                    border = fill;
                }

                break;

            case FluentButtonKind.Secondary:
            default:
                if (highContrast)
                {
                    fill = _palette.Surface;
                    fore = enabled ? _palette.TextPrimary : _palette.TextDisabled;
                    border = enabled ? _palette.TextPrimary : _palette.TextDisabled;
                    drawBorder = true;
                    borderWidth = Math.Max(1f, (pressed ? 3.2f : hover ? 2.4f : 2f) * scale);
                }
                else
                {
                    fill = !enabled ? _palette.SurfaceSecondary : pressed ? _palette.SurfacePressed : hover ? _palette.SurfaceHover : _palette.SurfaceSecondary;
                    fore = enabled ? _palette.TextPrimary : _palette.TextDisabled;
                    border = _palette.CardBorder;
                    drawBorder = true;
                }

                break;
        }

        if (highContrast)
        {
            var squared = new RectangleF(0f, 0f, width, height);
            using (var fillBrush = new SolidBrush(fill))
            {
                g.FillRectangle(fillBrush, squared);
            }

            if (drawBorder)
            {
                UiDrawing.DrawSquareBorder(g, squared, border, borderWidth);
            }
        }
        else
        {
            var radius = UiDrawing.S(this, 6f);
            if (fill != _palette.Surface || _kind is FluentButtonKind.Ghost or FluentButtonKind.DangerGhost)
            {
                UiDrawing.FillRounded(g, bounds, radius, fill);
            }

            if (drawBorder)
            {
                UiDrawing.DrawRounded(g, bounds, radius, border, borderWidth);
            }
        }

        var horizontalPadding = 8f * scale;
        var textBounds = Rectangle.Round(new RectangleF(horizontalPadding, 0f, Math.Max(0f, width - (horizontalPadding * 2f)), height));
        if (!string.IsNullOrEmpty(Text))
        {
            TextRenderer.DrawText(
                g,
                Text,
                Font,
                textBounds,
                fore,
                TextFormatFlags.HorizontalCenter |
                TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix |
                TextFormatFlags.NoPadding |
                TextFormatFlags.SingleLine);
        }

        if (Focused && ShowFocusCues)
        {
            var ringColor = highContrast
                ? (_kind is FluentButtonKind.Primary or FluentButtonKind.Danger ? _palette.OnAccent : _palette.TextPrimary)
                : _kind switch
                {
                    FluentButtonKind.Primary => _palette.OnAccent,
                    FluentButtonKind.Danger => _palette.OnDangerFill,
                    FluentButtonKind.DangerGhost => _palette.Danger,
                    _ => _palette.FocusRing,
                };
            var ringThickness = Math.Max(1.5f, 1.8f * scale);
            var ringInset = 2.2f * scale;
            var ringRect = new RectangleF(ringInset, ringInset, Math.Max(0f, width - (ringInset * 2f)), Math.Max(0f, height - (ringInset * 2f)));
            using var ringPen = new Pen(ringColor, ringThickness);
            if (highContrast)
            {
                ringPen.DashStyle = DashStyle.Dot;
                g.DrawRectangle(ringPen, ringInset, ringInset, Math.Max(0f, width - (ringInset * 2f) - 1f), Math.Max(0f, height - (ringInset * 2f) - 1f));
            }
            else
            {
                using var ringPath = UiDrawing.CreateRoundedRectangle(ringRect, Math.Max(0f, UiDrawing.S(this, 6f) - ringInset));
                g.DrawPath(ringPen, ringPath);
            }
        }
    }
}
