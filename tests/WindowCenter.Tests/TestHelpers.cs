using WindowCenter.Core;

namespace WindowCenter.Tests;

internal static class TestHelpers
{
    public static IntPtr H(long value) => new(value);

    public static WindowDescriptor Make(
        long handle,
        bool visible = true,
        bool minimized = false,
        bool maximized = false,
        bool cloaked = false,
        bool tool = false,
        bool noActivate = false,
        bool topMost = false,
        bool appWindow = false,
        bool systemMenu = false,
        bool own = false,
        bool shell = false,
        bool topLevel = true,
        string processName = "notepad.exe",
        int processId = 100,
        string className = "TestWindow",
        RectInt? outer = null,
        RectInt? visibleBounds = null,
        bool notificationPopup = false)
    {
        var outerRect = outer ?? new RectInt(100, 100, 400, 300);
        return new WindowDescriptor
        {
            Handle = H(handle),
            ProcessId = processId,
            ProcessName = processName,
            ClassName = className,
            IsTopLevel = topLevel,
            IsVisible = visible,
            IsMinimized = minimized,
            IsMaximized = maximized,
            IsCloaked = cloaked,
            IsToolWindow = tool,
            IsNoActivate = noActivate,
            IsTopMost = topMost,
            IsAppWindow = appWindow,
            HasSystemMenu = systemMenu,
            IsOwnProcess = own,
            IsShellSurface = shell,
            IsNotificationAreaPopup = notificationPopup,
            OuterBounds = outerRect,
            VisibleBounds = visibleBounds ?? outerRect,
        };
    }

    public static WindowDescriptor Visible(long handle, RectInt? outer = null) => Make(handle, outer: outer);

    public static AutomaticCenterEngine Engine(
        ExcludedProgramSet? exclusions = null,
        int stabilityDelayMs = AutomaticCenterEngine.DefaultStabilityDelayMs,
        int maxWaitMs = AutomaticCenterEngine.DefaultMaxWaitMs,
        int missingGraceMs = AutomaticCenterEngine.DefaultMissingWindowGraceMs)
    {
        return new AutomaticCenterEngine(exclusions, stabilityDelayMs, maxWaitMs, missingGraceMs);
    }
}

internal sealed class TemporaryDirectory : IDisposable
{
    public TemporaryDirectory()
    {
        Root = Path.Combine(Path.GetTempPath(), "WindowCenter.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string PathFor(string name) => Path.Combine(Root, name);

    public void Dispose()
    {
        const int attempts = 5;

        for (var attempt = 0; attempt < attempts; attempt++)
        {
            try
            {
                if (!Directory.Exists(Root))
                {
                    return;
                }

                foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }

                Directory.Delete(Root, recursive: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < attempts - 1)
            {
                Thread.Sleep(50);
            }
        }
    }
}
