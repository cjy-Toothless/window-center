using System.Collections;

namespace WindowCenter.Core;

/// <summary>
/// 按程序名排除的集合。集合内始终保存规范化后的“小写基本名 + .exe”。
/// 接受裸程序名、带/不带 .exe 的名称，以及以 \ 或 / 分隔的完整路径（只取最后一段）。
/// </summary>
public sealed class ExcludedProgramSet : IEnumerable<string>
{
    private readonly HashSet<string> _items = new(StringComparer.Ordinal);

    public int Count => _items.Count;

    /// <summary>按序数排序的规范化项快照，便于确定性序列化与显示。</summary>
    public IReadOnlyList<string> Items => _items.OrderBy(static item => item, StringComparer.Ordinal).ToArray();

    /// <summary>
    /// 把输入规范化为小写并带 .exe。拒绝空值、通配符（* 或 ?）、控制字符、
    /// 非法文件名/路径字符、没有文件名的路径（例如以分隔符结尾）以及 .exe 前为空的名字。
    /// 支持 "C:\Apps\Foo.EXE"、"C:/Apps/Foo"、"/usr/bin/Foo"、无路径的 "Foo"。
    /// </summary>
    public static bool TryNormalize(string? value, out string normalized, out string? error)
    {
        normalized = string.Empty;

        if (string.IsNullOrWhiteSpace(value))
        {
            error = "程序名不能为空。";
            return false;
        }

        var text = value.Trim();

        if (text.IndexOfAny(['*', '?']) >= 0)
        {
            error = "程序名不能包含通配符（* 或 ?）。";
            return false;
        }

        foreach (var ch in text)
        {
            if (char.IsControl(ch))
            {
                error = "程序名或路径不能包含控制字符。";
                return false;
            }
        }

        var drivePrefixLength = 0;
        if (text.Length >= 2 && char.IsAsciiLetter(text[0]) && text[1] == ':')
        {
            if (text.Length < 3 || (text[2] != '\\' && text[2] != '/'))
            {
                error = "程序路径格式无效：盘符后必须是路径分隔符。";
                return false;
            }

            drivePrefixLength = 2;
        }

        var invalidNameChars = Path.GetInvalidFileNameChars();
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];

            if (drivePrefixLength == 2 && i == 1)
            {
                continue;
            }

            if (ch is '\\' or '/')
            {
                continue;
            }

            if (Array.IndexOf(invalidNameChars, ch) >= 0)
            {
                error = "程序名或路径包含非法字符。";
                return false;
            }
        }

        var lastSeparator = text.LastIndexOfAny(['\\', '/']);
        var leaf = (lastSeparator >= 0 ? text[(lastSeparator + 1)..] : text).Trim();

        if (leaf.Length == 0)
        {
            error = "程序名不能为空，且路径必须以文件名结尾。";
            return false;
        }

        if (leaf is "." or "..")
        {
            error = "程序名无效。";
            return false;
        }

        var baseName = leaf;
        if (baseName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            baseName = baseName[..^4];
        }

        baseName = baseName.Trim();
        if (baseName.Length == 0)
        {
            error = "程序名不能只有 .exe 后缀。";
            return false;
        }

        normalized = baseName.ToLowerInvariant() + ".exe";
        error = null;
        return true;
    }

    /// <summary>规范化并在非法时抛出 <see cref="ArgumentException"/>。</summary>
    public static string Normalize(string? value)
    {
        if (!TryNormalize(value, out var normalized, out var error))
        {
            throw new ArgumentException(error, nameof(value));
        }

        return normalized;
    }

    /// <summary>加入一项；输入非法时抛出 <see cref="ArgumentException"/>。返回是否为新项。</summary>
    public bool Add(string? value)
    {
        return _items.Add(Normalize(value));
    }

    /// <summary>
    /// 非异常地尝试加入一项。返回 true 表示确实新增；
    /// 重复项返回 false 且 error 为 null；非法项返回 false 且 error 非空。
    /// </summary>
    public bool TryAdd(string? value, out string? normalized, out string? error)
    {
        if (!TryNormalize(value, out var item, out error))
        {
            normalized = null;
            return false;
        }

        normalized = item;
        return _items.Add(item);
    }

    /// <summary>按任意合法写法移除一项；非法输入或不存在返回 false。</summary>
    public bool Remove(string? value)
    {
        if (!TryNormalize(value, out var normalized, out _))
        {
            return false;
        }

        return _items.Remove(normalized);
    }

    /// <summary>尝试移除，并返回本次规范化后的程序名（即使它原本不在集合中）。</summary>
    public bool TryRemove(string? value, out string? normalized)
    {
        if (!TryNormalize(value, out var item, out _))
        {
            normalized = null;
            return false;
        }

        normalized = item;
        return _items.Remove(item);
    }

    /// <summary>判断一个进程名或带路径的映像名是否被排除；空值/非法输入返回 false。</summary>
    public bool Contains(string? value)
    {
        if (!TryNormalize(value, out var normalized, out _))
        {
            return false;
        }

        return _items.Contains(normalized);
    }

    /// <summary>批量加入。任何一项非法时抛出 <see cref="ArgumentException"/>，且不修改集合。</summary>
    public int AddRange(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        var normalized = new List<string>();
        foreach (var value in values)
        {
            normalized.Add(Normalize(value));
        }

        var added = 0;
        foreach (var item in normalized)
        {
            if (_items.Add(item))
            {
                added++;
            }
        }

        return added;
    }

    public void Clear() => _items.Clear();

    public static ExcludedProgramSet From(IEnumerable<string> values)
    {
        var set = new ExcludedProgramSet();
        set.AddRange(values);
        return set;
    }

    public IEnumerator<string> GetEnumerator()
    {
        return _items.OrderBy(static item => item, StringComparer.Ordinal).GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
