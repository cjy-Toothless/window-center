using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WindowCenter.Core;

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
}

/// <summary>支持普通键 A-Z、数字 0-9 与功能键 F1-F24。</summary>
public enum HotkeyKey
{
    A = 1,
    B,
    C,
    D,
    E,
    F,
    G,
    H,
    I,
    J,
    K,
    L,
    M,
    N,
    O,
    P,
    Q,
    R,
    S,
    T,
    U,
    V,
    W,
    X,
    Y,
    Z,
    Digit0,
    Digit1,
    Digit2,
    Digit3,
    Digit4,
    Digit5,
    Digit6,
    Digit7,
    Digit8,
    Digit9,
    F1,
    F2,
    F3,
    F4,
    F5,
    F6,
    F7,
    F8,
    F9,
    F10,
    F11,
    F12,
    F13,
    F14,
    F15,
    F16,
    F17,
    F18,
    F19,
    F20,
    F21,
    F22,
    F23,
    F24,
}

/// <summary>
/// 不可变快捷键值对象。修饰键只支持 Ctrl、Alt、Shift，且必须至少含 Ctrl 或 Alt 之一；
/// 普通键只支持 A-Z、0-9、F1-F24。显示顺序固定为 Ctrl、Alt、Shift、按键。
/// 默认值为 Ctrl+Alt+C。JSON 中表示为格式化后的字符串。
/// </summary>
[JsonConverter(typeof(HotkeyGestureJsonConverter))]
public readonly record struct HotkeyGesture
{
    private const HotkeyModifiers SupportedModifiers =
        HotkeyModifiers.Alt | HotkeyModifiers.Control | HotkeyModifiers.Shift;

    public HotkeyModifiers Modifiers { get; }

    public HotkeyKey Key { get; }

    public HotkeyGesture(HotkeyModifiers modifiers, HotkeyKey key)
    {
        if (!TryValidate(modifiers, key, out var error))
        {
            throw new ArgumentException(error);
        }

        Modifiers = modifiers;
        Key = key;
    }

    public static HotkeyGesture Default { get; } =
        new(HotkeyModifiers.Control | HotkeyModifiers.Alt, HotkeyKey.C);

    /// <summary>该值是否由受支持的修饰键与普通键组成（用于识别 default 结构体）。</summary>
    public bool IsValid => TryValidate(Modifiers, Key, out _);

    public static HotkeyGesture Create(HotkeyModifiers modifiers, HotkeyKey key) => new(modifiers, key);

    public static bool TryCreate(HotkeyModifiers modifiers, HotkeyKey key, out HotkeyGesture gesture)
    {
        return TryCreate(modifiers, key, out gesture, out _);
    }

    public static bool TryCreate(
        HotkeyModifiers modifiers,
        HotkeyKey key,
        out HotkeyGesture gesture,
        out string? error)
    {
        gesture = default;
        if (!TryValidate(modifiers, key, out error))
        {
            return false;
        }

        gesture = new HotkeyGesture(modifiers, key);
        return true;
    }

    /// <summary>解析不区分大小写的 "+" 分隔文本，修饰键顺序任意，必须包含合法普通键。</summary>
    public static bool TryParse(string? text, out HotkeyGesture gesture)
    {
        gesture = default;

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var tokens = text.Split('+');
        var modifiers = HotkeyModifiers.None;
        HotkeyKey? key = null;

        foreach (var rawToken in tokens)
        {
            var token = rawToken.Trim();
            if (token.Length == 0)
            {
                return false;
            }

            if (TryParseModifier(token, out var modifier))
            {
                if ((modifiers & modifier) != 0)
                {
                    return false;
                }

                modifiers |= modifier;
                continue;
            }

            if (key.HasValue || !TryParseKey(token, out var parsedKey))
            {
                return false;
            }

            key = parsedKey;
        }

        return key.HasValue && TryCreate(modifiers, key.Value, out gesture);
    }

    public static HotkeyGesture Parse(string? text)
    {
        if (!TryParse(text, out var gesture))
        {
            throw new FormatException("快捷键格式无效；示例：Ctrl+Alt+C。");
        }

        return gesture;
    }

    public static string GetKeyDisplayName(HotkeyKey key)
    {
        if (key >= HotkeyKey.A && key <= HotkeyKey.Z)
        {
            return ((char)('A' + ((int)key - (int)HotkeyKey.A))).ToString();
        }

        if (key >= HotkeyKey.Digit0 && key <= HotkeyKey.Digit9)
        {
            return ((char)('0' + ((int)key - (int)HotkeyKey.Digit0))).ToString();
        }

        if (key >= HotkeyKey.F1 && key <= HotkeyKey.F24)
        {
            return "F" + (((int)key - (int)HotkeyKey.F1) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        throw new ArgumentOutOfRangeException(nameof(key), "只支持 A-Z、0-9、F1-F24。");
    }

    public override string ToString()
    {
        if (!IsValid)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(24);
        if ((Modifiers & HotkeyModifiers.Control) != 0)
        {
            builder.Append("Ctrl+");
        }

        if ((Modifiers & HotkeyModifiers.Alt) != 0)
        {
            builder.Append("Alt+");
        }

        if ((Modifiers & HotkeyModifiers.Shift) != 0)
        {
            builder.Append("Shift+");
        }

        builder.Append(GetKeyDisplayName(Key));
        return builder.ToString();
    }

    private static bool TryValidate(HotkeyModifiers modifiers, HotkeyKey key, out string? error)
    {
        if ((modifiers & ~SupportedModifiers) != 0)
        {
            error = "不支持的修饰键；只支持 Ctrl、Alt、Shift。";
            return false;
        }

        if ((modifiers & (HotkeyModifiers.Control | HotkeyModifiers.Alt)) == 0)
        {
            error = "快捷键必须包含 Ctrl 或 Alt。";
            return false;
        }

        if (!Enum.IsDefined(key))
        {
            error = "不支持的按键；只支持 A-Z、0-9、F1-F24。";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryParseModifier(string token, out HotkeyModifiers modifier)
    {
        if (token.Equals("ctrl", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("control", StringComparison.OrdinalIgnoreCase))
        {
            modifier = HotkeyModifiers.Control;
            return true;
        }

        if (token.Equals("alt", StringComparison.OrdinalIgnoreCase))
        {
            modifier = HotkeyModifiers.Alt;
            return true;
        }

        if (token.Equals("shift", StringComparison.OrdinalIgnoreCase))
        {
            modifier = HotkeyModifiers.Shift;
            return true;
        }

        modifier = HotkeyModifiers.None;
        return false;
    }

    private static bool TryParseKey(string token, out HotkeyKey key)
    {
        key = default;
        var upper = token.ToUpperInvariant();

        if (upper.Length == 1)
        {
            var ch = upper[0];
            if (ch is >= 'A' and <= 'Z')
            {
                key = (HotkeyKey)((int)HotkeyKey.A + (ch - 'A'));
                return true;
            }

            if (ch is >= '0' and <= '9')
            {
                key = (HotkeyKey)((int)HotkeyKey.Digit0 + (ch - '0'));
                return true;
            }

            return false;
        }

        if (upper.Length is 2 or 3 && upper[0] == 'F' && upper[1] != '0')
        {
            for (var i = 1; i < upper.Length; i++)
            {
                if (upper[i] is < '0' or > '9')
                {
                    return false;
                }
            }

            if (int.TryParse(upper.AsSpan(1), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var functionNumber) &&
                functionNumber is >= 1 and <= 24)
            {
                key = (HotkeyKey)((int)HotkeyKey.F1 + functionNumber - 1);
                return true;
            }
        }

        return false;
    }
}

/// <summary>将快捷键序列化为 "Ctrl+Alt+C" 形式的字符串，并在读取时校验。</summary>
public sealed class HotkeyGestureJsonConverter : JsonConverter<HotkeyGesture>
{
    public override HotkeyGesture Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException("快捷键必须是字符串。");
        }

        var text = reader.GetString();
        if (!HotkeyGesture.TryParse(text, out var gesture))
        {
            throw new JsonException("快捷键格式无效；示例：Ctrl+Alt+C。");
        }

        return gesture;
    }

    public override void Write(Utf8JsonWriter writer, HotkeyGesture value, JsonSerializerOptions options)
    {
        if (!value.IsValid)
        {
            throw new JsonException("不能序列化无效的快捷键。");
        }

        // "+" 在默认 HTML 安全编码器下会被写成 \u002B；快捷键不是 HTML，固定输出可读文本。
        writer.WriteStringValue(JsonEncodedText.Encode(
            value.ToString(),
            JavaScriptEncoder.UnsafeRelaxedJsonEscaping));
    }
}
