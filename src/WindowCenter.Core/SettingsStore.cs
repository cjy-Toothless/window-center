using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WindowCenter.Core;

/// <summary>
/// 设置 JSON 存储。写入使用同目录临时文件 + 原子替换，UTF-8 无 BOM、LF、camelCase。
/// 加载时缺字段用默认值；非法/损坏内容先在同目录创建可辨识的 .bak 备份，再恢复默认值。
/// 所有可预期的文件系统错误都通过结果对象返回，不让启动崩溃。
/// </summary>
public sealed class SettingsStore
{
    public const string DefaultDirectoryName = "WindowCenter";
    public const string DefaultFileName = "settings.json";
    public const string BackupMarker = ".invalid-";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public SettingsStore(string? filePath = null)
    {
        if (filePath is null)
        {
            FilePath = GetDefaultFilePath();
        }
        else
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("设置文件路径不能为空。", nameof(filePath));
            }

            FilePath = Path.GetFullPath(filePath);
        }
    }

    /// <summary>规范化后的完整设置文件路径。</summary>
    public string FilePath { get; }

    /// <summary>
    /// 默认路径：%LOCALAPPDATA%/WindowCenter/settings.json。
    /// App 通常应显式传入自己的路径。
    /// </summary>
    public static string GetDefaultFilePath()
    {
        var localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }

        if (string.IsNullOrWhiteSpace(localAppData))
        {
            throw new InvalidOperationException("无法确定 LOCALAPPDATA 目录。");
        }

        return Path.Combine(Path.GetFullPath(localAppData), DefaultDirectoryName, DefaultFileName);
    }

    /// <summary>
    /// 读取设置。此方法不会因文件不存在、文件损坏、字段非法或常规 I/O 错误而抛出。
    /// 非法内容会先尝试移动到同目录备份，再把默认设置原子写回主路径；若备份或写回失败，
    /// 仍返回默认值，并通过 BackupPath/Warning 说明实际情况。
    /// </summary>
    public SettingsLoadResult Load()
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(FilePath);
        }
        catch (FileNotFoundException)
        {
            return new SettingsLoadResult(WindowCenterSettings.Default, SettingsLoadStatus.MissingFile, null, null);
        }
        catch (DirectoryNotFoundException)
        {
            return new SettingsLoadResult(WindowCenterSettings.Default, SettingsLoadStatus.MissingFile, null, null);
        }
        catch (Exception ex) when (IsExpectedFileException(ex))
        {
            return FallbackAfterReadError(ex);
        }

        if ((attributes & FileAttributes.Directory) != 0)
        {
            return new SettingsLoadResult(
                WindowCenterSettings.Default,
                SettingsLoadStatus.FallbackAfterError,
                null,
                "读取设置失败：目标路径是一个目录。");
        }

        byte[] originalBytes;
        try
        {
            originalBytes = File.ReadAllBytes(FilePath);
        }
        catch (Exception ex) when (IsExpectedFileException(ex))
        {
            return FallbackAfterReadError(ex);
        }

        if (TryParseSettings(originalBytes, out var settings, out var parseError))
        {
            return new SettingsLoadResult(settings, SettingsLoadStatus.Loaded, null, null);
        }

        return RecoverFromInvalidFile(parseError ?? "未知格式错误。");
    }

    /// <summary>
    /// 启动期只读取“以管理员身份运行”偏好，不产生任何副作用：不备份、不写回、不恢复默认值。
    /// 文件缺失、无法读取、不是合法 JSON、字段缺失或类型不对时返回 false（按未启用处理），
    /// 由随后的 <see cref="Load"/> 走正常的校验与恢复流程。
    /// </summary>
    public bool TryPeekRunAsAdministrator()
    {
        try
        {
            var attributes = File.GetAttributes(FilePath);
            if ((attributes & FileAttributes.Directory) != 0)
            {
                return false;
            }

            var bytes = File.ReadAllBytes(FilePath);
            ReadOnlySpan<byte> jsonBytes = bytes;
            if (jsonBytes.Length >= 3 && jsonBytes[0] == 0xEF && jsonBytes[1] == 0xBB && jsonBytes[2] == 0xBF)
            {
                jsonBytes = jsonBytes[3..];
            }

            if (jsonBytes.IsEmpty)
            {
                return false;
            }

            using var document = JsonDocument.Parse(StrictUtf8.GetString(jsonBytes));
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "runAsAdministrator", StringComparison.Ordinal))
                {
                    return TryReadBoolean(property.Value, out var enabled) && enabled;
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                       or System.Security.SecurityException or ArgumentException or JsonException
                                       or DecoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>
    /// 规范化并保存设置。成功返回 Succeeded=true 和真正写入的规范化设置。
    /// 任何校验、编码或文件系统失败都返回 Succeeded=false 和清晰的 Error，不伪装成功。
    /// </summary>
    public SettingsSaveResult Save(WindowCenterSettings settings)
    {
        if (settings is null)
        {
            return Failure("设置不能为 null。");
        }

        WindowCenterSettings normalized;
        try
        {
            normalized = settings.Normalize();
        }
        catch (ArgumentException ex)
        {
            return Failure("设置无效：" + ex.Message);
        }

        byte[] bytes;
        try
        {
            var json = JsonSerializer.Serialize(normalized, SerializerOptions)
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n');
            bytes = StrictUtf8.GetBytes(json);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return Failure("序列化设置失败：" + ex.Message);
        }

        string? tempPath = null;
        try
        {
            var directory = Path.GetDirectoryName(FilePath) ?? Directory.GetCurrentDirectory();
            Directory.CreateDirectory(directory);

            tempPath = Path.Combine(directory, "." + Path.GetFileName(FilePath) + "." + Guid.NewGuid().ToString("N") + ".tmp");

            using (var stream = new FileStream(
                       tempPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       bufferSize: 4096,
                       FileOptions.WriteThrough))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            // 同一目录、同一卷：用重命名原子替换目标。目标被占用、只读或为目录时失败，
            // 原文件保持不变，临时文件在 finally 中清理。
            File.Move(tempPath, FilePath, overwrite: true);
            tempPath = null;
            return new SettingsSaveResult(true, FilePath, null, normalized);
        }
        catch (Exception ex) when (IsExpectedFileException(ex))
        {
            return Failure("保存设置失败：" + ex.Message);
        }
        finally
        {
            if (tempPath is not null)
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch (Exception ex) when (IsExpectedFileException(ex))
                {
                    // 清理临时文件失败不覆盖主保存结果；临时文件使用 ".settings.json.<guid>.tmp"
                    // 形式，不会与主文件或备份混淆。
                }
            }
        }
    }

    private SettingsLoadResult RecoverFromInvalidFile(string parseError)
    {
        string backupPath;
        try
        {
            backupPath = CreateBackupPath();
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath) ?? Directory.GetCurrentDirectory());
            File.Move(FilePath, backupPath);
        }
        catch (Exception ex) when (IsExpectedFileException(ex))
        {
            return new SettingsLoadResult(
                WindowCenterSettings.Default,
                SettingsLoadStatus.RecoveredFromInvalidFile,
                null,
                $"设置文件无效（{parseError}），并且无法备份原文件：{ex.Message}。已仅在内存中使用默认设置，原文件未改动。");
        }

        var defaultSave = Save(WindowCenterSettings.Default);
        if (defaultSave.Succeeded)
        {
            return new SettingsLoadResult(
                WindowCenterSettings.Default,
                SettingsLoadStatus.RecoveredFromInvalidFile,
                backupPath,
                null);
        }

        return new SettingsLoadResult(
            WindowCenterSettings.Default,
            SettingsLoadStatus.RecoveredFromInvalidFile,
            backupPath,
            $"设置文件无效（{parseError}），原文件已备份到“{backupPath}”，但写回默认设置失败：{defaultSave.Error}");
    }

    private string CreateBackupPath()
    {
        var directory = Path.GetDirectoryName(FilePath) ?? Directory.GetCurrentDirectory();
        var fileName = Path.GetFileName(FilePath);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture);

        for (var attempt = 0; attempt < 16; attempt++)
        {
            var candidate = Path.Combine(
                directory,
                fileName + BackupMarker + stamp + "-" + Guid.NewGuid().ToString("N")[..8] + ".bak");

            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new IOException("无法生成唯一的备份文件名。");
    }

    private static bool TryParseSettings(byte[] bytes, out WindowCenterSettings settings, out string? error)
    {
        settings = WindowCenterSettings.Default;
        error = null;

        ReadOnlySpan<byte> jsonBytes = bytes;
        if (jsonBytes.Length >= 3 && jsonBytes[0] == 0xEF && jsonBytes[1] == 0xBB && jsonBytes[2] == 0xBF)
        {
            // 容忍外部编辑器带入的 UTF-8 BOM；本存储自身写入从不带 BOM。
            jsonBytes = jsonBytes[3..];
        }

        if (jsonBytes.IsEmpty)
        {
            error = "设置文件为空。";
            return false;
        }

        string json;
        try
        {
            json = StrictUtf8.GetString(jsonBytes);
        }
        catch (DecoderFallbackException)
        {
            error = "设置文件不是有效的 UTF-8。";
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "设置根节点必须是 JSON 对象。";
                return false;
            }

            var version = WindowCenterSettings.CurrentVersion;
            var autoCenterEnabled = false;
            var hotkey = HotkeyGesture.Default;
            var excluded = new ExcludedProgramSet();
            var runAtLogin = false;
            var runAsAdministrator = false;
            var allowManualSelfCentering = false;
            var seenFields = new HashSet<string>(StringComparer.Ordinal);

            foreach (var property in root.EnumerateObject())
            {
                if (!seenFields.Add(property.Name))
                {
                    error = $"设置字段重复：{property.Name}。";
                    return false;
                }

                switch (property.Name)
                {
                    case "version":
                        if (property.Value.ValueKind != JsonValueKind.Number ||
                            !property.Value.TryGetInt32(out version) ||
                            version != WindowCenterSettings.CurrentVersion)
                        {
                            error = $"字段 version 必须是受支持的整数版本 {WindowCenterSettings.CurrentVersion}。";
                            return false;
                        }

                        break;

                    case "autoCenterEnabled":
                        if (!TryReadBoolean(property.Value, out autoCenterEnabled))
                        {
                            error = "字段 autoCenterEnabled 必须是布尔值。";
                            return false;
                        }

                        break;

                    case "hotkey":
                        if (property.Value.ValueKind != JsonValueKind.String ||
                            !HotkeyGesture.TryParse(property.Value.GetString(), out hotkey))
                        {
                            error = "字段 hotkey 必须是合法的快捷键字符串。";
                            return false;
                        }

                        break;

                    case "excludedPrograms":
                        if (property.Value.ValueKind != JsonValueKind.Array)
                        {
                            error = "字段 excludedPrograms 必须是字符串数组。";
                            return false;
                        }

                        foreach (var item in property.Value.EnumerateArray())
                        {
                            if (item.ValueKind != JsonValueKind.String)
                            {
                                error = "字段 excludedPrograms 含无效项：每一项都必须是字符串。";
                                return false;
                            }

                            if (!ExcludedProgramSet.TryNormalize(item.GetString(), out var program, out var programError))
                            {
                                error = $"字段 excludedPrograms 含无效项：{programError ?? "程序名无效。"}";
                                return false;
                            }

                            excluded.Add(program);
                        }

                        break;

                    case "runAtLogin":
                        if (!TryReadBoolean(property.Value, out runAtLogin))
                        {
                            error = "字段 runAtLogin 必须是布尔值。";
                            return false;
                        }

                        break;

                    case "runAsAdministrator":
                        if (!TryReadBoolean(property.Value, out runAsAdministrator))
                        {
                            error = "字段 runAsAdministrator 必须是布尔值。";
                            return false;
                        }

                        break;

                    case "allowManualSelfCentering":
                        if (!TryReadBoolean(property.Value, out allowManualSelfCentering))
                        {
                            error = "字段 allowManualSelfCentering 必须是布尔值。";
                            return false;
                        }

                        break;

                    default:
                        // 未知字段向前兼容地忽略；不备份、不推断隐私数据。
                        break;
                }
            }

            settings = new WindowCenterSettings
            {
                Version = version,
                AutoCenterEnabled = autoCenterEnabled,
                Hotkey = hotkey,
                ExcludedPrograms = excluded.Items,
                RunAtLogin = runAtLogin,
                RunAsAdministrator = runAsAdministrator,
                AllowManualSelfCentering = allowManualSelfCentering,
            };
            return true;
        }
        catch (JsonException ex)
        {
            error = "JSON 解析失败：" + ex.Message;
            return false;
        }
    }

    private static bool TryReadBoolean(JsonElement element, out bool value)
    {
        if (element.ValueKind == JsonValueKind.True)
        {
            value = true;
            return true;
        }

        if (element.ValueKind == JsonValueKind.False)
        {
            value = false;
            return true;
        }

        value = false;
        return false;
    }

    private SettingsLoadResult FallbackAfterReadError(Exception exception)
    {
        return new SettingsLoadResult(
            WindowCenterSettings.Default,
            SettingsLoadStatus.FallbackAfterError,
            null,
            "读取设置失败：" + exception.Message);
    }

    private SettingsSaveResult Failure(string error)
    {
        return new SettingsSaveResult(false, FilePath, error, null);
    }

    private static bool IsExpectedFileException(Exception exception)
    {
        return exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or System.Security.SecurityException
            or ArgumentException;
    }
}
