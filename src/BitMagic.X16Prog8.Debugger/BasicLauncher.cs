using BitMagic.X16Emulator;

namespace BitMagic.X16Prog8.Debugger;

/// <summary>
/// Runs a program the way typing <c>RUN</c> at READY would: BASIC's <c>nmain</c> picks a line up from
/// EXEC before it waits for the keyboard. Prog8's PRGs start with a BASIC stub (<c>SYS</c> to its entry point), so
/// that's all it takes, and when the program ends BASIC is back at READY. The addresses are found in
/// the ROM, so any X16 ROM works without symbols.
/// </summary>
internal sealed class BasicLauncher
{
    public const int BasicBank = 4;

    /// <summary>BASIC waiting for a line at READY, with EXEC looked at first.</summary>
    public int Nmain { get; }
    private readonly int _execFlag;
    private readonly int _execAddr;
    private readonly int _execBank;

    private BasicLauncher(int nmain, int execFlag, int execAddr, int execBank)
    {
        Nmain = nmain;
        _execFlag = execFlag;
        _execAddr = execAddr;
        _execBank = execBank;
    }

    /// <summary>The debugger address (with the bank) for <see cref="Nmain"/>.</summary>
    public int NmainDebuggerAddress => (BasicBank << 16) | Nmain;

    public static BasicLauncher Find(Emulator emulator)
    {
        var bank = emulator.RomBank.Slice(BasicBank * 0x4000, 0x4000).ToArray();

        // nmain: stz ram_bank, lda exec_flag, beq, lda exec_addr, sta, lda exec_addr+1, sta, lda exec_bank, sta ram_bank
        int[] pattern = [0x64, 0x00, 0xad, -1, -1, 0xf0, -1, 0xad, -1, -1, 0x85, -1, 0xad, -1, -1, 0x85, -1, 0xad, -1, -1, 0x85, 0x00];
        for (var i = 0; i + pattern.Length <= bank.Length; i++)
        {
            var match = true;
            for (var j = 0; j < pattern.Length && match; j++)
                match = pattern[j] < 0 || bank[i + j] == pattern[j];
            if (!match)
                continue;

            int Word(int offset) => bank[i + offset] | (bank[i + offset + 1] << 8);
            return new BasicLauncher(0xc000 + i, Word(3), Word(8), Word(18));
        }

        throw new Exception($"Couldn't find BASIC's main loop in ROM bank {BasicBank}, so can't RUN the program. Set 'run' to false and start it yourself.");
    }

    /// <summary>Copies a .prg into memory at its load address.</summary>
    public static void Load(EmulatorMemory memory, byte[] prg)
    {
        if (prg.Length < 3)
            throw new Exception("The program is empty.");
        var load = prg[0] | (prg[1] << 8);
        for (var i = 2; i < prg.Length; i++)
            memory.WriteByte(load + i - 2, prg[i]);
    }

    /// <summary>
    /// Has BASIC type <c>RUN</c>. BASIC must be at <see cref="Nmain"/>. Its own end of program pointer
    /// isn't set as LOAD would: the stub's SYS is all that runs, and it doesn't use variables.
    /// </summary>
    public void Run(EmulatorMemory memory)
    {
        byte[] text = [(byte)'R', (byte)'U', (byte)'N', 13, 0];
        var address = 0xc000 - text.Length;
        memory.WriteBank(1, address, text);

        // BASIC's variables are in RAM bank 0, which nmain selects in its next instruction, so it may not be selected yet
        memory.WriteBank(0, _execFlag, [0x80]);
        memory.WriteBank(0, _execAddr, [(byte)address, (byte)(address >> 8)]);
        memory.WriteBank(0, _execBank, [1]);
    }
}
