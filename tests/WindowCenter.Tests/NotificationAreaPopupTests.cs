using WindowCenter.Core;

namespace WindowCenter.Tests;

public class NotificationAreaPopupDetectorTests
{
    private static readonly NotificationAreaRegion BottomTray = new(new RectInt(1961, 1528, 599, 72), 144);
    private static readonly NotificationAreaRegion QqTray = new(new RectInt(1673, 1528, 887, 72), 144);

    public static IEnumerable<object[]> ObservedTrayPopups()
    {
        yield return new object[]
        {
            "DeepSeek Harness", "Chrome_WidgetWin_1", true, false, new RectInt(1998, 1416, 335, 218),
        };
        yield return new object[]
        {
            "clash-verge.exe", "#32768", true, false, new RectInt(2084, 1169, 259, 411),
        };
        yield return new object[]
        {
            "steamwebhelper.exe", "SDL_app", true, false, new RectInt(2136, 898, 383, 682),
        };
        yield return new object[]
        {
            "OneDrive.exe", "OneDriveReactNativeWin32WindowClass", true, false, new RectInt(1896, 550, 540, 960),
        };
        yield return new object[]
        {
            "wetype_update.exe", "ConfigMenuWindow", true, true, new RectInt(2164, 1252, 381, 276),
        };
        yield return new object[]
        {
            "explorer.exe", "Xaml_WindowedPopupClass", false, true, new RectInt(2118, 1346, 312, 191),
        };
        yield return new object[]
        {
            "explorer.exe", "Xaml_WindowedPopupClass", false, true, new RectInt(2171, 1351, 289, 186),
        };
        yield return new object[]
        {
            "explorer.exe", "Xaml_WindowedPopupClass", false, true, new RectInt(2246, 1450, 268, 87),
        };
    }

    [Theory]
    [MemberData(nameof(ObservedTrayPopups))]
    public void Matches_ObservedTaskbarPopupShapes(
        string processName,
        string className,
        bool tool,
        bool noActivate,
        RectInt visibleBounds)
    {
        var window = TestHelpers.Make(
            1,
            processName: processName,
            className: className,
            tool: tool,
            noActivate: noActivate,
            outer: visibleBounds);

        Assert.True(NotificationAreaPopupDetector.Matches(window, BottomTray));
    }

    [Fact]
    public void Matches_ObservedQqTrayMenu_WithTopMostPopupStyle()
    {
        // QQNT 托盘状态菜单实测：无工具窗口/不可激活样式，临时改成置顶且无应用窗口/系统菜单样式。
        var window = TestHelpers.Make(
            1,
            processName: "QQ.exe",
            className: "Chrome_WidgetWin_1",
            topMost: true,
            outer: new RectInt(1842, 780, 219, 786));

        Assert.False(window.IsToolWindow);
        Assert.False(window.IsNoActivate);
        Assert.False(window.IsAppWindow);
        Assert.False(window.HasSystemMenu);
        Assert.True(NotificationAreaPopupDetector.HasTransientPopupStyle(window));
        Assert.True(NotificationAreaPopupDetector.Matches(window, QqTray));
    }

    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(false, false, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, true, false)]
    public void Matches_TopMostPopupStyle_RequiresNoAppWindowOrSystemMenu(
        bool topMost,
        bool appWindow,
        bool systemMenu,
        bool expected)
    {
        var window = TestHelpers.Make(
            1,
            topMost: topMost,
            appWindow: appWindow,
            systemMenu: systemMenu,
            outer: new RectInt(1842, 780, 219, 786));

        Assert.Equal(expected, NotificationAreaPopupDetector.HasTransientPopupStyle(window));
        Assert.Equal(expected, NotificationAreaPopupDetector.Matches(window, QqTray));
    }

    [Fact]
    public void Matches_RejectsOrdinaryAndQqMainLikeWindowsEvenAtNotificationArea()
    {
        var anchoredBounds = new RectInt(1842, 780, 219, 786);
        var ordinaryTopMostApp = TestHelpers.Make(
            1,
            topMost: true,
            appWindow: true,
            systemMenu: true,
            outer: anchoredBounds);
        var qqMainLike = TestHelpers.Make(
            2,
            processName: "QQ.exe",
            className: "Chrome_WidgetWin_1",
            systemMenu: true,
            outer: anchoredBounds);
        var toolWithSystemMenu = TestHelpers.Make(3, tool: true, appWindow: true, systemMenu: true, outer: anchoredBounds);

        Assert.False(NotificationAreaPopupDetector.Matches(ordinaryTopMostApp, QqTray));
        Assert.False(NotificationAreaPopupDetector.Matches(qqMainLike, QqTray));
        Assert.True(NotificationAreaPopupDetector.Matches(toolWithSystemMenu, QqTray));
    }

    [Fact]
    public void Matches_TopMostPopupStyleOutsideNotificationArea_IsRejected()
    {
        // QQ 会把同一个窗口先显示在旧位置，再移动到托盘上方；旧屏幕中心位置不得命中。
        var staleCenter = TestHelpers.Make(
            1,
            processName: "QQ.exe",
            className: "Chrome_WidgetWin_1",
            topMost: true,
            outer: new RectInt(1170, 371, 219, 786));
        var centered = staleCenter with
        {
            OuterBounds = new RectInt(800, 600, 900, 600),
            VisibleBounds = new RectInt(800, 600, 900, 600),
        };

        Assert.False(NotificationAreaPopupDetector.Matches(staleCenter, QqTray));
        Assert.False(NotificationAreaPopupDetector.Matches(centered, BottomTray));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void Matches_RequiresTransientWindowStyle(bool tool, bool noActivate, bool expected)
    {
        var window = TestHelpers.Make(
            1,
            tool: tool,
            noActivate: noActivate,
            outer: new RectInt(2118, 1346, 312, 191));

        Assert.Equal(expected, NotificationAreaPopupDetector.Matches(window, BottomTray));
    }

    [Fact]
    public void Matches_RejectsOrdinaryWindowEvenWhenItOverlapsNotificationArea()
    {
        var ordinary = TestHelpers.Make(1, outer: new RectInt(2118, 1346, 312, 191));
        var fullScreen = TestHelpers.Make(
            2,
            outer: new RectInt(0, 0, 2560, 1600),
            visibleBounds: new RectInt(0, 0, 2560, 1528));

        Assert.False(NotificationAreaPopupDetector.Matches(ordinary, BottomTray));
        Assert.False(NotificationAreaPopupDetector.Matches(fullScreen, BottomTray));
    }

    [Fact]
    public void Matches_RejectsToolAndNoActivateWindowsOutsideNotificationArea()
    {
        var centeredTool = TestHelpers.Make(1, tool: true, outer: new RectInt(1040, 598, 480, 340));
        var fullScreenOverlay = TestHelpers.Make(
            2,
            tool: true,
            noActivate: true,
            outer: new RectInt(0, 0, 2560, 1600),
            visibleBounds: new RectInt(0, 0, 2560, 1528));
        var leftSideMenu = TestHelpers.Make(3, tool: true, outer: new RectInt(260, 900, 280, 260));
        var otherMonitor = TestHelpers.Make(4, tool: true, outer: new RectInt(-1800, 1200, 300, 300));

        Assert.False(NotificationAreaPopupDetector.Matches(centeredTool, BottomTray));
        Assert.False(NotificationAreaPopupDetector.Matches(fullScreenOverlay, BottomTray));
        Assert.False(NotificationAreaPopupDetector.Matches(leftSideMenu, BottomTray));
        Assert.False(NotificationAreaPopupDetector.Matches(otherMonitor, BottomTray));
    }

    [Fact]
    public void Matches_HorizontalCenterMustBeInsideNotificationArea()
    {
        // 通知区域横向范围为 [1961, 2560]；中心恰好落在左边界算命中，向左半像素则不算。
        var onLeftBoundary = TestHelpers.Make(1, tool: true, outer: new RectInt(1911, 1416, 100, 100));
        var halfPixelLeft = TestHelpers.Make(2, tool: true, outer: new RectInt(1910, 1416, 100, 100));
        var onRightBoundary = TestHelpers.Make(3, tool: true, outer: new RectInt(2510, 1416, 100, 100));
        var halfPixelRight = TestHelpers.Make(4, tool: true, outer: new RectInt(2511, 1416, 100, 100));

        Assert.True(NotificationAreaPopupDetector.Matches(onLeftBoundary, BottomTray));
        Assert.False(NotificationAreaPopupDetector.Matches(halfPixelLeft, BottomTray));
        Assert.True(NotificationAreaPopupDetector.Matches(onRightBoundary, BottomTray));
        Assert.False(NotificationAreaPopupDetector.Matches(halfPixelRight, BottomTray));
    }

    [Theory]
    [InlineData(96, 24)]
    [InlineData(120, 30)]
    [InlineData(144, 36)]
    [InlineData(168, 42)]
    [InlineData(192, 48)]
    public void AnchorTolerancePixels_ScalesDipsByDpiAndRoundsUp(int dpi, int expected)
    {
        Assert.Equal(expected, NotificationAreaPopupDetector.GetAnchorTolerancePixels(dpi));
    }

    [Fact]
    public void AnchorTolerancePixels_RoundsFractionalPhysicalPixelsUp()
    {
        Assert.Equal(32, NotificationAreaPopupDetector.GetAnchorTolerancePixels(125));
        Assert.Equal(0, NotificationAreaPopupDetector.GetAnchorTolerancePixels(144, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => NotificationAreaPopupDetector.GetAnchorTolerancePixels(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => NotificationAreaPopupDetector.GetAnchorTolerancePixels(144, -1));
    }

    [Theory]
    [InlineData(96, 24, 24, true)]
    [InlineData(96, 25, 24, false)]
    [InlineData(144, 36, 36, true)]
    [InlineData(144, 37, 36, false)]
    [InlineData(192, 48, 48, true)]
    [InlineData(192, 49, 48, false)]
    public void Matches_BottomTaskbarGap_UsesDpiScaledInclusiveTolerance(
        int dpi,
        int gapPixels,
        int expectedTolerance,
        bool expected)
    {
        var region = new NotificationAreaRegion(new RectInt(1961, 1528, 599, 72), dpi);
        Assert.Equal(expectedTolerance, NotificationAreaPopupDetector.GetAnchorTolerancePixels(dpi));
        var bottom = region.Bounds.Top - gapPixels;
        var window = TestHelpers.Make(
            1,
            tool: true,
            outer: new RectInt(2150, bottom - 180, 310, 180));

        Assert.Equal(expected, NotificationAreaPopupDetector.Matches(window, region));
    }

    [Fact]
    public void Matches_OneDriveFlyout_WithTwelveDipGap_IsAccepted()
    {
        var window = TestHelpers.Make(1, tool: true, outer: new RectInt(1896, 550, 540, 960));

        Assert.Equal(18, BottomTray.Bounds.Top - window.VisibleBounds.Bottom);
        Assert.True(NotificationAreaPopupDetector.Matches(window, BottomTray));
        Assert.False(NotificationAreaPopupDetector.Matches(window, BottomTray, anchorToleranceDips: 11));
    }

    [Fact]
    public void Matches_TopTaskbar_AcceptsPopupBelowItWithinTolerance()
    {
        var topTray = new NotificationAreaRegion(new RectInt(1961, 0, 599, 72), 144);
        var near = TestHelpers.Make(1, noActivate: true, outer: new RectInt(2130, 108, 320, 260));
        var tooFar = TestHelpers.Make(2, noActivate: true, outer: new RectInt(2130, 109, 320, 260));

        Assert.True(NotificationAreaPopupDetector.Matches(near, topTray));
        Assert.False(NotificationAreaPopupDetector.Matches(tooFar, topTray));
    }

    [Theory]
    [InlineData(0, 1300, 72, 500, 90, 1400, 300, 200, true)]
    [InlineData(0, 1300, 72, 500, 109, 1400, 300, 200, false)]
    [InlineData(0, 1300, 72, 500, 90, 900, 300, 200, false)]
    [InlineData(2488, 1300, 72, 500, 2170, 1400, 300, 200, true)]
    [InlineData(2488, 1300, 72, 500, 2151, 1400, 300, 200, false)]
    [InlineData(2488, 1300, 72, 500, 2170, 1850, 300, 200, false)]
    public void Matches_VerticalTaskbars_AnchorAlongTrayAxisAndAcrossHorizontalGap(
        int trayX,
        int trayY,
        int trayWidth,
        int trayHeight,
        int windowX,
        int windowY,
        int windowWidth,
        int windowHeight,
        bool expected)
    {
        var region = new NotificationAreaRegion(new RectInt(trayX, trayY, trayWidth, trayHeight), 144);
        var window = TestHelpers.Make(
            1,
            tool: true,
            outer: new RectInt(windowX, windowY, windowWidth, windowHeight));

        Assert.Equal(expected, NotificationAreaPopupDetector.Matches(window, region));
    }

    [Fact]
    public void Matches_RequiresVisibleTopLevelCloakedFalseAndUsableBounds()
    {
        var normal = new RectInt(2118, 1346, 312, 191);
        Assert.False(NotificationAreaPopupDetector.Matches(
            TestHelpers.Make(1, tool: true, visible: false, outer: normal), BottomTray));
        Assert.False(NotificationAreaPopupDetector.Matches(
            TestHelpers.Make(1, tool: true, cloaked: true, outer: normal), BottomTray));
        Assert.False(NotificationAreaPopupDetector.Matches(
            TestHelpers.Make(1, tool: true, topLevel: false, outer: normal), BottomTray));
        Assert.False(NotificationAreaPopupDetector.Matches(
            TestHelpers.Make(1, tool: true, outer: normal, visibleBounds: new RectInt(2118, 1346, 0, 191)), BottomTray));
        Assert.False(NotificationAreaPopupDetector.Matches(
            TestHelpers.Make(1, tool: true, outer: new RectInt(0, 1528, 0, 72)), BottomTray));
    }

    [Fact]
    public void Matches_InvalidRegionOrTolerance_IsRejectedOrThrows()
    {
        var window = TestHelpers.Make(1, tool: true, outer: new RectInt(2118, 1346, 312, 191));

        var zeroDpiRegion = BottomTray with { Dpi = 0 };
        Assert.False(zeroDpiRegion.IsUsable);
        Assert.False(NotificationAreaPopupDetector.Matches(window, zeroDpiRegion));
        Assert.False(NotificationAreaPopupDetector.Matches(window, new NotificationAreaRegion(new RectInt(0, 0, 0, 0), 96)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            NotificationAreaPopupDetector.Matches(window, BottomTray, anchorToleranceDips: -1));
        Assert.Throws<ArgumentNullException>(() => NotificationAreaPopupDetector.Matches(null!, BottomTray));
    }

    [Fact]
    public void MatchesAny_UsesAnyAvailableTaskbarAndReturnsFalseWhenNoneMatch()
    {
        var window = TestHelpers.Make(1, tool: true, outer: new RectInt(2118, 1346, 312, 191));
        IReadOnlyList<NotificationAreaRegion> regions =
        [
            new NotificationAreaRegion(new RectInt(0, 0, 1920, 40), 96),
            BottomTray,
        ];
        IReadOnlyList<NotificationAreaRegion> noMatch =
        [
            new NotificationAreaRegion(new RectInt(0, 0, 1920, 40), 96),
        ];

        Assert.True(NotificationAreaPopupDetector.MatchesAny(window, regions));
        Assert.False(NotificationAreaPopupDetector.MatchesAny(window, noMatch));
        Assert.False(NotificationAreaPopupDetector.MatchesAny(window, Array.Empty<NotificationAreaRegion>()));
        Assert.Throws<ArgumentNullException>(() => NotificationAreaPopupDetector.MatchesAny(null!, regions));
        Assert.Throws<ArgumentNullException>(() => NotificationAreaPopupDetector.MatchesAny(window, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            NotificationAreaPopupDetector.MatchesAny(window, regions, anchorToleranceDips: -1));
    }
}

public class NotificationAreaPopupEligibilityTests
{
    [Theory]
    [InlineData(WindowCenteringPolicy.Automatic, true, false)]
    [InlineData(WindowCenteringPolicy.Automatic, false, true)]
    [InlineData(WindowCenteringPolicy.Automatic, true, true)]
    [InlineData(WindowCenteringPolicy.Manual, true, false)]
    [InlineData(WindowCenteringPolicy.Manual, false, true)]
    [InlineData(WindowCenteringPolicy.Manual, true, true)]
    public void Evaluator_FlaggedTrayPopup_IsAlwaysRejected(
        WindowCenteringPolicy policy,
        bool tool,
        bool noActivate)
    {
        var evaluator = new WindowEligibilityEvaluator(policy: policy);
        var window = TestHelpers.Make(
            1,
            tool: tool,
            noActivate: noActivate,
            notificationPopup: true,
            processName: "explorer.exe",
            className: "Xaml_WindowedPopupClass");

        var result = evaluator.Evaluate(window);

        Assert.False(result.IsEligible);
        Assert.Equal(WindowEligibilityReason.NotificationAreaPopup, result.Reason);
        Assert.False(evaluator.IsEligible(window));
    }

    [Fact]
    public void Evaluator_TrayPopupReason_TakesPrecedenceOverExcludedProgramAndTransientStyles()
    {
        var evaluator = new WindowEligibilityEvaluator(
            ExcludedProgramSet.From(["explorer.exe", "windowcenter.exe"]),
            WindowCenteringPolicy.Manual,
            TestHelpers.H(42));
        var window = TestHelpers.Make(
            42,
            own: true,
            tool: true,
            noActivate: true,
            processName: "explorer.exe",
            notificationPopup: true);

        // 即使传入手动自身授权句柄，标注为通知区域弹窗的窗口也仍然默认忽略。
        Assert.Equal(WindowEligibilityReason.NotificationAreaPopup, evaluator.Evaluate(window).Reason);
        var other = window with { Handle = TestHelpers.H(43), IsOwnProcess = false };
        Assert.Equal(WindowEligibilityReason.NotificationAreaPopup, evaluator.Evaluate(other).Reason);
        var ordinaryEvaluator = new WindowEligibilityEvaluator(policy: WindowCenteringPolicy.Manual);
        Assert.Equal(WindowEligibilityReason.OwnProcess, ordinaryEvaluator.Evaluate(window).Reason);
    }

    [Fact]
    public void Evaluator_UnflaggedToolAndNoActivateWindows_KeepExistingPolicyBehavior()
    {
        var automatic = new WindowEligibilityEvaluator(policy: WindowCenteringPolicy.Automatic);
        var manual = new WindowEligibilityEvaluator(policy: WindowCenteringPolicy.Manual);
        var tool = TestHelpers.Make(1, tool: true);
        var noActivate = TestHelpers.Make(2, noActivate: true);

        Assert.Equal(WindowEligibilityReason.ToolWindow, automatic.Evaluate(tool).Reason);
        Assert.Equal(WindowEligibilityReason.NoActivate, automatic.Evaluate(noActivate).Reason);
        Assert.Equal(WindowEligibilityReason.Eligible, manual.Evaluate(tool).Reason);
        Assert.Equal(WindowEligibilityReason.Eligible, manual.Evaluate(noActivate).Reason);
    }

    [Fact]
    public void PickPolicy_TrayPopup_IsNotOfferedAsProgramExclusion()
    {
        var window = TestHelpers.Make(
            1,
            tool: true,
            processName: "OneDrive.exe",
            className: "OneDriveReactNativeWin32WindowClass",
            notificationPopup: true);

        var result = WindowPickPolicy.Evaluate(window, new ExcludedProgramSet());

        Assert.Equal(WindowPickOutcome.ShellSurface, result.Outcome);
        Assert.Equal(string.Empty, result.ProgramName);
        Assert.False(result.IsEligible);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Engine_FlaggedTrayPopup_IsConsumedWithoutPendingOrOutput(bool tool, bool noActivate)
    {
        var engine = TestHelpers.Engine();
        var window = TestHelpers.Make(
            1,
            tool: tool,
            noActivate: noActivate,
            notificationPopup: true,
            outer: new RectInt(2118, 1346, 312, 191));
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([window], 0));
        Assert.Equal(0, engine.PendingCount);
        Assert.Equal(1, engine.TrackedWindowCount);
        Assert.Empty(engine.Observe([window], 120));
        Assert.Empty(engine.Observe([window], 1200));
        Assert.Equal(0, engine.PendingCount);
    }

    [Fact]
    public void Engine_QqMenu_FirstObservedAtStaleCenter_CancelsPendingWhenItAnchorsToTray()
    {
        var engine = TestHelpers.Engine();
        var staleCenter = TestHelpers.Make(
            1,
            processName: "QQ.exe",
            className: "Chrome_WidgetWin_1",
            topMost: true,
            outer: new RectInt(1170, 371, 219, 786));
        var anchoredBounds = new RectInt(1842, 780, 219, 786);
        var anchored = staleCenter with
        {
            OuterBounds = anchoredBounds,
            VisibleBounds = anchoredBounds,
            IsNotificationAreaPopup = NotificationAreaPopupDetector.Matches(staleCenter with
            {
                OuterBounds = anchoredBounds,
                VisibleBounds = anchoredBounds,
            }, new NotificationAreaRegion(new RectInt(1673, 1528, 887, 72), 144)),
        };
        engine.Enable([], 0);

        // 实测 QQ 显示初期可能仍停留在上次被移到的屏幕中心；此时尚未锚定托盘，引擎会先记为待办。
        Assert.False(staleCenter.IsNotificationAreaPopup);
        Assert.Empty(engine.Observe([staleCenter], 0));
        Assert.Equal(1, engine.PendingCount);

        // QQ 随后自行贴到托盘；锚定后的明确弹窗判定必须撤销待办，后续轮询也不得移动。
        Assert.True(anchored.IsNotificationAreaPopup);
        Assert.Empty(engine.Observe([anchored], 30));
        Assert.Equal(0, engine.PendingCount);
        Assert.Equal(1, engine.TrackedWindowCount);
        Assert.Empty(engine.Observe([anchored], 150));
        Assert.Empty(engine.Observe([anchored], 120));
        Assert.Empty(engine.Observe([anchored], 1000));
        Assert.Equal(0, engine.PendingCount);
    }
}
