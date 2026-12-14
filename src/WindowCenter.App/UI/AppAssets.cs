using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace WindowCenter.App.UI;

/// <summary>
/// 已嵌入应用资源的图标 / 徽标加载器。资源名来自 App.csproj 的 LogicalName：
/// WindowCenter.App.Assets.app.ico 与 WindowCenter.App.Assets.app-logo.png。
/// 资源缺失或损坏时绘制同风格兜底图形，不抛异常。
/// </summary>
public sealed class AppAssets : IDisposable
{
    private const string IconResourceName = "WindowCenter.App.Assets.app.ico";
    private const string LogoResourceName = "WindowCenter.App.Assets.app-logo.png";

    private static readonly Lazy<AppAssets> Shared =
        new(static () => new AppAssets(), LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly List<IDisposable> _owned = new();
    private bool _disposed;

    /// <summary>进程级共享实例；宿主通常直接使用它，无需自行释放。</summary>
    public static AppAssets Current => Shared.Value;

    public AppAssets()
    {
        var assembly = typeof(AppAssets).Assembly;
        Icon? icon = null;
        Image? logo = null;
        var usedFallback = false;

        try
        {
            using var iconStream = assembly.GetManifestResourceStream(IconResourceName);
            if (iconStream is not null)
            {
                icon = new Icon(iconStream);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or OutOfMemoryException or InvalidDataException)
        {
            icon?.Dispose();
            icon = null;
        }

        if (icon is null)
        {
            usedFallback = true;
            try
            {
                icon = CreateFallbackIcon(32);
                _owned.Add(icon);
            }
            catch (Exception ex) when (ex is ExternalException or ArgumentException or OutOfMemoryException)
            {
                icon = SystemIcons.Application;
                usedFallback = true;
            }
        }

        try
        {
            using var logoStream = assembly.GetManifestResourceStream(LogoResourceName);
            if (logoStream is not null)
            {
                using var decoded = Image.FromStream(logoStream, useEmbeddedColorManagement: false, validateImageData: true);
                logo = new Bitmap(decoded);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or OutOfMemoryException or ExternalException)
        {
            logo?.Dispose();
            logo = null;
        }

        if (logo is null)
        {
            usedFallback = true;
            try
            {
                var fallback = CreateFallbackLogo(256);
                _owned.Add(fallback);
                logo = fallback;
            }
            catch (Exception ex) when (ex is ExternalException or ArgumentException or OutOfMemoryException)
            {
                var fallback = new Bitmap(64, 64, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(fallback))
                {
                    g.Clear(ThemePalette.DefaultAccent);
                }

                _owned.Add(fallback);
                logo = fallback;
            }
        }

        AppIcon = icon;
        TrayIcon = icon;
        Logo = logo;
        UsedFallback = usedFallback;

        // 无论来自嵌入资源还是兜底，都由本实例负责释放（静态 Current 随进程存活，不主动 Dispose）。
        if (!_owned.Contains(icon))
        {
            _owned.Add(icon);
        }

        if (!_owned.Contains(logo))
        {
            _owned.Add(logo);
        }
    }

    /// <summary>窗体/任务栏图标（嵌入 ICO；失败时为矢量兜底图标）。</summary>
    public Icon AppIcon { get; }

    /// <summary>托盘图标；可直接赋给 NotifyIcon.Icon（NotifyIcon 不接管所有权）。</summary>
    public Icon TrayIcon { get; }

    /// <summary>多分辨率应用徽标（嵌入 256×256 PNG；失败时为矢量兜底）。</summary>
    public Image Logo { get; }

    /// <summary>是否至少有一项资源走了兜底路径（诊断用）。</summary>
    public bool UsedFallback { get; }

    /// <summary>生成指定像素尺寸的高质量徽标位图；调用方负责 Dispose。</summary>
    public Bitmap CreateLogo(int pixelSize)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfLessThan(pixelSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pixelSize, 2048);

        var bitmap = new Bitmap(pixelSize, pixelSize, PixelFormat.Format32bppPArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Transparent);
            graphics.CompositingMode = CompositingMode.SourceOver;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.SmoothingMode = SmoothingMode.HighQuality;
            graphics.DrawImage(Logo, new Rectangle(0, 0, pixelSize, pixelSize));
        }

        return bitmap;
    }

    /// <summary>把小尺寸图标渲染成位图（通知气泡、菜单图标或视觉自检用）；调用方负责 Dispose。</summary>
    public Bitmap CreateTrayBitmap(int pixelSize)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfLessThan(pixelSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pixelSize, 1024);

        var bitmap = new Bitmap(pixelSize, pixelSize, PixelFormat.Format32bppPArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.Transparent);
        graphics.CompositingMode = CompositingMode.SourceOver;
        graphics.CompositingQuality = CompositingQuality.HighQuality;
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.SmoothingMode = SmoothingMode.HighQuality;
        using var iconBitmap = AppIcon.ToBitmap();
        graphics.DrawImage(iconBitmap, new Rectangle(0, 0, pixelSize, pixelSize));
        return bitmap;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        for (var i = _owned.Count - 1; i >= 0; i--)
        {
            _owned[i].Dispose();
        }

        _owned.Clear();
    }

    private static Icon CreateFallbackIcon(int size)
    {
        using var bitmap = CreateFallbackLogo(size);
        var handle = bitmap.GetHicon();
        try
        {
            using var temporary = Icon.FromHandle(handle);
            return (Icon)temporary.Clone();
        }
        finally
        {
            UiNativeMethods.DestroyIcon(handle);
        }
    }

    /// <summary>兜底徽标：蓝色圆角方块 + 四角括号与中央方块，与嵌入资源同风格。</summary>
    private static Bitmap CreateFallbackLogo(int size)
    {
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.Transparent);
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var unit = size / 256f;
        using var background = new LinearGradientBrush(
            new RectangleF(0, 0, size, size),
            Color.FromArgb(255, 10, 132, 255),
            Color.FromArgb(255, 0, 89, 184),
            90f);
        using var rounded = UiDrawing.CreateRoundedRectangle(new RectangleF(20 * unit, 20 * unit, 216 * unit, 216 * unit), 50 * unit);
        g.FillPath(background, rounded);

        using var white = new SolidBrush(Color.White);
        using var soft = new SolidBrush(Color.FromArgb(52, 255, 255, 255));
        using var shine = UiDrawing.CreateRoundedRectangle(new RectangleF(36 * unit, 36 * unit, 184 * unit, 104 * unit), 34 * unit);
        g.FillPath(soft, shine);

        using var center = UiDrawing.CreateRoundedRectangle(new RectangleF(96 * unit, 94 * unit, 64 * unit, 70 * unit), 17 * unit);
        g.FillPath(white, center);

        var stroke = 14 * unit;
        using var pen = new Pen(Color.White, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        DrawCorner(g, pen, 64, 94, 64 + 36, 94, 64, 94 + 9);
        DrawCorner(g, pen, 192, 94, 192 - 36, 94, 192, 94 + 9);
        DrawCorner(g, pen, 64, 164, 64 + 36, 164, 64, 164 - 9);
        DrawCorner(g, pen, 192, 164, 192 - 36, 164, 192, 164 - 9);

        return bitmap;

        void DrawCorner(Graphics graphics, Pen line, float x, float y, float horizontalX, float horizontalY, float verticalX, float verticalY)
        {
            graphics.DrawLine(line, x * unit, y * unit, horizontalX * unit, horizontalY * unit);
            graphics.DrawLine(line, x * unit, y * unit, verticalX * unit, verticalY * unit);
        }
    }
}
