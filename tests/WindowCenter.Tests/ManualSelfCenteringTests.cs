using System.Text;
using WindowCenter.Core;

namespace WindowCenter.Tests;

public class ManualSelfCenteringSettingsTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    [Fact]
    public void Settings_Default_Disabled()
    {
        Assert.False(WindowCenterSettings.Default.AllowManualSelfCentering);
        Assert.False(new WindowCenterSettings().Normalize().AllowManualSelfCentering);
    }

    [Fact]
    public void Settings_NormalizePreservesFlag()
    {
        var normalized = new WindowCenterSettings
        {
            AllowManualSelfCentering = true,
            AutoCenterEnabled = true,
            RunAtLogin = true,
        }.Normalize();

        Assert.True(normalized.AllowManualSelfCentering);
        Assert.True(normalized.AutoCenterEnabled);
        Assert.True(normalized.RunAtLogin);
    }

    [Fact]
    public void Settings_EqualityAndHashIncludeFlag()
    {
        var off = new WindowCenterSettings();
        var on = new WindowCenterSettings { AllowManualSelfCentering = true };

        Assert.NotEqual(off, on);
        Assert.False(off.Equals(on));
        var same = new WindowCenterSettings { AllowManualSelfCentering = true };
        Assert.Equal(on, same);
        Assert.True(on == same);
        Assert.Equal(on.GetHashCode(), same.GetHashCode());
    }

    [Fact]
    public void Load_LegacyFileWithoutField_DefaultsToDisabled()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        File.WriteAllText(
            path,
            "{\"version\":1,\"autoCenterEnabled\":true,\"hotkey\":\"Ctrl+Alt+C\",\"excludedPrograms\":[],\"runAtLogin\":true,\"runAsAdministrator\":false}",
            Utf8NoBom);
        var store = new SettingsStore(path);

        var load = store.Load();

        Assert.Equal(SettingsLoadStatus.Loaded, load.Status);
        Assert.True(load.Settings.AutoCenterEnabled);
        Assert.False(load.Settings.AllowManualSelfCentering);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsEnabled()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        var store = new SettingsStore(path);

        var save = store.Save(new WindowCenterSettings { AllowManualSelfCentering = true });
        var text = File.ReadAllText(path, Utf8NoBom);
        var load = store.Load();

        Assert.True(save.Succeeded, save.Error);
        Assert.Contains("\"allowManualSelfCentering\": true", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", text);
        Assert.Equal(SettingsLoadStatus.Loaded, load.Status);
        Assert.True(load.Settings.AllowManualSelfCentering);
        Assert.Equal(save.SavedSettings, load.Settings);
    }

    [Theory]
    [InlineData("\"true\"")]
    [InlineData("1")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void Load_InvalidFieldType_RecoversDefaultsAndBacksUp(string invalidValue)
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        File.WriteAllText(
            path,
            "{\"version\":1,\"allowManualSelfCentering\":" + invalidValue + "}",
            Utf8NoBom);
        var store = new SettingsStore(path);

        var load = store.Load();

        Assert.Equal(SettingsLoadStatus.RecoveredFromInvalidFile, load.Status);
        Assert.False(load.Settings.AllowManualSelfCentering);
        Assert.NotNull(load.BackupPath);
        Assert.True(File.Exists(load.BackupPath!));
    }
}

public class ManualSelfCenteringEligibilityTests
{
    private static readonly IntPtr SettingsHandle = TestHelpers.H(42);

    [Fact]
    public void Manual_WithMatchingAllowedHandle_AllowsOwnSettingsWindow()
    {
        var evaluator = new WindowEligibilityEvaluator(
            policy: WindowCenteringPolicy.Manual,
            allowedManualOwnWindowHandle: SettingsHandle);

        var result = evaluator.Evaluate(TestHelpers.Make(42, own: true, processName: "windowcenter.exe"));

        Assert.True(result.IsEligible);
        Assert.Equal(WindowEligibilityReason.Eligible, result.Reason);
        Assert.Equal(SettingsHandle, evaluator.AllowedManualOwnWindowHandle);
    }

    [Fact]
    public void Manual_AllowedSettingsHandle_DoesNotAuthorizeOtherOwnWindows()
    {
        var evaluator = new WindowEligibilityEvaluator(
            policy: WindowCenteringPolicy.Manual,
            allowedManualOwnWindowHandle: SettingsHandle);

        var otherOwn = evaluator.Evaluate(TestHelpers.Make(43, own: true, processName: "windowcenter.exe"));

        Assert.False(otherOwn.IsEligible);
        Assert.Equal(WindowEligibilityReason.OwnProcess, otherOwn.Reason);
    }

    [Fact]
    public void Automatic_IgnoresAllowedHandle_AndStillSkipsOwnWindow()
    {
        var evaluator = new WindowEligibilityEvaluator(
            policy: WindowCenteringPolicy.Automatic,
            allowedManualOwnWindowHandle: SettingsHandle);

        var result = evaluator.Evaluate(TestHelpers.Make(42, own: true, processName: "windowcenter.exe"));

        Assert.False(result.IsEligible);
        Assert.Equal(WindowEligibilityReason.OwnProcess, result.Reason);
    }

    [Fact]
    public void Manual_ZeroAllowedHandle_StillSkipsOwnWindow()
    {
        var evaluator = new WindowEligibilityEvaluator(policy: WindowCenteringPolicy.Manual);

        var result = evaluator.Evaluate(TestHelpers.Make(42, own: true, processName: "windowcenter.exe"));

        Assert.False(result.IsEligible);
        Assert.Equal(WindowEligibilityReason.OwnProcess, result.Reason);
        Assert.Equal(IntPtr.Zero, evaluator.AllowedManualOwnWindowHandle);
    }

    [Fact]
    public void Manual_AllowedOwnWindow_StillSkipsExcludedProgram()
    {
        var evaluator = new WindowEligibilityEvaluator(
            ExcludedProgramSet.From(["windowcenter.exe"]),
            WindowCenteringPolicy.Manual,
            SettingsHandle);

        var result = evaluator.Evaluate(TestHelpers.Make(42, own: true, processName: "windowcenter.exe"));

        Assert.False(result.IsEligible);
        Assert.Equal(WindowEligibilityReason.ExcludedApplication, result.Reason);
    }

    [Fact]
    public void Manual_AllowedOwnWindow_StillHonorsMinimizedMaximizedCloakedAndVisibility()
    {
        var evaluator = new WindowEligibilityEvaluator(
            policy: WindowCenteringPolicy.Manual,
            allowedManualOwnWindowHandle: SettingsHandle);

        var minimized = evaluator.Evaluate(TestHelpers.Make(42, own: true, minimized: true));
        var maximized = evaluator.Evaluate(TestHelpers.Make(42, own: true, maximized: true));
        var cloaked = evaluator.Evaluate(TestHelpers.Make(42, own: true, cloaked: true));
        var hidden = evaluator.Evaluate(TestHelpers.Make(42, own: true, visible: false));

        Assert.Equal(WindowEligibilityReason.Minimized, minimized.Reason);
        Assert.Equal(WindowEligibilityReason.Maximized, maximized.Reason);
        Assert.Equal(WindowEligibilityReason.Cloaked, cloaked.Reason);
        Assert.Equal(WindowEligibilityReason.NotVisible, hidden.Reason);
    }
}
