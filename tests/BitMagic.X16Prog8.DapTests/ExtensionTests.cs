using System.Diagnostics;
using Newtonsoft.Json.Linq;

namespace BitMagic.X16Prog8.DapTests;

/// <summary>The VS Code extension's side: its build and the project it writes for X16D, debugging its sample.</summary>
[TestClass]
public sealed class ExtensionTests
{
    private static string Repo => Path.GetFullPath(Path.Combine(DapClient.Programs, "..", ".."));

    [TestMethod]
    public void TheExtensionsBuildAndProjectDebugTheSample()
    {
        var launchJs = Path.Combine(Repo, "vscode", "out", "launch.js");
        if (!File.Exists(launchJs))
            Assert.Inconclusive($"No {launchJs}: compile the extension first (npm run compile in vscode).");

        var tools = Tools();
        var sample = Path.Combine(Repo, "samples", "hello", "main.p8");
        var folder = Path.Combine(Path.GetTempPath(), "BitMagic.X16Prog8.DapTests", Guid.NewGuid().ToString("N"));
        var outputFolder = Path.Combine(folder, "build");
        Directory.CreateDirectory(outputFolder);
        var projectFile = Path.Combine(folder, "project.json");

        // what the extension does: compile with its arguments, keep the variables dump, then write the project.
        // The listing with line numbers isn't made here: the debug mode makes it, with the 64tass it's given.
        var config = new JObject { ["program"] = sample, ["onProgramEnd"] = "terminate", ["romFile"] = Path.Combine(DapClient.RomDirectory, "rom.bin") };
        var script = $$"""
            const l = require({{Json(launchJs)}});
            const cp = require('child_process'), fs = require('fs'), path = require('path');
            const sample = {{Json(sample)}}, out = {{Json(outputFolder)}};
            const c = l.compilerCommand({{Json(tools.Prog8c)}}, {{Json(tools.Java)}}, l.compilerArguments(path.basename(sample), out));
            const env = { ...process.env, PATH: path.dirname({{Json(tools.Tass64)}}) + path.delimiter + process.env.PATH };
            const r = cp.spawnSync(c.exe, c.args, { cwd: path.dirname(sample), env, encoding: 'utf8', maxBuffer: 1 << 26 });
            if (r.status !== 0) { console.error(l.compilerMessages(r.stdout ?? '', r.stderr ?? '')); process.exit(1); }
            fs.writeFileSync(path.join(out, 'main.p8vars'), l.varsFile(r.stdout, path.dirname(sample)));
            const p = l.buildProject({{config.ToString(Newtonsoft.Json.Formatting.None)}}, path.join(out, 'main.prg'), {{Json(DapClient.DebugMode)}}, { tass64: {{Json(tools.Tass64)}} });
            fs.writeFileSync({{Json(projectFile)}}, JSON.stringify(p, null, 4));
            """;
        RunNode(script);
        Assert.IsFalse(File.Exists(Path.Combine(outputFolder, "main.lines.list")));

        using var dap = DapClient.Start();
        var line = Array.FindIndex(File.ReadAllLines(sample), l => l.Contains("total += squares[i]")) + 1;
        dap.LaunchProject(projectFile, () => dap.SetBreakpoints(sample, line));

        dap.WaitForStop();
        Assert.AreEqual("main.start", dap.StackTrace()[0].Name, dap.OutputText);
        Assert.AreEqual("0", dap.Evaluate("i"));
        Assert.AreEqual("{x=3, y=4}", dap.Evaluate("corner^^"));
        Assert.IsTrue(File.Exists(Path.Combine(outputFolder, "main.lines.list")), "the debug mode made the listing");

        dap.SetBreakpoints(sample, Array.Empty<int>());
        dap.Continue();
        Assert.IsTrue(dap.WaitForTerminate(), dap.OutputText);
    }

    [TestMethod]
    public void TheDebugModeLoadsFromItsNuGetPackage()
    {
        // the newest pack of the debug mode in artifacts/packages (dotnet pack, see daptests.sh and the workflow)
        var package = Directory.Exists(DapClient.PackageFolder)
            ? Directory.GetFiles(DapClient.PackageFolder, "BitMagic.X16Prog8.Debugger.*.nupkg").Where(f => !f.EndsWith(".snupkg")).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
            : null;
        if (package is null)
            Assert.Inconclusive($"No debug mode package in {DapClient.PackageFolder}: dotnet pack src/BitMagic.X16Prog8 and src/BitMagic.X16Prog8.Debugger first.");
        var version = Path.GetFileNameWithoutExtension(package)["BitMagic.X16Prog8.Debugger.".Length..];

        using var dap = DapClient.Start();
        var debugMode = new JObject { ["package"] = "BitMagic.X16Prog8.Debugger", ["version"] = version, ["source"] = DapClient.PackageFolder };
        var line = Array.FindIndex(File.ReadAllLines(DapClient.Source("calls.p8")), l => l.Contains("uword i = x as uword + 100")) + 1;
        dap.Launch("calls_noopt", debugMode: debugMode, breakpoints: [line]);

        dap.WaitForStop();
        Assert.AreEqual("main.inner", dap.StackTrace()[0].Name, dap.OutputText);
        Assert.IsTrue(Directory.EnumerateFiles(dap.PackageCache, "BitMagic.X16Prog8.Debugger.dll", SearchOption.AllDirectories).Any(), "loaded from the package cache");
    }

    private sealed record ToolPaths(string Prog8c, string Java, string Tass64);

    /// <summary>The tools the TestData tool used, found the same way.</summary>
    private static ToolPaths Tools()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var jar = Environment.GetEnvironmentVariable("PROG8C") ?? Path.Combine(local, "BitMagic", "Prog8", "12.3.5", "prog8c-12.3.5-all.jar");
        var tass = Environment.GetEnvironmentVariable("TASS64") ?? OnPath("64tass.exe") ?? Path.Combine(local, "Programs", "64tass", "64tass.exe");
        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        var java = javaHome is not null ? Path.Combine(javaHome, "bin", "java.exe") : OnPath("java.exe")
            ?? Directory.GetDirectories(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Eclipse Adoptium")).Select(d => Path.Combine(d, "bin", "java.exe")).FirstOrDefault(File.Exists);

        foreach (var (name, path) in new[] { ("Prog8", jar), ("64tass", tass), ("Java", java) })
        {
            if (path is null || !File.Exists(path))
                Assert.Inconclusive($"No {name} ({path}): the unit tests' build sets these up.");
        }
        return new ToolPaths(jar, java!, tass);
    }

    private static string? OnPath(string exe) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(f => Path.Combine(f.Trim('"'), exe)).FirstOrDefault(File.Exists);

    private static string Json(string s) => new JValue(s).ToString(Newtonsoft.Json.Formatting.None);

    private static void RunNode(string script)
    {
        var psi = new ProcessStartInfo("node") { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("-e");
        psi.ArgumentList.Add(script);
        Process process;
        try
        {
            process = Process.Start(psi)!;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Assert.Inconclusive("No node on the PATH.");
            return;
        }
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.AreEqual(0, process.ExitCode, error + output.Result);
    }
}
