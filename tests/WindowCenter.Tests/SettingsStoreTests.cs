using System.Text;
using System.Text.Json;
using WindowCenter.Core;

namespace WindowCenter.Tests;

public class SettingsStoreTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static string[] FileNamesIn(string directory)
    {
        return Directory.GetFiles(directory)
            .Select(static path => Path.GetFileName(path))
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();
    }

    [Fact]
    public void Save_NewFile_WritesCamelCaseUtf8NoBomLfAndNormalizedValues()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor(Path.Combine("nested", "dir", "settings.json"));
        var store = new SettingsStore(path);
        var expectedExcluded = new[] { "calc.exe", "chrome.exe", "notepad.exe" };
        var input = new WindowCenterSettings
        {
            Version = 99,
            AutoCenterEnabled = true,
            Hotkey = HotkeyGesture.Create(HotkeyModifiers.Control | HotkeyModifiers.Shift, HotkeyKey.F12),
            ExcludedPrograms = ["Chrome", " C:\\Apps\\Notepad.EXE ", "chrome.exe", "calc"],
            RunAtLogin = true,
            RunAsAdministrator = true,
            AllowManualSelfCentering = true,
        };

        var result = store.Save(input);

        Assert.True(result.Succeeded, result.Error);
        Assert.Null(result.Error);
        Assert.Equal(Path.GetFullPath(path), result.FilePath);
        Assert.Equal(store.FilePath, result.FilePath);
        Assert.NotNull(result.SavedSettings);
        var saved = result.SavedSettings!;
        Assert.Equal(1, saved.Version);
        Assert.True(saved.AutoCenterEnabled);
        Assert.Equal(input.Hotkey, saved.Hotkey);
        Assert.Equal(expectedExcluded, saved.ExcludedPrograms);
        Assert.True(saved.RunAtLogin);
        Assert.True(saved.RunAsAdministrator);
        Assert.True(saved.AllowManualSelfCentering);

        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.DoesNotContain((byte)'\r', bytes);

        var text = new UTF8Encoding(false, true).GetString(bytes);
        Assert.Contains("\"autoCenterEnabled\": true", text);
        Assert.Contains("\"hotkey\": \"Ctrl+Shift+F12\"", text);
        Assert.Contains("\"runAtLogin\": true", text);
        Assert.Contains("\"runAsAdministrator\": true", text);
        Assert.Contains("\"allowManualSelfCentering\": true", text);
        Assert.Contains("\"version\": 1", text);
        Assert.DoesNotContain("\"Version\"", text);
        Assert.DoesNotContain("\"auto_center_enabled\"", text);

        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        Assert.Equal(JsonValueKind.Object, root.ValueKind);
        var propertyNames = root.EnumerateObject().Select(static property => property.Name).OrderBy(static name => name, StringComparer.Ordinal).ToArray();
        Assert.Equal(["allowManualSelfCentering", "autoCenterEnabled", "excludedPrograms", "hotkey", "runAsAdministrator", "runAtLogin", "version"], propertyNames);
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.True(root.GetProperty("autoCenterEnabled").GetBoolean());
        Assert.Equal("Ctrl+Shift+F12", root.GetProperty("hotkey").GetString());
        Assert.True(root.GetProperty("runAtLogin").GetBoolean());
        Assert.True(root.GetProperty("runAsAdministrator").GetBoolean());
        Assert.True(root.GetProperty("allowManualSelfCentering").GetBoolean());
        Assert.Equal(
            expectedExcluded,
            root.GetProperty("excludedPrograms").EnumerateArray().Select(static item => item.GetString()).ToArray());

        Assert.Equal(["settings.json"], FileNamesIn(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public void Save_WithNonAsciiProgramNames_WritesUtf8WithoutBomAndRoundTrips()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        var store = new SettingsStore(path);
        var input = new WindowCenterSettings
        {
            AutoCenterEnabled = true,
            ExcludedPrograms = ["微信", "C:\\Apps\\记事本.EXE"],
        };

        var result = store.Save(input);

        Assert.True(result.Succeeded, result.Error);
        Assert.NotNull(result.SavedSettings);
        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        var text = new UTF8Encoding(false, true).GetString(bytes);
        Assert.Contains("\"微信.exe\"", text);
        Assert.Contains("\"记事本.exe\"", text);
        Assert.DoesNotContain("\r", text);

        var loaded = store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, loaded.Status);
        Assert.False(loaded.RestoredDefaults);
        Assert.Null(loaded.BackupPath);
        Assert.Null(loaded.Warning);
        Assert.Equal(result.SavedSettings, loaded.Settings);
        Assert.Contains("微信.exe", loaded.Settings.ExcludedPrograms);
        Assert.Contains("记事本.exe", loaded.Settings.ExcludedPrograms);
        Assert.Equal(["settings.json"], FileNamesIn(temp.Root));
    }

    [Fact]
    public void Save_OverwritesExistingFile_AndLeavesNoTemporaryFiles()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        var store = new SettingsStore(path);

        var first = store.Save(new WindowCenterSettings
        {
            AutoCenterEnabled = false,
            ExcludedPrograms = ["chrome", "notepad"],
        });
        Assert.True(first.Succeeded, first.Error);
        Assert.True(File.Exists(path));

        var secondInput = new WindowCenterSettings
        {
            AutoCenterEnabled = true,
            Hotkey = HotkeyGesture.Create(HotkeyModifiers.Alt, HotkeyKey.F4),
            ExcludedPrograms = [],
            RunAtLogin = true,
        };
        var second = store.Save(secondInput);
        Assert.True(second.Succeeded, second.Error);

        var loaded = store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, loaded.Status);
        Assert.False(loaded.RestoredDefaults);
        Assert.Equal(second.SavedSettings, loaded.Settings);
        Assert.True(loaded.Settings.AutoCenterEnabled);
        Assert.True(loaded.Settings.RunAtLogin);
        Assert.Equal("Alt+F4", loaded.Settings.Hotkey.ToString());
        Assert.Empty(loaded.Settings.ExcludedPrograms);
        Assert.Equal(["settings.json"], FileNamesIn(temp.Root));
        Assert.Empty(Directory.GetFiles(temp.Root, "*.tmp", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(temp.Root, "*.bak", SearchOption.AllDirectories));
    }

    [Fact]
    public void Save_WithInvalidSettings_ReturnsFailure_WithoutCreatingFileOrTemp()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        var store = new SettingsStore(path);
        var invalidSettings = new[]
        {
            new WindowCenterSettings { ExcludedPrograms = ["*.exe"] },
            new WindowCenterSettings { ExcludedPrograms = [""] },
            new WindowCenterSettings { ExcludedPrograms = ["ok", "bad|name"] },
            new WindowCenterSettings { Hotkey = default },
        };

        foreach (var settings in invalidSettings)
        {
            var result = store.Save(settings);

            Assert.False(result.Succeeded);
            Assert.False(string.IsNullOrWhiteSpace(result.Error));
            Assert.Equal(store.FilePath, result.FilePath);
            Assert.Null(result.SavedSettings);
            Assert.False(File.Exists(path));
            Assert.Empty(Directory.EnumerateFileSystemEntries(temp.Root));
        }

        var nullResult = store.Save(null!);
        Assert.False(nullResult.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(nullResult.Error));
        Assert.Null(nullResult.SavedSettings);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Save_WhenParentPathComponentIsAFile_ReturnsFailureAndKeepsBlocker()
    {
        using var temp = new TemporaryDirectory();
        var blocker = temp.PathFor("blocker");
        File.WriteAllText(blocker, "not a directory", Utf8NoBom);
        var store = new SettingsStore(Path.Combine(blocker, "settings.json"));

        var result = store.Save(new WindowCenterSettings { AutoCenterEnabled = true });

        Assert.False(result.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
        Assert.Null(result.SavedSettings);
        Assert.Equal(store.FilePath, result.FilePath);
        Assert.Equal("not a directory", File.ReadAllText(blocker));
        Assert.Equal(["blocker"], FileNamesIn(temp.Root));
    }

    [Fact]
    public void Save_WhenTargetIsDirectory_ReturnsFailureAndCleansUpTemporaryFile()
    {
        using var temp = new TemporaryDirectory();
        var targetDirectory = temp.PathFor("settings.json");
        Directory.CreateDirectory(targetDirectory);
        var store = new SettingsStore(targetDirectory);

        var result = store.Save(new WindowCenterSettings { AutoCenterEnabled = true });

        Assert.False(result.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
        Assert.Null(result.SavedSettings);
        Assert.Equal(store.FilePath, result.FilePath);
        Assert.True(Directory.Exists(targetDirectory));
        Assert.Empty(Directory.EnumerateFileSystemEntries(targetDirectory));
        Assert.Equal([targetDirectory], Directory.EnumerateFileSystemEntries(temp.Root).ToArray());
        Assert.Empty(Directory.GetFiles(temp.Root, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void Save_WhenExistingTargetIsLocked_ReturnsFailure_LeavesOriginalIntact_AndCleansUpTemp()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        var store = new SettingsStore(path);
        var first = store.Save(new WindowCenterSettings
        {
            AutoCenterEnabled = false,
            ExcludedPrograms = ["chrome"],
        });
        Assert.True(first.Succeeded, first.Error);
        var originalBytes = File.ReadAllBytes(path);

        SettingsSaveResult saveResult;
        using (var lockStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            saveResult = store.Save(new WindowCenterSettings
            {
                AutoCenterEnabled = true,
                ExcludedPrograms = ["notepad"],
            });
        }

        Assert.False(saveResult.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(saveResult.Error));
        Assert.Null(saveResult.SavedSettings);
        Assert.Equal(originalBytes, File.ReadAllBytes(path));
        Assert.Equal(["settings.json"], FileNamesIn(temp.Root));
        Assert.Empty(Directory.GetFiles(temp.Root, "*.tmp", SearchOption.AllDirectories));

        var loaded = store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, loaded.Status);
        Assert.False(loaded.Settings.AutoCenterEnabled);
        Assert.Equal(["chrome.exe"], loaded.Settings.ExcludedPrograms);
    }

    [Fact]
    public void Load_MissingFile_ReturnsDefaults_WithoutRestoreOrBackup()
    {
        using var temp = new TemporaryDirectory();
        var directory = temp.PathFor("not-created");
        var path = Path.Combine(directory, "settings.json");
        var store = new SettingsStore(path);

        var result = store.Load();

        Assert.Equal(SettingsLoadStatus.MissingFile, result.Status);
        Assert.False(result.RestoredDefaults);
        Assert.Null(result.BackupPath);
        Assert.Null(result.Warning);
        Assert.Equal(WindowCenterSettings.Default, result.Settings);
        Assert.Equal(1, result.Settings.Version);
        Assert.False(result.Settings.AutoCenterEnabled);
        Assert.False(result.Settings.RunAtLogin);
        Assert.Equal("Ctrl+Alt+C", result.Settings.Hotkey.ToString());
        Assert.Empty(result.Settings.ExcludedPrograms);
        Assert.False(Directory.Exists(directory));
        Assert.Empty(Directory.EnumerateFileSystemEntries(temp.Root));
    }

    [Fact]
    public void Load_EmptyObject_ReturnsDefaults_AsLoadedWithoutBackup()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        File.WriteAllText(path, "{}", Utf8NoBom);
        var store = new SettingsStore(path);

        var result = store.Load();

        Assert.Equal(SettingsLoadStatus.Loaded, result.Status);
        Assert.False(result.RestoredDefaults);
        Assert.Null(result.BackupPath);
        Assert.Null(result.Warning);
        Assert.Equal(WindowCenterSettings.Default, result.Settings);
        Assert.Equal(["settings.json"], FileNamesIn(temp.Root));
    }

    [Fact]
    public void Load_PartialJson_UsesDefaultsForMissingFields_AndNormalizesProvidedFields()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        var json = """
                   {
                     "futureField": { "ignored": [1, 2, 3] },
                     "hotkey": " alt + shift + f5 ",
                     "excludedPrograms": [ " C:/Apps/Chrome.EXE ", "chrome", "CALC" ]
                   }
                   """;
        File.WriteAllText(path, json, Utf8NoBom);
        var store = new SettingsStore(path);

        var result = store.Load();

        Assert.Equal(SettingsLoadStatus.Loaded, result.Status);
        Assert.False(result.RestoredDefaults);
        Assert.Null(result.BackupPath);
        Assert.Null(result.Warning);
        Assert.Equal(1, result.Settings.Version);
        Assert.False(result.Settings.AutoCenterEnabled);
        Assert.False(result.Settings.RunAtLogin);
        Assert.Equal("Alt+Shift+F5", result.Settings.Hotkey.ToString());
        Assert.Equal(
            HotkeyGesture.Create(HotkeyModifiers.Alt | HotkeyModifiers.Shift, HotkeyKey.F5),
            result.Settings.Hotkey);
        Assert.Equal(["calc.exe", "chrome.exe"], result.Settings.ExcludedPrograms);
        Assert.Equal(["settings.json"], FileNamesIn(temp.Root));
        Assert.Equal(json, File.ReadAllText(path));

        var secondPath = temp.PathFor("auto-only.json");
        File.WriteAllText(secondPath, "{\"autoCenterEnabled\": true, \"runAtLogin\": false}", Utf8NoBom);
        var autoOnly = new SettingsStore(secondPath).Load();
        Assert.Equal(SettingsLoadStatus.Loaded, autoOnly.Status);
        Assert.True(autoOnly.Settings.AutoCenterEnabled);
        Assert.False(autoOnly.Settings.RunAtLogin);
        Assert.Equal(HotkeyGesture.Default, autoOnly.Settings.Hotkey);
        Assert.Empty(autoOnly.Settings.ExcludedPrograms);
        Assert.Equal(1, autoOnly.Settings.Version);
    }

    [Fact]
    public void Load_Utf8BomValidJson_IsAcceptedWithoutBackup()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        var preamble = new byte[] { 0xEF, 0xBB, 0xBF };
        var payload = Utf8NoBom.GetBytes("{\"autoCenterEnabled\": true, \"hotkey\": \"ctrl+alt+c\"}");
        File.WriteAllBytes(path, [.. preamble, .. payload]);
        var store = new SettingsStore(path);

        var result = store.Load();

        Assert.Equal(SettingsLoadStatus.Loaded, result.Status);
        Assert.False(result.RestoredDefaults);
        Assert.Null(result.BackupPath);
        Assert.Null(result.Warning);
        Assert.True(result.Settings.AutoCenterEnabled);
        Assert.Equal(HotkeyGesture.Default, result.Settings.Hotkey);
        Assert.Equal(["settings.json"], FileNamesIn(temp.Root));
    }

    [Fact]
    public void Load_CorruptJson_BacksUpOriginalBytes_ThenRestoresDefaultFile()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        var originalBytes = Utf8NoBom.GetBytes("{ \"version\": 1, \"autoCenterEnabled\": tru");
        File.WriteAllBytes(path, originalBytes);
        var store = new SettingsStore(path);

        var result = store.Load();

        Assert.Equal(SettingsLoadStatus.RecoveredFromInvalidFile, result.Status);
        Assert.True(result.RestoredDefaults);
        Assert.Null(result.Warning);
        Assert.Equal(WindowCenterSettings.Default, result.Settings);
        Assert.NotNull(result.BackupPath);

        var backupPath = result.BackupPath!;
        Assert.Equal(Path.GetDirectoryName(path), Path.GetDirectoryName(backupPath));
        Assert.NotEqual(path, backupPath);
        Assert.True(File.Exists(backupPath));
        Assert.Equal(originalBytes, File.ReadAllBytes(backupPath));
        var backupName = Path.GetFileName(backupPath);
        Assert.StartsWith("settings.json.invalid-", backupName);
        Assert.EndsWith(".bak", backupName);
        Assert.Contains("settings.json", backupName);

        Assert.True(File.Exists(path));
        var restoredBytes = File.ReadAllBytes(path);
        Assert.NotEqual(originalBytes, restoredBytes);
        using (var document = JsonDocument.Parse(restoredBytes))
        {
            var root = document.RootElement;
            Assert.Equal(1, root.GetProperty("version").GetInt32());
            Assert.False(root.GetProperty("autoCenterEnabled").GetBoolean());
            Assert.Equal("Ctrl+Alt+C", root.GetProperty("hotkey").GetString());
            Assert.False(root.GetProperty("runAtLogin").GetBoolean());
            Assert.Empty(root.GetProperty("excludedPrograms").EnumerateArray());
        }

        var files = FileNamesIn(temp.Root);
        Assert.Equal(2, files.Length);
        Assert.Contains("settings.json", files);
        Assert.Contains(backupName, files);
        Assert.DoesNotContain(files, static name => name.EndsWith(".tmp", StringComparison.Ordinal));

        var secondLoad = store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, secondLoad.Status);
        Assert.False(secondLoad.RestoredDefaults);
        Assert.Null(secondLoad.BackupPath);
        Assert.Null(secondLoad.Warning);
        Assert.Equal(WindowCenterSettings.Default, secondLoad.Settings);
        Assert.Equal(files, FileNamesIn(temp.Root));
    }

    [Fact]
    public void Load_InvalidUtf8Bytes_BacksUpExactBytesAndRestoresDefault()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        var originalBytes = new byte[] { 0x7B, 0x22, 0x61, 0x22, 0x3A, 0x22, 0xFF, 0xFE, 0x22, 0x7D };
        File.WriteAllBytes(path, originalBytes);
        var store = new SettingsStore(path);

        var result = store.Load();

        Assert.Equal(SettingsLoadStatus.RecoveredFromInvalidFile, result.Status);
        Assert.True(result.RestoredDefaults);
        Assert.NotNull(result.BackupPath);
        Assert.Null(result.Warning);
        Assert.Equal(WindowCenterSettings.Default, result.Settings);
        Assert.Equal(originalBytes, File.ReadAllBytes(result.BackupPath!));

        var after = store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, after.Status);
        Assert.True(File.Exists(path));
        Assert.Equal(WindowCenterSettings.Default, after.Settings);
    }

    public static IEnumerable<object[]> InvalidSettingsJson()
    {
        // JSON 语法损坏或根类型错误。
        yield return new object[] { "" };
        yield return new object[] { "   " };
        yield return new object[] { "{" };
        yield return new object[] { "null" };
        yield return new object[] { "[]" };
        yield return new object[] { "\"text\"" };
        yield return new object[] { "123" };
        yield return new object[] { "true" };
        yield return new object[] { "{\"version\": 1,}" };
        yield return new object[] { "{\"version\": 1} trailing" };
        yield return new object[] { "// comment\n{\"version\":1}" };

        // version 非法。
        yield return new object[] { "{\"version\": 0}" };
        yield return new object[] { "{\"version\": 2}" };
        yield return new object[] { "{\"version\": \"1\"}" };
        yield return new object[] { "{\"version\": null}" };
        yield return new object[] { "{\"version\": true}" };
        yield return new object[] { "{\"version\": 1.5}" };

        // autoCenterEnabled 非法。
        yield return new object[] { "{\"autoCenterEnabled\": \"true\"}" };
        yield return new object[] { "{\"autoCenterEnabled\": 1}" };
        yield return new object[] { "{\"autoCenterEnabled\": null}" };
        yield return new object[] { "{\"autoCenterEnabled\": []}" };
        yield return new object[] { "{\"autoCenterEnabled\": {}}" };

        // hotkey 非法。
        yield return new object[] { "{\"hotkey\": \"Ctrl+Win+C\"}" };
        yield return new object[] { "{\"hotkey\": \"Ctrl+Alt\"}" };
        yield return new object[] { "{\"hotkey\": \"Shift+C\"}" };
        yield return new object[] { "{\"hotkey\": \"C\"}" };
        yield return new object[] { "{\"hotkey\": \"\"}" };
        yield return new object[] { "{\"hotkey\": 123}" };
        yield return new object[] { "{\"hotkey\": null}" };
        yield return new object[] { "{\"hotkey\": [\"Ctrl+Alt+C\"]}" };

        // excludedPrograms 非法。
        yield return new object[] { "{\"excludedPrograms\": \"Chrome\"}" };
        yield return new object[] { "{\"excludedPrograms\": null}" };
        yield return new object[] { "{\"excludedPrograms\": {}}" };
        yield return new object[] { "{\"excludedPrograms\": [123]}" };
        yield return new object[] { "{\"excludedPrograms\": [\"ok\", \"*.exe\"]}" };
        yield return new object[] { "{\"excludedPrograms\": [\"ok\", \"\"]}" };
        yield return new object[] { "{\"excludedPrograms\": [\"ok\", \"   \"]}" };
        yield return new object[] { "{\"excludedPrograms\": [\"ok\", null]}" };
        yield return new object[] { "{\"excludedPrograms\": [\"ok\", [\"nested\"]]}" };
        yield return new object[] { "{\"excludedPrograms\": [\"ok\", \"C:/Apps/\"]}" };
        yield return new object[] { "{\"excludedPrograms\": [\"ok\", \"foo|bar\"]}" };
        yield return new object[] { "{\"excludedPrograms\": [\"ok\", \"a:b\"]}" };
        yield return new object[] { "{\"excludedPrograms\": [\"ok\", \"bad?name\"]}" };

        // runAtLogin 非法。
        yield return new object[] { "{\"runAtLogin\": \"false\"}" };
        yield return new object[] { "{\"runAtLogin\": 0}" };
        yield return new object[] { "{\"runAtLogin\": null}" };
        yield return new object[] { "{\"runAtLogin\": []}" };

        // 字段重复。
        yield return new object[] { "{\"version\": 1, \"version\": 1}" };
        yield return new object[] { "{\"hotkey\": \"Alt+A\", \"hotkey\": \"Alt+B\"}" };
        yield return new object[] { "{\"unknown\": 1, \"unknown\": 2}" };

        // 合法字段之后紧跟另一个非法字段，仍必须整体回退。
        yield return new object[] { "{\"autoCenterEnabled\": true, \"excludedPrograms\": [\"chrome\", \"*\"]}" };
    }

    [Theory]
    [MemberData(nameof(InvalidSettingsJson))]
    public void Load_InvalidJsonOrInvalidFieldValue_BacksUpOriginalAndRestoresDefaults(string json)
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        var originalBytes = Utf8NoBom.GetBytes(json);
        File.WriteAllBytes(path, originalBytes);
        var store = new SettingsStore(path);

        var result = store.Load();

        Assert.Equal(SettingsLoadStatus.RecoveredFromInvalidFile, result.Status);
        Assert.True(result.RestoredDefaults);
        Assert.Null(result.Warning);
        Assert.Equal(WindowCenterSettings.Default, result.Settings);
        Assert.NotNull(result.BackupPath);
        var backupPath = result.BackupPath!;
        Assert.True(File.Exists(backupPath));
        Assert.Equal(Path.GetDirectoryName(path), Path.GetDirectoryName(backupPath));
        Assert.NotEqual(path, backupPath);
        Assert.Equal(originalBytes, File.ReadAllBytes(backupPath));
        Assert.Contains(".invalid-", Path.GetFileName(backupPath));
        Assert.EndsWith(".bak", backupPath);

        Assert.True(File.Exists(path));
        Assert.NotEqual(originalBytes, File.ReadAllBytes(path));
        using (var document = JsonDocument.Parse(File.ReadAllBytes(path)))
        {
            var root = document.RootElement;
            Assert.Equal(1, root.GetProperty("version").GetInt32());
            Assert.False(root.GetProperty("autoCenterEnabled").GetBoolean());
            Assert.Equal("Ctrl+Alt+C", root.GetProperty("hotkey").GetString());
            Assert.False(root.GetProperty("runAtLogin").GetBoolean());
            Assert.Empty(root.GetProperty("excludedPrograms").EnumerateArray());
        }

        Assert.Equal(2, Directory.GetFiles(temp.Root).Length);
        Assert.Empty(Directory.GetFiles(temp.Root, "*.tmp", SearchOption.AllDirectories));

        var second = store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, second.Status);
        Assert.False(second.RestoredDefaults);
        Assert.Null(second.BackupPath);
        Assert.Null(second.Warning);
        Assert.Equal(WindowCenterSettings.Default, second.Settings);
        Assert.Equal(2, Directory.GetFiles(temp.Root).Length);
    }

    [Fact]
    public void Load_WhenCorruptOriginalCannotBeMovedForBackup_ReturnsDefaultsWithWarning_AndKeepsOriginal()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        var originalBytes = Utf8NoBom.GetBytes("{ not valid json");
        File.WriteAllBytes(path, originalBytes);
        var store = new SettingsStore(path);

        SettingsLoadResult result;
        using (var lockStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            // FileShare.Read 允许读取，但不允许重命名/删除。
            result = store.Load();
        }

        Assert.Equal(SettingsLoadStatus.RecoveredFromInvalidFile, result.Status);
        Assert.True(result.RestoredDefaults);
        Assert.Null(result.BackupPath);
        Assert.False(string.IsNullOrWhiteSpace(result.Warning));
        Assert.Equal(WindowCenterSettings.Default, result.Settings);
        Assert.Equal([path], Directory.GetFiles(temp.Root));
        Assert.Equal(originalBytes, File.ReadAllBytes(path));

        var afterLockReleased = store.Load();
        Assert.Equal(SettingsLoadStatus.RecoveredFromInvalidFile, afterLockReleased.Status);
        Assert.True(afterLockReleased.RestoredDefaults);
        Assert.NotNull(afterLockReleased.BackupPath);
        Assert.Null(afterLockReleased.Warning);
        Assert.Equal(originalBytes, File.ReadAllBytes(afterLockReleased.BackupPath!));
        Assert.Equal(2, Directory.GetFiles(temp.Root).Length);
    }

    [Fact]
    public void Load_WhenPathIsDirectory_ReturnsDefaultsWithWarning_WithoutBackupOrOverwrite()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.PathFor("settings.json");
        Directory.CreateDirectory(path);
        var store = new SettingsStore(path);

        var result = store.Load();

        Assert.Equal(SettingsLoadStatus.FallbackAfterError, result.Status);
        Assert.True(result.RestoredDefaults);
        Assert.Null(result.BackupPath);
        Assert.False(string.IsNullOrWhiteSpace(result.Warning));
        Assert.Equal(WindowCenterSettings.Default, result.Settings);
        Assert.True(Directory.Exists(path));
        Assert.Empty(Directory.EnumerateFileSystemEntries(path));
        Assert.Equal([path], Directory.EnumerateFileSystemEntries(temp.Root).ToArray());
    }

    [Fact]
    public void Normalize_CanonicalizesVersionHotkeyAndExclusions_AndRejectsInvalidValues()
    {
        var input = new WindowCenterSettings
        {
            Version = 99,
            AutoCenterEnabled = true,
            Hotkey = HotkeyGesture.Parse("shift + alt + F5"),
            ExcludedPrograms = ["Chrome", "C:/Program Files/Google/Chrome.exe", "notepad", "CHROME.EXE"],
            RunAtLogin = true,
        };

        var normalized = input.Normalize();

        Assert.Equal(1, normalized.Version);
        Assert.True(normalized.AutoCenterEnabled);
        Assert.True(normalized.RunAtLogin);
        Assert.Equal("Alt+Shift+F5", normalized.Hotkey.ToString());
        Assert.Equal(["chrome.exe", "notepad.exe"], normalized.ExcludedPrograms);

        Assert.Throws<ArgumentException>(() =>
            new WindowCenterSettings { ExcludedPrograms = ["chrome", "*"] }.Normalize());
        Assert.Throws<ArgumentException>(() =>
            new WindowCenterSettings { ExcludedPrograms = [""] }.Normalize());
        Assert.Throws<ArgumentException>(() =>
            new WindowCenterSettings { Hotkey = default }.Normalize());

        var withNullList = new WindowCenterSettings { ExcludedPrograms = null!, AutoCenterEnabled = true }.Normalize();
        Assert.Empty(withNullList.ExcludedPrograms);
        Assert.True(withNullList.AutoCenterEnabled);
    }

    [Fact]
    public void Settings_HaveValueEquality_IncludingExcludedProgramsSequence()
    {
        var first = new WindowCenterSettings
        {
            AutoCenterEnabled = true,
            ExcludedPrograms = ["chrome.exe", "notepad.exe"],
        };
        var second = new WindowCenterSettings
        {
            AutoCenterEnabled = true,
            ExcludedPrograms = new List<string> { "chrome.exe", "notepad.exe" },
        };

        Assert.Equal(first, second);
        Assert.True(first == second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.NotEqual(first, first with { AutoCenterEnabled = false });
        Assert.NotEqual(first, first with { RunAtLogin = true });
        Assert.NotEqual(first, first with { Hotkey = HotkeyGesture.Create(HotkeyModifiers.Alt, HotkeyKey.C) });
        Assert.NotEqual(first, first with { ExcludedPrograms = ["chrome.exe"] });
        Assert.NotEqual(first, first with { ExcludedPrograms = ["notepad.exe", "chrome.exe"] });
        Assert.NotEqual(first, first with { ExcludedPrograms = ["chrome.exe", "notepad.exe", "calc.exe"] });
        Assert.False(first.Equals(null));
        Assert.NotEqual(first, WindowCenterSettings.Default);
    }

    [Fact]
    public void Constructor_AndDefaultPath_AreWellFormed()
    {
        var defaultPath = SettingsStore.GetDefaultFilePath();
        Assert.True(Path.IsPathRooted(defaultPath));
        Assert.Equal(Path.Combine("WindowCenter", "settings.json"), Path.Combine(Path.GetFileName(Path.GetDirectoryName(defaultPath)!), Path.GetFileName(defaultPath)));
        Assert.Equal(defaultPath, new SettingsStore().FilePath);
        Assert.Equal(defaultPath, new SettingsStore(null).FilePath);

        var localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            Assert.Equal(
                Path.Combine(Path.GetFullPath(localAppData), "WindowCenter", "settings.json"),
                defaultPath);
        }

        using var temp = new TemporaryDirectory();
        var explicitPath = temp.PathFor("custom.json");
        Assert.Equal(Path.GetFullPath(explicitPath), new SettingsStore(explicitPath).FilePath);

        Assert.Throws<ArgumentException>(() => new SettingsStore(""));
        Assert.Throws<ArgumentException>(() => new SettingsStore("   "));
    }
}
