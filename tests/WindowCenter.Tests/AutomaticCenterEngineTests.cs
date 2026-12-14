using WindowCenter.Core;

namespace WindowCenter.Tests;

public class AutomaticCenterEngineTests
{
    private static readonly RectInt DefaultRect = new(100, 100, 400, 300);
    private static readonly RectInt MovedRect = new(180, 140, 400, 300);

    [Fact]
    public void NewVisibleWindow_IsReturnedExactlyOnce_AfterStayingStableFor120Ms()
    {
        var engine = TestHelpers.Engine();
        var window = TestHelpers.Make(1);

        engine.Enable([], 0);
        Assert.True(engine.IsEnabled);
        Assert.Equal(AutomaticCenterEngine.DefaultStabilityDelayMs, engine.StabilityDelayMs);
        Assert.Equal(AutomaticCenterEngine.DefaultMaxWaitMs, engine.MaxWaitMs);

        Assert.Empty(engine.Observe([window], 0));
        Assert.Equal(1, engine.TrackedWindowCount);
        Assert.Equal(1, engine.PendingCount);

        Assert.Empty(engine.Observe([window], 50));
        Assert.Empty(engine.Observe([window], 119));
        Assert.Equal(1, engine.PendingCount);

        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([window], 120));
        Assert.Equal(0, engine.PendingCount);
        Assert.Equal(1, engine.TrackedWindowCount);

        Assert.Empty(engine.Observe([window], 121));
        Assert.Empty(engine.Observe([window], 240));
        Assert.Empty(engine.Observe([window], 1000));
        Assert.Empty(engine.Observe([TestHelpers.Make(1)], 1001));
    }

    [Fact]
    public void NewVisibleWindow_At120Boundary_OnlyOutputsWhenDue()
    {
        var engine = TestHelpers.Engine();
        var window = TestHelpers.Make(1);
        engine.Enable([], 5000);

        Assert.Empty(engine.Observe([window], 5000));
        Assert.Empty(engine.Observe([window], 5119));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([window], 5120));
    }

    [Fact]
    public void InjectedDurations_AreUsedInsteadOfDefaults()
    {
        var engine = TestHelpers.Engine(stabilityDelayMs: 50, maxWaitMs: 100, missingGraceMs: 25);
        var window = TestHelpers.Make(1);

        Assert.Equal(50, engine.StabilityDelayMs);
        Assert.Equal(100, engine.MaxWaitMs);
        Assert.Equal(25, engine.MissingWindowGraceMs);

        engine.Enable([], 1000);
        Assert.Empty(engine.Observe([window], 1000));
        Assert.Empty(engine.Observe([window], 1049));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([window], 1050));
        Assert.Empty(engine.Observe([window], 1060));
    }

    [Fact]
    public void ZeroDelays_OutputImmediatelyOnAppearance()
    {
        var engine = TestHelpers.Engine(stabilityDelayMs: 0, maxWaitMs: 0, missingGraceMs: 0);
        engine.Enable([], 0);

        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([TestHelpers.Make(1)], 0));
        Assert.Empty(engine.Observe([TestHelpers.Make(1)], 1));
    }

    [Theory]
    [InlineData(-1, 800, 300)]
    [InlineData(120, -1, 300)]
    [InlineData(120, 800, -1)]
    [InlineData(120, 119, 300)]
    public void Constructor_RejectsInvalidDurations(int stabilityDelayMs, int maxWaitMs, int missingGraceMs)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new AutomaticCenterEngine(null, stabilityDelayMs, maxWaitMs, missingGraceMs));
    }

    [Fact]
    public void Stability_ResetsOnPositionChange()
    {
        var engine = TestHelpers.Engine();
        var first = TestHelpers.Make(1, outer: DefaultRect);
        var moved = TestHelpers.Make(1, outer: MovedRect);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([first], 0));
        Assert.Empty(engine.Observe([first], 50));
        Assert.Empty(engine.Observe([moved], 100));
        Assert.Empty(engine.Observe([moved], 150));
        Assert.Empty(engine.Observe([moved], 219));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([moved], 220));
        Assert.Empty(engine.Observe([moved], 221));
    }

    [Fact]
    public void Stability_ResetsOnSizeChange()
    {
        var engine = TestHelpers.Engine();
        var before = new RectInt(100, 100, 400, 300);
        var resized = new RectInt(100, 100, 450, 300);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([TestHelpers.Make(1, outer: before)], 0));
        Assert.Empty(engine.Observe([TestHelpers.Make(1, outer: resized)], 100));
        Assert.Empty(engine.Observe([TestHelpers.Make(1, outer: resized)], 219));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([TestHelpers.Make(1, outer: resized)], 220));
    }

    [Fact]
    public void Stability_ResetsWhenOnlyVisibleBoundsChange()
    {
        var engine = TestHelpers.Engine();
        var outer = new RectInt(100, 100, 420, 320);
        var firstVisible = new RectInt(108, 108, 400, 300);
        var secondVisible = new RectInt(110, 108, 398, 300);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([TestHelpers.Make(1, outer: outer, visibleBounds: firstVisible)], 0));
        Assert.Empty(engine.Observe([TestHelpers.Make(1, outer: outer, visibleBounds: secondVisible)], 100));
        Assert.Empty(engine.Observe([TestHelpers.Make(1, outer: outer, visibleBounds: secondVisible)], 219));
        Assert.Equal(
            new[] { TestHelpers.H(1) },
            engine.Observe([TestHelpers.Make(1, outer: outer, visibleBounds: secondVisible)], 220));
    }

    [Fact]
    public void Stability_DoesNotResetWhenSnapshotRecordsAreEqual()
    {
        var engine = TestHelpers.Engine();
        engine.Enable([], 0);

        for (var t = 0; t < 120; t += 10)
        {
            // 每次都是新对象，但外/可见矩形相同；不能因为引用不同而重置稳定计时。
            Assert.Empty(engine.Observe([TestHelpers.Make(1, outer: new RectInt(100, 100, 400, 300))], t));
        }

        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([TestHelpers.Make(1)], 120));
    }

    [Fact]
    public void GeometryThatKeepsChangingPast800Ms_IsSkipped_AndThatAppearanceNeverRetriggers()
    {
        var engine = TestHelpers.Engine();
        engine.Enable([], 0);

        WindowDescriptor At(int t) => TestHelpers.Make(1, outer: new RectInt(100 + t, 100, 400, 300));

        for (var t = 0; t <= 700; t += 100)
        {
            Assert.Empty(engine.Observe([At(t)], t));
        }

        // 最后一次移动在 700ms：要在 820ms 才满 120ms，超出 800ms 总等待预算。
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([At(700)], 800));
        Assert.Equal(1, engine.PendingCount);

        Assert.Empty(engine.Observe([At(700)], 801));
        Assert.Equal(0, engine.PendingCount);
        Assert.Equal(1, engine.TrackedWindowCount);

        Assert.Empty(engine.Observe([At(700)], 900));
        Assert.Empty(engine.Observe([At(700)], 1000));
        Assert.Empty(engine.Observe([At(700)], 2000));
        Assert.Equal(0, engine.PendingCount);
    }

    [Fact]
    public void BudgetBoundary_StreakCompletingExactlyAtDeadlineOutputs_OneMsLaterDoesNot()
    {
        var first = TestHelpers.Make(1, outer: DefaultRect);
        var firstMoved = TestHelpers.Make(1, outer: MovedRect);

        var okEngine = TestHelpers.Engine();
        okEngine.Enable([], 0);
        Assert.Empty(okEngine.Observe([first], 0));
        Assert.Empty(okEngine.Observe([firstMoved], 680));
        Assert.Empty(okEngine.Observe([firstMoved], 799));
        Assert.Equal(new[] { TestHelpers.H(1) }, okEngine.Observe([firstMoved], 800));
        Assert.Empty(okEngine.Observe([firstMoved], 801));

        var second = TestHelpers.Make(2, outer: DefaultRect);
        var secondMoved = TestHelpers.Make(2, outer: MovedRect);

        var tooLateEngine = TestHelpers.Engine();
        tooLateEngine.Enable([], 0);
        Assert.Empty(tooLateEngine.Observe([second], 0));
        Assert.Empty(tooLateEngine.Observe([secondMoved], 681));
        Assert.Empty(tooLateEngine.Observe([secondMoved], 799));
        Assert.Equal(1, tooLateEngine.PendingCount);
        Assert.Empty(tooLateEngine.Observe([secondMoved], 800));
        Assert.Equal(1, tooLateEngine.PendingCount);

        Assert.Empty(tooLateEngine.Observe([secondMoved], 801));
        Assert.Equal(0, tooLateEngine.PendingCount);
        Assert.Empty(tooLateEngine.Observe([secondMoved], 1000));
        Assert.Empty(tooLateEngine.Observe([secondMoved], 5000));
    }

    [Fact]
    public void LatePoll_AlreadyStableStreakOutputs_StillChangingStreakTimesOut()
    {
        var stableEngine = TestHelpers.Engine();
        var stableWindow = TestHelpers.Make(1);
        stableEngine.Enable([], 0);
        Assert.Empty(stableEngine.Observe([stableWindow], 0));
        // 轮询间隔很大，但矩形自 0ms 起未曾改变，逻辑上在 120ms 已满足稳定性。
        Assert.Equal(new[] { TestHelpers.H(1) }, stableEngine.Observe([stableWindow], 900));

        var changingEngine = TestHelpers.Engine();
        var before = TestHelpers.Make(1, outer: DefaultRect);
        var after = TestHelpers.Make(1, outer: MovedRect);
        changingEngine.Enable([], 0);
        Assert.Empty(changingEngine.Observe([before], 0));
        // 900ms 时才第一次观察到变化：新的稳定段不可能在 800ms 预算内完成。
        Assert.Empty(changingEngine.Observe([after], 900));
        Assert.Equal(0, changingEngine.PendingCount);
        Assert.Empty(changingEngine.Observe([after], 1020));
        Assert.Empty(changingEngine.Observe([after], 2000));
    }

    [Fact]
    public void NewWindow_FirstObservedHidden_ThenVisible_TriggersOnlyOnVisibilityEdge()
    {
        var engine = TestHelpers.Engine();
        var hidden = TestHelpers.Make(1, visible: false);
        var shown = TestHelpers.Make(1);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([hidden], 0));
        Assert.Equal(1, engine.TrackedWindowCount);
        Assert.Equal(0, engine.PendingCount);
        Assert.Empty(engine.Observe([hidden], 50));

        Assert.Empty(engine.Observe([shown], 100));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([shown], 219));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([shown], 220));
        Assert.Empty(engine.Observe([shown], 500));
    }

    [Fact]
    public void Enable_VisibleBaseline_IsNotRetroactivelyTriggered()
    {
        var engine = TestHelpers.Engine();
        var window = TestHelpers.Make(1);
        engine.Enable([window], 0);

        Assert.Equal(1, engine.TrackedWindowCount);
        Assert.Equal(0, engine.PendingCount);
        Assert.Empty(engine.Observe([window], 0));
        Assert.Empty(engine.Observe([window], 100));
        Assert.Empty(engine.Observe([window], 121));
        Assert.Empty(engine.Observe([window], 500));
        Assert.Empty(engine.Observe([window], 5000));
        Assert.Equal(0, engine.PendingCount);
    }

    [Fact]
    public void Enable_HiddenExistingWindow_BecomesVisibleOnlyAfterEnable_Triggers()
    {
        var engine = TestHelpers.Engine();
        var hidden = TestHelpers.Make(1, visible: false);
        var shown = TestHelpers.Make(1);
        engine.Enable([hidden], 0);

        Assert.Empty(engine.Observe([hidden], 50));
        Assert.Equal(0, engine.PendingCount);
        Assert.Empty(engine.Observe([shown], 100));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([shown], 219));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([shown], 220));
        Assert.Empty(engine.Observe([shown], 500));
    }

    [Fact]
    public void BaselineWindow_HiddenThenReshown_TriggersAgain()
    {
        var engine = TestHelpers.Engine();
        engine.Enable([TestHelpers.Make(1)], 0);

        Assert.Empty(engine.Observe([TestHelpers.Make(1)], 100));
        Assert.Empty(engine.Observe([TestHelpers.Make(1, visible: false)], 200));
        Assert.Empty(engine.Observe([TestHelpers.Make(1)], 250));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([TestHelpers.Make(1)], 369));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([TestHelpers.Make(1)], 370));
        Assert.Empty(engine.Observe([TestHelpers.Make(1)], 500));
    }

    [Fact]
    public void BaselineMinimizedWindow_RestoreDoesNotTrigger_UntilHiddenAndShownAgain()
    {
        var engine = TestHelpers.Engine();
        var minimized = TestHelpers.Make(1, minimized: true);
        var normal = TestHelpers.Make(1);
        engine.Enable([minimized], 0);

        Assert.Empty(engine.Observe([minimized], 50));
        Assert.Empty(engine.Observe([normal], 100));
        Assert.Equal(0, engine.PendingCount);
        Assert.Empty(engine.Observe([normal], 220));
        Assert.Empty(engine.Observe([normal], 500));

        // 再次最小化再还原也不是新的 WS_VISIBLE 出现。
        Assert.Empty(engine.Observe([minimized], 600));
        Assert.Empty(engine.Observe([normal], 700));
        Assert.Empty(engine.Observe([normal], 1000));
        Assert.Equal(0, engine.PendingCount);

        Assert.Empty(engine.Observe([TestHelpers.Make(1, visible: false)], 1010));
        Assert.Empty(engine.Observe([normal], 1020));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([normal], 1139));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([normal], 1140));
    }

    [Fact]
    public void BaselineMaximizedWindow_RestoreDoesNotTrigger_UntilHiddenAndShownAgain()
    {
        var engine = TestHelpers.Engine();
        var maximized = TestHelpers.Make(1, maximized: true);
        var normal = TestHelpers.Make(1);
        engine.Enable([maximized], 0);

        Assert.Empty(engine.Observe([maximized], 50));
        Assert.Empty(engine.Observe([normal], 100));
        Assert.Empty(engine.Observe([normal], 220));
        Assert.Empty(engine.Observe([normal], 1000));
        Assert.Equal(0, engine.PendingCount);

        Assert.Empty(engine.Observe([TestHelpers.Make(1, visible: false)], 1010));
        Assert.Empty(engine.Observe([normal], 1020));
        Assert.Empty(engine.Observe([normal], 1139));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([normal], 1140));
    }

    [Fact]
    public void BaselineCloakedWindow_UncloakDoesNotTrigger_UntilHiddenAndShownAgain()
    {
        var engine = TestHelpers.Engine();
        var cloaked = TestHelpers.Make(1, cloaked: true);
        var uncloaked = TestHelpers.Make(1);
        engine.Enable([cloaked], 0);

        Assert.Empty(engine.Observe([cloaked], 50));
        Assert.Empty(engine.Observe([uncloaked], 100));
        Assert.Empty(engine.Observe([uncloaked], 220));
        Assert.Empty(engine.Observe([uncloaked], 1000));
        Assert.Equal(0, engine.PendingCount);

        Assert.Empty(engine.Observe([TestHelpers.Make(1, visible: false)], 1010));
        Assert.Empty(engine.Observe([uncloaked], 1020));
        Assert.Empty(engine.Observe([uncloaked], 1139));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([uncloaked], 1140));
    }

    [Fact]
    public void NewWindow_InitiallyMinimizedOrMaximized_IsConsumed_AndRestoreDoesNotTrigger()
    {
        var cases = new (string Name, WindowDescriptor Blocked)[]
        {
            ("minimized", TestHelpers.Make(1, minimized: true)),
            ("maximized", TestHelpers.Make(1, maximized: true)),
        };

        foreach (var (name, blocked) in cases)
        {
            var engine = TestHelpers.Engine();
            var normal = TestHelpers.Make(1);
            engine.Enable([], 0);

            Assert.Empty(engine.Observe([blocked], 0));
            Assert.True(engine.TrackedWindowCount == 1, name);
            Assert.True(engine.PendingCount == 0, name);
            Assert.Empty(engine.Observe([normal], 50));
            Assert.Empty(engine.Observe([normal], 100));
            Assert.Empty(engine.Observe([normal], 220));
            Assert.Empty(engine.Observe([normal], 1000));
            Assert.True(engine.PendingCount == 0, name);

            // 只有先隐藏再重新可见，才构成下一次出现。
            Assert.Empty(engine.Observe([TestHelpers.Make(1, visible: false)], 1010));
            Assert.Empty(engine.Observe([normal], 1020));
            Assert.True(engine.PendingCount == 1, name);
            Assert.Empty(engine.Observe([normal], 1139));
            Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([normal], 1140));
        }
    }

    [Fact]
    public void NewWindow_InitiallyCloaked_EntersPending_AndCentersAfterUncloakAndStability()
    {
        var engine = TestHelpers.Engine();
        var cloaked = TestHelpers.Make(1, cloaked: true);
        var uncloaked = TestHelpers.Make(1);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([cloaked], 0));
        Assert.Equal(1, engine.TrackedWindowCount);
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([cloaked], 50));
        Assert.Empty(engine.Observe([cloaked], 100));
        Assert.Equal(1, engine.PendingCount);

        // 100ms 取消隐藏：cloaked 期间不计稳定时长，从 100ms 起重新累计 120ms。
        Assert.Empty(engine.Observe([uncloaked], 100));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([uncloaked], 120));
        Assert.Empty(engine.Observe([uncloaked], 219));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([uncloaked], 220));
        Assert.Empty(engine.Observe([uncloaked], 221));
        Assert.Equal(0, engine.PendingCount);
    }

    [Fact]
    public void PendingWindow_TemporarilyCloaked_RetainsOccurrence_AndRecountsStabilityAfterUncloak()
    {
        var engine = TestHelpers.Engine();
        var normal = TestHelpers.Make(1);
        var cloaked = TestHelpers.Make(1, cloaked: true);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([normal], 0));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([cloaked], 40));
        Assert.Equal(1, engine.PendingCount);
        // 不能按 0ms 时的稳定段在 120ms 输出。
        Assert.Empty(engine.Observe([cloaked], 120));
        Assert.Empty(engine.Observe([cloaked], 150));
        Assert.Equal(1, engine.PendingCount);

        Assert.Empty(engine.Observe([normal], 200));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([normal], 319));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([normal], 320));
        Assert.Empty(engine.Observe([normal], 321));
        Assert.Equal(0, engine.PendingCount);
    }

    [Fact]
    public void NewWindow_ThatStaysCloakedPastBudget_IsSkipped_AndLaterUncloakDoesNotRetrigger()
    {
        var engine = TestHelpers.Engine();
        var cloaked = TestHelpers.Make(1, cloaked: true);
        var uncloaked = TestHelpers.Make(1);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([cloaked], 0));
        Assert.Empty(engine.Observe([cloaked], 400));
        Assert.Empty(engine.Observe([cloaked], 800));
        Assert.Equal(1, engine.PendingCount);

        Assert.Empty(engine.Observe([cloaked], 801));
        Assert.Equal(0, engine.PendingCount);
        Assert.Equal(1, engine.TrackedWindowCount);

        Assert.Empty(engine.Observe([uncloaked], 900));
        Assert.Empty(engine.Observe([uncloaked], 1020));
        Assert.Empty(engine.Observe([uncloaked], 2000));
        Assert.Equal(0, engine.PendingCount);

        // 必须先隐藏再显示，才开启下一次出现。
        Assert.Empty(engine.Observe([TestHelpers.Make(1, visible: false)], 2010));
        Assert.Empty(engine.Observe([uncloaked], 2020));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([uncloaked], 2139));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([uncloaked], 2140));
    }

    [Fact]
    public void CloakedWindow_UncloakingTooLateForRemainingBudget_IsSkipped()
    {
        var engine = TestHelpers.Engine();
        var cloaked = TestHelpers.Make(1, cloaked: true);
        var uncloaked = TestHelpers.Make(1);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([cloaked], 0));
        Assert.Equal(1, engine.PendingCount);

        // 750ms 才取消隐藏：最早 870ms 才满稳定时长，超出 800ms 总预算。
        Assert.Empty(engine.Observe([uncloaked], 750));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([uncloaked], 800));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([uncloaked], 801));
        Assert.Equal(0, engine.PendingCount);
        Assert.Empty(engine.Observe([uncloaked], 870));
        Assert.Empty(engine.Observe([uncloaked], 1000));
    }

    [Fact]
    public void BaselineVisibleWindow_AfterOutput_CloakAndUncloakOnly_DoNotStartANewOccurrence()
    {
        var engine = TestHelpers.Engine();
        var normal = TestHelpers.Make(1);
        var cloaked = TestHelpers.Make(1, cloaked: true);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([normal], 0));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([normal], 120));
        Assert.Equal(0, engine.PendingCount);

        Assert.Empty(engine.Observe([cloaked], 200));
        Assert.Empty(engine.Observe([normal], 300));
        Assert.Empty(engine.Observe([normal], 420));
        Assert.Empty(engine.Observe([normal], 1000));
        Assert.Equal(0, engine.PendingCount);
    }

    [Fact]
    public void NewWindow_InitiallyToolNoActivateOwnShellOrNonTopLevel_IsConsumed_AndFlagChangesDoNotBackfill()
    {
        var cases = new (string Name, WindowDescriptor Blocked, WindowDescriptor Cleared)[]
        {
            ("tool", TestHelpers.Make(1, tool: true), TestHelpers.Make(1)),
            ("no-activate", TestHelpers.Make(1, noActivate: true), TestHelpers.Make(1)),
            ("own-process", TestHelpers.Make(1, own: true), TestHelpers.Make(1)),
            ("shell-surface", TestHelpers.Make(1, shell: true), TestHelpers.Make(1)),
            ("not-top-level", TestHelpers.Make(1, topLevel: false), TestHelpers.Make(1)),
        };

        foreach (var (name, blocked, cleared) in cases)
        {
            var engine = TestHelpers.Engine();
            engine.Enable([], 0);

            Assert.Empty(engine.Observe([blocked], 0));
            Assert.True(engine.TrackedWindowCount == 1, name);
            Assert.True(engine.PendingCount == 0, name);

            Assert.Empty(engine.Observe([cleared], 50));
            Assert.Empty(engine.Observe([cleared], 200));
            Assert.Empty(engine.Observe([cleared], 1000));
            Assert.True(engine.PendingCount == 0, name);

            Assert.Empty(engine.Observe([TestHelpers.Make(1, visible: false)], 1010));
            Assert.Empty(engine.Observe([cleared], 1020));
            Assert.True(engine.PendingCount == 1, name);
            Assert.Empty(engine.Observe([cleared], 1139));
            Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([cleared], 1140));
        }
    }

    [Fact]
    public void NewWindow_InitiallyExcluded_IsConsumed_AndRemovingFromExclusionsDoesNotBackfill()
    {
        var exclusions = ExcludedProgramSet.From(["blocked"]);
        var engine = TestHelpers.Engine(exclusions);
        var blocked = TestHelpers.Make(1, processName: "C:\\Apps\\Blocked.EXE");
        var normal = TestHelpers.Make(1);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([blocked], 0));
        Assert.Equal(0, engine.PendingCount);

        Assert.True(exclusions.Remove("C:/Program Files/Blocked.exe"));
        Assert.Empty(engine.Observe([blocked], 50));
        Assert.Empty(engine.Observe([blocked], 200));
        Assert.Empty(engine.Observe([blocked], 1000));
        Assert.Equal(0, engine.PendingCount);

        Assert.Empty(engine.Observe([TestHelpers.Make(1, visible: false)], 1010));
        Assert.Empty(engine.Observe([blocked], 1020));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([blocked], 1139));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([blocked], 1140));
    }

    [Fact]
    public void HardIneligibility_TakesPrecedenceOverTransientCloakOrInvalidBounds()
    {
        // 工具窗口即使刚出现时 cloaked，也必须立即消费本次出现。
        var toolEngine = TestHelpers.Engine();
        var toolCloaked = TestHelpers.Make(1, tool: true, cloaked: true);
        var toolUncloaked = TestHelpers.Make(1, tool: true);
        toolEngine.Enable([], 0);
        Assert.Empty(toolEngine.Observe([toolCloaked], 0));
        Assert.Equal(0, toolEngine.PendingCount);
        Assert.Empty(toolEngine.Observe([toolUncloaked], 10));
        Assert.Empty(toolEngine.Observe([toolUncloaked], 200));
        Assert.Empty(toolEngine.Observe([toolUncloaked], 1000));
        Assert.Equal(0, toolEngine.PendingCount);

        // 排除应用即使初始面积无效，也必须立即消费本次出现；稍后移除排除且面积有效不补触发。
        var exclusions = ExcludedProgramSet.From(["blocked"]);
        var excludedEngine = TestHelpers.Engine(exclusions);
        var excludedInvalid = TestHelpers.Make(
            1,
            processName: "blocked.exe",
            outer: new RectInt(0, 0, 0, 0),
            visibleBounds: new RectInt(0, 0, 0, 0));
        var excludedValid = TestHelpers.Make(1, processName: "blocked.exe");
        excludedEngine.Enable([], 0);
        Assert.Empty(excludedEngine.Observe([excludedInvalid], 0));
        Assert.Equal(0, excludedEngine.PendingCount);
        Assert.True(exclusions.Remove("BLOCKED"));
        Assert.Empty(excludedEngine.Observe([excludedValid], 10));
        Assert.Empty(excludedEngine.Observe([excludedValid], 200));
        Assert.Empty(excludedEngine.Observe([excludedValid], 1000));
        Assert.Equal(0, excludedEngine.PendingCount);

        // 隐藏后重新可见才是新的出现。
        Assert.Empty(excludedEngine.Observe([TestHelpers.Make(1, processName: "blocked.exe", visible: false)], 1010));
        Assert.Empty(excludedEngine.Observe([excludedValid], 1020));
        Assert.Equal(1, excludedEngine.PendingCount);
        Assert.Empty(excludedEngine.Observe([excludedValid], 1139));
        Assert.Equal(new[] { TestHelpers.H(1) }, excludedEngine.Observe([excludedValid], 1140));
    }

    [Fact]
    public void NewWindow_InitiallyInvalidBounds_WaitsForValidGeometry_ThenCenters()
    {
        var engine = TestHelpers.Engine();
        var invalid = TestHelpers.Make(
            1,
            outer: new RectInt(0, 0, 0, 0),
            visibleBounds: new RectInt(0, 0, 0, 0));
        var valid = TestHelpers.Make(1);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([invalid], 0));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([invalid], 50));
        Assert.Equal(1, engine.PendingCount);

        Assert.Empty(engine.Observe([valid], 100));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([valid], 219));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([valid], 220));
        Assert.Empty(engine.Observe([valid], 221));
    }

    [Fact]
    public void NewWindow_WithInvalidBoundsBeyondBudget_IsSkipped_AndLaterValidBoundsDoNotRetrigger()
    {
        var engine = TestHelpers.Engine();
        var invalid = TestHelpers.Make(
            1,
            outer: new RectInt(0, 0, 0, 0),
            visibleBounds: new RectInt(0, 0, 0, 0));
        var valid = TestHelpers.Make(1);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([invalid], 0));
        Assert.Empty(engine.Observe([invalid], 400));
        Assert.Empty(engine.Observe([invalid], 800));
        Assert.Equal(1, engine.PendingCount);

        Assert.Empty(engine.Observe([invalid], 801));
        Assert.Equal(0, engine.PendingCount);

        Assert.Empty(engine.Observe([valid], 900));
        Assert.Empty(engine.Observe([valid], 1100));
        Assert.Empty(engine.Observe([valid], 2000));
        Assert.Equal(0, engine.PendingCount);

        Assert.Empty(engine.Observe([TestHelpers.Make(1, visible: false)], 2010));
        Assert.Empty(engine.Observe([valid], 2020));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([valid], 2139));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([valid], 2140));
    }

    [Fact]
    public void PendingWindow_TemporarilyInvalidBounds_ResetsStabilityClock()
    {
        var engine = TestHelpers.Engine();
        var valid = TestHelpers.Make(1);
        var invalid = TestHelpers.Make(
            1,
            outer: new RectInt(0, 0, 0, 0),
            visibleBounds: new RectInt(0, 0, 0, 0));
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([valid], 0));
        Assert.Empty(engine.Observe([valid], 100));
        Assert.Empty(engine.Observe([invalid], 110));
        Assert.Equal(1, engine.PendingCount);

        Assert.Empty(engine.Observe([valid], 150));
        Assert.Empty(engine.Observe([valid], 269));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([valid], 270));
        Assert.Empty(engine.Observe([valid], 271));
    }

    [Fact]
    public void PendingWindow_BecomesToolOrNoActivate_CancelsOccurrence_AndClearingFlagDoesNotResume()
    {
        var cases = new (string Name, WindowDescriptor Blocked)[]
        {
            ("tool", TestHelpers.Make(1, tool: true)),
            ("no-activate", TestHelpers.Make(1, noActivate: true)),
        };

        foreach (var (name, blocked) in cases)
        {
            var engine = TestHelpers.Engine();
            var normal = TestHelpers.Make(1);
            engine.Enable([], 0);

            Assert.Empty(engine.Observe([normal], 0));
            Assert.Equal(1, engine.PendingCount);
            Assert.Empty(engine.Observe([blocked], 50));
            Assert.True(engine.PendingCount == 0, name);

            Assert.Empty(engine.Observe([normal], 60));
            Assert.Empty(engine.Observe([normal], 100));
            Assert.Empty(engine.Observe([normal], 220));
            Assert.Empty(engine.Observe([normal], 1000));
            Assert.True(engine.PendingCount == 0, name);

            Assert.Empty(engine.Observe([TestHelpers.Make(1, visible: false)], 1010));
            Assert.Empty(engine.Observe([normal], 1020));
            Assert.Empty(engine.Observe([normal], 1139));
            Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([normal], 1140));
        }
    }

    [Fact]
    public void PendingWindow_BecomesExcluded_CancelsOccurrence_AndRemovingExclusionDoesNotResume()
    {
        var exclusions = new ExcludedProgramSet();
        var engine = TestHelpers.Engine(exclusions);
        var normal = TestHelpers.Make(1);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([normal], 0));
        Assert.Equal(1, engine.PendingCount);
        Assert.True(exclusions.Add("notepad"));
        Assert.Empty(engine.Observe([normal], 50));
        Assert.Equal(0, engine.PendingCount);

        Assert.True(exclusions.Remove("C:/Apps/NOTEPAD.EXE"));
        Assert.Empty(engine.Observe([normal], 60));
        Assert.Empty(engine.Observe([normal], 220));
        Assert.Empty(engine.Observe([normal], 1000));
        Assert.Equal(0, engine.PendingCount);

        Assert.Empty(engine.Observe([TestHelpers.Make(1, visible: false)], 1010));
        Assert.Empty(engine.Observe([normal], 1020));
        Assert.Empty(engine.Observe([normal], 1139));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([normal], 1140));
    }

    [Fact]
    public void PendingWindow_BecomesMinimizedOrMaximized_CancelsOccurrence_AndRestoreDoesNotRetrigger()
    {
        var cases = new (string Name, WindowDescriptor Blocked)[]
        {
            ("minimized", TestHelpers.Make(1, minimized: true)),
            ("maximized", TestHelpers.Make(1, maximized: true)),
        };

        foreach (var (name, blocked) in cases)
        {
            var engine = TestHelpers.Engine();
            var normal = TestHelpers.Make(1);
            engine.Enable([], 0);

            Assert.Empty(engine.Observe([normal], 0));
            Assert.Equal(1, engine.PendingCount);
            Assert.Empty(engine.Observe([blocked], 50));
            Assert.True(engine.PendingCount == 0, name);

            Assert.Empty(engine.Observe([normal], 100));
            Assert.Empty(engine.Observe([normal], 200));
            Assert.Empty(engine.Observe([normal], 1000));
            Assert.True(engine.PendingCount == 0, name);

            Assert.Empty(engine.Observe([TestHelpers.Make(1, visible: false)], 1010));
            Assert.Empty(engine.Observe([normal], 1020));
            Assert.True(engine.PendingCount == 1, name);
            Assert.Empty(engine.Observe([normal], 1139));
            Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([normal], 1140));
        }
    }

    [Fact]
    public void HiddenWindow_CancelsPending_AndReshowStartsANewStabilityWindow()
    {
        var engine = TestHelpers.Engine();
        var normal = TestHelpers.Make(1);
        var hidden = TestHelpers.Make(1, visible: false);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([normal], 0));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([hidden], 60));
        Assert.Equal(0, engine.PendingCount);
        Assert.Equal(1, engine.TrackedWindowCount);
        Assert.Empty(engine.Observe([hidden], 80));

        Assert.Empty(engine.Observe([normal], 100));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([normal], 120));
        Assert.Empty(engine.Observe([normal], 219));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([normal], 220));
        Assert.Empty(engine.Observe([normal], 221));
    }

    [Fact]
    public void AfterOutput_MovingOrResizingDoesNotRetrigger_ButHideThenShowDoes()
    {
        var engine = TestHelpers.Engine();
        var first = TestHelpers.Make(1, outer: DefaultRect);
        var moved = TestHelpers.Make(1, outer: MovedRect);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([first], 0));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([first], 120));
        Assert.Equal(0, engine.PendingCount);

        Assert.Empty(engine.Observe([moved], 200));
        Assert.Empty(engine.Observe([moved], 320));
        Assert.Empty(engine.Observe([moved], 500));
        Assert.Empty(engine.Observe([moved], 1000));
        Assert.Equal(0, engine.PendingCount);

        Assert.Empty(engine.Observe([TestHelpers.Make(1, visible: false, outer: MovedRect)], 1100));
        Assert.Empty(engine.Observe([moved], 1120));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([moved], 1239));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([moved], 1240));
        Assert.Empty(engine.Observe([moved], 1241));
        Assert.Empty(engine.Observe([moved], 1500));
    }

    [Fact]
    public void MultipleWindows_HaveIndependentAppearanceTimers_AndOutputInSnapshotOrder()
    {
        var engine = TestHelpers.Engine();
        var w1 = TestHelpers.Make(1);
        var w2 = TestHelpers.Make(2);
        var w3 = TestHelpers.Make(3);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([w1, w2], 0));
        Assert.Equal(2, engine.PendingCount);
        Assert.Empty(engine.Observe([w1, w2], 60));
        Assert.Empty(engine.Observe([w1, w2, w3], 80));
        Assert.Equal(3, engine.PendingCount);

        Assert.Equal(new[] { TestHelpers.H(1), TestHelpers.H(2) }, engine.Observe([w1, w2, w3], 120));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([w1, w2, w3], 199));
        Assert.Equal(new[] { TestHelpers.H(3) }, engine.Observe([w1, w2, w3], 200));
        Assert.Equal(0, engine.PendingCount);
        Assert.Empty(engine.Observe([w1, w2, w3], 320));
        Assert.Empty(engine.Observe([w1, w2, w3], 500));
    }

    [Fact]
    public void SnapshotOrder_ControlsOutputOrder()
    {
        var engine = TestHelpers.Engine();
        var w1 = TestHelpers.Make(1);
        var w2 = TestHelpers.Make(2);
        engine.Enable([], 0);
        Assert.Empty(engine.Observe([w1, w2], 0));

        Assert.Equal(new[] { TestHelpers.H(2), TestHelpers.H(1) }, engine.Observe([w2, w1], 120));
    }

    [Fact]
    public void TransientOmission_WithinGrace_DoesNotCancelOrRestartPending()
    {
        var engine = TestHelpers.Engine();
        var window = TestHelpers.Make(1);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([window], 0));
        Assert.Empty(engine.Observe([], 50));
        Assert.Equal(1, engine.TrackedWindowCount);
        Assert.Equal(1, engine.PendingCount);

        Assert.Empty(engine.Observe([window], 100));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([window], 120));
        Assert.Empty(engine.Observe([window], 121));
        Assert.Empty(engine.Observe([window], 500));
        Assert.Equal(0, engine.PendingCount);
    }

    [Fact]
    public void TransientOmission_AtGraceMinusOne_PreservesPending_AndOutputsWhenItReturns()
    {
        var engine = TestHelpers.Engine(missingGraceMs: 300);
        var window = TestHelpers.Make(1);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([window], 0));
        Assert.Empty(engine.Observe([], 50));
        Assert.Empty(engine.Observe([], 349));
        Assert.Equal(1, engine.TrackedWindowCount);
        Assert.Equal(1, engine.PendingCount);

        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([window], 350));
        Assert.Empty(engine.Observe([window], 351));
        Assert.Equal(0, engine.PendingCount);
    }

    [Fact]
    public void CompleteSnapshotMissingForGracePeriod_CleansUp_AndHandleReuseThenStartsFresh()
    {
        var engine = TestHelpers.Engine(missingGraceMs: 300);
        var window = TestHelpers.Make(1);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([window], 0));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([window], 120));
        Assert.Empty(engine.Observe([], 200));
        Assert.Equal(1, engine.TrackedWindowCount);
        Assert.Empty(engine.Observe([], 499));
        Assert.Equal(1, engine.TrackedWindowCount);

        Assert.Empty(engine.Observe([], 500));
        Assert.Equal(0, engine.TrackedWindowCount);
        Assert.Equal(0, engine.PendingCount);

        // 同一 HWND/PID/类名：旧记录已清理，因此这是全新出现。
        Assert.Empty(engine.Observe([window], 510));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([window], 629));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([window], 630));
        Assert.Empty(engine.Observe([window], 750));
    }

    [Fact]
    public void DestructionDuringGraceExpiry_CancelsPendingOccurrence()
    {
        var engine = TestHelpers.Engine(missingGraceMs: 100);
        var window = TestHelpers.Make(1);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([window], 0));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([], 50));
        Assert.Equal(1, engine.PendingCount);
        Assert.Equal(1, engine.TrackedWindowCount);

        Assert.Empty(engine.Observe([], 150));
        Assert.Equal(0, engine.PendingCount);
        Assert.Equal(0, engine.TrackedWindowCount);

        // 重新出现按新窗口处理，重新累计 120ms。
        Assert.Empty(engine.Observe([window], 200));
        Assert.Empty(engine.Observe([window], 319));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([window], 320));
    }

    [Fact]
    public void PartialSnapshots_NeverAdvanceDestructionCleanup()
    {
        var engine = TestHelpers.Engine(missingGraceMs: 300);
        var window = TestHelpers.Make(1);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([window], 0));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([window], 120));

        Assert.Empty(engine.Observe([], 1000, SnapshotCompleteness.Partial));
        Assert.Empty(engine.Observe([], 2000, SnapshotCompleteness.Partial));
        Assert.Equal(1, engine.TrackedWindowCount);

        // 部分快照期间不应被当作销毁；重新完整出现时仍是同一个已输出窗口，不重触发。
        Assert.Empty(engine.Observe([window], 2100, SnapshotCompleteness.Complete));
        Assert.Empty(engine.Observe([window], 2220, SnapshotCompleteness.Complete));
        Assert.Equal(0, engine.PendingCount);
        Assert.Equal(1, engine.TrackedWindowCount);

        // 完整快照中的缺失才从第一次缺失的完整快照开始计时。
        Assert.Empty(engine.Observe([], 2400, SnapshotCompleteness.Complete));
        Assert.Empty(engine.Observe([], 2699, SnapshotCompleteness.Complete));
        Assert.Equal(1, engine.TrackedWindowCount);
        Assert.Empty(engine.Observe([], 2700, SnapshotCompleteness.Complete));
        Assert.Equal(0, engine.TrackedWindowCount);
    }

    [Fact]
    public void PartialSnapshot_ThatStillContainsTheWindow_ContinuesItsPendingStability()
    {
        var engine = TestHelpers.Engine(missingGraceMs: 0);
        var window = TestHelpers.Make(1);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([window], 0, SnapshotCompleteness.Partial));
        Assert.Empty(engine.Observe([window], 100, SnapshotCompleteness.Partial));
        Assert.Equal(1, engine.PendingCount);
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([window], 120, SnapshotCompleteness.Partial));
        Assert.Empty(engine.Observe([window], 121, SnapshotCompleteness.Partial));
    }

    [Fact]
    public void ExplicitRemoveWindow_CancelsPending_AndHandleReuseStartsFresh()
    {
        var engine = TestHelpers.Engine();
        var window = TestHelpers.Make(1);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([window], 0));
        Assert.Equal(1, engine.PendingCount);
        Assert.True(engine.RemoveWindow(TestHelpers.H(1)));
        Assert.False(engine.RemoveWindow(TestHelpers.H(1)));
        Assert.Equal(0, engine.TrackedWindowCount);
        Assert.Equal(0, engine.PendingCount);

        Assert.Empty(engine.Observe([window], 100));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([window], 219));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([window], 220));
    }

    [Fact]
    public void Disable_CancelsPending_ClearsState_AndObserveReturnsEmpty()
    {
        var engine = TestHelpers.Engine();
        var window = TestHelpers.Make(1);

        Assert.Empty(engine.Observe([window], 0));
        engine.Enable([], 0);
        Assert.Empty(engine.Observe([window], 0));
        Assert.Equal(1, engine.PendingCount);
        Assert.Equal(1, engine.TrackedWindowCount);

        engine.Disable();
        Assert.False(engine.IsEnabled);
        Assert.Equal(0, engine.PendingCount);
        Assert.Equal(0, engine.TrackedWindowCount);

        Assert.Empty(engine.Observe([window], 100));
        Assert.Empty(engine.Observe([window], 120));
        Assert.Empty(engine.Observe([window], 500));
        Assert.Equal(0, engine.TrackedWindowCount);

        engine.Disable();
        Assert.False(engine.IsEnabled);

        // 再次开启时以当前可见窗口为基线，不追溯。
        engine.Enable([window], 600);
        Assert.True(engine.IsEnabled);
        Assert.Equal(1, engine.TrackedWindowCount);
        Assert.Equal(0, engine.PendingCount);
        Assert.Empty(engine.Observe([window], 700));
        Assert.Empty(engine.Observe([window], 1000));

        Assert.Empty(engine.Observe([TestHelpers.Make(1, visible: false)], 1100));
        Assert.Empty(engine.Observe([window], 1110));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([window], 1229));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([window], 1230));
    }

    [Fact]
    public void Enable_Again_DiscardsPendingOccurrence_AndRebuildsBaseline()
    {
        var engine = TestHelpers.Engine();
        var window = TestHelpers.Make(1);
        engine.Enable([], 0);
        Assert.Empty(engine.Observe([window], 0));
        Assert.Equal(1, engine.PendingCount);

        engine.Enable([window], 50);
        Assert.Equal(0, engine.PendingCount);
        Assert.Equal(1, engine.TrackedWindowCount);
        Assert.Empty(engine.Observe([window], 100));
        Assert.Empty(engine.Observe([window], 170));
        Assert.Empty(engine.Observe([window], 500));
        Assert.Equal(0, engine.PendingCount);

        Assert.Empty(engine.Observe([TestHelpers.Make(1, visible: false)], 600));
        Assert.Empty(engine.Observe([window], 610));
        Assert.Empty(engine.Observe([window], 729));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([window], 730));
    }

    [Fact]
    public void AutoPolicy_IgnoresToolNoActivateOwnShellExcluded_ButCentersOrdinaryWindow()
    {
        var exclusions = ExcludedProgramSet.From(["chrome"]);
        var engine = TestHelpers.Engine(exclusions);
        engine.Enable([], 0);

        var snapshot = new[]
        {
            TestHelpers.Make(1, tool: true),
            TestHelpers.Make(2, noActivate: true),
            TestHelpers.Make(3, own: true),
            TestHelpers.Make(4, shell: true),
            TestHelpers.Make(5, topLevel: false),
            TestHelpers.Make(6, processName: "chrome.exe"),
            TestHelpers.Make(7, processName: "notepad.exe"),
        };

        Assert.Empty(engine.Observe(snapshot, 0));
        Assert.Equal(7, engine.TrackedWindowCount);
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe(snapshot, 119));
        Assert.Equal(new[] { TestHelpers.H(7) }, engine.Observe(snapshot, 120));
        Assert.Empty(engine.Observe(snapshot, 300));
        Assert.Equal(0, engine.PendingCount);
    }

    [Fact]
    public void ExcludedProgramsProperty_ReplacementIsLive_AndDoesNotBackfillExistingAppearance()
    {
        var engine = TestHelpers.Engine();
        var window = TestHelpers.Make(1, processName: "chrome.exe");
        engine.Enable([], 0);

        var firstSet = ExcludedProgramSet.From(["chrome"]);
        engine.ExcludedPrograms = firstSet;
        Assert.Same(firstSet, engine.ExcludedPrograms);
        Assert.Empty(engine.Observe([window], 0));
        Assert.Equal(0, engine.PendingCount);

        // 替换集合后旧集合失效；当前出现早已被消费，不会补触发。
        engine.ExcludedPrograms = new ExcludedProgramSet();
        Assert.Empty(engine.Observe([window], 50));
        Assert.Empty(engine.Observe([window], 500));
        Assert.Equal(0, engine.PendingCount);

        // 新集合上的修改实时生效。
        engine.ExcludedPrograms.Add("notepad");
        Assert.Empty(engine.Observe([TestHelpers.Make(1, visible: false)], 600));
        Assert.Empty(engine.Observe([window], 610));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([window], 730));

        Assert.Throws<ArgumentNullException>(() => engine.ExcludedPrograms = null!);
    }

    [Fact]
    public void HwndReuse_WithChangedProcessId_IsTreatedAsANewWindow()
    {
        var engine = TestHelpers.Engine();
        var oldWindow = TestHelpers.Make(1, processId: 100, className: "OldClass");
        var reused = TestHelpers.Make(1, processId: 200, className: "OldClass");
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([oldWindow], 0));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([oldWindow], 120));
        Assert.Empty(engine.Observe([oldWindow], 130));

        Assert.Empty(engine.Observe([reused], 200));
        Assert.Equal(1, engine.PendingCount);
        Assert.Equal(1, engine.TrackedWindowCount);
        Assert.Empty(engine.Observe([reused], 319));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([reused], 320));
        Assert.Empty(engine.Observe([reused], 400));
    }

    [Fact]
    public void HwndReuse_WithChangedClassName_IsTreatedAsANewWindow()
    {
        var engine = TestHelpers.Engine();
        var oldWindow = TestHelpers.Make(1, processId: 100, className: "OldClass");
        var reused = TestHelpers.Make(1, processId: 100, className: "NewClass");
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([oldWindow], 0));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([oldWindow], 120));

        Assert.Empty(engine.Observe([reused], 200));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([reused], 319));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([reused], 320));
        Assert.Empty(engine.Observe([reused], 400));
    }

    [Fact]
    public void HwndReuse_WhileOldOccurrencePending_DiscardsOldPendingAndStartsNewStabilityTimer()
    {
        var engine = TestHelpers.Engine();
        var oldWindow = TestHelpers.Make(1, processId: 100, className: "OldClass");
        var reused = TestHelpers.Make(1, processId: 200, className: "NewClass");
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([oldWindow], 0));
        Assert.Equal(1, engine.PendingCount);
        Assert.Empty(engine.Observe([reused], 50));
        Assert.Equal(1, engine.PendingCount);
        Assert.Equal(1, engine.TrackedWindowCount);
        Assert.Empty(engine.Observe([reused], 169));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([reused], 170));
        Assert.Empty(engine.Observe([reused], 200));
    }

    [Fact]
    public void SameIdentity_AcrossMissingGrace_IsStillTheSameTrackedWindow()
    {
        var engine = TestHelpers.Engine(missingGraceMs: 300);
        var window = TestHelpers.Make(1, processId: 100, className: "Class");
        var same = TestHelpers.Make(1, processId: 100, className: "Class");
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([window], 0));
        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([window], 120));
        Assert.Empty(engine.Observe([], 200));
        Assert.Empty(engine.Observe([same], 250));
        Assert.Empty(engine.Observe([same], 500));
        Assert.Equal(0, engine.PendingCount);
        Assert.Equal(1, engine.TrackedWindowCount);
    }

    [Fact]
    public void DuplicateHandlesInSnapshot_AreProcessedOnce_AndZeroHandleIsIgnored()
    {
        var engine = TestHelpers.Engine();
        var window = TestHelpers.Make(1);
        engine.Enable([], 0);

        Assert.Empty(engine.Observe([TestHelpers.Make(0), window, window], 0));
        Assert.Equal(1, engine.TrackedWindowCount);
        Assert.Equal(1, engine.PendingCount);

        Assert.Equal(new[] { TestHelpers.H(1) }, engine.Observe([window, window], 120));
        Assert.Empty(engine.Observe([window, window], 121));
    }

    [Fact]
    public void NullArguments_AndUnknownCompleteness_AreRejected()
    {
        var engine = TestHelpers.Engine();
        Assert.Throws<ArgumentNullException>(() => engine.Enable(null!, 0));
        Assert.Throws<ArgumentNullException>(() => engine.Observe(null!, 0));

        engine.Enable([], 0);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            engine.Observe([], 1, (SnapshotCompleteness)99));
    }
}
