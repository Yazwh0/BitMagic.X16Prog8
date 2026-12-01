using System.Globalization;

namespace BitMagic.X16Prog8.Build;

/// <summary>A variable from Prog8's <c>-dumpvars</c>: its type as Prog8 writes it, its assembler name, and its address if the dump gives one.</summary>
/// <param name="Type">eg <c>ubyte</c>, <c>uword[] (split)</c>, <c>^^p8b_main.p8t_Point</c></param>
/// <param name="AsmName">eg <c>p8b_main.p8s_start.p8v_lWord</c></param>
/// <param name="Address">for zero page and memory mapped variables</param>
public sealed record DumpedVariable(string Type, string AsmName, int? Address, DumpSection Section);

public enum DumpSection
{
    ZeroPage,
    Static,
    MemoryMapped,
}

/// <summary>
/// The output of <c>prog8c -dumpvars</c> (with <c>-plaintext</c>), which the build saves next to the
/// program. Sections: <c>ZeroPage:</c> (<c>  $35	word	name</c>), <c>Static variables (not in ZeroPage):</c>
/// (<c>  float	name</c>), <c>Floats:</c> (constants, ignored) and <c>Memory mapped:</c> (<c>  $0300	uword	name</c>).
/// Lines starting <c>#</c> are the build's own notes (<c># cwd: path</c>, where the compiler ran).
/// </summary>
public sealed class VarsDump
{
    public IReadOnlyList<DumpedVariable> Variables { get; }
    /// <summary>The folder the compiler ran in: source paths in the .asm are relative to it.</summary>
    public string? CompilerDirectory { get; }

    public VarsDump(IEnumerable<string> lines)
    {
        var variables = new List<DumpedVariable>();
        DumpSection? section = null;
        foreach (var raw in lines)
        {
            if (raw.StartsWith("# cwd:", StringComparison.Ordinal))
            {
                CompilerDirectory = raw[6..].Trim();
                continue;
            }

            var line = raw.TrimEnd();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            if (!char.IsWhiteSpace(line[0]))
            {
                section = line switch
                {
                    _ when line.StartsWith("ZeroPage", StringComparison.Ordinal) => DumpSection.ZeroPage,
                    _ when line.StartsWith("Static variables", StringComparison.Ordinal) => DumpSection.Static,
                    _ when line.StartsWith("Memory mapped", StringComparison.Ordinal) => DumpSection.MemoryMapped,
                    _ => null,
                };
                continue;
            }

            if (section is null)
                continue;

            var parts = line.Trim().Split('\t', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (section == DumpSection.Static)
            {
                if (parts.Length >= 2)
                    variables.Add(new DumpedVariable(parts[0], parts[1], null, DumpSection.Static));
            }
            else if (parts.Length >= 3 && parts[0].StartsWith('$') &&
                     int.TryParse(parts[0][1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var address))
                variables.Add(new DumpedVariable(parts[1], parts[2], address, section.Value));
        }
        Variables = variables;
    }

    public static VarsDump Load(string path) => new(File.ReadLines(path));
}
