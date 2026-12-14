using System.Windows.Forms;

namespace WindowCenter.App.UI;

/// <summary>可由宿主或父容器统一换肤的自定义控件。</summary>
public interface IThemedControl
{
    /// <summary>应用新的语义调色板与动画偏好；animationsEnabled=false 时立即停用/跳过动效。</summary>
    void ApplyTheme(ThemePalette palette, bool animationsEnabled);
}

/// <summary>把主题递归分发给控件树；普通 Label/Panel 由窗体自身按字段更新颜色。</summary>
internal static class ThemePropagation
{
    public static void Apply(Control parent, ThemePalette palette, bool animationsEnabled)
    {
        foreach (Control child in parent.Controls)
        {
            if (child is IThemedControl themed)
            {
                themed.ApplyTheme(palette, animationsEnabled);
            }

            if (child.HasChildren)
            {
                Apply(child, palette, animationsEnabled);
            }
        }
    }
}
