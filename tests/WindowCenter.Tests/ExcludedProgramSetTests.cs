using WindowCenter.Core;

namespace WindowCenter.Tests;

public class ExcludedProgramSetTests
{
    public static IEnumerable<object[]> ValidProgramNames()
    {
        yield return new object[] { "Chrome", "chrome.exe" };
        yield return new object[] { "chrome.exe", "chrome.exe" };
        yield return new object[] { "  CHROME.EXE  ", "chrome.exe" };
        yield return new object[] { "Notepad", "notepad.exe" };
        yield return new object[] { "C:\\Program Files\\Google Chrome\\Chrome.exe", "chrome.exe" };
        yield return new object[] { "C:/Program Files/My App/My App.EXE", "my app.exe" };
        yield return new object[] { "/usr/bin/Demo", "demo.exe" };
        yield return new object[] { "relative/path/Tool", "tool.exe" };
        yield return new object[] { "\\\\server\\share\\Apps\\Foo.EXE", "foo.exe" };
        yield return new object[] { "  My   App  ", "my   app.exe" };
        yield return new object[] { "foo.exe.exe", "foo.exe.exe" };
        yield return new object[] { "微信", "微信.exe" };
    }

    [Theory]
    [MemberData(nameof(ValidProgramNames))]
    public void TryNormalize_AcceptsNamesPathsAndOptionalExeSuffix(string input, string expected)
    {
        var ok = ExcludedProgramSet.TryNormalize(input, out var normalized, out var error);

        Assert.True(ok);
        Assert.Equal(expected, normalized);
        Assert.Null(error);
        Assert.Equal(expected, ExcludedProgramSet.Normalize(input));
    }

    public static IEnumerable<object?[]> InvalidProgramNames()
    {
        yield return new object?[] { null };
        yield return new object?[] { "" };
        yield return new object?[] { "   " };
        yield return new object?[] { "*" };
        yield return new object?[] { "*.exe" };
        yield return new object?[] { "chr?me" };
        yield return new object?[] { "C:\\Apps\\*.exe" };
        yield return new object?[] { "C:\\Apps\\" };
        yield return new object?[] { "C:/Apps/" };
        yield return new object?[] { "foo/" };
        yield return new object?[] { "foo\\" };
        yield return new object?[] { "\\" };
        yield return new object?[] { "/" };
        yield return new object?[] { ".exe" };
        yield return new object?[] { "   .EXE" };
        yield return new object?[] { "C:" };
        yield return new object?[] { "C:chrome.exe" };
        yield return new object?[] { "foo:bar.exe" };
        yield return new object?[] { "ab:cd.exe" };
        yield return new object?[] { "foo|bar.exe" };
        yield return new object?[] { "foo\"bar.exe" };
        yield return new object?[] { "foo<bar.exe" };
        yield return new object?[] { "foo>bar.exe" };
        yield return new object?[] { "foo\tbar.exe" };
        yield return new object?[] { "foo\r\n.exe" };
        yield return new object?[] { "C:\\Apps\\bad|dir\\app.exe" };
        yield return new object?[] { "C:\\Apps\\bad\0name.exe" };
        yield return new object?[] { "C:\\Apps\\..\\" };
        yield return new object?[] { "C:\\Apps\\." };
        yield return new object?[] { "\\\\?\\C:\\Apps\\foo.exe" };
    }

    [Theory]
    [MemberData(nameof(InvalidProgramNames))]
    public void TryNormalize_RejectsEmptyWildcardsAndIllegalCharacters(string? input)
    {
        Assert.False(ExcludedProgramSet.TryNormalize(input, out var normalized, out var error));
        Assert.Equal(string.Empty, normalized);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Throws<ArgumentException>(() => ExcludedProgramSet.Normalize(input));
    }

    [Fact]
    public void Add_IsCaseInsensitiveTrimmedAndDeduplicated_AndStoresNormalizedNames()
    {
        var set = new ExcludedProgramSet();

        Assert.True(set.Add("Chrome"));
        Assert.False(set.Add("chrome.exe"));
        Assert.False(set.Add("C:/Program Files/Google/CHROME.EXE"));
        Assert.Equal(1, set.Count);
        Assert.Equal(["chrome.exe"], set.Items);
        Assert.Equal(["chrome.exe"], set.ToArray());
        Assert.Contains("chrome.exe", set);
        Assert.DoesNotContain("Chrome", set);
    }

    [Fact]
    public void Add_WithInvalidValue_Throws_AndLeavesSetUnchanged()
    {
        var set = ExcludedProgramSet.From(["notepad"]);

        Assert.Throws<ArgumentException>(() => set.Add("*.exe"));
        Assert.Throws<ArgumentException>(() => set.Add("  "));
        Assert.Throws<ArgumentException>(() => set.Add(null));
        Assert.Equal(["notepad.exe"], set.Items);
    }

    [Fact]
    public void TryAdd_DistinguishesInvalidFromDuplicate()
    {
        var set = new ExcludedProgramSet();

        Assert.True(set.TryAdd("Notepad", out var added, out var addError));
        Assert.Equal("notepad.exe", added);
        Assert.Null(addError);

        Assert.False(set.TryAdd("C:\\Apps\\NOTEPAD.EXE", out var duplicate, out var duplicateError));
        Assert.Equal("notepad.exe", duplicate);
        Assert.Null(duplicateError);

        Assert.False(set.TryAdd("bad|name", out var invalid, out var invalidError));
        Assert.Null(invalid);
        Assert.False(string.IsNullOrWhiteSpace(invalidError));

        Assert.Equal(1, set.Count);
    }

    [Fact]
    public void Remove_AcceptsAnyValidSpelling_AndRejectsInvalidOrAbsentInputs()
    {
        var set = ExcludedProgramSet.From(["Chrome", "Notepad.exe"]);

        Assert.True(set.Remove("C:\\Program Files\\Google\\CHROME.EXE"));
        Assert.False(set.Contains("chrome"));
        Assert.False(set.Remove("chrome"));
        Assert.False(set.Remove("*.exe"));
        Assert.False(set.Remove(null));
        Assert.False(set.Remove(""));
        Assert.Equal(["notepad.exe"], set.Items);

        Assert.True(set.TryRemove("C:/Apps/NOTEPAD", out var removedNormalized));
        Assert.Equal("notepad.exe", removedNormalized);
        Assert.False(set.TryRemove("notepad", out var absentNormalized));
        Assert.Equal("notepad.exe", absentNormalized);
        Assert.False(set.TryRemove("*", out var invalidNormalized));
        Assert.Null(invalidNormalized);
        Assert.Equal(0, set.Count);
    }

    [Fact]
    public void Contains_MatchesBareNamesAndFullPaths_ButNotArbitrarySubstrings()
    {
        var set = ExcludedProgramSet.From(["Chrome", "Notepad.exe", "calc"]);

        Assert.True(set.Contains("chrome"));
        Assert.True(set.Contains("CHROME.EXE"));
        Assert.True(set.Contains("  chrome.exe  "));
        Assert.True(set.Contains("C:\\Program Files\\Google\\Chrome\\chrome.exe"));
        Assert.True(set.Contains("C:/Apps/Chrome"));
        Assert.True(set.Contains("notepad"));
        Assert.True(set.Contains("calc.exe"));

        Assert.False(set.Contains("chrome.exe.exe"));
        Assert.False(set.Contains("chrom"));
        Assert.False(set.Contains("chrome.e"));
        Assert.False(set.Contains("*.exe"));
        Assert.False(set.Contains("bad|name"));
        Assert.False(set.Contains(null));
        Assert.False(set.Contains(""));
        Assert.False(set.Contains("   "));
        Assert.False(new ExcludedProgramSet().Contains("chrome"));
    }

    [Fact]
    public void ExeSuffixIsOnlyStrippedOnce_ForMatchingToo()
    {
        var set = ExcludedProgramSet.From(["foo.exe.exe"]);

        Assert.Equal(["foo.exe.exe"], set.Items);
        Assert.True(set.Contains("foo.exe.exe"));
        Assert.True(set.Contains("C:/Apps/FOO.EXE.EXE"));
        Assert.False(set.Contains("foo"));
        Assert.False(set.Contains("foo.exe"));
    }

    [Fact]
    public void AddRange_Deduplicates_SortsEnumeration_AndIsAtomicOnInvalidInput()
    {
        var set = ExcludedProgramSet.From(["zzz"]);

        Assert.Throws<ArgumentException>(() => set.AddRange(["calc", "*bad", "chrome"]));
        Assert.Equal(["zzz.exe"], set.Items);

        var added = set.AddRange(["Chrome", "calc.exe", "CHROME", "notepad", "C:/Apps/zzz.exe"]);
        Assert.Equal(3, added);
        Assert.Equal(4, set.Count);
        Assert.Equal(["calc.exe", "chrome.exe", "notepad.exe", "zzz.exe"], set.Items);
        Assert.Equal(["calc.exe", "chrome.exe", "notepad.exe", "zzz.exe"], set.ToArray());

        Assert.Throws<ArgumentNullException>(() => set.AddRange(null!));
        Assert.Throws<ArgumentNullException>(() => ExcludedProgramSet.From(null!));
    }

    [Fact]
    public void Clear_EmptiesSet_AndEnumerationIsDeterministic()
    {
        var set = ExcludedProgramSet.From(["Notepad", "chrome", "calc"]);
        Assert.Equal(["calc.exe", "chrome.exe", "notepad.exe"], set.Select(item => item).ToArray());

        set.Clear();

        Assert.Equal(0, set.Count);
        Assert.Empty(set.Items);
        Assert.Empty(set);
    }
}
