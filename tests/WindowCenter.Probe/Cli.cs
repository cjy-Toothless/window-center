using System.Globalization;

namespace WindowCenter.Probe;

internal sealed class CliUsageException : Exception
{
    public CliUsageException(string message)
        : base(message)
    {
    }
}

internal sealed record TargetOptions(int X, int Y, int Width, int Height, string ReadyPath, bool NoActivate = false);

internal sealed class CliOptions
{
    public bool HelpRequested { get; set; }

    public bool IsTarget { get; set; }

    public string Mode { get; set; } = string.Empty;

    public string? OutPath { get; set; }

    public long? Hwnd { get; set; }

    public bool Spawn { get; set; }

    public bool NoActivate { get; set; }

    public string? ClickButton { get; set; }

    public string? KeyName { get; set; }

    public string? ImagePath { get; set; }

    public int? X { get; set; }

    public int? Y { get; set; }

    public int? Width { get; set; }

    public int? Height { get; set; }

    public string? Ready { get; set; }

    public TargetOptions? Target { get; set; }
}

internal static class Cli
{
    public static readonly string Usage = string.Join('\n', new[]
    {
        "WindowCenter.Probe — 真实 Windows 窗口验证探针（独立 --target 子进程 + 隐藏 WinForms 消息循环）",
        string.Empty,
        "用法:",
        "  WindowCenter.Probe.exe placement [--out <json>]",
        "      启动独立可见目标窗口，调 PlacementService.CenterAsync 并核验 DWM 可见矩形居中、尺寸不变、非激活；",
        "      紧接着再调用一次应返回 AlreadyCentered 且不写入。",
        "  WindowCenter.Probe.exe auto [--out <json>]",
        "      在驱动进程内创建 PlacementService + AutomaticCenterCoordinator（默认内存设置，不读写用户配置/注册表）；",
        "      验证基线不追溯、新窗口自动居中、手动挪动/最小化还原不被追回、隐藏再显示重新自动居中、",
        "      排除程序名单（自动与手动都不移动）、Disable 后新窗口不移动。",
        "  WindowCenter.Probe.exe oversized [--out <json>]",
        "      可选：启动大于鼠标所在工作区的真实 Sizable 窗体，验证保持尺寸且可见前缘对齐工作区前缘；",
        "      若系统/Form 不允许超过屏幕则按环境限制报告。",
        "  WindowCenter.Probe.exe inspect --hwnd <十进制或0x十六进制> [--out <json>]",
        "      只读检查已有窗口：GetWindowRect、DWM 扩展边框、鼠标所在显示器工作区、中心误差与是否居中。",
        "  WindowCenter.Probe.exe inspect --spawn [--x <x> --y <y> --width <w> --height <h>] [--out <json>]",
        "      临时启动一个自有目标窗口做同样检查，检查完立即关闭它（方便自检 inspect 本身）。",
        "  WindowCenter.Probe.exe --target --x <x> --y <y> --width <w> --height <h> --ready <file> [--no-activate]",
        "      子进程模式：显示一个 Sizable 顶层 WinForms Form（外矩形=指定 x/y/宽/高），",
        "      把 {\"pid\":...,\"hwnd\":...} 原子写入 ready 文件，然后等待父进程发送 WM_CLOSE。",
        "      --no-activate 让目标窗口显示但不抢前台，用于在拾取器点选期间创建目标。",
        "  WindowCenter.Probe.exe input --click left|right --x <物理x> --y <物理y> [--out <json>]",
        "      用 SendInput 发送一次真实鼠标点击（绝对坐标，DPI 无关）；也可用 --key escape 发送真实 Esc。",
        "      只用于验证屏幕点选拾取器；调用方必须自行确认目标坐标处的置顶窗口是预期的。",
        "  WindowCenter.Probe.exe capture --image <png> [--out <json>]",
        "      用 PerMonitorV2 的 CopyFromScreen 截取整个虚拟屏幕（物理像素），只用于界面自检。",
        "  WindowCenter.Probe.exe elevation [--out <json>]",
        "      只读报告当前进程的令牌提升状态，并核对管理员重启参数构造器的若干样例。",
        "  WindowCenter.Probe.exe --help",
        "      显示本帮助。",
        string.Empty,
        "选项:",
        "  --out <json>   报告文件路径；默认 <工作区>/DataCache/window-center-probe/<mode>.json。",
        "  --hwnd <值>    inspect 的目标句柄：十进制或 0x 十六进制。",
        "  --spawn        inspect 临时启动并检查自己的目标窗口。",
        "  --x/--y/--width/--height    --target 必填；inspect --spawn 可选（默认取鼠标工作区偏置位置）。",
        "  --click left|right    input 模式：要发送的真实鼠标点击（必须显式指定）。",
        "  --key escape          input 模式：发送一次真实 Esc。",
        "  --image <png>         capture 模式：截图输出文件；--out 仍是 JSON 报告路径。",
        "  --help, -h     显示帮助。",
        string.Empty,
        "退出码: 0=全部通过/检查成功；1=断言失败；2=用法或环境/探针前置条件失败。",
        "说明: 探针只操作自己启动的 --target 子进程，不终止、不激活任意第三方窗口，不修改注册表或用户设置。",
        string.Empty,
    });

    public static CliOptions Parse(string[] args)
    {
        var options = new CliOptions();
        var positionals = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            var raw = args[i];
            if (raw.Length == 0)
            {
                continue;
            }

            if (raw is "--help" or "-h" or "/?" or "-?")
            {
                options.HelpRequested = true;
                continue;
            }

            if (!raw.StartsWith("--", StringComparison.Ordinal))
            {
                positionals.Add(raw);
                continue;
            }

            var name = raw;
            string? inlineValue = null;
            var equalsIndex = raw.IndexOf('=');
            if (equalsIndex > 0)
            {
                name = raw[..equalsIndex];
                inlineValue = raw[(equalsIndex + 1)..];
            }

            string TakeValue()
            {
                if (inlineValue is not null)
                {
                    return inlineValue;
                }

                if (i + 1 >= args.Length)
                {
                    throw new CliUsageException($"选项 {name} 需要一个值。");
                }

                i++;
                return args[i];
            }

            switch (name.ToLowerInvariant())
            {
                case "--target":
                    EnsureNoInlineValue(name, inlineValue);
                    options.IsTarget = true;
                    break;
                case "--spawn":
                    EnsureNoInlineValue(name, inlineValue);
                    options.Spawn = true;
                    break;
                case "--no-activate":
                    EnsureNoInlineValue(name, inlineValue);
                    options.NoActivate = true;
                    break;
                case "--out":
                    options.OutPath = Path.GetFullPath(TakeValue());
                    break;
                case "--hwnd":
                    options.Hwnd = ParseHwnd(TakeValue());
                    break;
                case "--x":
                    options.X = ParseInt(name, TakeValue());
                    break;
                case "--y":
                    options.Y = ParseInt(name, TakeValue());
                    break;
                case "--width":
                    options.Width = ParsePositiveInt(name, TakeValue());
                    break;
                case "--height":
                    options.Height = ParsePositiveInt(name, TakeValue());
                    break;
                case "--click":
                    options.ClickButton = TakeValue().ToLowerInvariant();
                    break;
                case "--key":
                    options.KeyName = TakeValue().ToLowerInvariant();
                    break;
                case "--image":
                    options.ImagePath = Path.GetFullPath(TakeValue());
                    break;
                case "--ready":
                    options.Ready = TakeValue();
                    break;
                default:
                    throw new CliUsageException($"未知选项：{raw}");
            }
        }

        if (options.HelpRequested)
        {
            return options;
        }

        if (options.IsTarget)
        {
            if (positionals.Count > 0)
            {
                throw new CliUsageException($"--target 模式不接受位置参数：{positionals[0]}");
            }

            if (options.X is null || options.Y is null || options.Width is null || options.Height is null || string.IsNullOrEmpty(options.Ready))
            {
                throw new CliUsageException("--target 需要 --x、--y、--width、--height、--ready 全部参数。");
            }

            if (options.Width <= 0 || options.Height <= 0 || options.Width > 32000 || options.Height > 32000)
            {
                throw new CliUsageException("--target 的 --width/--height 必须在 1..32000 之间。");
            }

            options.Target = new TargetOptions(options.X.Value, options.Y.Value, options.Width.Value, options.Height.Value, options.Ready!, options.NoActivate);
            return options;
        }

        if (options.NoActivate)
        {
            throw new CliUsageException("--no-activate 只能与 --target 一起使用。");
        }

        if (positionals.Count == 0)
        {
            throw new CliUsageException("缺少模式（placement / auto / oversized / inspect / input / capture / elevation）或 --target。使用 --help 查看帮助。");
        }

        if (positionals.Count > 1)
        {
            throw new CliUsageException($"多余的位置参数：{positionals[1]}");
        }

        options.Mode = positionals[0].ToLowerInvariant();
        if (options.Mode is not ("placement" or "auto" or "oversized" or "inspect" or "input" or "capture" or "elevation"))
        {
            throw new CliUsageException($"未知模式：{positionals[0]}");
        }

        if (options.Mode == "input")
        {
            if (options.ClickButton is null && options.KeyName is null)
            {
                throw new CliUsageException("input 需要 --click left|right 或 --key escape。");
            }

            if (options.ClickButton is not (null or "left" or "right"))
            {
                throw new CliUsageException("--click 只支持 left 或 right。");
            }

            if (options.KeyName is not (null or "escape"))
            {
                throw new CliUsageException("--key 目前只支持 escape。");
            }

            if (options.ClickButton is not null && (options.X is null || options.Y is null))
            {
                throw new CliUsageException("input --click 需要 --x 与 --y（物理像素屏幕坐标）。");
            }

            if (options.Hwnd is not null || options.Spawn || options.IsTarget)
            {
                throw new CliUsageException("input 不接受 --hwnd/--spawn/--target。");
            }
        }
        else if (options.Mode == "capture")
        {
            if (options.ImagePath is null)
            {
                throw new CliUsageException("capture 需要 --image <png> 指定截图输出文件。");
            }

            if (options.Hwnd is not null || options.Spawn || options.X is not null || options.Y is not null
                || options.ClickButton is not null || options.KeyName is not null)
            {
                throw new CliUsageException("capture 不接受 --hwnd/--spawn/--x/--y/--click/--key。");
            }
        }
        else if (options.Mode == "elevation")
        {
            if (options.Hwnd is not null || options.Spawn || options.X is not null || options.Y is not null
                || options.ClickButton is not null || options.KeyName is not null)
            {
                throw new CliUsageException("elevation 不接受 --hwnd/--spawn/--x/--y/--click/--key。");
            }
        }
        else if (options.Mode == "inspect")
        {
            if (options.Hwnd is not null && options.Spawn)
            {
                throw new CliUsageException("inspect 不能同时指定 --hwnd 与 --spawn。");
            }

            if (options.Hwnd is null && !options.Spawn)
            {
                throw new CliUsageException("inspect 需要 --hwnd <句柄> 或 --spawn。");
            }
        }
        else
        {
            if (options.Hwnd is not null || options.Spawn)
            {
                throw new CliUsageException($"{options.Mode} 模式不接受 --hwnd/--spawn。");
            }
        }

        return options;
    }

    private static void EnsureNoInlineValue(string name, string? inlineValue)
    {
        if (inlineValue is not null)
        {
            throw new CliUsageException($"选项 {name} 是开关，不接受值。");
        }
    }

    private static int ParseInt(string name, string text)
    {
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            throw new CliUsageException($"{name} 需要十进制整数，收到：{text}");
        }

        return value;
    }

    private static int ParsePositiveInt(string name, string text)
    {
        var value = ParseInt(name, text);
        if (value <= 0)
        {
            throw new CliUsageException($"{name} 必须为正整数，收到：{text}");
        }

        return value;
    }

    private static long ParseHwnd(string text)
    {
        var trimmed = text.Trim();
        long value;
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            var hex = trimmed[2..];
            if (hex.Length == 0 || !long.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
            {
                throw new CliUsageException($"--hwnd 的十六进制值无效：{text}");
            }
        }
        else if (!long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            throw new CliUsageException($"--hwnd 需要十进制或 0x 十六进制整数，收到：{text}");
        }

        if (value <= 0)
        {
            throw new CliUsageException($"--hwnd 必须为正整数句柄，收到：{text}");
        }

        return value;
    }
}

internal static class ReportPaths
{
    public static string DefaultOutPath(string mode)
    {
        var root = FindWorkspaceRoot();
        return Path.Combine(root, "DataCache", "window-center-probe", mode + ".json");
    }

    private static string FindWorkspaceRoot()
    {
        var dir = new DirectoryInfo(Environment.CurrentDirectory);
        for (var current = dir; current is not null; current = current.Parent)
        {
            if (Directory.Exists(Path.Combine(current.FullName, "DataCache")) &&
                Directory.Exists(Path.Combine(current.FullName, "window-center")))
            {
                return current.FullName;
            }
        }

        return Environment.CurrentDirectory;
    }
}
