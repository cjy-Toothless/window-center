using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace WindowCenter.App.UI;

/// <summary>
/// 主题感知的托盘菜单渲染器：表面、悬停底、文字、勾选、分隔线均取 <see cref="ThemePalette"/>；
/// 高对比度时选中项使用系统 Highlight / HighlightText，普通项使用 Window / WindowText。
/// 宿主在主题切换后更新 <see cref="Palette"/>（或调用 <see cref="ThemeMenuFactory.ApplyTheme"/>）即可。
/// </summary>
public sealed class ThemeMenuRenderer : ToolStripProfessionalRenderer
{
    private readonly ThemePaletteColorTable _colorTable;
    private ThemePalette _palette;

    public ThemeMenuRenderer(ThemePalette palette)
        : this(new ThemePaletteColorTable(palette ?? throw new ArgumentNullException(nameof(palette))))
    {
    }

    private ThemeMenuRenderer(ThemePaletteColorTable colorTable)
        : base(colorTable)
    {
        _colorTable = colorTable;
        _palette = colorTable.Palette;
        RoundedEdges = false;
    }

    public ThemePalette Palette
    {
        get => _palette;
        set
        {
            _palette = value ?? throw new ArgumentNullException(nameof(value));
            _colorTable.Palette = _palette;
        }
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.None;
        using var fill = new SolidBrush(_palette.Surface);
        g.FillRectangle(fill, new Rectangle(0, 0, e.ToolStrip.Width, e.ToolStrip.Height));
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
    {
        // 不绘制默认的浅色渐变边栏：勾选区域与菜单使用同一表面色，深色/浅色都一致。
        using var brush = new SolidBrush(_palette.Surface);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        var g = e.Graphics;
        var width = e.ToolStrip.Width;
        var height = e.ToolStrip.Height;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var thickness = _palette.IsHighContrast ? 2f : 1f;
        var isDropDown = e.ToolStrip is ToolStripDropDown;
        if (isDropDown)
        {
            using var pen = new Pen(_palette.CardBorder, thickness);
            var inset = thickness / 2f;
            g.DrawRectangle(pen, inset, inset, Math.Max(0f, width - thickness), Math.Max(0f, height - thickness));
        }
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        var item = e.Item;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var selected = item.Selected && item.Enabled;
        var scale = item.Owner is { } owner ? UiDrawing.Dpi(owner) / 96f : 1f;
        var bounds = new RectangleF(item.Bounds.X + (2f * scale), item.Bounds.Y + (1f * scale), Math.Max(0f, item.Bounds.Width - (4f * scale)), Math.Max(0f, item.Bounds.Height - (2f * scale)));

        if (!selected)
        {
            return;
        }

        if (_palette.IsHighContrast)
        {
            using var fill = new SolidBrush(_palette.Accent);
            g.FillRectangle(fill, new RectangleF(item.Bounds.X, item.Bounds.Y, item.Bounds.Width, item.Bounds.Height));
            return;
        }

        var radius = 4f * scale;
        UiDrawing.FillRounded(g, bounds, radius, _palette.SurfaceHover);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        var item = e.Item;
        Color color;
        if (!item.Enabled)
        {
            color = _palette.IsHighContrast ? SystemColors.GrayText : _palette.TextDisabled;
        }
        else if (_palette.IsHighContrast)
        {
            color = item.Selected ? _palette.OnAccent : _palette.TextPrimary;
        }
        else
        {
            color = _palette.TextPrimary;
        }

        e.TextColor = color;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var item = e.Item;
        var scale = item.Owner is { } owner ? UiDrawing.Dpi(owner) / 96f : 1f;

        var selected = item.Selected && item.Enabled;
        Color color;
        if (!item.Enabled)
        {
            color = _palette.IsHighContrast ? SystemColors.GrayText : _palette.TextDisabled;
        }
        else if (_palette.IsHighContrast)
        {
            color = selected ? _palette.OnAccent : _palette.TextPrimary;
        }
        else
        {
            color = selected ? _palette.TextPrimary : _palette.AccentText;
        }

        var size = 14f * scale;
        var centerX = e.ImageRectangle.Width > 0 ? e.ImageRectangle.X + (e.ImageRectangle.Width / 2f) : item.Bounds.X + (12f * scale);
        var centerY = e.ImageRectangle.Height > 0 ? e.ImageRectangle.Y + (e.ImageRectangle.Height / 2f) : item.Bounds.Y + (item.Bounds.Height / 2f);
        var glyphRect = new RectangleF(centerX - (size / 2f), centerY - (size / 2f), size, size);
        UiDrawing.DrawGlyph(g, UiGlyph.Check, glyphRect, color, Math.Max(1.5f, 1.7f * scale));
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        var g = e.Graphics;
        var scale = e.Item.Owner is { } owner ? UiDrawing.Dpi(owner) / 96f : 1f;
        var y = e.Item.Bounds.Top + (e.Item.Bounds.Height / 2f);
        var x1 = e.Item.Bounds.Left + (10f * scale);
        var x2 = e.Item.Bounds.Right - (10f * scale);
        using var pen = new Pen(_palette.IsHighContrast ? _palette.CardBorder : _palette.Divider, Math.Max(1f, 1f * scale));
        g.DrawLine(pen, x1, y, x2, y);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        if (e.Item is not null)
        {
            e.ArrowColor = e.Item.Enabled ? e.ArrowColor : _palette.TextDisabled;
        }

        base.OnRenderArrow(e);
    }

    private sealed class ThemePaletteColorTable : ProfessionalColorTable
    {
        private ThemePalette _palette;

        public ThemePaletteColorTable(ThemePalette palette)
        {
            _palette = palette;
        }

        public ThemePalette Palette
        {
            get => _palette;
            set => _palette = value ?? throw new ArgumentNullException(nameof(value));
        }

        public override Color ToolStripDropDownBackground => _palette.Surface;
        public override Color MenuBorder => _palette.CardBorder;
        public override Color MenuItemBorder => _palette.SurfaceHover;
        public override Color MenuItemSelected => _palette.SurfaceHover;
        public override Color MenuItemSelectedGradientBegin => _palette.SurfaceHover;
        public override Color MenuItemSelectedGradientEnd => _palette.SurfaceHover;
        public override Color MenuItemPressedGradientBegin => _palette.SurfacePressed;
        public override Color MenuItemPressedGradientEnd => _palette.SurfacePressed;
        public override Color MenuItemPressedGradientMiddle => _palette.SurfacePressed;
        public override Color ImageMarginGradientBegin => _palette.Surface;
        public override Color ImageMarginGradientMiddle => _palette.Surface;
        public override Color ImageMarginGradientEnd => _palette.Surface;
        public override Color SeparatorDark => _palette.Divider;
        public override Color SeparatorLight => _palette.Divider;
        public override Color MenuStripGradientBegin => _palette.Surface;
        public override Color MenuStripGradientEnd => _palette.Surface;
        public override Color ToolStripBorder => _palette.CardBorder;
        public override Color ToolStripGradientBegin => _palette.Surface;
        public override Color ToolStripGradientMiddle => _palette.Surface;
        public override Color ToolStripGradientEnd => _palette.Surface;
    }
}

/// <summary>
/// 创建主题一致的 <see cref="ContextMenuStrip"/> 与菜单项。宿主负责绑定命令和切换项状态；
/// 主题变化时调用 <see cref="ApplyTheme(ContextMenuStrip, ThemePalette)"/>。
/// </summary>
public static class ThemeMenuFactory
{
    public static ThemeMenuRenderer CreateRenderer(ThemePalette palette)
    {
        ArgumentNullException.ThrowIfNull(palette);
        return new ThemeMenuRenderer(palette);
    }

    /// <summary>创建已换肤的空托盘菜单；建议宿主把它赋给 NotifyIcon.ContextMenuStrip。</summary>
    public static ContextMenuStrip CreateMenu(ThemePalette palette, string accessibleName = "窗口居中托盘菜单")
    {
        ArgumentNullException.ThrowIfNull(palette);
        var menu = new ContextMenuStrip
        {
            BackColor = palette.Surface,
            ForeColor = palette.TextPrimary,
            Font = UiFonts.Body,
            ShowImageMargin = false,
            ShowCheckMargin = true,
            DropShadowEnabled = true,
            Padding = new Padding(4, 4, 4, 4),
            AutoSize = true,
            AccessibleName = string.IsNullOrWhiteSpace(accessibleName) ? "窗口居中托盘菜单" : accessibleName,
        };
        // 顺序很重要：RenderMode 必须在 Renderer 之前设置，否则 Professional 会把自定义渲染器重置成默认浅色渲染器。
        menu.RenderMode = ToolStripRenderMode.Professional;
        menu.Renderer = CreateRenderer(palette);
        return menu;
    }

    /// <summary>创建普通命令项，例如“居中当前窗口”“设置…”“退出”。</summary>
    public static ToolStripMenuItem CreateItem(ThemePalette palette, string text, EventHandler? onClick = null)
    {
        ArgumentNullException.ThrowIfNull(palette);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var item = new ToolStripMenuItem(text)
        {
            ForeColor = palette.TextPrimary,
            BackColor = palette.Surface,
        };
        if (onClick is not null)
        {
            item.Click += onClick;
        }

        return item;
    }

    /// <summary>创建带勾选状态的切换项，例如“自动居中”。勾选仍由宿主在 Click 中更新 item.Checked。</summary>
    public static ToolStripMenuItem CreateToggleItem(ThemePalette palette, string text, bool isChecked, EventHandler? onClick = null)
    {
        var item = CreateItem(palette, text, onClick);
        item.Checked = isChecked;
        item.CheckOnClick = false;
        return item;
    }

    public static ToolStripSeparator CreateSeparator() => new();

    /// <summary>主题切换后刷新菜单、渲染器与一级菜单项的配色。</summary>
    public static void ApplyTheme(ContextMenuStrip menu, ThemePalette palette)
    {
        ArgumentNullException.ThrowIfNull(menu);
        ArgumentNullException.ThrowIfNull(palette);

        // RenderMode 的 setter 可能重建默认渲染器：仅在不是 Professional 时设置，并且始终在其后确保自定义渲染器生效。
        if (menu.RenderMode != ToolStripRenderMode.Professional)
        {
            menu.RenderMode = ToolStripRenderMode.Professional;
        }

        if (menu.Renderer is ThemeMenuRenderer renderer)
        {
            renderer.Palette = palette;
        }
        else
        {
            menu.Renderer = CreateRenderer(palette);
        }

        menu.BackColor = palette.Surface;
        menu.ForeColor = palette.TextPrimary;
        menu.Font = UiFonts.Body;

        foreach (ToolStripItem item in menu.Items)
        {
            ApplyItemColors(item, palette);
        }

        menu.Invalidate(true);
    }

    private static void ApplyItemColors(ToolStripItem item, ThemePalette palette)
    {
        item.ForeColor = palette.TextPrimary;
        item.BackColor = palette.Surface;
        if (item is ToolStripDropDownItem dropDown)
        {
            dropDown.DropDown.BackColor = palette.Surface;
            dropDown.DropDown.ForeColor = palette.TextPrimary;
            if (dropDown.DropDown.Renderer is ThemeMenuRenderer nested)
            {
                nested.Palette = palette;
            }
            else
            {
                dropDown.DropDown.Renderer = CreateRenderer(palette);
            }

            foreach (ToolStripItem child in dropDown.DropDownItems)
            {
                ApplyItemColors(child, palette);
            }
        }
    }
}
