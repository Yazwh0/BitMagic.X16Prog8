// Makes the unit tests' data in tests/programs: out/<build>/ (compiled programs) and snapshots/.
// Usage: BitMagic.X16Prog8.TestData <tests/programs folder> [--rom <folder with rom.bin and basic.sym>]
// The ROM folder can also come from X16_ROM_DIR. Without a ROM the snapshots are skipped.
// Needs Java 17+ and 64tass (JAVA_HOME/TASS64, the PATH, or the usual places) and the pinned Prog8
// (PROG8C, or downloaded once into %LOCALAPPDATA%\BitMagic\Prog8).
// Only what's missing or older than its inputs is made, or everything if the pinned Prog8 has changed;
// out/.generated is written once everything is.
using BitMagic.X16Prog8;
using BitMagic.X16Prog8.Build;
using BitMagic.X16Prog8.TestData;

try
{
    if (args.Length < 1)
        throw new ToolException("Usage: BitMagic.X16Prog8.TestData <tests/programs folder> [--rom <folder>]");

    var folder = Path.GetFullPath(args[0]);
    var romIndex = Array.IndexOf(args, "--rom");
    var rom = romIndex >= 0 && romIndex + 1 < args.Length ? args[romIndex + 1] : Environment.GetEnvironmentVariable("X16_ROM_DIR");

    var output = Path.Combine(folder, "out");
    var snapshots = Path.Combine(folder, "snapshots");
    Directory.CreateDirectory(output);
    Directory.CreateDirectory(snapshots);

    // made with another Prog8: start again
    var generated = Path.Combine(output, ".generated");
    var madeWith = $"Prog8 {ToolLocator.Prog8Version}";
    var stale = File.Exists(generated) && File.ReadAllText(generated).Trim() != madeWith;
    if (stale)
        Console.WriteLine($"The test programs were made with {File.ReadAllText(generated).Trim()}, so making them again with {madeWith}");

    // ---- compile
    Prog8Tools? tools = null;
    foreach (var build in TestPrograms.Builds)
    {
        var source = Path.Combine(folder, build.Source);
        var files = new Prog8BuildFiles(Path.Combine(output, build.Name), Path.GetFileNameWithoutExtension(build.Source));
        if (!stale && UpToDate([files.Prg, files.Vars, files.LineListing], [source]))
            continue;

        tools ??= Tools.Find();
        Console.WriteLine($"Compiling {build.Source} ({build.Options}) into out/{build.Name}");
        var result = Prog8Compiler.Compile(tools, source, files.Folder, build.Options.Split(' ', StringSplitOptions.RemoveEmptyEntries), folder);
        if (!result.Success)
            throw new ToolException($"Prog8 failed on {build.Source} ({build.Options}):\n{result.Output}");
    }

    // ---- the library sources, for the tests that step into it
    var library = Path.Combine(output, "lib");
    if (stale && Directory.Exists(library))
        Directory.Delete(library, recursive: true);
    if (!Directory.Exists(library) || Directory.GetDirectories(library, "prog8lib*").Length == 0)
    {
        tools ??= Tools.Find();
        Console.WriteLine($"Dumping the Prog8 library into {library}");
        Prog8Compiler.DumpLibrary(tools, library);
    }

    // ---- snapshots
    if (string.IsNullOrWhiteSpace(rom) || !File.Exists(Path.Combine(rom, "rom.bin")) || !File.Exists(Path.Combine(rom, "basic.sym")))
    {
        Console.WriteLine($"warning: no ROM{(string.IsNullOrWhiteSpace(rom) ? "" : $" at '{rom}'")}, so no memory snapshots: the tests that use them will be inconclusive. Set X16_ROM_DIR to a folder with rom.bin and basic.sym.");
        return 0;
    }

    foreach (var spec in TestPrograms.Snapshots)
    {
        var build = TestPrograms.Builds.First(b => b.Name == spec.Program);
        var files = new Prog8BuildFiles(Path.Combine(output, build.Name), Path.GetFileNameWithoutExtension(build.Source));
        var path = Path.Combine(snapshots, spec.Name);
        if (!stale && UpToDate([path + ".bin", path + ".regs"], [files.Prg, files.LineListing]))
            continue;

        var program = Prog8Program.Load(files.Prg);
        var sourceFile = Path.Combine(folder, build.Source);
        var line = Array.FindIndex(File.ReadAllLines(sourceFile), l => l.Contains(spec.LineText)) + 1;
        if (line == 0)
            throw new ToolException($"'{spec.LineText}' isn't in {build.Source}.");
        var ranges = program.RangesForLine(sourceFile, line);
        if (ranges.Count == 0)
            throw new ToolException($"Line {line} ('{spec.LineText}') has no code in {spec.Program}.");
        var entry = program.EntryPoint ?? throw new ToolException($"{spec.Program} has no prog8_entrypoint label.");

        Console.WriteLine($"Snapshot {spec.Name}: {spec.Program} at line {line} (${ranges[0].Start:X4}), hit {spec.Hit}");
        Snapshots.Take(rom, File.ReadAllBytes(files.Prg), entry, ranges[0].Start, spec.Hit, path, program.VarsHighBank);
    }

    File.WriteAllText(generated, madeWith + "\n");
    return 0;
}
catch (Exception e) when (e is ToolException or BuildException)
{
    Console.Error.WriteLine($"error: {e.Message}");
    return 1;
}

static bool UpToDate(string[] outputs, string[] inputs)
{
    if (!outputs.All(File.Exists))
        return false;
    var oldest = outputs.Min(File.GetLastWriteTimeUtc);
    return inputs.All(i => File.GetLastWriteTimeUtc(i) <= oldest);
}
