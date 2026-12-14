using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace WindowCenter.App.UI;

/// <summary>
/// 排除项行：左侧显示规范化程序名（带省略号），右侧是危险语义的“删除”幽灵按钮。
/// 行自身不进入 Tab 顺序（避免屏幕阅读器重复停留），删除按钮可键盘聚焦并带明确 UIA 名称。
/// </summary>
public sealed class ExcludedItemRow : Control, IThemedControl
{
    private readonly FluentButton _deleteButton;
    private ThemePalette _palette = ThemePalette.CreateLight();
    private bool _hover;

    public ExcludedItemRow(string programName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(programName);
        ProgramName = programName;
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Opaque,
            true);
        TabStop = false;
        BackColor = _palette.Surface;
        AccessibleRole = AccessibleRole.ListItem;
        AccessibleName = programName;
        AccessibleDescription = "已排除的程序，不会自动居中";

        _deleteButton = new FluentButton
        {
            Kind = FluentButtonKind.DangerGhost,
            Text = "删除",
            Font = UiFonts.Caption,
            TabStop = true,
            AccessibleName = "删除排除项 " + programName,
            AccessibleDescription = "从排除列表中删除该程序",
        };
        Controls.Add(_deleteButton);

        _deleteButton.Click += OnDeleteButtonClick;
        _deleteButton.MouseEnter += OnDeleteButtonMouseEnter;
        _deleteButton.MouseLeave += OnDeleteButtonMouseLeave;
    }

    public string ProgramName { get; }

    public FluentButton DeleteButton => _deleteButton;

    public bool IsHovered => _hover;

    /// <summary>用户点击“删除”时触发；由列表/窗体决定是否调用宿主 Apply。</summary>
    public event EventHandler? RemoveRequested;

    public void ApplyTheme(ThemePalette palette, bool animationsEnabled)
    {
        ArgumentNullException.ThrowIfNull(palette);
        _palette = palette;
        BackColor = palette.Surface;
        _deleteButton.ApplyTheme(palette, animationsEnabled);
        _deleteButton.BackColor = palette.Surface;
        Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        LayoutButton();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutButton();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        SetHover(true);
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        RefreshHoverFromPointer();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        SetHover(true);
        base.OnMouseMove(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_palette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var scale = UiDrawing.Dpi(this) / 96f;
        var width = ClientSize.Width;
        var height = ClientSize.Height;
        var highContrast = _palette.IsHighContrast;

        if (_hover && Enabled)
        {
            if (highContrast)
            {
                UiDrawing.DrawSquareBorder(g, new RectangleF(0.5f, 0.5f, width - 1f, height - 1f), _palette.TextPrimary, Math.Max(2f, 2f * scale));
            }
            else
            {
                var hoverRect = new RectangleF(5f * scale, 3f * scale, Math.Max(0f, width - (10f * scale)), Math.Max(0f, height - (6f * scale)));
                UiDrawing.FillRounded(g, hoverRect, 5f * scale, _palette.SurfaceHover);
            }
        }

        var textLeft = (int)Math.Round(13f * scale);
        var textRight = _deleteButton.Left - (int)Math.Round(8f * scale);
        var textWidth = Math.Max(0, textRight - textLeft);
        if (textWidth > 0)
        {
            var rect = new Rectangle(textLeft, 0, textWidth, height);
            UiDrawing.DrawText(g, ProgramName, UiFonts.Body, _palette.TextPrimary, rect);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && _deleteButton is not null)
        {
            _deleteButton.Click -= OnDeleteButtonClick;
            _deleteButton.MouseEnter -= OnDeleteButtonMouseEnter;
            _deleteButton.MouseLeave -= OnDeleteButtonMouseLeave;
        }

        base.Dispose(disposing);
    }

    private void LayoutButton()
    {
        if (_deleteButton is null)
        {
            return;
        }

        var scale = UiDrawing.Dpi(this) / 96f;
        var buttonWidth = (int)Math.Round(52f * scale);
        var buttonHeight = (int)Math.Round(28f * scale);
        var rightInset = (int)Math.Round(6f * scale);
        var x = Math.Max(0, ClientSize.Width - rightInset - buttonWidth);
        var y = Math.Max(0, (ClientSize.Height - buttonHeight) / 2);
        _deleteButton.SetBounds(x, y, buttonWidth, buttonHeight);
    }

    private void OnDeleteButtonClick(object? sender, EventArgs e) => RemoveRequested?.Invoke(this, EventArgs.Empty);

    private void OnDeleteButtonMouseEnter(object? sender, EventArgs e) => SetHover(true);

    private void OnDeleteButtonMouseLeave(object? sender, EventArgs e) => RefreshHoverFromPointer();

    private void RefreshHoverFromPointer()
    {
        var inside = ClientRectangle.Contains(PointToClient(Cursor.Position));
        SetHover(inside);
    }

    private void SetHover(bool value)
    {
        if (_hover == value)
        {
            return;
        }

        _hover = value;
        Invalidate();
    }
}
