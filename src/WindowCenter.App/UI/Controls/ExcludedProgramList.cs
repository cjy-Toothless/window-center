using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace WindowCenter.App.UI;

/// <summary>用户点击某一行的“删除”时触发；ProgramName 为 Core 规范化后的程序名。</summary>
public sealed class ExcludeRemoveEventArgs : EventArgs
{
    public ExcludeRemoveEventArgs(string programName)
    {
        ProgramName = programName;
    }

    public string ProgramName { get; }
}

/// <summary>
/// 排除程序列表：圆角描边容器，最多显示 4 行（其余滚动），每行是真实的 <see cref="ExcludedItemRow"/> 控件，
/// 空列表时绘制带图标的中文引导。支持鼠标滚轮（含悬停在行/删除按钮上）、聚焦后 ↑/↓/PageUp/PageDown/Home/End 滚动；
/// 删除按钮本身在 Tab 顺序中，UIA 可定位到“删除排除项 xxx”。不直接访问存储或 Core 集合，只负责显示与发出请求。
/// </summary>
public sealed class ExcludedProgramList : Control, IThemedControl
{
    public const int DefaultMaxVisibleRows = 4;
    private const float RowLogicalHeight = 38f;
    private const float ListPaddingLogical = 4f;
    private const float EmptyLogicalHeight = 92f;
    private const float ScrollbarLogicalWidth = 8f;

    private readonly List<string> _items = new();
    private readonly List<ExcludedItemRow> _rows = new();
    private ThemePalette _palette = ThemePalette.CreateLight();
    private bool _animationsEnabled = true;
    private int _firstVisibleRow;
    private int _maxVisibleRows = DefaultMaxVisibleRows;

    public ExcludedProgramList()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Opaque |
            ControlStyles.Selectable,
            true);
        TabStop = true;
        BackColor = _palette.Surface;
        AccessibleRole = AccessibleRole.List;
        AccessibleName = "排除的应用";
        Size = new Size(400, 46);
    }

    public event EventHandler<ExcludeRemoveEventArgs>? RemoveRequested;

    public IReadOnlyList<string> Items => _items;

    public bool IsEmpty => _items.Count == 0;

    public bool HasOverflow => _items.Count > MaxVisibleRows;

    public int VisibleRowCount => Math.Min(_items.Count, MaxVisibleRows);

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int MaxVisibleRows
    {
        get => _maxVisibleRows;
        set
        {
            var clamped = Math.Clamp(value, 1, 12);
            if (_maxVisibleRows == clamped)
            {
                return;
            }

            _maxVisibleRows = clamped;
            _firstVisibleRow = ClampFirst(_firstVisibleRow);
            LayoutRows();
            Invalidate();
        }
    }

    /// <summary>当前需要的逻辑高度（空列表 92，列表为上下 8 + 可见行数 × 38）。</summary>
    public float PreferredLogicalHeight => IsEmpty ? EmptyLogicalHeight : (ListPaddingLogical * 2f) + (VisibleRowCount * RowLogicalHeight);

    /// <summary>按当前 DPI 取整后的推荐像素高度。</summary>
    public int PreferredPixelHeight => (int)Math.Round(PreferredLogicalHeight * UiDrawing.Dpi(this) / 96f);

    private int MaxFirstRow => Math.Max(0, _items.Count - MaxVisibleRows);

    /// <summary>替换显示项（通常来自宿主实际生效的 <c>ExcludedPrograms</c>）；会重建行控件并释放旧行。</summary>
    public void SetItems(IReadOnlyList<string>? items)
    {
        _items.Clear();
        if (items is not null)
        {
            foreach (var item in items)
            {
                if (!string.IsNullOrWhiteSpace(item))
                {
                    _items.Add(item);
                }
            }
        }

        foreach (var row in _rows)
        {
            row.RemoveRequested -= OnRowRemoveRequested;
            row.MouseWheel -= OnChildMouseWheel;
            row.DeleteButton.MouseWheel -= OnChildMouseWheel;
            Controls.Remove(row);
            row.Dispose();
        }

        _rows.Clear();
        foreach (var item in _items)
        {
            var row = new ExcludedItemRow(item);
            row.ApplyTheme(_palette, _animationsEnabled);
            row.RemoveRequested += OnRowRemoveRequested;
            row.MouseWheel += OnChildMouseWheel;
            row.DeleteButton.MouseWheel += OnChildMouseWheel;
            _rows.Add(row);
            Controls.Add(row);
        }

        _firstVisibleRow = ClampFirst(_firstVisibleRow);
        LayoutRows();
        Invalidate();
    }

    public void ApplyTheme(ThemePalette palette, bool animationsEnabled)
    {
        ArgumentNullException.ThrowIfNull(palette);
        _palette = palette;
        _animationsEnabled = animationsEnabled;
        BackColor = palette.Surface;
        foreach (var row in _rows)
        {
            row.ApplyTheme(palette, animationsEnabled);
        }

        Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        LayoutRows();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutRows();
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (HasOverflow && e.Delta != 0)
        {
            ScrollByRows(-Math.Sign(e.Delta));
            if (e is HandledMouseEventArgs handled)
            {
                handled.Handled = true;
            }

            return;
        }

        base.OnMouseWheel(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Handled || !HasOverflow)
        {
            base.OnKeyDown(e);
            return;
        }

        var handled = e.KeyCode switch
        {
            Keys.Down => ScrollByRows(1),
            Keys.Up => ScrollByRows(-1),
            Keys.PageDown => ScrollByRows(MaxVisibleRows - 1),
            Keys.PageUp => ScrollByRows(-(MaxVisibleRows - 1)),
            Keys.Home => ScrollToRow(0),
            Keys.End => ScrollToRow(MaxFirstRow),
            _ => false,
        };

        if (handled)
        {
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_palette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var scale = UiDrawing.Dpi(this) / 96f;
        var width = Math.Max(1, ClientSize.Width);
        var height = Math.Max(1, ClientSize.Height);
        var bounds = new RectangleF(0.5f, 0.5f, Math.Max(0f, width - 1f), Math.Max(0f, height - 1f));
        var highContrast = _palette.IsHighContrast;

        if (highContrast)
        {
            using (var fill = new SolidBrush(_palette.Surface))
            {
                g.FillRectangle(fill, 0f, 0f, width, height);
            }

            UiDrawing.DrawSquareBorder(g, new RectangleF(0f, 0f, width, height), _palette.CardBorder, Math.Max(2f, 2f * scale));
        }
        else
        {
            var radius = UiDrawing.S(this, 6f);
            UiDrawing.FillRounded(g, bounds, radius, _palette.Surface);
            UiDrawing.DrawRounded(g, bounds, radius, _palette.CardBorder, Math.Max(1f, 1f * scale));
        }

        if (IsEmpty)
        {
            DrawEmptyState(g, scale, highContrast, width);
        }
        else if (HasOverflow)
        {
            DrawScrollbar(g, scale, highContrast, width, height);
        }

        if (Focused && ShowFocusCues)
        {
            var inset = 2f * scale;
            var thickness = Math.Max(1.4f, 1.5f * scale);
            using var ringPen = new Pen(_palette.FocusRing, thickness);
            if (highContrast)
            {
                ringPen.DashStyle = DashStyle.Dot;
                g.DrawRectangle(ringPen, inset, inset, Math.Max(0f, width - (inset * 2f) - 1f), Math.Max(0f, height - (inset * 2f) - 1f));
            }
            else
            {
                var ringRect = new RectangleF(inset, inset, Math.Max(0f, width - (inset * 2f)), Math.Max(0f, height - (inset * 2f)));
                using var ringPath = UiDrawing.CreateRoundedRectangle(ringRect, 4.5f * scale);
                g.DrawPath(ringPen, ringPath);
            }
        }
    }

    private void DrawEmptyState(Graphics g, float scale, bool highContrast, int width)
    {
        var circleSize = 38f * scale;
        var circleTop = 10f * scale;
        var circleRect = new RectangleF((width - circleSize) / 2f, circleTop, circleSize, circleSize);
        var glyphSize = 22f * scale;

        if (!highContrast)
        {
            using var circleBrush = new SolidBrush(_palette.SurfaceSecondary);
            g.FillEllipse(circleBrush, circleRect);
        }

        var glyphRect = new RectangleF(circleRect.X + ((circleSize - glyphSize) / 2f), circleRect.Y + ((circleSize - glyphSize) / 2f), glyphSize, glyphSize);
        UiDrawing.DrawGlyph(g, UiGlyph.Exclude, glyphRect, highContrast ? _palette.TextPrimary : _palette.TextTertiary, Math.Max(1.4f, 1.5f * scale));

        var titleRect = Rectangle.Round(new RectangleF(8f * scale, 52f * scale, width - (16f * scale), 19f * scale));
        TextRenderer.DrawText(
            g,
            "还没有排除的应用",
            UiFonts.BodyStrong,
            titleRect,
            _palette.TextPrimary,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

        var captionRect = Rectangle.Round(new RectangleF(8f * scale, 71f * scale, width - (16f * scale), 17f * scale));
        TextRenderer.DrawText(
            g,
            "添加后，这些程序的窗口不会被自动居中。",
            UiFonts.Caption,
            captionRect,
            _palette.TextSecondary,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
    }

    private void DrawScrollbar(Graphics g, float scale, bool highContrast, int width, int height)
    {
        var trackTop = 7f * scale;
        var trackBottom = height - (7f * scale);
        var trackLength = trackBottom - trackTop;
        if (trackLength <= 4f)
        {
            return;
        }

        var ratio = (float)MaxVisibleRows / _items.Count;
        var thumbLength = Math.Clamp(trackLength * ratio, Math.Min(trackLength, 24f * scale), trackLength);
        var maxFirst = MaxFirstRow;
        var progress = maxFirst <= 0 ? 0f : (float)_firstVisibleRow / maxFirst;
        var thumbTop = trackTop + ((trackLength - thumbLength) * progress);
        var thumbWidth = 3f * scale;
        var x = width - (7.5f * scale);
        var thumbColor = highContrast ? _palette.TextPrimary : ThemeColorMath.Mix(_palette.Surface, _palette.TextTertiary, 0.62d);
        var thumbRect = new RectangleF(x, thumbTop, thumbWidth, thumbLength);

        if (highContrast)
        {
            using var brush = new SolidBrush(thumbColor);
            g.FillRectangle(brush, thumbRect);
        }
        else
        {
            UiDrawing.FillRounded(g, thumbRect, thumbWidth / 2f, thumbColor);
        }
    }

    private void LayoutRows()
    {
        if (_rows.Count == 0)
        {
            return;
        }

        var scale = UiDrawing.Dpi(this) / 96f;
        var padding = (int)Math.Round(ListPaddingLogical * scale);
        var rowHeight = (int)Math.Round(RowLogicalHeight * scale);
        var reserved = HasOverflow ? (int)Math.Round((ScrollbarLogicalWidth + 1f) * scale) : 0;
        var rowWidth = Math.Max(0, ClientSize.Width - (padding * 2) - reserved);

        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            var visible = i >= _firstVisibleRow && i < _firstVisibleRow + MaxVisibleRows;
            row.Visible = visible;
            if (visible)
            {
                var y = padding + ((i - _firstVisibleRow) * rowHeight);
                row.SetBounds(padding, y, rowWidth, rowHeight);
            }
        }
    }

    private int ClampFirst(int value) => Math.Clamp(value, 0, MaxFirstRow);

    private bool ScrollByRows(int delta)
    {
        if (!HasOverflow)
        {
            return false;
        }

        var next = ClampFirst(_firstVisibleRow + delta);
        if (next == _firstVisibleRow)
        {
            return false;
        }

        _firstVisibleRow = next;
        LayoutRows();
        Invalidate();
        return true;
    }

    private bool ScrollToRow(int index)
    {
        if (!HasOverflow)
        {
            return false;
        }

        var next = ClampFirst(index);
        if (next == _firstVisibleRow)
        {
            return false;
        }

        _firstVisibleRow = next;
        LayoutRows();
        Invalidate();
        return true;
    }

    private void OnRowRemoveRequested(object? sender, EventArgs e)
    {
        if (sender is ExcludedItemRow row)
        {
            RemoveRequested?.Invoke(this, new ExcludeRemoveEventArgs(row.ProgramName));
        }
    }

    private void OnChildMouseWheel(object? sender, MouseEventArgs e)
    {
        if (!HasOverflow || e.Delta == 0)
        {
            return;
        }

        ScrollByRows(-Math.Sign(e.Delta));
        if (e is HandledMouseEventArgs handled)
        {
            handled.Handled = true;
        }
    }
}
