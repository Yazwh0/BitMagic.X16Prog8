using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.VisualStudio.Shared.VSCodeDebugProtocol;
using Microsoft.VisualStudio.Shared.VSCodeDebugProtocol.Messages;
using Newtonsoft.Json.Linq;
using Process = System.Diagnostics.Process;
using ProcessStartInfo = System.Diagnostics.ProcessStartInfo;

namespace BitMagic.X16Prog8.DapTests;

/// <summary>Runs X16D headless and talks DAP to it, the way VS Code does. From BitMagic.X16Basic's DAP tests.</summary>
internal sealed class DapClient : IDisposable
{
    private readonly Process _process;
    private readonly DebugProtocolHost _host;
    private readonly BlockingCollection<StoppedEvent> _stops = new();
    private readonly TaskCompletionSource _terminated = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentQueue<string> _output = new();

    public static string Setting(string key) =>
        Environment.GetEnvironmentVariable(key.ToUpperInvariant() + "_PATH") ??
        typeof(DapClient).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value ?? "";

    public static string X16D => Setting("X16D");
    public static string DebugMode => Setting("DebugMode");
    public static string RomDirectory => Environment.GetEnvironmentVariable("X16_ROM_DIR") ?? Setting("X16RomDirectory");

    /// <summary>tests/programs, where the test programs are built (out/&lt;build&gt;/) and their sources are.</summary>
    public static string Programs { get; } = typeof(DapClient).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "TestPrograms").Value!.TrimEnd('\\', '/');

    /// <summary>A test program's source, eg <c>calls.p8</c>.</summary>
    public static string Source(string file) => Path.Combine(Programs, file);

    /// <summary>A build's program, eg <c>calls_noopt</c> (from calls.p8).</summary>
    public static string ProgramOf(string build) => Path.Combine(Programs, "out", build, build.Split('_')[0] + ".prg");

    /// <summary>A build's source, eg calls.p8 for <c>calls_noopt</c>.</summary>
    public static string SourceOf(string build) => Source(build.Split('_')[0] + ".p8");

    public string OutputText => string.Concat(_output);
    public bool Terminated => _terminated.Task.IsCompleted;

    private DapClient(Process process, string packageCache)
    {
        _process = process;
        PackageCache = packageCache;
        _host = new DebugProtocolHost(process.StandardInput.BaseStream, process.StandardOutput.BaseStream, registerStandardHandlers: false);
        _host.RegisterEventType<StoppedEvent>(e => _stops.Add(e));
        _host.RegisterEventType<TerminatedEvent>(_ => _terminated.TrySetResult());
        _host.RegisterEventType<ExitedEvent>(_ => { });
        _host.RegisterEventType<OutputEvent>(e => _output.Enqueue(e.Output ?? ""));
        _host.RegisterEventType<BreakpointEvent>(_ => { });
        _host.RegisterEventType<InitializedEvent>(_ => { });
        _host.RegisterEventType<MemoryEvent>(_ => { });
        _host.RegisterEventType<LoadedSourceEvent>(_ => { });
        _host.RegisterEventType<InvalidatedEvent>(_ => { });
        _host.Run();
    }

    public static DapClient Start()
    {
        foreach (var (name, path) in new[] { ("X16D", X16D), ("the debug mode", DebugMode), ("rom.bin", Path.Combine(RomDirectory, "rom.bin")) })
        {
            if (!File.Exists(path))
                Assert.Inconclusive($"No {name} at '{path}'. Build it first (see daptests.sh), or set the path.");
        }

        var psi = new ProcessStartInfo(X16D)
        {
            Arguments = "--headless", // no emulator window popping up
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(X16D)!,
        };
        psi.Environment["BITMAGIC_ROM"] = Path.Combine(RomDirectory, "rom.bin");

        // a debug mode package cache of its own, so the user's isn't touched and nothing from an earlier run is used
        var packageCache = Path.Combine(Path.GetTempPath(), "BitMagic.X16Prog8.DapTests", "cache-" + Guid.NewGuid().ToString("N"));
        psi.Environment["BITMAGIC_DEBUGMODE_CACHE"] = packageCache;

        var process = Process.Start(psi) ?? throw new Exception("X16D didn't start.");
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        return new DapClient(process, packageCache);
    }

    /// <summary>Where this X16D keeps debug mode packages.</summary>
    public string PackageCache { get; }

    /// <summary>Where dotnet pack puts this repo's NuGet packages.</summary>
    public static string PackageFolder => Path.GetFullPath(Path.Combine(Programs, "..", "..", "artifacts", "packages"));

    /// <summary>Writes a project for one of the test programs in a new folder and launches it.</summary>
    /// <param name="debugMode">the project's debugMode without its settings; the built assembly if not given</param>
    /// <param name="breakpoints">lines of the build's source to break on</param>
    public void Launch(string build, JObject? settings = null, IEnumerable<int>? breakpoints = null, JObject? debugMode = null)
    {
        var folder = Path.Combine(Path.GetTempPath(), "BitMagic.X16Prog8.DapTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);

        settings ??= new JObject();
        settings["program"] = ProgramOf(build);

        var project = new JObject
        {
            ["startStepping"] = false,
            ["autobootRun"] = false,
            ["muteAudio"] = true,
            ["romFile"] = Path.Combine(RomDirectory, "rom.bin"),
            ["debugMode"] = debugMode ?? new JObject { ["assembly"] = DebugMode },
        };

        ((JObject)project["debugMode"]!)["settings"] = settings;
        var projectFile = Path.Combine(folder, "project.json");
        File.WriteAllText(projectFile, project.ToString());

        LaunchProject(projectFile, () =>
        {
            if (breakpoints != null)
                SetBreakpoints(SourceOf(build), breakpoints.ToArray());
        });
    }

    /// <summary>Launches a project file, eg one the extension wrote. <paramref name="beforeConfigured"/> runs while it's launching, as VS Code sets breakpoints.</summary>
    public void LaunchProject(string projectFile, Action? beforeConfigured = null)
    {
        var folder = Path.GetDirectoryName(projectFile)!;
        _host.SendRequestSync(new InitializeRequest("dap-tests"));

        var launched = new TaskCompletionSource();
        _host.SendRequest<LaunchArguments>(new LaunchRequest
        {
            ConfigurationProperties = new Dictionary<string, JToken?>
            {
                ["program"] = projectFile,
                ["cwd"] = folder,
                ["stopOnEntryOverride"] = false,
                ["muteAudioOverride"] = true,
            },
        }, _ => launched.TrySetResult(), (_, e) => launched.TrySetException(e));

        beforeConfigured?.Invoke();

        if (!launched.Task.Wait(TimeSpan.FromSeconds(60)))
            Assert.Fail("Launch didn't finish.");
        if (launched.Task.IsFaulted)
            Assert.Fail($"Launch failed: {launched.Task.Exception?.InnerException?.Message}{Environment.NewLine}{OutputText}");

        _host.SendRequestSync(new ConfigurationDoneRequest());
    }

    public SetBreakpointsResponse SetBreakpoints(string source, params int[] lines) =>
        SetBreakpoints(source, lines.Select(l => new SourceBreakpoint(l)).ToArray());

    public SetBreakpointsResponse SetBreakpoints(string source, params SourceBreakpoint[] breakpoints) =>
        _host.SendRequestSync(new SetBreakpointsRequest(new Source { Path = source, Name = Path.GetFileName(source) }) { Breakpoints = breakpoints.ToList() });

    public StoppedEvent WaitForStop(int seconds = 30)
    {
        if (_stops.TryTake(out var stop, TimeSpan.FromSeconds(seconds)))
            return stop;

        string screen;
        try
        {
            screen = "Screen: " + SaveScreen("no-stop-" + Guid.NewGuid().ToString("N")[..8]);
        }
        catch (Exception e)
        {
            screen = "No screen: " + e.Message;
        }
        Assert.Fail($"Didn't stop within {seconds}s. {screen}{Environment.NewLine}{OutputText}");
        return null!;
    }

    public bool WaitForTerminate(int seconds = 30) => _terminated.Task.Wait(TimeSpan.FromSeconds(seconds));

    public void Continue() => _host.SendRequestSync(new ContinueRequest(0));
    public void StepIn() => _host.SendRequestSync(new StepInRequest(0));
    public void StepOver() => _host.SendRequestSync(new NextRequest(0));
    public void StepOut() => _host.SendRequestSync(new StepOutRequest(0));

    public List<StackFrame> StackTrace() => _host.SendRequestSync(new StackTraceRequest(0)).StackFrames;

    public List<Scope> Scopes(int frameId) => _host.SendRequestSync(new ScopesRequest(frameId)).Scopes;

    public List<Variable> Variables(int reference, int? start = null, int? count = null) =>
        _host.SendRequestSync(new VariablesRequest(reference) { Start = start, Count = count }).Variables;

    /// <summary>The variables in a scope of a frame (the top one by default), by name.</summary>
    public Dictionary<string, Variable> ScopeVariables(string scope, int frame = 0)
    {
        var f = StackTrace()[frame];
        var reference = Scopes(f.Id).Single(s => s.Name == scope).VariablesReference;
        return Variables(reference).ToDictionary(v => v.Name);
    }

    public EvaluateResponse EvaluateFull(string expression, int? frameId = null, EvaluateArguments.ContextValue context = EvaluateArguments.ContextValue.Watch) =>
        _host.SendRequestSync(new EvaluateRequest(expression) { Context = context, FrameId = frameId });

    public string Evaluate(string expression, int? frameId = null) => EvaluateFull(expression, frameId).Result;

    public JToken? ModeRequest(string command) => _host.SendRequestSync(new ModeRequest(command)).Result;

    /// <summary>The screen as a PNG (base64): what the window shows (<c>beam</c>), or drawn from VERA's state (<c>fromState</c>).</summary>
    public string Screen(string? renderMode = null) => _host.SendRequestSync(new ScreenRequest(renderMode)).Display;

    /// <summary>Saves the screen to a file, for looking at when a test fails.</summary>
    public string SaveScreen(string name)
    {
        var path = Path.Combine(Path.GetTempPath(), "BitMagic.X16Prog8.DapTests", name + ".png");
        File.WriteAllBytes(path, Convert.FromBase64String(Screen("fromState")));
        return path;
    }

    public DisassembleResponse Disassemble(string memoryReference, int instructionOffset, int count) =>
        _host.SendRequestSync(new DisassembleRequest(memoryReference, count) { InstructionOffset = instructionOffset, ResolveSymbols = true });

    public SetVariableResponse SetVariable(int reference, string name, string value) =>
        _host.SendRequestSync(new SetVariableRequest(reference, name, value));

    public void Dispose()
    {
        try
        {
            _host.SendRequestSync(new DisconnectRequest { TerminateDebuggee = true });
        }
        catch
        {
            // already gone
        }

        try
        {
            if (!_process.WaitForExit(10000))
                _process.Kill(true);
        }
        catch
        {
            // ignore
        }

        _host.Stop();
        _process.Dispose();
    }
}
