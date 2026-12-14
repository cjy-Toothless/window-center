using WindowCenter.Core;

namespace WindowCenter.Tests;

public class WindowPickPolicyTests
{
    private static ExcludedProgramSet Excluded(params string[] items) => ExcludedProgramSet.From(items);

    [Fact]
    public void Evaluate_NullWindow_ReturnsNoWindow()
    {
        var result = WindowPickPolicy.Evaluate(null, Excluded());

        Assert.Equal(WindowPickOutcome.NoWindow, result.Outcome);
        Assert.Equal(string.Empty, result.ProgramName);
        Assert.False(result.IsEligible);
    }

    [Fact]
    public void Evaluate_NormalApplicationWindow_IsEligibleWithNormalizedName()
    {
        var window = TestHelpers.Make(1, processName: "Notepad.EXE");

        var result = WindowPickPolicy.Evaluate(window, Excluded());

        Assert.Equal(WindowPickOutcome.Eligible, result.Outcome);
        Assert.Equal("notepad.exe", result.ProgramName);
        Assert.True(result.IsEligible);
    }

    [Theory]
    [InlineData("C:\\Apps\\Notepad.EXE")]
    [InlineData("C:/Apps/Notepad")]
    [InlineData("  /usr/bin/Notepad  ")]
    [InlineData("NOTEPAD")]
    public void Evaluate_FullPathOrBareName_IsNormalizedToImageName(string processName)
    {
        var result = WindowPickPolicy.Evaluate(TestHelpers.Make(1, processName: processName), Excluded());

        Assert.Equal(WindowPickOutcome.Eligible, result.Outcome);
        Assert.Equal("notepad.exe", result.ProgramName);
    }

    [Fact]
    public void Evaluate_OwnProcess_ReturnsOwnProcess()
    {
        var window = TestHelpers.Make(1, own: true, processName: "windowcenter.exe");

        var result = WindowPickPolicy.Evaluate(window, Excluded());

        Assert.Equal(WindowPickOutcome.OwnProcess, result.Outcome);
        Assert.Equal(string.Empty, result.ProgramName);
    }

    [Fact]
    public void Evaluate_ShellSurface_ReturnsShellSurface()
    {
        var window = TestHelpers.Make(1, shell: true, processName: "explorer.exe");

        var result = WindowPickPolicy.Evaluate(window, Excluded());

        Assert.Equal(WindowPickOutcome.ShellSurface, result.Outcome);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Evaluate_UnreadableProcessName_ReturnsUnreadableProcess(string? processName)
    {
        var window = TestHelpers.Make(1, processName: processName ?? string.Empty);

        var result = WindowPickPolicy.Evaluate(window, Excluded());

        Assert.Equal(WindowPickOutcome.UnreadableProcess, result.Outcome);
        Assert.Equal(string.Empty, result.ProgramName);
    }

    [Theory]
    [InlineData("bad*.exe")]
    [InlineData("bad?.exe")]
    [InlineData("bad|name.exe")]
    [InlineData("C:\\")]
    [InlineData(".exe")]
    [InlineData("C:relative.exe")]
    public void Evaluate_ReadableButInvalidProcessName_ReturnsInvalidProgram(string processName)
    {
        var result = WindowPickPolicy.Evaluate(TestHelpers.Make(1, processName: processName), Excluded());

        Assert.Equal(WindowPickOutcome.InvalidProgram, result.Outcome);
        Assert.Equal(string.Empty, result.ProgramName);
    }

    [Theory]
    [InlineData("notepad.exe")]
    [InlineData("NOTEPAD")]
    [InlineData("C:\\Windows\\Notepad.EXE")]
    public void Evaluate_AlreadyExcluded_ReturnsAlreadyExcludedWithNormalizedName(string processName)
    {
        var result = WindowPickPolicy.Evaluate(
            TestHelpers.Make(1, processName: processName),
            Excluded("Notepad"));

        Assert.Equal(WindowPickOutcome.AlreadyExcluded, result.Outcome);
        Assert.Equal("notepad.exe", result.ProgramName);
    }

    [Fact]
    public void Evaluate_OtherProgramExcluded_IsStillEligible()
    {
        var result = WindowPickPolicy.Evaluate(
            TestHelpers.Make(1, processName: "calc.exe"),
            Excluded("notepad.exe"));

        Assert.Equal(WindowPickOutcome.Eligible, result.Outcome);
        Assert.Equal("calc.exe", result.ProgramName);
    }

    [Fact]
    public void Evaluate_OwnProcess_TakesPrecedenceOverShellAndExclusion()
    {
        var window = TestHelpers.Make(1, own: true, shell: true, processName: "windowcenter.exe");

        var result = WindowPickPolicy.Evaluate(window, Excluded("windowcenter.exe"));

        Assert.Equal(WindowPickOutcome.OwnProcess, result.Outcome);
    }

    [Fact]
    public void Evaluate_ShellSurface_TakesPrecedenceOverUnreadableNameAndExclusion()
    {
        var window = TestHelpers.Make(1, shell: true, processName: string.Empty);

        var result = WindowPickPolicy.Evaluate(window, Excluded("explorer.exe"));

        Assert.Equal(WindowPickOutcome.ShellSurface, result.Outcome);
    }

    [Fact]
    public void Evaluate_ValidProgramNotInExclusions_IsEligible()
    {
        // 排除集合无法保存非法项，因此这里只确认非法名不会被误判为已在名单。
        var result = WindowPickPolicy.Evaluate(
            TestHelpers.Make(1, processName: "notepad.exe"),
            Excluded("calc.exe"));

        Assert.Equal(WindowPickOutcome.Eligible, result.Outcome);
    }

    [Fact]
    public void Evaluate_NullExcludedSet_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => WindowPickPolicy.Evaluate(null, null!));
        Assert.Throws<ArgumentNullException>(() => WindowPickPolicy.Evaluate(TestHelpers.Make(1), null!));
    }
}
