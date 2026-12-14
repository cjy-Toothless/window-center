using System.Drawing;

namespace WindowCenter.App.UI;

/// <summary>颜色混合、相对亮度与 WCAG 2.x 对比度计算。仅用于派生主题色与自检。</summary>
internal static class ThemeColorMath
{
    /// <summary>按 sRGB 通道线性混合两个不透明颜色；weightB=1 返回 b。</summary>
    public static Color Mix(Color a, Color b, double weightB)
    {
        var t = Math.Clamp(weightB, 0d, 1d);
        return Color.FromArgb(
            255,
            (int)Math.Round(a.R + ((b.R - a.R) * t)),
            (int)Math.Round(a.G + ((b.G - a.G) * t)),
            (int)Math.Round(a.B + ((b.B - a.B) * t)));
    }

    public static Color TowardBlack(Color color, double amount) => Mix(color, Color.Black, amount);

    public static Color TowardWhite(Color color, double amount) => Mix(color, Color.White, amount);

    public static double RelativeLuminance(Color color)
    {
        static double Linear(byte channel)
        {
            var value = channel / 255d;
            return value <= 0.04045d ? value / 12.92d : Math.Pow((value + 0.055d) / 1.055d, 2.4d);
        }

        return (0.2126d * Linear(color.R)) + (0.7152d * Linear(color.G)) + (0.0722d * Linear(color.B));
    }

    /// <summary>WCAG 对比度，范围 1..21。</summary>
    public static double ContrastRatio(Color first, Color second)
    {
        var a = RelativeLuminance(first);
        var b = RelativeLuminance(second);
        var lighter = Math.Max(a, b);
        var darker = Math.Min(a, b);
        return (lighter + 0.05d) / (darker + 0.05d);
    }

    /// <summary>固定背景色，把前景色朝黑或朝白渐变，直到达到目标对比度（搜索不到时返回极端色）。</summary>
    public static Color EnsureContrast(Color color, Color background, double target, bool towardWhite)
    {
        if (ContrastRatio(color, background) >= target)
        {
            return color;
        }

        var low = 0d;
        var high = 1d;
        for (var i = 0; i < 28; i++)
        {
            var middle = (low + high) / 2d;
            var candidate = towardWhite ? TowardWhite(color, middle) : TowardBlack(color, middle);
            if (ContrastRatio(candidate, background) >= target)
            {
                high = middle;
            }
            else
            {
                low = middle;
            }
        }

        return towardWhite ? TowardWhite(color, high) : TowardBlack(color, high);
    }

    public static Color WithAlpha(Color color, int alpha) =>
        Color.FromArgb(Math.Clamp(alpha, 0, 255), color.R, color.G, color.B);

    public static uint ToColorRef(Color color) =>
        (uint)(color.R | (color.G << 8) | (color.B << 16));
}
