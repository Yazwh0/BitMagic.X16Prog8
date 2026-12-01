namespace BitMagic.X16Prog8.Values;

/// <summary>
/// The 5-byte floating point format of the Commodore and X16 BASIC ROMs that Prog8 floats use:
/// an exponent byte (excess 128, zero means the value is zero), then a 32-bit big endian mantissa
/// whose top bit is replaced by the sign (the mantissa's top bit is always 1 otherwise).
/// </summary>
public static class Mflpt
{
    public const int Size = 5;

    public static double Decode(ReadOnlySpan<byte> b)
    {
        if (b.Length < Size || b[0] == 0)
            return 0;
        var mantissa = ((uint)(b[1] | 0x80) << 24) | ((uint)b[2] << 16) | ((uint)b[3] << 8) | b[4];
        var value = mantissa / 4294967296.0 * Math.Pow(2, b[0] - 128);
        return (b[1] & 0x80) != 0 ? -value : value;
    }

    /// <summary>Encodes a value, rounding the mantissa to 32 bits. Out of range values saturate.</summary>
    public static byte[] Encode(double value)
    {
        var result = new byte[Size];
        if (value == 0 || double.IsNaN(value))
            return result;

        var negative = value < 0;
        var v = Math.Abs(value);
        if (double.IsInfinity(v))
            v = double.MaxValue;

        // v = m * 2^e with 0.5 <= m < 1
        var e = (int)Math.Floor(Math.Log2(v)) + 1;
        var m = v / Math.Pow(2, e);
        if (m >= 1) { m /= 2; e++; }
        if (m < 0.5) { m *= 2; e--; }

        var mantissa = (ulong)Math.Round(m * 4294967296.0);
        if (mantissa > 0xffffffff)
        {
            mantissa >>= 1;
            e++;
        }

        var exponent = e + 128;
        if (exponent <= 0)
            return result; // underflow to zero
        if (exponent > 255)
        {
            exponent = 255;
            mantissa = 0xffffffff;
        }

        result[0] = (byte)exponent;
        result[1] = (byte)(((mantissa >> 24) & 0x7f) | (negative ? 0x80u : 0));
        result[2] = (byte)(mantissa >> 16);
        result[3] = (byte)(mantissa >> 8);
        result[4] = (byte)mantissa;
        return result;
    }
}
