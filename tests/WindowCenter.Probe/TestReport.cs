using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WindowCenter.Probe;

/// <summary>探针环境/用法不满足运行条件（退出码 2），区别于产品断言失败（退出码 1）。</summary>
internal sealed class ProbeEnvironmentException : Exception
{
    public ProbeEnvironmentException(string message)
        : base(message)
    {
    }
}

internal sealed class CheckRecord
{
    public string Name { get; set; } = string.Empty;

    public bool Passed { get; set; }

    public string? Expected { get; set; }

    public string? Actual { get; set; }

    public string? Detail { get; set; }
}

internal sealed class ProbeReport
{
    public string Tool { get; set; } = "WindowCenter.Probe";

    public string Mode { get; set; } = string.Empty;

    public bool Passed { get; set; }

    public int ExitCode { get; set; }

    public string? Error { get; set; }

    public string StartedAtUtc { get; set; } = string.Empty;

    public string FinishedAtUtc { get; set; } = string.Empty;

    public double DurationMs { get; set; }

    public List<CheckRecord> Checks { get; set; } = new();

    [JsonExtensionData]
    public Dictionary<string, object?> Data { get; set; } = new();
}

internal sealed class CheckContext
{
    private readonly ProbeReport _report;

    public CheckContext(ProbeReport report)
    {
        _report = report;
    }

    public bool AllPassed => _report.Checks.TrueForAll(static c => c.Passed);

    public int FailedCount => _report.Checks.FindAll(static c => !c.Passed).Count;

    public bool Add(string name, bool passed, object? expected = null, object? actual = null, string? detail = null)
    {
        var record = new CheckRecord
        {
            Name = name,
            Passed = passed,
            Expected = ToText(expected),
            Actual = ToText(actual),
            Detail = detail,
        };
        _report.Checks.Add(record);
        var line = $"[{(passed ? "PASS" : "FAIL")}] {name}";
        if (record.Expected is not null)
        {
            line += $" | expected={record.Expected}";
        }

        if (record.Actual is not null)
        {
            line += $" | actual={record.Actual}";
        }

        if (!string.IsNullOrEmpty(detail))
        {
            line += $" | {detail}";
        }

        Console.WriteLine(line);
        return passed;
    }

    private static string? ToText(object? value)
    {
        return value switch
        {
            null => null,
            string s => s,
            bool b => b ? "true" : "false",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };
    }
}

internal static class ReportWriter
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize(ProbeReport report)
    {
        var json = JsonSerializer.Serialize(report, Options).Replace("\r\n", "\n", StringComparison.Ordinal);
        if (!json.EndsWith('\n'))
        {
            json += "\n";
        }

        return json;
    }

    public static void Write(ProbeReport report, string outPath)
    {
        var fullPath = Path.GetFullPath(outPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = Serialize(report);
        File.WriteAllText(fullPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var passedChecks = report.Checks.FindAll(static c => c.Passed).Count;
        Console.WriteLine();
        Console.WriteLine(
            $"RESULT mode={report.Mode} passed={(report.Passed ? "true" : "false")} exitCode={report.ExitCode} " +
            $"checks={passedChecks}/{report.Checks.Count} durationMs={report.DurationMs.ToString("0.###", CultureInfo.InvariantCulture)}");
        if (!string.IsNullOrEmpty(report.Error))
        {
            Console.WriteLine($"ERROR {report.Error}");
        }

        Console.WriteLine($"JSON={fullPath}");
    }
}

internal static class Hex
{
    public static string Of(long value) => "0x" + value.ToString("X", CultureInfo.InvariantCulture);

    public static string Of(IntPtr value) => Of(value.ToInt64());
}
