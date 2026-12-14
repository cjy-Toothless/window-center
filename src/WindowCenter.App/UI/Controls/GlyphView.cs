using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace WindowCenter.App.UI;

/// <summary>卡片标题前的小型强调色矢量图标（无交互、无 Tab 停靠）。</summary>
internal sealed class GlyphView : Control, IThemedControl
{
    private ThemePalette _palette = ThemePalette.CreateLight();

    public GlyphView()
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
        AccessibleRole = AccessibleRole.Graphic;
        AccessibleName = string.Empty;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public UiGlyph Glyph { get; set; } = UiGlyph.Center;

    public void ApplyTheme(ThemePalette palette, bool animationsEnabled)
    {
        ArgumentNullException.ThrowIfNull(palette);
        _palette = palette;
        BackColor = palette.Surface;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_palette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var size = Math.Min(ClientSize.Width, ClientSize.Height);
        if (size <= 0)
        {
            return;
        }

        var rect = new RectangleF((ClientSize.Width - size) / 2f, (ClientSize.Height - size) / 2f, size, size);
        var color = _palette.IsHighContrast ? _palette.TextPrimary : _palette.AccentText;
        var stroke = Math.Max(1.4f, UiDrawing.Dpi(this) / 96f * 1.75f);
        UiDrawing.DrawGlyph(g, Glyph, rect, color, stroke);
    }
}
