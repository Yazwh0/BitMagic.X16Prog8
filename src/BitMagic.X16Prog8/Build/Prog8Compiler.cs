using System.Diagnostics;

namespace BitMagic.X16Prog8.Build;

/// <summary>The tools a build needs: Java, the Prog8 compiler jar (or a <c>prog8c</c> launcher) and 64tass.</summary>
/// <param name="Prog8c">a <c>prog8c-*-all.jar</c>, run with <paramref name="Java"/>, or an executable launcher</param>
/// <param name="Java">java, if <paramref name="Prog8c"/> is a jar; <c>java</c> on the PATH if null</param>
/// <param name="Tass64">64tass; <c>64tass</c> on the PATH if null</param>
public sealed record Prog8Tools(string Prog8c, string? Java = null, string? Tass64 = null)
{
    public bool IsJar => Prog8c.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
    public string Tass64OrDefault => Tass64 ?? "64tass";
}

/// <summary>The files of a build, all named after the main module: <c>out/types.prg</c>, <c>out/types.asm</c> and so on.</summary>
public sealed record Prog8BuildFiles(string Folder, string Stem)
{
    public string Prg => Path.Combine(Folder, Stem + ".prg");
    public string Asm => Path.Combine(Folder, Stem + ".asm");
    /// <summary>Prog8's own listing (<c>-asmlist</c>), only used for the 64tass command line.</summary>
    public string Prog8Listing => Path.Combine(Folder, Stem + ".list");
    public string Labels => Path.Combine(Folder, Stem + ".vice-mon-list");
    /// <summary>The <c>-dumpvars</c> output, saved by <see cref="Prog8Compiler"/>.</summary>
    public string Vars => Path.Combine(Folder, Stem + ".p8vars");
    /// <summary>The listing with .asm line numbers, made by <see cref="Listing.Make"/>.</summary>
    public string LineListing => Path.Combine(Folder, Stem + ".lines.list");

    /// <summary>The build files for a program: its <c>.prg</c> (or any of its files).</summary>
    public static Prog8BuildFiles For(string programPath)
    {
        var full = Path.GetFullPath(programPath);
        var name = Path.GetFileName(full);
        foreach (var suffix in new[] { ".lines.list", ".vice-mon-list", ".p8vars", ".prg", ".asm", ".list" })
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return new Prog8BuildFiles(Path.GetDirectoryName(full)!, name[..^suffix.Length]);
        }
        return new Prog8BuildFiles(Path.GetDirectoryName(full)!, Path.GetFileNameWithoutExtension(full));
    }
}

/// <summary>A compile's outcome: the files, and what the compiler printed (warnings, errors, INFO lines).</summary>
public sealed record Prog8CompileResult(bool Success, Prog8BuildFiles Files, string Output);

/// <summary>
/// Compiles a Prog8 program for the cx16 with what the debugger needs: <c>-dumpvars</c> (saved as
/// <c>.p8vars</c>, with the folder the compiler ran in, which the source paths in the .asm are
/// relative to), <c>-asmlist</c> (for 64tass's command line), then a listing with line numbers.
/// </summary>
public static class Prog8Compiler
{
    public const string DumpMarker = "---- VARIABLES DUMP ----";

    /// <param name="source">the main module</param>
    /// <param name="outputFolder">where the files go</param>
    /// <param name="arguments">more prog8c arguments, eg <c>-noopt</c></param>
    /// <param name="workingDirectory">where the compiler runs; the source's folder if null</param>
    public static Prog8CompileResult Compile(Prog8Tools tools, string source, string outputFolder, IEnumerable<string> arguments, string? workingDirectory = null)
    {
        source = Path.GetFullPath(source);
        outputFolder = Path.GetFullPath(outputFolder);
        workingDirectory ??= Path.GetDirectoryName(source)!;
        Directory.CreateDirectory(outputFolder);

        var files = new Prog8BuildFiles(outputFolder, Path.GetFileNameWithoutExtension(source));

        var start = new ProcessStartInfo(tools.IsJar ? tools.Java ?? "java" : tools.Prog8c)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = workingDirectory,
        };
        if (tools.IsJar)
        {
            start.ArgumentList.Add("-jar");
            start.ArgumentList.Add(tools.Prog8c);
        }
        foreach (var a in new[] { "-target", "cx16", "-plaintext", "-quiet", "-dumpvars", "-asmlist", "-out", outputFolder })
            start.ArgumentList.Add(a);
        foreach (var a in arguments)
            start.ArgumentList.Add(a);
        start.ArgumentList.Add(Path.GetRelativePath(workingDirectory, source));

        // prog8c runs 64tass from the PATH
        if (tools.Tass64 is not null && Path.GetDirectoryName(Path.GetFullPath(tools.Tass64)) is { } tassFolder)
            start.Environment["PATH"] = tassFolder + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");

        string stdout, stderr;
        int exitCode;
        try
        {
            using var process = Process.Start(start) ?? throw new BuildException($"Couldn't start {start.FileName}.");
            var errorTask = process.StandardError.ReadToEndAsync();
            stdout = process.StandardOutput.ReadToEnd();
            stderr = errorTask.Result;
            process.WaitForExit();
            exitCode = process.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new BuildException($"Couldn't run {start.FileName}: {e.Message}");
        }

        // the dump is the end of stdout; everything before it is the compiler's messages
        var marker = stdout.IndexOf(DumpMarker, StringComparison.Ordinal);
        var messages = (marker >= 0 ? stdout[..marker] : stdout) + stderr;
        if (exitCode != 0 || !File.Exists(files.Prg))
            return new Prog8CompileResult(false, files, messages.Trim());

        File.WriteAllText(files.Vars, $"# cwd: {workingDirectory}\n" + (marker >= 0 ? stdout[marker..] : ""));

        var tassArguments = Listing.ArgumentsFromProg8Listing(files.Prog8Listing) ?? Listing.DefaultArguments;
        Listing.Make(tools.Tass64OrDefault, files.Asm, files.LineListing, tassArguments, files.Prg);

        return new Prog8CompileResult(true, files, messages.Trim());
    }

    /// <summary>
    /// Writes the compiler's library sources into <paramref name="folder"/> (<c>prog8c -libdump</c>, which
    /// puts them in a <c>prog8lib-&lt;version&gt;</c> folder), so the debugger can show and step through them.
    /// Use the folder as <see cref="ProgramOptions.LibraryFolder"/>.
    /// </summary>
    public static void DumpLibrary(Prog8Tools tools, string folder)
    {
        Directory.CreateDirectory(folder);
        var start = new ProcessStartInfo(tools.IsJar ? tools.Java ?? "java" : tools.Prog8c)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (tools.IsJar)
        {
            start.ArgumentList.Add("-jar");
            start.ArgumentList.Add(tools.Prog8c);
        }
        start.ArgumentList.Add("-libdump");
        start.ArgumentList.Add(Path.GetFullPath(folder));

        try
        {
            using var process = Process.Start(start) ?? throw new BuildException($"Couldn't start {start.FileName}.");
            var errorTask = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
                throw new BuildException($"prog8c -libdump failed: {output}{errorTask.Result}".Trim());
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new BuildException($"Couldn't run {start.FileName}: {e.Message}");
        }
    }

    /// <summary>
    /// Makes the listing with line numbers for a build that hasn't got one (or whose .asm is newer),
    /// eg one the user compiled themselves. Needs the .asm and 64tass.
    /// </summary>
    public static void EnsureLineListing(Prog8BuildFiles files, string? tass64)
    {
        if (File.Exists(files.LineListing) && File.GetLastWriteTimeUtc(files.LineListing) >= File.GetLastWriteTimeUtc(files.Asm))
            return;
        if (!File.Exists(files.Asm))
            throw new BuildException($"{files.Asm} isn't there: the debugger needs the .asm Prog8 writes alongside the program.");
        var tassArguments = Listing.ArgumentsFromProg8Listing(files.Prog8Listing) ?? Listing.DefaultArguments;
        Listing.Make(tass64 ?? "64tass", files.Asm, files.LineListing, tassArguments, files.Prg);
    }
}
