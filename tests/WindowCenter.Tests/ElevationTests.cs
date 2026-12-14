using System.Text;
using System.Text.Json;
using WindowCenter.Core;

namespace WindowCenter.Tests;

public class ElevationPolicyTests
{
    [Theory]
    [InlineData(false, false, false, ElevationAction.None)]
    [InlineData(false, false, true, ElevationAction.None)]
    [InlineData(false, true, true, ElevationAction.None)]
    [InlineData(true, true, true, ElevationAction.None)]
    [InlineData(true, false, true, ElevationAction.RelaunchElevated)]
    [InlineData(true, false, false, ElevationAction.DisablePreference)]
    public void Decide_ReturnsExpectedAction(bool runAsAdministrator, bool isElevated, bool canElevate, ElevationAction expected)
    {
        Assert.Equal(expected, ElevationPolicy.Decide(runAsAdministrator, isElevated, canElevate));
    }
}

public class ElevationLaunchArgumentsTests
{
    [Fact]
    public void BuildForRestart_RemovesOldMarkersAndPreservesOtherArguments()
    {
        string[] original = ["--settings", "--data-dir", "C:\\Temp Data\\wc", "--elevated", "--wait-for-pid", "123"];

        var args = ElevationLaunchArguments.BuildForRestart(original, 456, includeSettings: false);

        Assert.Equal(
            ["--settings", "--data-dir", "C:\\Temp Data\\wc", "--elevated", "--wait-for-pid", "456"],
            args);
    }

    [Fact]
    public void BuildForRestart_AddsSettingsWhenRequested()
    {
        var args = ElevationLaunchArguments.BuildForRestart(["--data-dir", "D:\\wc"], 42, includeSettings: true);

        Assert.Equal(["--data-dir", "D:\\wc", "--settings", "--elevated", "--wait-for-pid", "42"], args);
    }

    [Fact]
    public void BuildForRestart_DoesNotDuplicateExistingSettings()
    {
        var args = ElevationLaunchArguments.BuildForRestart(["--SETTINGS"], 42, includeSettings: true);

        Assert.Equal(["--SETTINGS", "--elevated", "--wait-for-pid", "42"], args);
    }

    [Fact]
    public void BuildForRestart_TreatsMarkersCaseInsensitively()
    {
        var args = ElevationLaunchArguments.BuildForRestart(["--ELEVATED", "--Wait-For-Pid", "7", "--settings"], 8, includeSettings: true);

        Assert.Equal(["--settings", "--elevated", "--wait-for-pid", "8"], args);
    }

    [Fact]
    public void BuildForRestart_RejectsNonPositiveParentProcessId()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ElevationLaunchArguments.BuildForRestart([], 0, includeSettings: false));
        Assert.Throws<ArgumentOutOfRangeException>(() => ElevationLaunchArguments.BuildForRestart([], -5, includeSettings: true));
    }

    [Fact]
    public void BuildForRestart_RejectsNullArguments()
    {
        Assert.Throws<ArgumentNullException>(() => ElevationLaunchArguments.BuildForRestart(null!, 1, includeSettings: false));
    }

    [Fact]
    public void ToParameterString_LeavesSimpleArgumentsUnquoted()
    {
        Assert.Equal("--elevated --wait-for-pid 42", ElevationLaunchArguments.ToParameterString(["--elevated", "--wait-for-pid", "42"]));
    }

    [Fact]
    public void ToParameterString_QuotesArgumentsContainingSpaces()
    {
        Assert.Equal(
            "--data-dir \"C:\\Temp Data\\wc\" --settings",
            ElevationLaunchArguments.ToParameterString(["--data-dir", "C:\\Temp Data\\wc", "--settings"]));
    }

    [Fact]
    public void ToParameterString_EscapesEmbeddedQuotes()
    {
        Assert.Equal("\"say \\\"hi\\\"\"", ElevationLaunchArguments.ToParameterString(["say \"hi\""]));
    }

    [Fact]
    public void ToParameterString_DoublesTrailingBackslashesBeforeClosingQuote()
    {
        Assert.Equal("\"C:\\Temp Data\\\\\"", ElevationLaunchArguments.ToParameterString(["C:\\Temp Data\\"]));
    }

    [Fact]
    public void ToParameterString_DoesNotDoubleBackslashesThatAreNotBeforeAQuote()
    {
        Assert.Equal("C:\\a\\b", ElevationLaunchArguments.ToParameterString(["C:\\a\\b"]));
        Assert.Equal("\"a b\\c d\"", ElevationLaunchArguments.ToParameterString(["a b\\c d"]));
    }

    [Fact]
    public void ToParameterString_QuotesEmptyArgument()
    {
        Assert.Equal("\"\" next", ElevationLaunchArguments.ToParameterString(["", "next"]));
        Assert.Equal(string.Empty, ElevationLaunchArguments.ToParameterString([]));
    }
}

public class AdministratorSettingsTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    [Fact]
    public void Settings_Default_Disabled()
    {
        Assert.False(WindowCenterSettings.Default.RunAsAdministrator);
        Assert.False(new WindowCenterSettings().Normalize().RunAsAdministrator);
    }

    [Fact]
    public void Settings_NormalizePreservesFlag()
    {
        var normalized = new WindowCenterSettings { RunAsAdministrator = true, RunAtLogin = true }.Normalize();

        Assert.True(normalized.RunAsAdministrator);
        Assert.True(normalized.RunAtLogin);
    }

    [Fact]
    public void Settings_EqualityAndHashIncludeFlag()
    {
        var off = new WindowCenterSettings();
        var on = new WindowCenterSettings { RunAsAdministrator = true };

        Assert.NotEqual(off, on);
        Assert.False(off.Equals(on));
        var same = new WindowCenterSettings { RunAsAdministrator = true };
        Assert.Equal(on, same);
        Assert.Equal(on.GetHashCode(), same.GetHashCode());
    }

    [Fact]
    public void Load_LegacyFileWithoutField_DefaultsToDisabled()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        File.WriteAllText(path, "{\"version\":1,\"autoCenterEnabled\":true,\"hotkey\":\"Ctrl+Alt+C\",\"excludedPrograms\":[],\"runAtLogin\":true}", Utf8NoBom);
        var store = new SettingsStore(path);

        var load = store.Load();

        Assert.Equal(SettingsLoadStatus.Loaded, load.Status);
        Assert.True(load.Settings.RunAtLogin);
        Assert.False(load.Settings.RunAsAdministrator);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsEnabled()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        var store = new SettingsStore(path);

        var save = store.Save(new WindowCenterSettings { RunAsAdministrator = true });
        var load = store.Load();

        Assert.True(save.Succeeded, save.Error);
        Assert.True(File.ReadAllText(path, Utf8NoBom).Contains("\"runAsAdministrator\": true", StringComparison.Ordinal));
        Assert.Equal(SettingsLoadStatus.Loaded, load.Status);
        Assert.True(load.Settings.RunAsAdministrator);
    }

    [Theory]
    [InlineData("\"true\"")]
    [InlineData("1")]
    [InlineData("null")]
    [InlineData("[]")]
    public void Load_InvalidFieldType_RecoversDefaultsAndBacksUp(string invalidValue)
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        File.WriteAllText(path, "{\"version\":1,\"runAsAdministrator\":" + invalidValue + "}", Utf8NoBom);
        var store = new SettingsStore(path);

        var load = store.Load();

        Assert.Equal(SettingsLoadStatus.RecoveredFromInvalidFile, load.Status);
        Assert.False(load.Settings.RunAsAdministrator);
        Assert.NotNull(load.BackupPath);
        Assert.True(File.Exists(load.BackupPath!));
    }

    [Fact]
    public void Peek_ReturnsTrueOnlyWhenEnabled()
    {
        using var temp = new TemporaryDirectory();
        var enabled = temp.PathFor("enabled.json");
        var disabled = temp.PathFor("disabled.json");
        var legacy = temp.PathFor("legacy.json");
        File.WriteAllText(enabled, "{\"version\":1,\"runAsAdministrator\":true}", Utf8NoBom);
        File.WriteAllText(disabled, "{\"version\":1,\"runAsAdministrator\":false}", Utf8NoBom);
        File.WriteAllText(legacy, "{\"version\":1,\"runAtLogin\":true}", Utf8NoBom);

        Assert.True(new SettingsStore(enabled).TryPeekRunAsAdministrator());
        Assert.False(new SettingsStore(disabled).TryPeekRunAsAdministrator());
        Assert.False(new SettingsStore(legacy).TryPeekRunAsAdministrator());
    }

    [Fact]
    public void Peek_DoesNotMutateOrBackUpInvalidFile()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        var content = "{\"version\":1,\"runAsAdministrator\":\"yes\"}";
        File.WriteAllText(path, content, Utf8NoBom);
        var store = new SettingsStore(path);

        Assert.False(store.TryPeekRunAsAdministrator());

        Assert.Equal(content, File.ReadAllText(path, Utf8NoBom));
        Assert.Equal(["settings.json"], Directory.GetFiles(temp.Root).Select(static p => Path.GetFileName(p)!).ToArray());
    }

    [Fact]
    public void Peek_ReturnsFalseForMissingOrNonJsonFile()
    {
        using var temp = new TemporaryDirectory();
        var missing = temp.PathFor("missing.json");
        var garbage = temp.PathFor("garbage.json");
        File.WriteAllText(garbage, "not json", Utf8NoBom);

        Assert.False(new SettingsStore(missing).TryPeekRunAsAdministrator());
        Assert.False(new SettingsStore(garbage).TryPeekRunAsAdministrator());
        Assert.False(File.Exists(missing));
        Assert.Equal("not json", File.ReadAllText(garbage, Utf8NoBom));
    }

    [Fact]
    public void Peek_HandlesBomAndUtf8Field()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        File.WriteAllText(path, "{\"runAsAdministrator\":true,\"excludedPrograms\":[\"记事本\"]}", new UTF8Encoding(true));

        Assert.True(new SettingsStore(path).TryPeekRunAsAdministrator());
    }

    [Fact]
    public void Peek_ReturnsFalseForDirectoryPath()
    {
        using var temp = new TemporaryDirectory();
        var directory = temp.PathFor("as-directory");
        Directory.CreateDirectory(directory);

        Assert.False(new SettingsStore(directory).TryPeekRunAsAdministrator());
    }

    [Fact]
    public void Load_UnknownFutureFieldIsIgnoredAlongsideAdministratorFlag()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        File.WriteAllText(path, "{\"version\":1,\"runAsAdministrator\":true,\"futureField\":{\"x\":1}}", Utf8NoBom);
        var store = new SettingsStore(path);

        var load = store.Load();

        Assert.Equal(SettingsLoadStatus.Loaded, load.Status);
        Assert.True(load.Settings.RunAsAdministrator);
    }
}
