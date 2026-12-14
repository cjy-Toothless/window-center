using WindowCenter.Core;

namespace WindowCenter.Tests;

public class WindowEligibilityTests
{
    [Fact]
    public void OrdinaryTopLevelWindow_IsEligible()
    {
        var evaluator = new WindowEligibilityEvaluator();
        var window = TestHelpers.Visible(1);

        var result = evaluator.Evaluate(window);

        Assert.True(result.IsEligible);
        Assert.Equal(WindowEligibilityReason.Eligible, result.Reason);
        Assert.True(evaluator.IsEligible(window));
    }

    public static IEnumerable<object[]> CommonExclusions()
    {
        yield return new object[]
        {
            "zero handle", TestHelpers.Make(0), WindowEligibilityReason.InvalidHandle,
        };
        yield return new object[]
        {
            "not top-level", TestHelpers.Make(1, topLevel: false), WindowEligibilityReason.NotTopLevel,
        };
        yield return new object[]
        {
            "not visible", TestHelpers.Make(1, visible: false), WindowEligibilityReason.NotVisible,
        };
        yield return new object[]
        {
            "minimized", TestHelpers.Make(1, minimized: true), WindowEligibilityReason.Minimized,
        };
        yield return new object[]
        {
            "maximized", TestHelpers.Make(1, maximized: true), WindowEligibilityReason.Maximized,
        };
        yield return new object[]
        {
            "cloaked", TestHelpers.Make(1, cloaked: true), WindowEligibilityReason.Cloaked,
        };
        yield return new object[]
        {
            "own process", TestHelpers.Make(1, own: true), WindowEligibilityReason.OwnProcess,
        };
        yield return new object[]
        {
            "shell surface", TestHelpers.Make(1, shell: true), WindowEligibilityReason.ShellSurface,
        };
        yield return new object[]
        {
            "outer zero width",
            TestHelpers.Make(1, outer: new RectInt(0, 0, 0, 100)),
            WindowEligibilityReason.InvalidBounds,
        };
        yield return new object[]
        {
            "outer negative height",
            TestHelpers.Make(1, outer: new RectInt(0, 0, 100, -5)),
            WindowEligibilityReason.InvalidBounds,
        };
        yield return new object[]
        {
            "visible zero width",
            TestHelpers.Make(
                1,
                outer: new RectInt(0, 0, 100, 100),
                visibleBounds: new RectInt(3, 3, 0, 50)),
            WindowEligibilityReason.InvalidBounds,
        };
        yield return new object[]
        {
            "visible negative height",
            TestHelpers.Make(
                1,
                outer: new RectInt(0, 0, 100, 100),
                visibleBounds: new RectInt(3, 3, 50, -1)),
            WindowEligibilityReason.InvalidBounds,
        };
    }

    [Theory]
    [MemberData(nameof(CommonExclusions))]
    public void CommonExclusions_AlwaysApply_InBothPolicies(
        string description,
        WindowDescriptor window,
        WindowEligibilityReason expectedReason)
    {
        Assert.False(string.IsNullOrWhiteSpace(description));

        foreach (var policy in new[] { WindowCenteringPolicy.Automatic, WindowCenteringPolicy.Manual })
        {
            var evaluator = new WindowEligibilityEvaluator(policy: policy);
            var result = evaluator.Evaluate(window);

            Assert.False(result.IsEligible);
            Assert.Equal(expectedReason, result.Reason);
        }
    }

    [Fact]
    public void AutomaticPolicy_ExcludesToolAndNoActivateWindows_WithDistinctReasons()
    {
        var evaluator = new WindowEligibilityEvaluator(policy: WindowCenteringPolicy.Automatic);

        var tool = evaluator.Evaluate(TestHelpers.Make(1, tool: true));
        var noActivate = evaluator.Evaluate(TestHelpers.Make(2, noActivate: true));

        Assert.False(tool.IsEligible);
        Assert.Equal(WindowEligibilityReason.ToolWindow, tool.Reason);
        Assert.False(noActivate.IsEligible);
        Assert.Equal(WindowEligibilityReason.NoActivate, noActivate.Reason);
        Assert.Equal(WindowCenteringPolicy.Automatic, evaluator.Policy);
    }

    [Fact]
    public void ManualPolicy_AllowsToolAndNoActivateWindows()
    {
        var evaluator = new WindowEligibilityEvaluator(policy: WindowCenteringPolicy.Manual);

        var tool = evaluator.Evaluate(TestHelpers.Make(1, tool: true));
        var noActivate = evaluator.Evaluate(TestHelpers.Make(2, noActivate: true));
        var both = evaluator.Evaluate(TestHelpers.Make(3, tool: true, noActivate: true));

        Assert.True(tool.IsEligible);
        Assert.Equal(WindowEligibilityReason.Eligible, tool.Reason);
        Assert.True(noActivate.IsEligible);
        Assert.True(both.IsEligible);
        Assert.Equal(WindowCenteringPolicy.Manual, evaluator.Policy);
    }

    [Fact]
    public void DefaultPolicy_IsAutomatic()
    {
        var evaluator = new WindowEligibilityEvaluator();

        Assert.Equal(WindowCenteringPolicy.Automatic, evaluator.Policy);
        Assert.False(evaluator.IsEligible(TestHelpers.Make(1, tool: true)));
    }

    [Theory]
    [InlineData("chrome.exe", WindowEligibilityReason.ExcludedApplication)]
    [InlineData("Chrome", WindowEligibilityReason.ExcludedApplication)]
    [InlineData("C:\\Program Files\\Google\\Chrome\\chrome.exe", WindowEligibilityReason.ExcludedApplication)]
    [InlineData("notepad", WindowEligibilityReason.ExcludedApplication)]
    [InlineData("C:/Apps/NOTEPAD.EXE", WindowEligibilityReason.ExcludedApplication)]
    [InlineData("calc.exe", WindowEligibilityReason.Eligible)]
    [InlineData("", WindowEligibilityReason.Eligible)]
    public void ExcludedPrograms_AreMatchedByNormalizedImageName(
        string processName,
        WindowEligibilityReason expectedReason)
    {
        var exclusions = ExcludedProgramSet.From(["Chrome", " C:/Apps/Notepad.EXE "]);

        foreach (var policy in new[] { WindowCenteringPolicy.Automatic, WindowCenteringPolicy.Manual })
        {
            var evaluator = new WindowEligibilityEvaluator(exclusions, policy);
            var result = evaluator.Evaluate(TestHelpers.Make(1, processName: processName));

            Assert.Equal(expectedReason, result.Reason);
            Assert.Equal(expectedReason == WindowEligibilityReason.Eligible, result.IsEligible);
        }
    }

    [Fact]
    public void ExcludedPrograms_SetIsLive_AndInvalidNamesNeverMatch()
    {
        var exclusions = new ExcludedProgramSet();
        var evaluator = new WindowEligibilityEvaluator(exclusions, WindowCenteringPolicy.Automatic);
        var chrome = TestHelpers.Make(1, processName: "chrome.exe");
        var weird = TestHelpers.Make(2, processName: "*.exe");

        Assert.True(evaluator.IsEligible(chrome));
        Assert.True(exclusions.Add("Chrome"));
        Assert.False(evaluator.IsEligible(chrome));
        Assert.Equal(WindowEligibilityReason.ExcludedApplication, evaluator.Evaluate(chrome).Reason);

        Assert.True(evaluator.IsEligible(weird));
        Assert.False(exclusions.Contains("*.exe"));

        Assert.True(exclusions.Remove("C:/Apps/chrome.EXE"));
        Assert.True(evaluator.IsEligible(chrome));
        Assert.Same(exclusions, evaluator.ExcludedPrograms);
    }

    [Fact]
    public void ExcludedApplication_TakesEffectInManualPolicyAsWell()
    {
        var evaluator = new WindowEligibilityEvaluator(
            ExcludedProgramSet.From(["chrome"]),
            WindowCenteringPolicy.Manual);

        var result = evaluator.Evaluate(TestHelpers.Make(1, processName: "chrome", tool: true));

        Assert.False(result.IsEligible);
        Assert.Equal(WindowEligibilityReason.ExcludedApplication, result.Reason);
    }

    [Fact]
    public void InvalidPolicyOrNullDescriptor_IsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new WindowEligibilityEvaluator(policy: (WindowCenteringPolicy)42));

        var evaluator = new WindowEligibilityEvaluator();
        Assert.Throws<ArgumentNullException>(() => evaluator.Evaluate(null!));
    }
}
