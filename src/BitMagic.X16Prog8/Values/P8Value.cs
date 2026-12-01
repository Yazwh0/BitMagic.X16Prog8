using BitMagic.X16Prog8.Memory;
using BitMagic.X16Prog8.Types;

namespace BitMagic.X16Prog8.Values;

/// <summary>
/// A typed value: in memory (an lvalue, which can be assigned to and have its address taken) or
/// computed (held as its bytes). Multi-byte integers are little endian, floats are 5-byte MFLPT.
/// An element of a split word array is in memory in two places: its LSB at <see cref="Address"/>
/// and its MSB at <see cref="MsbAddress"/>.
/// </summary>
public sealed class P8Value
{
    public P8Type Type { get; }
    /// <summary>Where it is in memory, for an lvalue (a <see cref="MemoryAddress"/>).</summary>
    public int? Address { get; }
    /// <summary>For a word in a split array, where its MSB is.</summary>
    public int? MsbAddress { get; }
    /// <summary>The string encoding, for a str or a ubyte array holding text.</summary>
    public StringEncoding Encoding { get; }
    private readonly byte[]? _bytes;

    private P8Value(P8Type type, int? address, int? msbAddress, byte[]? bytes, StringEncoding encoding)
    {
        Type = type;
        Address = address;
        MsbAddress = msbAddress;
        _bytes = bytes;
        Encoding = encoding;
    }

    public static P8Value At(P8Type type, int address, StringEncoding encoding = StringEncoding.Petscii) =>
        new(type, address, null, null, encoding);

    /// <summary>A word whose two bytes are apart, as in a split word array.</summary>
    public static P8Value SplitAt(P8Type type, int lsbAddress, int msbAddress) => new(type, lsbAddress, msbAddress, null, StringEncoding.Petscii);

    public static P8Value FromBytes(P8Type type, byte[] bytes) => new(type, null, null, bytes, StringEncoding.Petscii);

    public bool IsLValue => Address is not null;

    public byte[] Bytes(IMemoryReader memory)
    {
        if (_bytes is not null)
            return _bytes;
        if (MsbAddress is int msb)
            return [memory.ReadByte(Address!.Value), memory.ReadByte(msb)];
        if (Type.Kind == TypeKind.Array && Type.Split)
        {
            // as a whole: the LSBs then the MSBs, as stored
            return memory.ReadBytes(Address!.Value, Type.Size);
        }
        return memory.ReadBytes(Address!.Value, Math.Min(Type.Size, 0x10000));
    }

    /// <summary>Writes this value's bytes (already of its type) to memory.</summary>
    internal void Write(IMemoryWriter memory, byte[] bytes)
    {
        if (MsbAddress is int msb)
        {
            memory.WriteByte(Address!.Value, bytes[0]);
            memory.WriteByte(msb, bytes.Length > 1 ? bytes[1] : (byte)0);
            return;
        }
        memory.WriteBytes(Address!.Value, bytes);
    }

    /// <summary>A field of a struct value.</summary>
    public P8Value Part(P8Type type, int offset) =>
        Address is int a
            ? At(type, MemoryAddress.Add(a, offset))
            : FromBytes(type, Slice(_bytes!, offset, type.Size));

    /// <summary>An element of an array value (split word arrays have their bytes apart).</summary>
    public P8Value Element(int index)
    {
        var element = Type.Element!;
        if (Type.Kind == TypeKind.Str)
            return Address is int s ? At(P8Type.UByte, MemoryAddress.Add(s, index)) : FromBytes(P8Type.UByte, Slice(_bytes!, index, 1));

        if (Type.Split)
        {
            if (Address is int a)
                return SplitAt(element, MemoryAddress.Add(a, index), MemoryAddress.Add(a, Type.Length + index));
            return FromBytes(element, [At(_bytes!, index), At(_bytes!, Type.Length + index)]);
        }

        var offset = index * element.Size;
        return Address is int b
            ? At(element, MemoryAddress.Add(b, offset), Encoding)
            : FromBytes(element, Slice(_bytes!, offset, element.Size));
    }

    private static byte At(byte[] bytes, int index) => index < bytes.Length ? bytes[index] : (byte)0;

    private static byte[] Slice(byte[] bytes, int offset, int size)
    {
        var result = new byte[size];
        if (offset < bytes.Length)
            bytes.AsSpan(offset, Math.Min(size, bytes.Length - offset)).CopyTo(result);
        return result;
    }

    // ---- reading as numbers

    /// <summary>An integer, bool or pointer, sign extended if the type is signed; a float is truncated.</summary>
    public long AsInteger(IMemoryReader memory)
    {
        if (Type.Kind == TypeKind.Float)
            return (long)AsDouble(memory);

        var bytes = Bytes(memory);
        var size = Math.Min(bytes.Length, 8);
        ulong v = 0;
        for (var i = size - 1; i >= 0; i--)
            v = (v << 8) | bytes[i];

        if (Type.IsSigned && size is > 0 and < 8 && (bytes[size - 1] & 0x80) != 0)
            v |= ulong.MaxValue << (size * 8);

        return (long)v;
    }

    public double AsDouble(IMemoryReader memory) =>
        Type.Kind == TypeKind.Float ? Mflpt.Decode(Bytes(memory)) : AsInteger(memory);

    public bool IsTrue(IMemoryReader memory) =>
        Type.Kind == TypeKind.Float ? AsDouble(memory) != 0 : Bytes(memory).Any(b => b != 0);

    // ---- making values

    public static P8Value Integer(P8Type type, long value)
    {
        var bytes = new byte[type.Size];
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] = (byte)(value >> (i * 8));
        return FromBytes(type, bytes);
    }

    public static P8Value Float(double value) => FromBytes(P8Type.Float, Mflpt.Encode(value));

    public static P8Value Boolean(bool value) => Integer(P8Type.Bool, value ? 1 : 0);

    public override string ToString() =>
        Address is int a ? $"{Type} @ ${MemoryAddress.Format(a)}" : $"{Type} = [{string.Join(" ", _bytes!.Select(b => b.ToString("X2")))}]";
}
