using System.Drawing;
using System.Drawing.Imaging;

namespace WindowCenter.Probe;

/// <summary>以 PerMonitorV2 物理像素截取整个虚拟屏幕，仅用于界面自检；输出位置由调用方指定。</summary>
internal static class CaptureCommand
{
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    public static int Run(CliOptions cli, ProbeReport report)
    {
        var outPath = System.IO.Path.GetFullPath(cli.ImagePath!);
        var directory = System.IO.Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var left = GetSystemMetrics(SM_XVIRTUALSCREEN);
        var top = GetSystemMetrics(SM_YVIRTUALSCREEN);
        var width = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        var height = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        if (width <= 0 || height <= 0)
        {
            Console.Error.WriteLine("[ENV] 无法读取虚拟屏幕尺寸。");
            return 2;
        }

        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen(left, top, 0, 0, new Size(width, height), CopyPixelOperation.SourceCopy);
        }

        bitmap.Save(outPath, ImageFormat.Png);
        report.Data["path"] = outPath;
        report.Data["left"] = left;
        report.Data["top"] = top;
        report.Data["width"] = width;
        report.Data["height"] = height;
        Console.WriteLine($"[PASS] 截取虚拟屏幕 {width}x{height} → {outPath}");
        return 0;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetrics(int nIndex);
}
