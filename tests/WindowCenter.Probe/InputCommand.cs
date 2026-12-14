using System.ComponentModel;
using System.Runtime.InteropServices;

namespace WindowCenter.Probe;

/// <summary>
/// 用 SendInput 发送一次真实的鼠标点击或 Esc，供屏幕点选拾取器的端到端验证使用。
/// 坐标是虚拟屏幕的物理像素；鼠标事件使用 ABSOLUTE|VIRTUALDESK，与调用进程的 DPI 无关。
/// 本模式会真实操作前台输入，调用方必须先确认目标坐标处的置顶窗口是预期窗口。
/// </summary>
internal static class InputCommand
{
    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
    private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
    private const ushort VK_ESCAPE = 0x1B;
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    private static readonly int InputSize = Marshal.SizeOf<INPUT>();

    public static int Run(CliOptions cli, ProbeReport report)
    {
        var checks = new CheckContext(report);
        report.Data["click"] = cli.ClickButton;
        report.Data["key"] = cli.KeyName;
        report.Data["virtualScreen"] = new
        {
            left = GetSystemMetrics(SM_XVIRTUALSCREEN),
            top = GetSystemMetrics(SM_YVIRTUALSCREEN),
            width = GetSystemMetrics(SM_CXVIRTUALSCREEN),
            height = GetSystemMetrics(SM_CYVIRTUALSCREEN),
        };
        var cursorBefore = ReadCursor();
        report.Data["cursorBefore"] = new { x = cursorBefore.X, y = cursorBefore.Y };

        if (cli.ClickButton is not null)
        {
            var x = cli.X ?? 0;
            var y = cli.Y ?? 0;
            report.Data["x"] = x;
            report.Data["y"] = y;
            var right = cli.ClickButton == "right";
            SendClick(x, y, right);
            Thread.Sleep(120);

            var cursor = ReadCursor();
            report.Data["cursorAfter"] = new { x = cursor.X, y = cursor.Y };
            checks.Add(
                $"真实{(right ? "右" : "左")}键点击发送到 ({x},{y})",
                Math.Abs(cursor.X - x) <= 1 && Math.Abs(cursor.Y - y) <= 1,
                $"{x},{y}",
                $"{cursor.X},{cursor.Y}");
        }

        if (cli.KeyName == "escape")
        {
            SendKey(VK_ESCAPE);
            checks.Add("真实 Esc 按键事件已发送", true);
        }

        return checks.AllPassed ? 0 : 1;
    }

    private static void SendClick(int x, int y, bool right)
    {
        var (nx, ny) = Normalize(x, y);
        var baseFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK;
        Send([MouseInput(nx, ny, baseFlags)]);
        Thread.Sleep(60);
        Send(
        [
            MouseInput(nx, ny, baseFlags | (right ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_LEFTDOWN)),
            MouseInput(nx, ny, baseFlags | (right ? MOUSEEVENTF_RIGHTUP : MOUSEEVENTF_LEFTUP)),
        ]);
    }

    private static void SendKey(ushort virtualKey)
    {
        Send(
        [
            KeyInput(virtualKey, 0),
            KeyInput(virtualKey, KEYEVENTF_KEYUP),
        ]);
    }

    private static void Send(INPUT[] inputs)
    {
        var sent = SendInput((uint)inputs.Length, inputs, InputSize);
        if (sent != inputs.Length)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"SendInput 只插入了 {sent}/{inputs.Length} 个事件");
        }
    }

    private static (int X, int Y) Normalize(int x, int y)
    {
        var left = GetSystemMetrics(SM_XVIRTUALSCREEN);
        var top = GetSystemMetrics(SM_YVIRTUALSCREEN);
        var width = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
        var height = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));
        var nx = (int)Math.Round((x - left) * 65535.0 / Math.Max(1, width - 1));
        var ny = (int)Math.Round((y - top) * 65535.0 / Math.Max(1, height - 1));
        return (nx, ny);
    }

    private static POINT ReadCursor()
    {
        return GetCursorPos(out var point) ? point : default;
    }

    private static INPUT MouseInput(int dx, int dy, uint flags) => new()
    {
        type = INPUT_MOUSE,
        U = new InputUnion
        {
            mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = 0, dwFlags = flags, time = 0, dwExtraInfo = IntPtr.Zero },
        },
    };

    private static INPUT KeyInput(ushort virtualKey, uint flags) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion
        {
            ki = new KEYBDINPUT { wVk = virtualKey, wScan = 0, dwFlags = flags, time = 0, dwExtraInfo = IntPtr.Zero },
        },
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MOUSEINPUT mi;

        [FieldOffset(0)]
        public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetrics(int nIndex);
}
