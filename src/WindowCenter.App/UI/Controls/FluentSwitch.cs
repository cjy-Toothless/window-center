using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace WindowCenter.App.UI;

/// <summary>
/// Fluent 开关：外描边轨道 + 圆形滑块，开启时填充强调色。保留 CheckBox 原生的
/// Checked / CheckedChanged / Space 切换 / UIA Toggle，额外支持 Enter；视觉全部自绘。
/// 仅在系统允许动画且非高对比度时播放约 150ms 的滑块过渡。
/// </summary>
public sealed class FluentSwitch : CheckBox, IThemedControl
{
    private const int AnimationDurationMs = 150;
    private const float TrackWidth = 44f;
    private const float TrackHeight = 22f;
    private const float KnobSize = 16f;

    private readonly System.Windows.Forms.Timer _animationTimer;
    private ThemePalette _palette = ThemePalette.CreateLight();
    private bool _animationsEnabled;
    private float _progress;
    private float _from;
    private float _to;
    private long _startedAt;
    private bool _hover;

    public FluentSwitch()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Opaque |
            ControlStyles.Selectable,
            true);
        AutoSize = false;
        Size = new Size(56, 34);
        TabStop = true;
        UseMnemonic = false;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.CheckButton;
        _animationTimer = new System.Windows.Forms.Timer { Interval = 15 };
        _animationTimer.Tick += OnAnimationTick;
    }

    public ThemePalette Palette => _palette;

    public bool AnimationsEnabled => _animationsEnabled;

    public void ApplyTheme(ThemePalette palette, bool animationsEnabled)
    {
        ArgumentNullException.ThrowIfNull(palette);
        _palette = palette;
        _animationsEnabled = animationsEnabled;
        BackColor = palette.Surface;
        if (!animationsEnabled)
        {
            SnapToState();
        }

        Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!_animationTimer.Enabled)
        {
            _progress = Checked ? 1f : 0f;
            _to = _progress;
        }
    }

    protected override void OnCheckedChanged(EventArgs e)
    {
        base.OnCheckedChanged(e);
        var target = Checked ? 1f : 0f;
        if (!_animationsEnabled || !IsHandleCreated || !Visible || IsDisposed || Math.Abs(_progress - target) < 0.001f)
        {
            SnapToState();
            return;
        }

        _from = _progress;
        _to = target;
        _startedAt = Stopwatch.GetTimestamp();
        _animationTimer.Stop();
        _animationTimer.Start();
        Invalidate();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            if (Enabled && AutoCheck)
            {
                Checked = !Checked;
            }

            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        _hover = false;
        base.OnEnabledChanged(e);
        Invalidate();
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

    protected override void OnHandleDestroyed(EventArgs e)
    {
        _animationTimer.Stop();
        base.OnHandleDestroyed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animationTimer.Stop();
            _animationTimer.Tick -= OnAnimationTick;
            _animationTimer.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        var g = pevent.Graphics;
        g.Clear(_palette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var scale = UiDrawing.Dpi(this) / 96f;
        var trackWidth = TrackWidth * scale;
        var trackHeight = TrackHeight * scale;
        var track = new RectangleF((ClientSize.Width - trackWidth) / 2f, (ClientSize.Height - trackHeight) / 2f, trackWidth, trackHeight);
        var progress = Math.Clamp(_progress, 0f, 1f);
        var highContrast = _palette.IsHighContrast;
        var enabled = Enabled;

        Color trackFill;
        Color borderColor;
        Color knobColor;
        var borderThickness = Math.Max(1f, 1.4f * scale);

        if (!enabled)
        {
            trackFill = highContrast ? _palette.Surface : _palette.SurfaceSecondary;
            borderColor = _palette.TextDisabled;
            knobColor = _palette.TextDisabled;
            borderThickness = highContrast ? Math.Max(2f, 2f * scale) : borderThickness;
        }
        else if (highContrast)
        {
            if (Checked)
            {
                trackFill = _palette.Accent;
                borderColor = _palette.Accent;
                knobColor = _palette.OnAccent;
            }
            else
            {
                trackFill = _palette.Surface;
                borderColor = _palette.ControlBorder;
                knobColor = _palette.TextSecondary;
            }

            borderThickness = Math.Max(2f, 2f * scale);
        }
        else
        {
            trackFill = ThemeColorMath.Mix(_palette.Surface, _palette.Accent, progress);
            borderColor = ThemeColorMath.Mix(_palette.ControlBorder, _palette.Accent, progress);
            knobColor = ThemeColorMath.Mix(_palette.TextSecondary, _palette.OnAccent, progress);
            if (_hover)
            {
                borderColor = ThemeColorMath.Mix(borderColor, _palette.TextPrimary, 0.45f * (1f - progress));
                trackFill = ThemeColorMath.Mix(trackFill, _palette.AccentHover, 0.4f * progress);
            }
        }

        if (highContrast)
        {
            var snapped = Round(track);
            using (var fill = new SolidBrush(trackFill))
            {
                g.FillRectangle(fill, snapped);
            }

            UiDrawing.DrawSquareBorder(g, snapped, borderColor, borderThickness);
        }
        else
        {
            var radius = trackHeight / 2f;
            using (var path = UiDrawing.CreateRoundedRectangle(track, radius))
            using (var fill = new SolidBrush(trackFill))
            using (var border = new Pen(borderColor, borderThickness))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }
        }

        var knobSize = KnobSize * scale;
        var inset = (trackHeight - knobSize) / 2f;
        var travel = Math.Max(0f, trackWidth - knobSize - (inset * 2f));
        var knobRect = new RectangleF(track.X + inset + (travel * progress), track.Y + inset, knobSize, knobSize);

        if (!highContrast && enabled && _hover)
        {
            var halo = knobSize + (8f * scale);
            var haloRect = new RectangleF(knobRect.X - ((halo - knobSize) / 2f), knobRect.Y - ((halo - knobSize) / 2f), halo, halo);
            using var haloBrush = new SolidBrush(ThemeColorMath.WithAlpha(_palette.AccentText, 26));
            g.FillEllipse(haloBrush, haloRect);
        }

        using (var knobBrush = new SolidBrush(knobColor))
        {
            if (highContrast)
            {
                g.FillRectangle(knobBrush, Round(knobRect));
            }
            else
            {
                g.FillEllipse(knobBrush, knobRect);
            }
        }

        if (Focused && ShowFocusCues)
        {
            var ringColor = highContrast ? _palette.TextPrimary : _palette.FocusRing;
            var ringThickness = Math.Max(1.5f, 2f * scale);
            var ringRect = highContrast ? RectangleF.Inflate(track, 4f * scale, 4f * scale) : RectangleF.Inflate(track, 4f * scale, 4f * scale);
            if (ringRect.Width >= ringRect.Height)
            {
                using var ringPen = new Pen(ringColor, ringThickness);
                if (highContrast)
                {
                    ringPen.DashStyle = DashStyle.Dot;
                    var r = Round(ringRect);
                    g.DrawRectangle(ringPen, r.X, r.Y, r.Width, r.Height);
                }
                else
                {
                    using var ringPath = UiDrawing.CreateRoundedRectangle(ringRect, ringRect.Height / 2f);
                    g.DrawPath(ringPen, ringPath);
                }
            }
        }
    }

    private void SnapToState()
    {
        _animationTimer.Stop();
        _to = Checked ? 1f : 0f;
        _progress = _to;
        if (IsHandleCreated && !IsDisposed)
        {
            Invalidate();
        }
    }

    private void OnAnimationTick(object? sender, EventArgs e)
    {
        if (!_animationsEnabled || IsDisposed || !IsHandleCreated)
        {
            SnapToState();
            return;
        }

        var elapsedMs = (Stopwatch.GetTimestamp() - _startedAt) * 1000d / Stopwatch.Frequency;
        var t = Math.Clamp(elapsedMs / AnimationDurationMs, 0d, 1d);
        var eased = 1d - Math.Pow(1d - t, 3d);
        _progress = (float)(_from + ((_to - _from) * eased));
        if (t >= 1d)
        {
            _progress = _to;
            _animationTimer.Stop();
        }

        if (IsHandleCreated && !IsDisposed)
        {
            Invalidate();
        }
    }

    private static RectangleF Round(RectangleF rect) =>
        new((float)Math.Round(rect.X), (float)Math.Round(rect.Y), (float)Math.Round(rect.Width), (float)Math.Round(rect.Height));
}
