using System.Text;

namespace BitMagic.X16Prog8.Values;

/// <summary>How a string's bytes are encoded, as the <c>.asm</c> notes on each string (<c>; PETSCII:"hello"</c>).</summary>
public enum StringEncoding
{
    Petscii,
    Iso,
    ScreenCodes,
}

/// <summary>Turns string bytes back into text for display.</summary>
public static class TextEncoding
{
    public static StringEncoding? Parse(string name) => name.ToUpperInvariant() switch
    {
        "PETSCII" => StringEncoding.Petscii,
        "ISO" or "ISO5" or "ISO16" or "CP437" or "KATAKANA" => StringEncoding.Iso,
        "SC" or "SCREENCODES" => StringEncoding.ScreenCodes,
        _ => null,
    };

    /// <summary>
    /// The text, with bytes that have no plain character shown as <c>\xNN</c>. PETSCII as Prog8 writes
    /// it: lower case letters are $41 to $5A and upper case $C1 to $DA.
    /// </summary>
    public static string Decode(ReadOnlySpan<byte> bytes, StringEncoding encoding)
    {
        var sb = new StringBuilder();
        foreach (var b in bytes)
        {
            var c = encoding switch
            {
                StringEncoding.Iso => b is >= 0x20 and < 0x7f or >= 0xa0 ? (char)b : (char?)null,
                StringEncoding.ScreenCodes => b switch
                {
                    0 => '@',
                    >= 1 and <= 26 => (char)('a' + b - 1),
                    >= 0x20 and <= 0x3f => (char)b,
                    >= 0x41 and <= 0x5a => (char)('A' + b - 0x41),
                    _ => null,
                },
                _ => b switch
                {
                    >= 0x41 and <= 0x5a => (char)('a' + b - 0x41),
                    >= 0xc1 and <= 0xda => (char)('A' + b - 0xc1),
                    >= 0x20 and <= 0x40 or 0x5b or 0x5d => (char)b,
                    0x5c => '£',
                    0x5e => '↑',
                    0x5f => '←',
                    _ => null,
                },
            };

            sb.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                char ch => ch.ToString(),
                null => $"\\x{b:x2}",
            });
        }
        return sb.ToString();
    }
}
