using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WindowCenter.App.UI;

/// <summary>本 UI 目录内部使用的小型矢量图标；不依赖图标字体，Win10/11 都能画。</summary>
internal enum UiGlyph
{
    Center,
    Exclude,
    Startup,
    Check,
    Info,
    Warning,
    Error,
    Pick,
    Admin,
}

/// <summary>圆角路径、文字渲染与 DPI 逻辑单位转换的绘制助手。</summary>
internal static class UiDrawing
{
    public const TextFormatFlags SingleLine =
        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    public const TextFormatFlags SingleLineCenter =
        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    public const TextFormatFlags Wrap =
        TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    public static float Dpi(Control control) => control.DeviceDpi <= 0 ? 96f : control.DeviceDpi;

    public static float S(Control control, float logical) => logical * Dpi(control) / 96f;

    public static int Si(Control control, int logical) => (int)Math.Round(logical * Dpi(control) / 96f);

    public static GraphicsPath CreateRoundedRectangle(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        if (rect.Width <= 0f || rect.Height <= 0f)
        {
            return path;
        }

        var r = Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2f);
        if (r <= 0.05f)
        {
            path.AddRectangle(rect);
            return path;
        }

        var d = r * 2f;
        path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
        path.CloseFigure();
        return path;
    }

    public static void FillRounded(Graphics g, RectangleF bounds, float radius, Color color)
    {
        if (bounds.Width <= 0f || bounds.Height <= 0f)
        {
            return;
        }

        using var path = CreateRoundedRectangle(bounds, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    public static void DrawRounded(Graphics g, RectangleF bounds, float radius, Color color, float thickness = 1f)
    {
        if (bounds.Width <= 0f || bounds.Height <= 0f)
        {
            return;
        }

        var inset = thickness / 2f;
        var rect = new RectangleF(bounds.X + inset, bounds.Y + inset, bounds.Width - thickness, bounds.Height - thickness);
        using var path = CreateRoundedRectangle(rect, Math.Max(0f, radius - inset));
        using var pen = new Pen(color, thickness);
        g.DrawPath(pen, path);
    }

    /// <summary>方形描边（高对比度使用，不依赖圆角）。</summary>
    public static void DrawSquareBorder(Graphics g, RectangleF bounds, Color color, float thickness)
    {
        var inset = thickness / 2f;
        using var pen = new Pen(color, thickness);
        g.DrawRectangle(pen, bounds.X + inset, bounds.Y + inset, Math.Max(0f, bounds.Width - thickness), Math.Max(0f, bounds.Height - thickness));
    }

    public static Size MeasureText(string? text, Font font, int proposedWidth, TextFormatFlags flags)
    {
        var value = text ?? string.Empty;
        if (proposedWidth <= 0)
        {
            return TextRenderer.MeasureText(value, font, new Size(int.MaxValue, int.MaxValue), flags);
        }

        return TextRenderer.MeasureText(value, font, new Size(proposedWidth, int.MaxValue), flags);
    }

    /// <summary>在矩形内按指定标志绘制文字；颜色由调用方从 ThemePalette 给出。</summary>
    public static void DrawText(Graphics g, string? text, Font font, Color color, Rectangle bounds, TextFormatFlags flags = SingleLine)
    {
        if (string.IsNullOrEmpty(text) || bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        TextRenderer.DrawText(g, text, font, bounds, color, flags);
    }

    /// <summary>绘制 16 级以内可缩放的小图标；bounds 应为正方形区域。</summary>
    public static void DrawGlyph(Graphics g, UiGlyph glyph, RectangleF b, Color color, float strokeWidth)
    {
        var oldMode = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var x = b.X;
        var y = b.Y;
        var s = Math.Min(b.Width, b.Height);
        var stroke = Math.Max(1f, strokeWidth);
        using var pen = new Pen(color, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var brush = new SolidBrush(color);

        try
        {
            switch (glyph)
            {
                case UiGlyph.Center:
                    {
                        var inset = s * 0.16f;
                        var arm = s * 0.24f;
                        DrawBracket(x + inset, y + inset, arm, arm, 1, 1);
                        DrawBracket(x + s - inset, y + inset, arm, arm, -1, 1);
                        DrawBracket(x + inset, y + s - inset, arm, arm, 1, -1);
                        DrawBracket(x + s - inset, y + s - inset, arm, arm, -1, -1);
                        using var center = CreateRoundedRectangle(new RectangleF(x + (s * 0.36f), y + (s * 0.36f), s * 0.28f, s * 0.28f), s * 0.08f);
                        g.FillPath(brush, center);
                        break;
                    }

                case UiGlyph.Exclude:
                    {
                        var rect = new RectangleF(x + (s * 0.16f), y + (s * 0.16f), s * 0.68f, s * 0.68f);
                        g.DrawEllipse(pen, rect);
                        var offset = s * 0.17f;
                        g.DrawLine(pen, x + offset + (s * 0.06f), y + offset + (s * 0.06f), x + s - offset - (s * 0.06f), y + s - offset - (s * 0.06f));
                        break;
                    }

                case UiGlyph.Startup:
                    {
                        var rect = new RectangleF(x + (s * 0.17f), y + (s * 0.19f), s * 0.66f, s * 0.66f);
                        g.DrawArc(pen, rect, -58f, 296f);
                        g.DrawLine(pen, x + (s * 0.5f), y + (s * 0.08f), x + (s * 0.5f), y + (s * 0.46f));
                        break;
                    }

                case UiGlyph.Check:
                    {
                        g.DrawLines(pen, new[]
                        {
                            new PointF(x + (s * 0.22f), y + (s * 0.53f)),
                            new PointF(x + (s * 0.42f), y + (s * 0.72f)),
                            new PointF(x + (s * 0.79f), y + (s * 0.30f)),
                        });
                        break;
                    }

                case UiGlyph.Info:
                    {
                        var rect = new RectangleF(x + (s * 0.15f), y + (s * 0.15f), s * 0.70f, s * 0.70f);
                        g.DrawEllipse(pen, rect);
                        g.DrawLine(pen, x + (s * 0.5f), y + (s * 0.46f), x + (s * 0.5f), y + (s * 0.70f));
                        using var dot = new SolidBrush(color);
                        var d = stroke * 1.05f;
                        g.FillEllipse(dot, x + (s * 0.5f) - (d / 2f), y + (s * 0.29f) - (d / 2f), d, d);
                        break;
                    }

                case UiGlyph.Error:
                    {
                        var rect = new RectangleF(x + (s * 0.15f), y + (s * 0.15f), s * 0.70f, s * 0.70f);
                        g.DrawEllipse(pen, rect);
                        g.DrawLine(pen, x + (s * 0.5f), y + (s * 0.30f), x + (s * 0.5f), y + (s * 0.55f));
                        var d = stroke * 1.05f;
                        g.FillEllipse(brush, x + (s * 0.5f) - (d / 2f), y + (s * 0.70f) - (d / 2f), d, d);
                        break;
                    }

                case UiGlyph.Warning:
                    {
                        g.DrawLines(pen, new[]
                        {
                            new PointF(x + (s * 0.5f), y + (s * 0.14f)),
                            new PointF(x + (s * 0.90f), y + (s * 0.82f)),
                            new PointF(x + (s * 0.10f), y + (s * 0.82f)),
                            new PointF(x + (s * 0.5f), y + (s * 0.14f)),
                        });
                        g.DrawLine(pen, x + (s * 0.5f), y + (s * 0.38f), x + (s * 0.5f), y + (s * 0.58f));
                        var d = stroke * 1.05f;
                        g.FillEllipse(brush, x + (s * 0.5f) - (d / 2f), y + (s * 0.70f) - (d / 2f), d, d);
                        break;
                    }

                case UiGlyph.Pick:
                    {
                        var circle = new RectangleF(x + (s * 0.22f), y + (s * 0.22f), s * 0.56f, s * 0.56f);
                        g.DrawEllipse(pen, circle);
                        g.DrawLine(pen, x + (s * 0.5f), y + (s * 0.05f), x + (s * 0.5f), y + (s * 0.22f));
                        g.DrawLine(pen, x + (s * 0.5f), y + (s * 0.78f), x + (s * 0.5f), y + (s * 0.95f));
                        g.DrawLine(pen, x + (s * 0.05f), y + (s * 0.5f), x + (s * 0.22f), y + (s * 0.5f));
                        g.DrawLine(pen, x + (s * 0.78f), y + (s * 0.5f), x + (s * 0.95f), y + (s * 0.5f));
                        break;
                    }

                case UiGlyph.Admin:
                    {
                        g.DrawLines(pen, new[]
                        {
                            new PointF(x + (s * 0.5f), y + (s * 0.09f)),
                            new PointF(x + (s * 0.84f), y + (s * 0.22f)),
                            new PointF(x + (s * 0.82f), y + (s * 0.52f)),
                            new PointF(x + (s * 0.72f), y + (s * 0.72f)),
                            new PointF(x + (s * 0.5f), y + (s * 0.93f)),
                            new PointF(x + (s * 0.28f), y + (s * 0.72f)),
                            new PointF(x + (s * 0.18f), y + (s * 0.52f)),
                            new PointF(x + (s * 0.16f), y + (s * 0.22f)),
                            new PointF(x + (s * 0.5f), y + (s * 0.09f)),
                        });
                        break;
                    }
            }
        }
        finally
        {
            g.SmoothingMode = oldMode;
        }

        void DrawBracket(float cornerX, float cornerY, float armX, float armY, int dirX, int dirY)
        {
            g.DrawLines(pen, new[]
            {
                new PointF(cornerX + (armX * dirX), cornerY),
                new PointF(cornerX, cornerY),
                new PointF(cornerX, cornerY + (armY * dirY)),
            });
        }
    }

    public static void DrawGlyph(Graphics g, UiGlyph glyph, RectangleF bounds, Color color)
    {
        DrawGlyph(g, glyph, bounds, color, Math.Max(1.4f, bounds.Width / 11f));
    }
}

/// <summary>
/// 进程级字体缓存。字号用 Point，GDI/GDI+ 会按实际 DPI 自动缩放；Font 不可变，静态缓存不持有窗口或事件引用。
/// </summary>
internal static class UiFonts
{
    private static readonly string PrimaryFamily = ResolveFamily("Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI");
    private static readonly string LatinFamily = ResolveFamily("Segoe UI", "Microsoft YaHei UI");

    public static Font Title { get; } = new(PrimaryFamily, 19f, FontStyle.Bold, GraphicsUnit.Point);

    public static Font CardTitle { get; } = new(PrimaryFamily, 11f, FontStyle.Bold, GraphicsUnit.Point);

    public static Font RowTitle { get; } = new(PrimaryFamily, 10.5f, FontStyle.Regular, GraphicsUnit.Point);

    public static Font Body { get; } = new(PrimaryFamily, 9.75f, FontStyle.Regular, GraphicsUnit.Point);

    public static Font BodyStrong { get; } = new(PrimaryFamily, 9.75f, FontStyle.Bold, GraphicsUnit.Point);

    public static Font Caption { get; } = new(PrimaryFamily, 9f, FontStyle.Regular, GraphicsUnit.Point);

    public static Font Small { get; } = new(PrimaryFamily, 8.75f, FontStyle.Regular, GraphicsUnit.Point);

    public static Font Button { get; } = new(PrimaryFamily, 9.5f, FontStyle.Regular, GraphicsUnit.Point);

    public static Font ButtonStrong { get; } = new(PrimaryFamily, 9.75f, FontStyle.Bold, GraphicsUnit.Point);

    public static Font Key { get; } = new(LatinFamily, 10f, FontStyle.Bold, GraphicsUnit.Point);

    public static Font Badge { get; } = new(PrimaryFamily, 9f, FontStyle.Regular, GraphicsUnit.Point);

    public static Font Subtitle { get; } = new(PrimaryFamily, 9.75f, FontStyle.Regular, GraphicsUnit.Point);

    private static string ResolveFamily(params string[] candidates)
    {
        foreach (var candidate in candidates)
        {
            try
            {
                using var family = new FontFamily(candidate);
                if (!string.IsNullOrEmpty(family.Name))
                {
                    return family.Name;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or ExternalException)
            {
                // 尝试下一个候选字体。
            }
        }

        return SystemFonts.MessageBoxFont?.FontFamily.Name ?? FontFamily.GenericSansSerif.Name;
    }
}
