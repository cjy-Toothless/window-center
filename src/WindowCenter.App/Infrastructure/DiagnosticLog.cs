using System.Globalization;
using System.Text;

namespace WindowCenter.App.Infrastructure;

/// <summary>
/// 简单有界滚动诊断日志。默认写入 %LOCALAPPDATA%\WindowCenter\logs\window-center.log，
/// UTF-8 无 BOM、LF 换行；记录条数/大小有界，自动建目录与轮转；任何 I/O 异常都被吞掉，不影响主程序。
/// 调用方只应传入事件类别、状态码、耗时等诊断信息，不要传入窗口标题、路径、剪贴板等隐私内容。
/// 异常对象只记录类型名与 HRESULT，不记录其 Message/StackTrace。
/// </summary>
public sealed class DiagnosticLog : IDisposable
{
    public const string DefaultFileName = "window-center.log";
    public const long DefaultMaxFileBytes = 512 * 1024;
    public const int DefaultMaxArchivedFiles = 3;
    public const int MaxMessageCharacters = 2000;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly object _gate = new();
    private readonly string? _directory;
    private readonly string? _filePath;
    private readonly long _maxFileBytes;
    private readonly int _maxArchivedFiles;
    private bool _disposed;

    /// <param name="directory">日志目录；为空时使用默认 %LOCALAPPDATA%\WindowCenter\logs，便于测试注入。</param>
    /// <param name="fileName">日志文件名，默认 window-center.log。</param>
    /// <param name="maxFileBytes">单个文件上限（最小 512 字节）；超过后轮转。</param>
    /// <param name="maxArchivedFiles">保留的历史文件个数（0 表示不保留，直接删除旧文件后重写）。</param>
    public DiagnosticLog(
        string? directory = null,
        string? fileName = DefaultFileName,
        long maxFileBytes = DefaultMaxFileBytes,
        int maxArchivedFiles = DefaultMaxArchivedFiles)
    {
        _maxFileBytes = Math.Max(512, maxFileBytes);
        _maxArchivedFiles = Math.Clamp(maxArchivedFiles, 0, 32);

        try
        {
            var safeName = string.IsNullOrWhiteSpace(fileName) ||
                           fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                ? DefaultFileName
                : fileName.Trim();

            string? resolvedDirectory;
            if (directory is null)
            {
                resolvedDirectory = TryGetDefaultDirectory();
            }
            else if (string.IsNullOrWhiteSpace(directory))
            {
                resolvedDirectory = null;
            }
            else
            {
                resolvedDirectory = SafeGetFullPath(directory.Trim());
            }

            if (resolvedDirectory is null)
            {
                return;
            }

            _directory = resolvedDirectory;
            _filePath = Path.Combine(resolvedDirectory, safeName);
        }
        catch
        {
            _directory = null;
            _filePath = null;
        }
    }

    /// <summary>日志目录的完整路径；无法确定时为 ToString() 返回空字符串。</summary>
    public string DirectoryPath => _directory ?? string.Empty;

    /// <summary>当前日志文件的完整路径；无法确定时为 ToString() 返回空字符串。</summary>
    public string FilePath => _filePath ?? string.Empty;

    public bool IsAvailable => _filePath is not null;

    public void Info(string message) => Write("INFO", message);

    public void Warn(string message) => Write("WARN", message);

    public void Error(string message, Exception? exception = null)
    {
        if (exception is null)
        {
            Write("ERROR", message);
        }
        else
        {
            Write(
                "ERROR",
                $"{message} [{exception.GetType().Name} HRESULT=0x{exception.HResult:X8}]");
        }
    }

    /// <summary>写入一条单行诊断日志；超过上限时截断，换行/控制字符替换为空格。不抛出异常。</summary>
    public void Write(string level, string? message)
    {
        if (_disposed || _filePath is null || _directory is null)
        {
            return;
        }

        try
        {
            var entry = BuildEntry(level, message);
            var bytes = Utf8NoBom.GetBytes(entry);
            if (bytes.Length > _maxFileBytes)
            {
                // 单条记录超过整个文件预算：丢弃该条，保证文件严格有界。
                return;
            }

            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                try
                {
                    Directory.CreateDirectory(_directory);
                    var currentLength = File.Exists(_filePath) ? new FileInfo(_filePath).Length : 0;
                    if (currentLength > 0 && currentLength + bytes.Length > _maxFileBytes)
                    {
                        if (!TryRotate())
                        {
                            // 轮转失败时丢弃本条，避免日志无限增长；不向外抛出。
                            return;
                        }
                    }

                    using var stream = new FileStream(
                        _filePath,
                        FileMode.Append,
                        FileAccess.Write,
                        FileShare.ReadWrite | FileShare.Delete,
                        bufferSize: 1024,
                        FileOptions.None);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush();
                }
                catch
                {
                    // 写日志失败不得拖垮主程序。
                }
            }
        }
        catch
        {
            // 编码/格式化等异常同样吞掉。
        }
    }

    /// <summary>停止后续写入；本实现不保持文件句柄。可重复调用。</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }
    }

    private bool TryRotate()
    {
        if (_filePath is null)
        {
            return false;
        }

        try
        {
            if (_maxArchivedFiles == 0)
            {
                if (File.Exists(_filePath))
                {
                    File.Delete(_filePath);
                }

                return true;
            }

            var oldest = ArchivePath(_maxArchivedFiles);
            if (File.Exists(oldest))
            {
                File.Delete(oldest);
            }

            for (var index = _maxArchivedFiles - 1; index >= 1; index--)
            {
                var source = ArchivePath(index);
                if (File.Exists(source))
                {
                    File.Move(source, ArchivePath(index + 1), overwrite: true);
                }
            }

            if (File.Exists(_filePath))
            {
                File.Move(_filePath, ArchivePath(1), overwrite: true);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private string ArchivePath(int index)
    {
        return _filePath + "." + index.ToString(CultureInfo.InvariantCulture);
    }

    private static string BuildEntry(string level, string? message)
    {
        var timestamp = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        var cleanLevel = SanitizeLevel(level);
        var cleanMessage = SanitizeMessage(message);
        return $"{timestamp} [{cleanLevel}] {cleanMessage}\n";
    }

    private static string SanitizeLevel(string? level)
    {
        if (string.IsNullOrWhiteSpace(level))
        {
            return "INFO";
        }

        var builder = new StringBuilder(8);
        foreach (var ch in level.Trim().ToUpperInvariant())
        {
            if (builder.Length >= 8)
            {
                break;
            }

            if (char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-')
            {
                builder.Append(ch);
            }
        }

        return builder.Length == 0 ? "INFO" : builder.ToString();
    }

    private static string SanitizeMessage(string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(message.Length, MaxMessageCharacters));
        foreach (var ch in message)
        {
            if (builder.Length >= MaxMessageCharacters)
            {
                break;
            }

            if (ch is '\r' or '\n' or '\t' || char.IsControl(ch))
            {
                builder.Append(' ');
            }
            else
            {
                builder.Append(ch);
            }
        }

        return builder.ToString().TrimEnd();
    }

    private static string? TryGetDefaultDirectory()
    {
        try
        {
            var localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            }

            if (string.IsNullOrWhiteSpace(localAppData))
            {
                return null;
            }

            var baseDirectory = SafeGetFullPath(localAppData);
            return baseDirectory is null ? null : Path.Combine(baseDirectory, "WindowCenter", "logs");
        }
        catch
        {
            return null;
        }
    }

    private static string? SafeGetFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return null;
        }
    }
}
