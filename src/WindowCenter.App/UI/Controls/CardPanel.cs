using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace WindowCenter.App.UI;

/// <summary>
/// 圆角卡片表面：自绘圆角、1px 描边与抗锯齿边缘，双缓冲避免闪烁。
/// 子控件与卡片使用同一 Surface 色；卡片圆角外填充 WindowBackdrop。
/// 高对比度时绘制直角 + 2px 系统色边框。
/// </summary>
public sealed class CardPanel : Panel, IThemedControl
{
    private ThemePalette _palette = ThemePalette.CreateLight();

    public CardPanel()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Opaque,
            true);
        TabStop = false;
        BackColor = _palette.WindowBackdrop;
    }

    /// <summary>圆角半径（逻辑像素，默认 8）。高对比度下忽略并绘制直角。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public float CornerRadius { get; set; } = 8f;

    public ThemePalette Palette => _palette;

    public void ApplyTheme(ThemePalette palette, bool animationsEnabled)
    {
        ArgumentNullException.ThrowIfNull(palette);
        _palette = palette;
        BackColor = palette.WindowBackdrop;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var highContrast = _palette.IsHighContrast;
        g.Clear(_palette.WindowBackdrop);
        var bounds = new RectangleF(0.5f, 0.5f, Math.Max(0, ClientSize.Width - 1f), Math.Max(0, ClientSize.Height - 1f));

        if (highContrast)
        {
            using var fill = new SolidBrush(_palette.Surface);
            g.FillRectangle(fill, bounds);
            UiDrawing.DrawSquareBorder(g, new RectangleF(0, 0, ClientSize.Width, ClientSize.Height), _palette.CardBorder, UiDrawing.S(this, 2f));
            return;
        }

        var radius = UiDrawing.S(this, CornerRadius);
        using (var path = UiDrawing.CreateRoundedRectangle(bounds, radius))
        using (var fill = new SolidBrush(_palette.Surface))
        {
            g.FillPath(fill, path);
        }

        var borderThickness = Math.Max(1f, UiDrawing.S(this, 1f));
        UiDrawing.DrawRounded(g, bounds, radius, _palette.CardBorder, borderThickness);
    }
}
