namespace BitMagic.X16Prog8.Memory;

/// <summary>
/// Memory as the program sees it. Addresses below $10000 are the CPU's 64K. A variable in banked RAM
/// (eg with <c>-varshigh</c>) has a <see cref="MemoryAddress.Banked">banked address</see>: the bank in
/// the bits above 16, so it reads the same whatever bank is selected.
/// </summary>
public interface IMemoryReader
{
    byte ReadByte(int address);
}

public interface IMemoryWriter : IMemoryReader
{
    void WriteByte(int address, byte value);
}

public static class MemoryAddress
{
    /// <summary>An address in RAM bank <paramref name="bank"/> ($A000 to $BFFF).</summary>
    public static int Banked(int bank, int address) => ((bank + 1) << 16) | (address & 0xffff);

    /// <summary>The RAM bank of a banked address, or null for the CPU's 64K.</summary>
    public static int? BankOf(int address) => address >= 0x10000 ? (address >> 16) - 1 : null;

    /// <summary>The address <paramref name="offset"/> on: the offset moves within the 64K, the bank stays.</summary>
    public static int Add(int address, int offset) => (address & ~0xffff) | ((address + offset) & 0xffff);

    public static string Format(int address) =>
        BankOf(address) is int bank ? $"{bank:X2}:{address & 0xffff:X4}" : $"{address & 0xffff:X4}";
}

public static class MemoryExtensions
{
    public static int ReadWord(this IMemoryReader memory, int address) =>
        memory.ReadByte(address) | (memory.ReadByte(MemoryAddress.Add(address, 1)) << 8);

    public static byte[] ReadBytes(this IMemoryReader memory, int address, int count)
    {
        var data = new byte[count];
        for (var i = 0; i < count; i++)
            data[i] = memory.ReadByte(MemoryAddress.Add(address, i));
        return data;
    }

    public static void WriteBytes(this IMemoryWriter memory, int address, ReadOnlySpan<byte> data)
    {
        for (var i = 0; i < data.Length; i++)
            memory.WriteByte(MemoryAddress.Add(address, i), data[i]);
    }
}

/// <summary>A 64K image in an array, with optional RAM banks: a snapshot, or a loaded PRG.</summary>
public sealed class ArrayMemory : IMemoryWriter
{
    public byte[] Data { get; }
    private readonly Dictionary<int, byte[]> _banks = [];

    /// <param name="data">the image, used as is if it's 64K, otherwise copied into the start of one</param>
    public ArrayMemory(byte[]? data = null)
    {
        if (data is { Length: >= 0x10000 })
        {
            Data = data;
            return;
        }

        Data = new byte[0x10000];
        data?.CopyTo(Data, 0);
    }

    /// <summary>Gives RAM bank <paramref name="bank"/> its 8K, for banked addresses.</summary>
    public void SetBank(int bank, byte[] data) => _banks[bank] = data;

    public byte ReadByte(int address)
    {
        if (MemoryAddress.BankOf(address) is int bank)
            return _banks.TryGetValue(bank, out var data) ? data[(address & 0xffff) - 0xa000 & 0x1fff] : (byte)0;
        return Data[address & 0xffff];
    }

    public void WriteByte(int address, byte value)
    {
        if (MemoryAddress.BankOf(address) is int bank)
        {
            if (!_banks.TryGetValue(bank, out var data))
                _banks[bank] = data = new byte[0x2000];
            data[(address & 0xffff) - 0xa000 & 0x1fff] = value;
            return;
        }
        Data[address & 0xffff] = value;
    }

    /// <summary>A .prg file (load address then data) placed in an otherwise empty 64K.</summary>
    public static ArrayMemory FromPrg(byte[] prg)
    {
        var memory = new ArrayMemory();
        if (prg.Length > 2)
        {
            var load = prg[0] | (prg[1] << 8);
            var length = Math.Min(prg.Length - 2, 0x10000 - load);
            prg.AsSpan(2, length).CopyTo(memory.Data.AsSpan(load));
        }
        return memory;
    }
}
