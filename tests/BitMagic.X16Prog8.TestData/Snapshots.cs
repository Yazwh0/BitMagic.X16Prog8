using System.Diagnostics;
using System.Globalization;
using BitMagic.X16Emulator;

namespace BitMagic.X16Prog8.TestData;

/// <summary>
/// Runs a PRG on the BitMagic emulator, headless: boots the ROM to BASIC's READY, copies the PRG in at
/// its load address, starts it at its entry point (where the BASIC stub's SYS goes), and saves memory
/// at a breakpoint.
/// </summary>
internal static class Snapshots
{
    private const int BasicBank = 4;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Saves <c>name.bin</c>, the 64K as the CPU sees it (with RAM bank 0 at $A000 and nothing for ROM),
    /// <c>name.bankN</c> with RAM bank N's 8K if <paramref name="extraBank"/> is given, and
    /// <c>name.regs</c> with the registers.
    /// </summary>
    public static void Take(string romDirectory, byte[] prg, int entry, int address, int hit, string pathWithoutExtension, int? extraBank)
    {
        var emulator = Boot(romDirectory);

        var load = prg[0] | (prg[1] << 8);
        prg.AsSpan(2).CopyTo(emulator.Memory.Slice(load));
        emulator.Pc = (ushort)entry;

        emulator.Breakpoints[address] = 1;
        for (var i = 0; i < hit; i++)
            RunTo(emulator, () => emulator.Pc == address, $"${address:X4} (hit {i + 1} of {hit})");

        var image = new byte[0x10000];
        emulator.Memory.Slice(0, 0xa000).CopyTo(image);
        emulator.RamBank.Slice(emulator.Memory[0] * 0x2000, 0x2000).CopyTo(image.AsSpan(0xa000)); // the selected bank
        File.WriteAllBytes(pathWithoutExtension + ".bin", image);
        if (extraBank is int bank)
            File.WriteAllBytes($"{pathWithoutExtension}.bank{bank}", emulator.RamBank.Slice(bank * 0x2000, 0x2000).ToArray());
        File.WriteAllText(pathWithoutExtension + ".regs",
            $"PC={emulator.Pc:X4} SP={emulator.StackPointer & 0xff:X2} A={emulator.A:X2} X={emulator.X:X2} Y={emulator.Y:X2}\n");
    }

    private static Emulator Boot(string romDirectory)
    {
        var nmain = Symbol(Path.Combine(romDirectory, "basic.sym"), "nmain");

        var emulator = new Emulator { Headless = true, FrameControl = FrameControl.Run };
        File.ReadAllBytes(Path.Combine(romDirectory, "rom.bin")).CopyTo(emulator.RomBank);
        emulator.RomBankAct = 0;
        emulator.Pc = (ushort)(emulator.RomBank[0x3ffc] | (emulator.RomBank[0x3ffd] << 8));

        // a ROM address has an entry per bank, which the core copies in when the bank changes
        var entry = 0x210000 + BasicBank * 0x4000 + nmain - 0xc000;
        emulator.Breakpoints[entry] = 1;
        RunTo(emulator, () => emulator.Pc == nmain && emulator.RomBankAct == BasicBank, "BASIC's READY");
        emulator.Breakpoints[entry] = 0;
        emulator.Breakpoints[nmain] = 0;
        return emulator;
    }

    private static void RunTo(Emulator emulator, Func<bool> until, string what)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            Emulator.EmulatorResult result;
            using (var cancel = new CancellationTokenSource(Timeout - clock.Elapsed))
            using (cancel.Token.Register(() => emulator.Control = Control.Stop))
                result = emulator.Emulate();

            if (clock.Elapsed >= Timeout)
                throw new ToolException($"Didn't reach {what} within {Timeout.TotalSeconds}s; PC is ${emulator.Pc:X4}.");
            if (result != Emulator.EmulatorResult.Breakpoint)
                throw new ToolException($"Emulation stopped with {result} at ${emulator.Pc:X4} before {what}.");
            if (until())
                return;
        }
    }

    /// <summary>An address from a VICE label file as the x16-rom build writes them (<c>al 00C719 .nmain</c>).</summary>
    private static int Symbol(string path, string name)
    {
        foreach (var line in File.ReadLines(path))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 3 && parts[0] == "al" && parts[2] == "." + name)
                return int.Parse(parts[1], NumberStyles.HexNumber) & 0xffff;
        }
        throw new ToolException($"'{name}' isn't in {path}.");
    }
}
