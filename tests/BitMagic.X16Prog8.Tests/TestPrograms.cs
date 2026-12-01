using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using BitMagic.X16Prog8.Expressions;
using BitMagic.X16Prog8.Memory;
using BitMagic.X16Prog8.Values;

namespace BitMagic.X16Prog8.Tests;

/// <summary>
/// The test programs in tests/programs, built by the TestData tool into out/&lt;build&gt;/, and memory
/// snapshots taken on the BitMagic emulator at line starts (64K as the CPU sees it, RAM bank 1, registers).
/// </summary>
internal static class TestPrograms
{
    public static string Folder { get; } = typeof(TestPrograms).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "TestPrograms").Value!;

    private static readonly ConcurrentDictionary<string, Prog8Program> Programs = new();

    /// <summary>A build, eg <c>types_noopt</c> (from types.p8).</summary>
    public static Prog8Program Load(string build) =>
        Programs.GetOrAdd(build, b => Prog8Program.Load(PrgOf(b), new ProgramOptions([Folder])));

    public static string PrgOf(string build) => Path.Combine(Folder, "out", build, build.Split('_')[0] + ".prg");

    public static string Source(string file) => Path.Combine(Folder, file);

    /// <summary>The line number of the first line in a test program containing <paramref name="text"/>.</summary>
    public static int LineOf(string file, string text)
    {
        var lines = File.ReadAllLines(Source(file));
        var index = Array.FindIndex(lines, l => l.Contains(text));
        Assert.IsGreaterThanOrEqualTo(0, index, $"'{text}' isn't in {file}");
        return index + 1;
    }

    /// <summary>The first address of the line containing <paramref name="text"/>.</summary>
    public static int AddressOfLine(Prog8Program program, string file, string text)
    {
        var ranges = program.RangesForLine(Source(file), LineOf(file, text));
        Assert.IsNotEmpty(ranges, $"'{text}' has no code");
        return ranges[0].Start;
    }

    public static Snapshot Snapshot(string name) => new(Path.Combine(Folder, "snapshots", name));
}

internal sealed class Snapshot
{
    public ArrayMemory Memory { get; }
    public int Pc { get; }
    public int Sp { get; }

    public Snapshot(string pathWithoutExtension)
    {
        if (!File.Exists(pathWithoutExtension + ".bin"))
            Assert.Inconclusive($"No snapshot '{Path.GetFileName(pathWithoutExtension)}': the TestData tool needs a ROM to take them. Set X16_ROM_DIR to a folder with rom.bin and basic.sym.");

        Memory = new ArrayMemory(File.ReadAllBytes(pathWithoutExtension + ".bin"));
        if (File.Exists(pathWithoutExtension + ".bank1"))
            Memory.SetBank(1, File.ReadAllBytes(pathWithoutExtension + ".bank1"));
        var regs = File.ReadAllText(pathWithoutExtension + ".regs")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(r => r.Split('='))
            .ToDictionary(r => r[0], r => int.Parse(r[1], NumberStyles.HexNumber));
        Pc = regs["PC"];
        Sp = regs["SP"];
    }

    /// <summary>Names as seen in the top frame.</summary>
    public ScopeContext Scope(Prog8Program program) => new(program, Memory, program.SubroutineAt(Pc)?.Name);

    public string Show(Prog8Program program, string expression, bool hex = false) =>
        ValueFormatter.Format(Evaluator.Evaluate(expression, Scope(program)), Memory, hex);

    public P8Value Value(Prog8Program program, string expression) => Evaluator.Evaluate(expression, Scope(program));
}
