using System.Drawing;

namespace WindowCenter.App.UI;

/// <summary>当前生效的主题种类。高对比度优先于深/浅色。</summary>
public enum ThemeKind
{
    Light,
    Dark,
    HighContrast,
}

/// <summary>一次对比度检查的结果（名称、前景、背景、实际比值、最低要求）。</summary>
public sealed record ContrastAudit(string Name, Color Foreground, Color Background, double Ratio, double Required)
{
    public bool Passed => Ratio + 0.005d >= Required;
}

/// <summary>
/// 颜色角色稳定的语义调色板。Light / Dark 由系统强调色派生，保证白字或深色字在强调填充上对比度 ≥ 4.5；
/// HighContrast 全部取系统颜色（<see cref="SystemColors"/>），不自行配色。
/// 强调色填充使用 <see cref="Accent"/>（已按对比度校正），文字/图标用 <see cref="AccentText"/>。
/// </summary>
public sealed record ThemePalette
{
    /// <summary>拿不到系统强调色时的默认 Windows 蓝。</summary>
    public static Color DefaultAccent { get; } = Color.FromArgb(0, 120, 212);

    private const double TextContrastTarget = 4.6d;
    private const double UiContrastTarget = 3.1d;
    private static readonly Color Ink = Color.FromArgb(15, 15, 15);

    public ThemeKind Kind { get; init; } = ThemeKind.Light;

    public bool IsDark => Kind == ThemeKind.Dark;

    public bool IsHighContrast => Kind == ThemeKind.HighContrast;

    // —— 表面 ——
    /// <summary>无 Mica 时的窗口底色，也是系统标题栏回退底色。</summary>
    public Color WindowBackdrop { get; init; }

    /// <summary>卡片表面；卡片上的控件背景也用它，以便圆角边缘与卡片融为一体。</summary>
    public Color Surface { get; init; }

    public Color SurfaceSecondary { get; init; }

    public Color SurfaceHover { get; init; }

    public Color SurfacePressed { get; init; }

    public Color CardBorder { get; init; }

    public Color Divider { get; init; }

    // —— 文字 ——
    public Color TextPrimary { get; init; }

    public Color TextSecondary { get; init; }

    public Color TextTertiary { get; init; }

    public Color TextDisabled { get; init; }

    // —— 输入/控件 ——
    public Color InputBackground { get; init; }

    public Color InputBorder { get; init; }

    public Color InputBorderHover { get; init; }

    /// <summary>开关关闭态描边等需要 3:1 的控件边界色。</summary>
    public Color ControlBorder { get; init; }

    // —— 强调色 ——
    public Color Accent { get; init; }

    public Color AccentHover { get; init; }

    public Color AccentPressed { get; init; }

    /// <summary>强调填充上的前景（按钮文字、开关滑块）。</summary>
    public Color OnAccent { get; init; }

    /// <summary>表面上的强调色文字/图标/焦点环（对比度 ≥ 4.5）。</summary>
    public Color AccentText { get; init; }

    public Color AccentSoft { get; init; }

    public Color OnAccentSoft { get; init; }

    public Color FocusRing { get; init; }

    // —— 状态 ——
    /// <summary>表面上的危险/错误文字与错误输入框边框。</summary>
    public Color Danger { get; init; }

    public Color DangerFill { get; init; }

    public Color DangerFillHover { get; init; }

    public Color DangerFillPressed { get; init; }

    public Color OnDangerFill { get; init; }

    public Color DangerSoft { get; init; }

    public Color OnDangerSoft { get; init; }

    public Color Success { get; init; }

    public Color SuccessSoft { get; init; }

    public Color OnSuccessSoft { get; init; }

    public Color Warning { get; init; }

    public Color WarningSoft { get; init; }

    public Color OnWarningSoft { get; init; }

    /// <summary>静态对比度计算（WCAG 2.x 相对亮度）。</summary>
    public static double ContrastRatio(Color first, Color second) => ThemeColorMath.ContrastRatio(first, second);

    public static ThemePalette Create(ThemeKind kind, Color? systemAccent = null) => kind switch
    {
        ThemeKind.Dark => CreateDark(systemAccent),
        ThemeKind.HighContrast => CreateHighContrast(),
        _ => CreateLight(systemAccent),
    };

    /// <summary>浅色语义板；systemAccent 为空或无效时用默认蓝。</summary>
    public static ThemePalette CreateLight(Color? systemAccent = null)
    {
        var accent = BuildAccent(NormalizeAccent(systemAccent), dark: false, surface: Color.FromArgb(252, 252, 252), window: Color.FromArgb(243, 243, 243));
        return new ThemePalette
        {
            Kind = ThemeKind.Light,
            WindowBackdrop = Color.FromArgb(243, 243, 243),
            Surface = Color.FromArgb(252, 252, 252),
            SurfaceSecondary = Color.FromArgb(241, 241, 241),
            SurfaceHover = Color.FromArgb(237, 237, 237),
            SurfacePressed = Color.FromArgb(228, 228, 228),
            CardBorder = Color.FromArgb(224, 224, 224),
            Divider = Color.FromArgb(234, 234, 234),
            TextPrimary = Color.FromArgb(26, 26, 26),
            TextSecondary = Color.FromArgb(90, 90, 90),
            TextTertiary = Color.FromArgb(107, 107, 107),
            TextDisabled = Color.FromArgb(140, 140, 140),
            InputBackground = Color.FromArgb(255, 255, 255),
            InputBorder = Color.FromArgb(128, 128, 128),
            InputBorderHover = Color.FromArgb(90, 90, 90),
            ControlBorder = Color.FromArgb(128, 128, 128),
            Accent = accent.Fill,
            AccentHover = accent.Hover,
            AccentPressed = accent.Pressed,
            OnAccent = accent.OnAccent,
            AccentText = accent.Text,
            AccentSoft = accent.Soft,
            OnAccentSoft = accent.OnSoft,
            FocusRing = accent.Text,
            Danger = Color.FromArgb(179, 38, 30),
            DangerFill = Color.FromArgb(196, 43, 28),
            DangerFillHover = Color.FromArgb(166, 35, 22),
            DangerFillPressed = Color.FromArgb(142, 29, 18),
            OnDangerFill = Color.FromArgb(255, 255, 255),
            DangerSoft = Color.FromArgb(252, 232, 230),
            OnDangerSoft = Color.FromArgb(154, 27, 19),
            Success = Color.FromArgb(14, 107, 58),
            SuccessSoft = Color.FromArgb(228, 245, 234),
            OnSuccessSoft = Color.FromArgb(11, 90, 48),
            Warning = Color.FromArgb(138, 83, 0),
            WarningSoft = Color.FromArgb(255, 243, 214),
            OnWarningSoft = Color.FromArgb(107, 65, 0),
        };
    }

    /// <summary>深色语义板；systemAccent 为空或无效时用默认蓝。</summary>
    public static ThemePalette CreateDark(Color? systemAccent = null)
    {
        var accent = BuildAccent(NormalizeAccent(systemAccent), dark: true, surface: Color.FromArgb(43, 43, 43), window: Color.FromArgb(32, 32, 32));
        return new ThemePalette
        {
            Kind = ThemeKind.Dark,
            WindowBackdrop = Color.FromArgb(32, 32, 32),
            Surface = Color.FromArgb(43, 43, 43),
            SurfaceSecondary = Color.FromArgb(51, 51, 51),
            SurfaceHover = Color.FromArgb(58, 58, 58),
            SurfacePressed = Color.FromArgb(68, 68, 68),
            CardBorder = Color.FromArgb(64, 64, 64),
            Divider = Color.FromArgb(58, 58, 58),
            TextPrimary = Color.FromArgb(255, 255, 255),
            TextSecondary = Color.FromArgb(201, 201, 201),
            TextTertiary = Color.FromArgb(170, 170, 170),
            TextDisabled = Color.FromArgb(124, 124, 124),
            InputBackground = Color.FromArgb(31, 31, 31),
            InputBorder = Color.FromArgb(143, 143, 143),
            InputBorderHover = Color.FromArgb(197, 197, 197),
            ControlBorder = Color.FromArgb(154, 154, 154),
            Accent = accent.Fill,
            AccentHover = accent.Hover,
            AccentPressed = accent.Pressed,
            OnAccent = accent.OnAccent,
            AccentText = accent.Text,
            AccentSoft = accent.Soft,
            OnAccentSoft = accent.OnSoft,
            FocusRing = accent.Text,
            Danger = Color.FromArgb(255, 154, 154),
            DangerFill = Color.FromArgb(196, 43, 28),
            DangerFillHover = Color.FromArgb(166, 35, 22),
            DangerFillPressed = Color.FromArgb(142, 29, 18),
            OnDangerFill = Color.FromArgb(255, 255, 255),
            DangerSoft = Color.FromArgb(68, 32, 29),
            OnDangerSoft = Color.FromArgb(255, 180, 171),
            Success = Color.FromArgb(111, 211, 148),
            SuccessSoft = Color.FromArgb(22, 52, 31),
            OnSuccessSoft = Color.FromArgb(143, 227, 169),
            Warning = Color.FromArgb(240, 195, 106),
            WarningSoft = Color.FromArgb(61, 46, 18),
            OnWarningSoft = Color.FromArgb(255, 217, 138),
        };
    }

    /// <summary>
    /// 高对比度：所有正文都落在 Window 上并使用 WindowText；填充强调/危险态使用 Highlight + HighlightText。
    /// 不使用 GrayText 做正文（仅禁用态）。悬停/按下不改变底色，避免覆盖系统配色。
    /// </summary>
    public static ThemePalette CreateHighContrast()
    {
        var window = SystemColors.Window;
        var text = SystemColors.WindowText;
        return new ThemePalette
        {
            Kind = ThemeKind.HighContrast,
            WindowBackdrop = window,
            Surface = window,
            SurfaceSecondary = window,
            SurfaceHover = window,
            SurfacePressed = window,
            CardBorder = text,
            Divider = text,
            TextPrimary = text,
            TextSecondary = text,
            TextTertiary = text,
            TextDisabled = SystemColors.GrayText,
            InputBackground = window,
            InputBorder = text,
            InputBorderHover = text,
            ControlBorder = text,
            Accent = SystemColors.Highlight,
            AccentHover = SystemColors.Highlight,
            AccentPressed = SystemColors.Highlight,
            OnAccent = SystemColors.HighlightText,
            AccentText = text,
            AccentSoft = window,
            OnAccentSoft = text,
            FocusRing = SystemColors.Highlight,
            Danger = text,
            DangerFill = SystemColors.Highlight,
            DangerFillHover = SystemColors.Highlight,
            DangerFillPressed = SystemColors.Highlight,
            OnDangerFill = SystemColors.HighlightText,
            DangerSoft = window,
            OnDangerSoft = text,
            Success = text,
            SuccessSoft = window,
            OnSuccessSoft = text,
            Warning = text,
            WarningSoft = window,
            OnWarningSoft = text,
        };
    }

    /// <summary>
    /// 返回稳定的主要前景/背景对比度清单，供自检、测试或宿主诊断使用；正文目标 4.5:1，图形/边界 3:1。
    /// </summary>
    public IReadOnlyList<ContrastAudit> AuditContrasts()
    {
        var items = new List<ContrastAudit>
        {
            Check("主文字 / 卡片", TextPrimary, Surface, 4.5),
            Check("主文字 / 窗口背景", TextPrimary, WindowBackdrop, 4.5),
            Check("主文字 / 次表面", TextPrimary, SurfaceSecondary, 4.5),
            Check("主文字 / 悬停表面", TextPrimary, SurfaceHover, 4.5),
            Check("主文字 / 按下表面", TextPrimary, SurfacePressed, 4.5),
            Check("次文字 / 卡片", TextSecondary, Surface, 4.5),
            Check("次文字 / 窗口背景", TextSecondary, WindowBackdrop, 4.5),
            Check("次文字 / 次表面", TextSecondary, SurfaceSecondary, 4.5),
            Check("次文字 / 悬停表面", TextSecondary, SurfaceHover, 4.5),
            Check("次文字 / 按下表面", TextSecondary, SurfacePressed, 4.5),
            Check("弱文字 / 卡片", TextTertiary, Surface, 4.5),
            Check("弱文字 / 窗口背景", TextTertiary, WindowBackdrop, 4.5),
            Check("弱文字 / 输入背景", TextTertiary, InputBackground, 4.5),
            Check("输入文字 / 输入背景", TextPrimary, InputBackground, 4.5),
            Check("强调填充文字 / 强调填充", OnAccent, Accent, 4.5),
            Check("强调填充文字 / 悬停", OnAccent, AccentHover, 4.5),
            Check("强调填充文字 / 按下", OnAccent, AccentPressed, 4.5),
            Check("强调文字 / 卡片", AccentText, Surface, 4.5),
            Check("强调文字 / 窗口背景", AccentText, WindowBackdrop, 4.5),
            Check("强调文字 / 柔和强调底", OnAccentSoft, AccentSoft, 4.5),
            Check("危险文字 / 卡片", Danger, Surface, 4.5),
            Check("危险填充文字 / 危险填充", OnDangerFill, DangerFill, 4.5),
            Check("危险填充文字 / 危险悬停", OnDangerFill, DangerFillHover, 4.5),
            Check("危险填充文字 / 危险按下", OnDangerFill, DangerFillPressed, 4.5),
            Check("危险柔和文字 / 危险柔和底", OnDangerSoft, DangerSoft, 4.5),
            Check("成功文字 / 卡片", Success, Surface, 4.5),
            Check("成功柔和文字 / 成功柔和底", OnSuccessSoft, SuccessSoft, 4.5),
            Check("警告文字 / 卡片", Warning, Surface, 4.5),
            Check("警告柔和文字 / 警告柔和底", OnWarningSoft, WarningSoft, 4.5),
            Check("焦点环 / 卡片", FocusRing, Surface, 3.0),
            Check("焦点环 / 输入背景", FocusRing, InputBackground, 3.0),
            Check("焦点环 / 窗口背景", FocusRing, WindowBackdrop, 3.0),
            Check("输入边框 / 输入背景", InputBorder, InputBackground, 3.0),
            Check("输入悬停边框 / 输入背景", InputBorderHover, InputBackground, 3.0),
            Check("控件描边 / 卡片", ControlBorder, Surface, 3.0),
        };
        return items;
    }

    private static ContrastAudit Check(string name, Color foreground, Color background, double required) =>
        new(name, foreground, background, ThemeColorMath.ContrastRatio(foreground, background), required);

    private static Color NormalizeAccent(Color? accent)
    {
        if (accent is not { } value || value.A == 0)
        {
            return DefaultAccent;
        }

        // 纯黑/纯白不是合理的强调色（多半来自缺失的注册表值），回退默认蓝。
        if (value.R == value.G && value.G == value.B)
        {
            return DefaultAccent;
        }

        return Color.FromArgb(255, value.R, value.G, value.B);
    }

    private readonly record struct AccentSet(Color Fill, Color Hover, Color Pressed, Color OnAccent, Color Text, Color Soft, Color OnSoft);

    private static AccentSet BuildAccent(Color raw, bool dark, Color surface, Color window)
    {
        Color fill;
        Color onAccent;

        if (!dark)
        {
            if (ThemeColorMath.ContrastRatio(raw, Color.White) >= 2.4d)
            {
                onAccent = Color.White;
                fill = EnsureAccentFill(raw, onAccent, towardWhite: false);
            }
            else
            {
                onAccent = Ink;
                fill = EnsureAccentFill(raw, onAccent, towardWhite: true);
            }
        }
        else
        {
            // 深色主题沿用 Fluent 习惯：先把强调色提亮一些，再配深色前景，获得鲜亮但不刺眼的填充。
            var lifted = ThemeColorMath.Mix(raw, Color.White, 0.22d);
            if (ThemeColorMath.ContrastRatio(lifted, Ink) >= 2.4d)
            {
                onAccent = Ink;
                fill = EnsureAccentFill(lifted, onAccent, towardWhite: true);
            }
            else
            {
                onAccent = Color.White;
                fill = EnsureAccentFill(lifted, onAccent, towardWhite: true);
            }
        }

        var onAccentIsLight = ThemeColorMath.RelativeLuminance(onAccent) > 0.5d;
        var hover = onAccentIsLight ? ThemeColorMath.TowardBlack(fill, 0.08d) : ThemeColorMath.TowardWhite(fill, 0.10d);
        var pressed = onAccentIsLight ? ThemeColorMath.TowardBlack(fill, 0.16d) : ThemeColorMath.TowardWhite(fill, 0.20d);
        hover = ThemeColorMath.EnsureContrast(hover, onAccent, 4.6d, towardWhite: !onAccentIsLight);
        pressed = ThemeColorMath.EnsureContrast(pressed, onAccent, 4.6d, towardWhite: !onAccentIsLight);

        // 表面上的强调色文字：在卡片和窗口底色上都达到正文对比度。
        var text = ThemeColorMath.EnsureContrast(raw, surface, TextContrastTarget, towardWhite: dark);
        text = ThemeColorMath.EnsureContrast(text, window, TextContrastTarget, towardWhite: dark);

        var soft = dark ? ThemeColorMath.Mix(surface, fill, 0.22d) : ThemeColorMath.Mix(surface, fill, 0.12d);
        var onSoft = ThemeColorMath.EnsureContrast(text, soft, TextContrastTarget, towardWhite: dark);

        return new AccentSet(fill, hover, pressed, onAccent, text, soft, onSoft);
    }

    private static Color EnsureAccentFill(Color fill, Color onAccent, bool towardWhite)
    {
        // 朝白或朝黑移动会单调改变亮度，因此二分寻找满足 4.6:1 的最小调整量。
        if (ThemeColorMath.ContrastRatio(fill, onAccent) >= TextContrastTarget)
        {
            return fill;
        }

        var low = 0d;
        var high = 1d;
        for (var i = 0; i < 28; i++)
        {
            var middle = (low + high) / 2d;
            var candidate = towardWhite ? ThemeColorMath.TowardWhite(fill, middle) : ThemeColorMath.TowardBlack(fill, middle);
            if (ThemeColorMath.ContrastRatio(candidate, onAccent) >= TextContrastTarget)
            {
                high = middle;
            }
            else
            {
                low = middle;
            }
        }

        return towardWhite ? ThemeColorMath.TowardWhite(fill, high) : ThemeColorMath.TowardBlack(fill, high);
    }
}
