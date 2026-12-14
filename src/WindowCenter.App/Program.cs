using WindowCenter.App.Infrastructure;

namespace WindowCenter.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var openSettingsOnStart = args.Any(static arg =>
            string.Equals(arg, "--settings", StringComparison.OrdinalIgnoreCase));

        using var guard = new SingleInstanceGuard();
        if (!guard.IsPrimary)
        {
            MessageBox.Show(
                "窗口居中已在系统托盘中运行。\n请从任务栏通知区域打开它的设置。",
                "窗口居中",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        try
        {
            using var context = new TrayApplicationContext(guard.Error, openSettingsOnStart);
            Application.Run(context);
        }
        catch (Exception ex)
        {
            using var fallbackLog = new DiagnosticLog();
            fallbackLog.Error("主程序遇到无法恢复的错误。", ex);
            MessageBox.Show(
                "窗口居中遇到无法恢复的错误，已停止运行。\n\n" + ex.Message,
                "窗口居中",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }
}
