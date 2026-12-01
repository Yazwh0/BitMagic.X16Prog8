using BitMagic.X16Emulator;
using BitMagic.X16Prog8.Memory;

namespace BitMagic.X16Prog8.Debugger;

/// <summary>
/// The 64K as the CPU sees it now (main RAM, the selected RAM bank at $A000 and the selected ROM bank at
/// $C000), and banked addresses (<see cref="MemoryAddress.Banked"/>) in the RAM bank they name.
/// </summary>
internal sealed class EmulatorMemory(Emulator emulator) : IMemoryWriter
{
    public byte ReadByte(int address)
    {
        if (MemoryAddress.BankOf(address) is int bank)
            return emulator.RamBank[BankOffset(bank, address)];

        address &= 0xffff;
        return address switch
        {
            < 0xa000 => emulator.Memory[address],
            < 0xc000 => emulator.RamBank[emulator.Memory[0] * 0x2000 + address - 0xa000],
            _ => emulator.RomBank[(int)emulator.RomBankAct * 0x4000 + address - 0xc000],
        };
    }

    public void WriteByte(int address, byte value)
    {
        if (MemoryAddress.BankOf(address) is int bank)
        {
            emulator.RamBank[BankOffset(bank, address)] = value;
            return;
        }

        address &= 0xffff;
        if (address < 0xa000)
            emulator.Memory[address] = value;
        else if (address < 0xc000)
            emulator.RamBank[emulator.Memory[0] * 0x2000 + address - 0xa000] = value;
    }

    private static int BankOffset(int bank, int address) => bank * 0x2000 + (((address & 0xffff) - 0xa000) & 0x1fff);

    /// <summary>Into a given RAM bank, eg for BASIC's EXEC text.</summary>
    public void WriteBank(int bank, int address, ReadOnlySpan<byte> data) =>
        data.CopyTo(emulator.RamBank[(bank * 0x2000 + address - 0xa000)..]);
}
