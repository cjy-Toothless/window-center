using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace WindowCenter.App.UI;

/// <summary>
/// 内联反馈条：显示宿主后台失败、启动恢复警告或设置应用失败等可读消息，替代系统消息框。
/// 文字自动换行、高度由窗体按推荐值调整；高对比度下使用系统颜色并以图标区分语义。
/// </summary>
public sealed class FeedbackBanner : Control, IThemedControl
{
    private ThemePalette _palette = ThemePalette.CreateLight();
    private string? _message;
    private FeedbackTone _tone = FeedbackTone.Warning;

    public FeedbackBanner()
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
        AccessibleRole = AccessibleRole.StaticText;
        AccessibleName = string.Empty;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? Message
    {
        get => _message;
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (_message == normalized)
            {
                return;
            }

            _message = normalized;
            AccessibleName = normalized ?? string.Empty;
            Invalidate();
        }
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public FeedbackTone Tone
    {
        get => _tone;
        set
        {
            if (_tone == value)
            {
                return;
            }

            _tone = value;
            Invalidate();
        }
    }

    public ThemePalette Palette => _palette;

    public void ApplyTheme(ThemePalette palette, bool animationsEnabled)
    {
        ArgumentNullException.ThrowIfNull(palette);
        _palette = palette;
        BackColor = palette.Surface;
        Invalidate();
    }

    /// <summary>给定控件宽度，返回容纳当前消息（自动换行）所需的像素高度，最小 34 逻辑像素。</summary>
    public int MeasurePreferredHeight(int width)
    {
        var scale = UiDrawing.Dpi(this) / 96f;
        var minHeight = (int)Math.Ceiling(34f * scale);
        if (string.IsNullOrEmpty(_message))
        {
            return minHeight;
        }

        var iconSize = 15f * scale;
        var textLeft = (10f * scale) + iconSize + (7f * scale);
        var textWidth = Math.Max(40, width - (int)Math.Round(textLeft) - (int)Math.Round(10f * scale));
        var measured = TextRenderer.MeasureText(
            _message,
            UiFonts.Caption,
            new Size(textWidth, int.MaxValue),
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        return Math.Max(minHeight, measured.Height + (int)Math.Round(16f * scale));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_palette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        if (string.IsNullOrEmpty(_message))
        {
            return;
        }

        var scale = UiDrawing.Dpi(this) / 96f;
        var width = Math.Max(1, ClientSize.Width);
        var height = Math.Max(1, ClientSize.Height);
        var highContrast = _palette.IsHighContrast;
        var rect = new RectangleF(0.5f, 0.5f, Math.Max(0f, width - 1f), Math.Max(0f, height - 1f));

        Color background;
        Color foreground;
        UiGlyph glyph;

        if (highContrast)
        {
            background = _palette.WindowBackdrop;
            foreground = _palette.TextPrimary;
            glyph = GlyphFor(_tone);
        }
        else
        {
            (background, foreground, glyph) = _tone switch
            {
                FeedbackTone.Error => (_palette.DangerSoft, _palette.OnDangerSoft, UiGlyph.Error),
                FeedbackTone.Warning => (_palette.WarningSoft, _palette.OnWarningSoft, UiGlyph.Warning),
                FeedbackTone.Success => (_palette.SuccessSoft, _palette.OnSuccessSoft, UiGlyph.Check),
                _ => (_palette.SurfaceSecondary, _palette.TextPrimary, UiGlyph.Info),
            };
        }

        if (highContrast)
        {
            using (var fill = new SolidBrush(background))
            {
                g.FillRectangle(fill, new RectangleF(0f, 0f, width, height));
            }

            UiDrawing.DrawSquareBorder(g, new RectangleF(0f, 0f, width, height), _palette.TextPrimary, Math.Max(1.5f, 1.5f * scale));
        }
        else
        {
            var radius = UiDrawing.S(this, 5f);
            UiDrawing.FillRounded(g, rect, radius, background);
            UiDrawing.DrawRounded(g, rect, radius, ThemeColorMath.Mix(background, foreground, 0.22d), Math.Max(1f, 1f * scale));
        }

        var iconSize = 15f * scale;
        var iconLeft = 10f * scale;
        var iconTop = Math.Max(8f * scale, (height - iconSize) / 2f);
        UiDrawing.DrawGlyph(g, glyph, new RectangleF(iconLeft, iconTop, iconSize, iconSize), foreground, Math.Max(1.3f, 1.4f * scale));

        var textLeft = iconLeft + iconSize + (7f * scale);
        var textRect = Rectangle.Round(new RectangleF(textLeft, 8f * scale, Math.Max(0f, width - textLeft - (10f * scale)), Math.Max(0f, height - (16f * scale))));
        TextRenderer.DrawText(
            g,
            _message,
            UiFonts.Caption,
            textRect,
            foreground,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
    }

    private static UiGlyph GlyphFor(FeedbackTone tone) => tone switch
    {
        FeedbackTone.Error => UiGlyph.Error,
        FeedbackTone.Warning => UiGlyph.Warning,
        FeedbackTone.Success => UiGlyph.Check,
        _ => UiGlyph.Info,
    };
}
