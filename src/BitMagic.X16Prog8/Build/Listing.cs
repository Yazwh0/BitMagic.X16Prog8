using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace BitMagic.X16Prog8.Build;

/// <summary>A line of the listing that has an address: its .asm line, address and how many bytes it lays down.</summary>
public sealed record ListingLine(int AsmLine, int Address, int Bytes, bool IsData);

/// <summary>
/// A 64tass listing made with <c>--line-numbers</c>, so each line carries the .asm line it came from
/// (Prog8's own <c>-asmlist</c> listing doesn't, and leaves out comment lines, so it can't be matched
/// to the source comments). <see cref="Make"/> runs 64tass again, the way Prog8 did, to make one.
/// </summary>
public sealed partial class Listing
{
    /// <summary>By .asm line: the lines with an address (a line can lay down bytes over several listing lines).</summary>
    private readonly Dictionary<int, ListingLine> _byAsmLine = [];

    public IReadOnlyCollection<ListingLine> Lines => _byAsmLine.Values;

    // 123	.0865	a9 07		lda #7     (code)
    // 49	>0840	81 40 00 00	.byte ...  (data; carries on in lines without a line number)
    // 75	=53		p8v_lWord = 53       (no address)
    [GeneratedRegex(@"^(?<asm>\d*)\t(?<kind>[.>])(?<address>[0-9a-fA-F]+)\t(?<hex>[0-9a-fA-F ]*)")]
    private static partial Regex LinePattern();

    public Listing(IEnumerable<string> lines)
    {
        ListingLine? current = null;
        foreach (var text in lines)
        {
            if (LinePattern().Match(text) is not { Success: true } m)
                continue;

            var bytes = m.Groups["hex"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            if (m.Groups["asm"].Value.Length == 0)
            {
                // a continuation of the line before
                if (current is not null)
                    _byAsmLine[current.AsmLine] = current = current with { Bytes = current.Bytes + bytes };
                continue;
            }

            var asmLine = int.Parse(m.Groups["asm"].Value, CultureInfo.InvariantCulture);
            var address = int.Parse(m.Groups["address"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            current = new ListingLine(asmLine, address, bytes, m.Groups["kind"].Value == ">");

            // a line in a macro or loop can be listed more than once; keep the first
            _byAsmLine.TryAdd(asmLine, current);
        }
    }

    public static Listing Load(string path) => new(File.ReadLines(path));

    public ListingLine? At(int asmLine) => _byAsmLine.GetValueOrDefault(asmLine);

    // ---- making one

    // the second line is the title ("; 64tass Turbo Assembler Macro V1.60 listing file"), the third the command
    [GeneratedRegex(@"^;\s*64tass\s+(?<args>-.*)$")]
    private static partial Regex CommandPattern();

    /// <summary>
    /// The 64tass arguments Prog8 used, from the third line of its own listing (<c>-asmlist</c>), without
    /// the output, listing, label and input file arguments. Null if the file doesn't have them.
    /// </summary>
    public static IReadOnlyList<string>? ArgumentsFromProg8Listing(string prog8ListingPath)
    {
        if (!File.Exists(prog8ListingPath))
            return null;
        foreach (var line in File.ReadLines(prog8ListingPath).Take(6))
        {
            if (CommandPattern().Match(line) is not { Success: true } m)
                continue;

            var args = new List<string>();
            var parts = m.Groups["args"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < parts.Length; i++)
            {
                var p = parts[i];
                if (p is "--output" or "-o")
                {
                    i++;
                    continue;
                }
                if (p.StartsWith("--list", StringComparison.Ordinal) || p.StartsWith("--labels", StringComparison.Ordinal) || p is "--dump-labels" or "--vice-labels" or "--quiet")
                    continue;
                if (p.EndsWith(".asm", StringComparison.OrdinalIgnoreCase) && !p.StartsWith('-'))
                    continue;
                args.Add(p);
            }
            return args;
        }
        return null;
    }

    /// <summary>What Prog8 12 passes to 64tass for the cx16, used when its own listing isn't there.</summary>
    public static readonly IReadOnlyList<string> DefaultArguments =
        ["--cbm-prg", "--ascii", "--case-sensitive", "--long-branch", "-Wall", "-Wno-implied-reg", "--no-monitor", "-Wno-shadow"];

    /// <summary>
    /// Assembles <paramref name="asmPath"/> again with <c>--line-numbers</c> to make <paramref name="listingPath"/>,
    /// checking the program it makes is the same as <paramref name="prgPath"/> (if given), so the listing
    /// is known to match. Throws <see cref="BuildException"/> if 64tass fails or the program differs.
    /// </summary>
    public static void Make(string tass64, string asmPath, string listingPath, IReadOnlyList<string> arguments, string? prgPath = null)
    {
        var scratch = Path.Combine(Path.GetTempPath(), $"x16prog8-{Guid.NewGuid():N}.prg");
        try
        {
            var start = new ProcessStartInfo(tass64)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(asmPath))!,
            };
            foreach (var a in arguments)
                start.ArgumentList.Add(a);
            start.ArgumentList.Add("--quiet");
            start.ArgumentList.Add("--line-numbers");
            start.ArgumentList.Add($"--list={Path.GetFullPath(listingPath)}");
            start.ArgumentList.Add("--output");
            start.ArgumentList.Add(scratch);
            start.ArgumentList.Add(Path.GetFullPath(asmPath));

            using var process = Process.Start(start) ?? throw new BuildException($"Couldn't start {tass64}.");
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
                throw new BuildException($"64tass failed making the listing: {error.Trim()} {output.Result.Trim()}".Trim());

            if (prgPath is not null && File.Exists(prgPath) && !File.ReadAllBytes(prgPath).AsSpan().SequenceEqual(File.ReadAllBytes(scratch)))
                throw new BuildException($"Assembling {Path.GetFileName(asmPath)} again didn't give the same program as {Path.GetFileName(prgPath)}, so the build is out of date or was made differently.");
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new BuildException($"Couldn't run 64tass ({tass64}): {e.Message}");
        }
        finally
        {
            if (File.Exists(scratch))
                File.Delete(scratch);
        }
    }
}

public sealed class BuildException(string message) : Exception(message);
