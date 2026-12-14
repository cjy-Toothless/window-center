using System.Text.Json;
using WindowCenter.Core;

namespace WindowCenter.Tests;

public class HotkeyGestureTests
{
    [Fact]
    public void Default_IsCtrlAltC_AndIsValid()
    {
        var gesture = HotkeyGesture.Default;

        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Alt, gesture.Modifiers);
        Assert.Equal(HotkeyKey.C, gesture.Key);
        Assert.Equal("Ctrl+Alt+C", gesture.ToString());
        Assert.True(gesture.IsValid);
        Assert.Equal(gesture, HotkeyGesture.Create(HotkeyModifiers.Control | HotkeyModifiers.Alt, HotkeyKey.C));
        Assert.Equal(gesture, HotkeyGesture.Parse("Ctrl+Alt+C"));
        Assert.Equal(gesture, new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Alt, HotkeyKey.C));
    }

    [Theory]
    [InlineData(HotkeyModifiers.Control | HotkeyModifiers.Alt, HotkeyKey.C, "Ctrl+Alt+C")]
    [InlineData(HotkeyModifiers.Control, HotkeyKey.Z, "Ctrl+Z")]
    [InlineData(HotkeyModifiers.Alt, HotkeyKey.A, "Alt+A")]
    [InlineData(HotkeyModifiers.Control | HotkeyModifiers.Shift, HotkeyKey.Z, "Ctrl+Shift+Z")]
    [InlineData(HotkeyModifiers.Alt | HotkeyModifiers.Shift, HotkeyKey.F1, "Alt+Shift+F1")]
    [InlineData(HotkeyModifiers.Shift | HotkeyModifiers.Alt, HotkeyKey.F24, "Alt+Shift+F24")]
    [InlineData(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift, HotkeyKey.Digit0, "Ctrl+Alt+Shift+0")]
    [InlineData(HotkeyModifiers.Control, HotkeyKey.Digit9, "Ctrl+9")]
    [InlineData(HotkeyModifiers.Alt, HotkeyKey.F12, "Alt+F12")]
    public void ToString_UsesCanonicalOrderAndDisplayNames(
        HotkeyModifiers modifiers,
        HotkeyKey key,
        string expected)
    {
        var gesture = HotkeyGesture.Create(modifiers, key);

        Assert.True(gesture.IsValid);
        Assert.Equal(expected, gesture.ToString());
        Assert.Equal(gesture, HotkeyGesture.Parse(expected));
    }

    [Fact]
    public void AllSupportedKeys_RoundTripAndFormatWithoutEnumNames()
    {
        var keys = Enum.GetValues<HotkeyKey>();

        Assert.Equal(26 + 10 + 24, keys.Length);
        Assert.Equal(60, keys.Distinct().Count());

        foreach (var key in keys)
        {
            var gesture = HotkeyGesture.Create(
                HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift,
                key);
            var text = gesture.ToString();

            Assert.True(HotkeyGesture.TryParse(text, out var parsed));
            Assert.Equal(gesture, parsed);
            Assert.DoesNotContain("Digit", text);
            Assert.StartsWith("Ctrl+Alt+Shift+", text);
        }

        Assert.Equal("A", HotkeyGesture.GetKeyDisplayName(HotkeyKey.A));
        Assert.Equal("Z", HotkeyGesture.GetKeyDisplayName(HotkeyKey.Z));
        Assert.Equal("0", HotkeyGesture.GetKeyDisplayName(HotkeyKey.Digit0));
        Assert.Equal("9", HotkeyGesture.GetKeyDisplayName(HotkeyKey.Digit9));
        Assert.Equal("F1", HotkeyGesture.GetKeyDisplayName(HotkeyKey.F1));
        Assert.Equal("F24", HotkeyGesture.GetKeyDisplayName(HotkeyKey.F24));
    }

    public static IEnumerable<object[]> InvalidKeyValues()
    {
        yield return new object[] { (HotkeyKey)0 };
        yield return new object[] { (HotkeyKey)(-1) };
        yield return new object[] { (HotkeyKey)61 };
        yield return new object[] { (HotkeyKey)999 };
        yield return new object[] { (HotkeyKey)int.MaxValue };
    }

    [Theory]
    [MemberData(nameof(InvalidKeyValues))]
    public void TryCreate_RejectsUnsupportedKeys(HotkeyKey key)
    {
        Assert.False(HotkeyGesture.TryCreate(HotkeyModifiers.Control, key, out var gesture, out var error));
        Assert.Equal(default, gesture);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Throws<ArgumentException>(() => HotkeyGesture.Create(HotkeyModifiers.Control, key));
    }

    [Theory]
    [InlineData(HotkeyModifiers.None)]
    [InlineData(HotkeyModifiers.Alt | HotkeyModifiers.Control | HotkeyModifiers.Shift | (HotkeyModifiers)8)]
    [InlineData((HotkeyModifiers)8)]
    [InlineData((HotkeyModifiers)16)]
    [InlineData((HotkeyModifiers)(-1))]
    public void TryCreate_RejectsMissingCtrlAltOrUndefinedModifiers(HotkeyModifiers modifiers)
    {
        Assert.False(HotkeyGesture.TryCreate(modifiers, HotkeyKey.C, out var gesture, out var error));
        Assert.Equal(default, gesture);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Throws<ArgumentException>(() => new HotkeyGesture(modifiers, HotkeyKey.C));
    }

    [Fact]
    public void TryCreate_RejectsShiftOnly_ButAcceptsEveryCombinationWithCtrlOrAlt()
    {
        Assert.False(HotkeyGesture.TryCreate(HotkeyModifiers.Shift, HotkeyKey.C, out _, out var shiftError));
        Assert.NotNull(shiftError);
        Assert.Throws<ArgumentException>(() => HotkeyGesture.Create(HotkeyModifiers.Shift, HotkeyKey.C));

        var accepted = new[]
        {
            HotkeyModifiers.Control,
            HotkeyModifiers.Alt,
            HotkeyModifiers.Control | HotkeyModifiers.Alt,
            HotkeyModifiers.Control | HotkeyModifiers.Shift,
            HotkeyModifiers.Alt | HotkeyModifiers.Shift,
            HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift,
        };

        foreach (var modifiers in accepted)
        {
            Assert.True(HotkeyGesture.TryCreate(modifiers, HotkeyKey.C, out var gesture, out var error));
            Assert.Null(error);
            Assert.Equal(modifiers, gesture.Modifiers);
            Assert.Equal(HotkeyKey.C, gesture.Key);
        }
    }

    [Fact]
    public void DefaultStruct_IsInvalid_AndFormatsAsEmpty()
    {
        var uninitialized = default(HotkeyGesture);

        Assert.False(uninitialized.IsValid);
        Assert.Equal(string.Empty, uninitialized.ToString());
        Assert.Throws<ArgumentException>(() => new WindowCenterSettings { Hotkey = uninitialized }.Normalize());
    }

    [Fact]
    public void TryParse_IsCaseInsensitiveTrimmedAndAcceptsAnyModifierOrder()
    {
        Assert.True(HotkeyGesture.TryParse("ctrl+alt+c", out var lower));
        Assert.Equal(HotkeyGesture.Default, lower);

        Assert.True(HotkeyGesture.TryParse("  alt + CONTROL + f5  ", out var spaced));
        Assert.Equal(HotkeyGesture.Create(HotkeyModifiers.Control | HotkeyModifiers.Alt, HotkeyKey.F5), spaced);
        Assert.Equal("Ctrl+Alt+F5", spaced.ToString());

        Assert.True(HotkeyGesture.TryParse("SHIFT+CTRL+0", out var shifted));
        Assert.Equal("Ctrl+Shift+0", shifted.ToString());

        Assert.True(HotkeyGesture.TryParse("shift+alt+control+F24", out var all));
        Assert.Equal("Ctrl+Alt+Shift+F24", all.ToString());

        Assert.True(HotkeyGesture.TryParse("Control+Alt+Digit9", out _) == false);
        Assert.True(HotkeyGesture.TryParse("Control+Alt+9", out var digit));
        Assert.Equal(HotkeyKey.Digit9, digit.Key);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("C")]
    [InlineData("A")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+Shift")]
    [InlineData("Alt")]
    [InlineData("Shift+Alt")]
    [InlineData("Ctrl+Alt+")]
    [InlineData("Ctrl+Alt++C")]
    [InlineData("+Ctrl+Alt+C")]
    [InlineData("Ctrl+Ctrl+C")]
    [InlineData("Ctrl+Control+C")]
    [InlineData("Ctrl+Alt+C+D")]
    [InlineData("Ctrl+Alt+Win+C")]
    [InlineData("Win+A")]
    [InlineData("Super+A")]
    [InlineData("Ctrl+Alt+KeyC")]
    [InlineData("Ctrl+Alt+AA")]
    [InlineData("Ctrl+Alt+Ä")]
    [InlineData("Ctrl+F0")]
    [InlineData("Ctrl+F25")]
    [InlineData("Ctrl+F01")]
    [InlineData("Ctrl+Alt+10")]
    [InlineData("Ctrl+Alt?C")]
    [InlineData("Ctrl+Alt+C,")]
    public void TryParse_RejectsMalformedOrDisallowedGestures(string? text)
    {
        Assert.False(HotkeyGesture.TryParse(text, out var gesture));
        Assert.Equal(default, gesture);
        Assert.Throws<FormatException>(() => HotkeyGesture.Parse(text));
    }

    [Fact]
    public void Equality_IsValueBased_AndIncludesModifiersAndKey()
    {
        var first = HotkeyGesture.Create(HotkeyModifiers.Control | HotkeyModifiers.Alt, HotkeyKey.C);
        var same = HotkeyGesture.Parse("alt+ctrl+c");
        var otherKey = HotkeyGesture.Create(HotkeyModifiers.Control | HotkeyModifiers.Alt, HotkeyKey.D);
        var extraShift = HotkeyGesture.Create(
            HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift,
            HotkeyKey.C);
        var ctrlOnly = HotkeyGesture.Create(HotkeyModifiers.Control, HotkeyKey.C);

        Assert.True(first == same);
        Assert.False(first != same);
        Assert.Equal(first.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(first, otherKey);
        Assert.NotEqual(first, extraShift);
        Assert.NotEqual(first, ctrlOnly);
        Assert.True(first != otherKey);
    }

    [Fact]
    public void Json_RoundTripsAsFormattedString()
    {
        var original = HotkeyGesture.Parse("alt+shift+f12");

        var json = JsonSerializer.Serialize(original);
        var roundTripped = JsonSerializer.Deserialize<HotkeyGesture>(json);

        Assert.Equal("\"Alt+Shift+F12\"", json);
        Assert.Equal(original, roundTripped);
        Assert.Equal("\"Ctrl+Alt+C\"", JsonSerializer.Serialize(HotkeyGesture.Default));
        Assert.Equal(HotkeyGesture.Default, JsonSerializer.Deserialize<HotkeyGesture>("\"ctrl+alt+c\""));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("123")]
    [InlineData("true")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("\"\"")]
    [InlineData("\"Ctrl+Alt\"")]
    [InlineData("\"Ctrl+Win+C\"")]
    [InlineData("\"Shift+C\"")]
    [InlineData("\"not a hotkey\"")]
    public void Json_DeserializeRejectsInvalidValues(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<HotkeyGesture>(json));
    }

    [Fact]
    public void Json_SerializeRejectsUninitializedStruct()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(default(HotkeyGesture)));
    }
}
