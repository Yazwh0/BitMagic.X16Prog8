using System.Text.RegularExpressions;
using BitMagic.X16Debugger.Modes;
using BitMagic.X16Emulator;
using BitMagic.X16Prog8.Build;
using BitMagic.X16Prog8.Expressions;
using BitMagic.X16Prog8.Memory;
using BitMagic.X16Prog8.Settings;
using BitMagic.X16Prog8.Values;
using Microsoft.VisualStudio.Shared.VSCodeDebugProtocol.Messages;
using Newtonsoft.Json.Linq;
using DapSource = Microsoft.VisualStudio.Shared.VSCodeDebugProtocol.Messages.Source;

namespace BitMagic.X16Prog8.Debugger;

/// <summary>
/// Debugs Prog8 programs at the level of the source. Everything is driven by system breakpoints at the
/// starts of lines, set only where needed:
/// <list type="bullet">
/// <item>the user's breakpoints and the program's <c>%breakpoint</c>s;</item>
/// <item>while stepping, every line start of the program (and the library's, if stepping into it) plus
/// the return address; which of them end the step depends on the CPU stack pointer, as Prog8
/// subroutines aren't re-entrant, so a deeper stack is always a call;</item>
/// <item><c>main.start</c>'s first line, to know the program has started (and stop on entry);</item>
/// <item>the library's <c>cleanup_at_exit</c>, where both returning from <c>main.start</c> and
/// <c>sys.exit</c> go, to know it has finished;</item>
/// <item>BASIC's READY, to load and RUN the program.</item>
/// </list>
/// Between them the program runs at full speed.
/// </summary>
public sealed partial class Prog8DebugMode : IX16DebugMode
{
    public string Name => "Prog8";
    public int ApiVersion => DebugModeApi.Version;

    private IX16DebugHost _host = null!;
    private Emulator _emulator = null!;
    private EmulatorMemory _memory = null!;
    private Prog8Settings _settings = new();
    private Prog8Program _program = null!;
    private BasicLauncher? _launcher;
    private byte[] _prg = [];
    private int _startEntry = -1;       // main.start's first line
    private int _programEnd = -1;       // cleanup_at_exit
    private int _brkHandler = -1;       // where the KERNAL goes on a BRK
    private volatile BrkStop? _brk;     // stopped on a BRK in the program: where it was
    private HashSet<int> _directives = [];
    private int[] _stepLineStarts = [];

    /// <param name="Address">the BRK instruction</param>
    /// <param name="CpuSp">the CPU stack pointer before it</param>
    private sealed record BrkStop(int Address, int CpuSp);

    private bool _loaded;
    private volatile bool _programRunning;
    private bool _stopOnEntry;

    // set on the protocol thread, read on the emulator thread
    private volatile IReadOnlyDictionary<int, LineBreakpoint> _breakpoints = new Dictionary<int, LineBreakpoint>();
    private readonly Dictionary<string, List<LineBreakpoint>> _breakpointsBySource = new(StringComparer.OrdinalIgnoreCase);
    private volatile StepState? _step;

    // where the last stop was, to tell a line carrying on in another range from a new visit to it
    private StopPoint? _lastStop;

    private readonly object _systemLock = new();
    private readonly HashSet<int> _systemBreakpoints = [];

    /// <param name="From">where the step started</param>
    /// <param name="ReturnAddress">where the current subroutine returns to, if that's in the middle of a line, or -1</param>
    private sealed record StepState(DebugModeStep Kind, StopPoint From, int ReturnAddress, IReadOnlySet<int> Addresses);
    private sealed record StopPoint(int Pc, SubroutineInfo? Subroutine, int Line, int CpuSp);

    private sealed class LineBreakpoint(Breakpoint breakpoint, SourceBreakpoint requested, string source, int line, IReadOnlyList<int> addresses)
    {
        public Breakpoint Breakpoint { get; } = breakpoint;
        public SourceBreakpoint Requested { get; } = requested;
        public string Source { get; } = source;
        public int Line { get; } = line;
        public IReadOnlyList<int> Addresses { get; } = addresses;
        public int Hits { get; set; }
    }

    #region Launch

    public void Launch(IX16DebugHost host, JObject? settings)
    {
        _host = host;
        _emulator = host.Emulator;
        _memory = new EmulatorMemory(_emulator);
        _settings = settings?.ToObject<Prog8Settings>() ?? new Prog8Settings();
        _stopOnEntry = _settings.StopOnEntry;

        var program = _settings.ProgramFile()
            ?? throw new Exception("No program given: set 'source' to the Prog8 file, or 'program' to the .prg Prog8 built.");

        var prgPath = Path.GetFullPath(program, host.BasePath);
        if (!File.Exists(prgPath))
            throw new Exception($"Program '{prgPath}' not found.");

        var folders = new List<string> { Path.GetDirectoryName(prgPath)!, host.BasePath };
        if (!string.IsNullOrWhiteSpace(_settings.SourceFolder))
            folders.Insert(0, Path.GetFullPath(_settings.SourceFolder, host.BasePath));
        var library = string.IsNullOrWhiteSpace(_settings.LibraryFolder) ? null : Path.GetFullPath(_settings.LibraryFolder, host.BasePath);

        _prg = File.ReadAllBytes(prgPath);
        try
        {
            _program = Prog8Program.Load(prgPath, new ProgramOptions(folders, library), _settings.Tass64 ?? ToolLocator.FindTass64());
        }
        catch (BuildException e)
        {
            throw new Exception(e.Message);
        }

        var start = _program.Start ?? throw new Exception("There's no main.start in the program.");
        _startEntry = start.FirstLineAddress ?? start.Start;
        _programEnd = _program.Subroutines.FirstOrDefault(s => s.Name == "p8_sys_startup.cleanup_at_exit")?.Start ?? -1;
        _directives = _settings.BreakpointDirectives ? _program.Breakpoints.ToHashSet() : [];
        _stepLineStarts = _program.Lines.Where(l => !l.IsEntry && StopsIn(l)).Select(l => l.Start).Distinct().ToArray();

        var subs = _program.Subroutines.Count(s => !s.IsLibrary);
        host.Logger.LogLine($"Prog8: '{Path.GetFileName(prgPath)}', {subs} subroutine{(subs == 1 ? "" : "s")} of yours.");
        foreach (var missing in _program.Lines.Where(l => !l.IsLibrary).Select(l => l.Source).Distinct().Where(s => _program.ResolveSource(s) is null))
            host.Logger.LogError($"Prog8: can't find the source '{missing}'. Set 'sourceFolder' to where it is.");

        if (_settings.Run)
            _launcher = BasicLauncher.Find(_emulator);

        SyncSystemBreakpoints();
    }

    /// <summary>Whether stepping stops on a line: the program's, and the library's if asked for.</summary>
    private bool StopsIn(LineRange line) => !line.IsLibrary || _settings.StepIntoLibrary;

    #endregion

    #region System breakpoints

    /// <summary>Sets the system breakpoints that should be set now, and clears the rest.</summary>
    private void SyncSystemBreakpoints()
    {
        lock (_systemLock)
        {
            var wanted = new HashSet<int>(_breakpoints.Keys);
            if (_launcher is not null && !_loaded)
                wanted.Add(_launcher.NmainDebuggerAddress);
            if (!_programRunning || _stopOnEntry)
                wanted.Add(_startEntry);
            if (_programRunning)
            {
                wanted.UnionWith(_directives);
                if (_programEnd >= 0)
                    wanted.Add(_programEnd);
                if (_brkHandler >= 0)
                    wanted.Add(_brkHandler);
            }
            if (_step is { } step)
                wanted.UnionWith(step.Addresses);

            foreach (var address in _systemBreakpoints.Except(wanted).ToList())
            {
                _host.SetSystemBreakpoint(address, false);
                _systemBreakpoints.Remove(address);
            }
            foreach (var address in wanted.Except(_systemBreakpoints).ToList())
            {
                _host.SetSystemBreakpoint(address);
                _systemBreakpoints.Add(address);
            }
        }
    }

    public DebugModeStop OnSystemBreakpoint(int debuggerAddress)
    {
        var stop = SystemBreakpoint(debuggerAddress);
        if (stop.Stop)
        {
            _step = null;
            _lastStop = CurrentStopPoint();
            SyncSystemBreakpoints();
            if (_settings.RenderOnStop)
                RenderScreen();
        }
        return stop;
    }

    private DebugModeStop SystemBreakpoint(int debuggerAddress)
    {
        if (_launcher is not null && debuggerAddress == _launcher.NmainDebuggerAddress)
            return OnReady();

        if (debuggerAddress == _brkHandler && _programRunning)
            return OnBrk();

        var pc = debuggerAddress & 0xffff;
        if (debuggerAddress > 0xffff)
            return DebugModeStop.Continue; // not ours: the program is below $A000

        if (pc == _startEntry && !_programRunning)
        {
            _programRunning = true;
            // the KERNAL's BRK handler goes through this RAM vector (CBINV), set up by now
            _brkHandler = _memory.ReadWord(0x0316);
            SyncSystemBreakpoints();

            if (_stopOnEntry)
            {
                _stopOnEntry = false;
                return new DebugModeStop(true, StoppedEvent.ReasonValue.Entry, "Entry");
            }
        }

        if (pc == _programEnd && _programRunning)
            return ProgramEnded();

        if (!_programRunning && (_breakpoints.ContainsKey(pc) || _step is not null))
            _programRunning = true; // started some other way (run: false)

        var step = _step;
        if (step is not null && StepEnds(step, pc))
            return DebugModeStop.Step();

        if (_breakpoints.TryGetValue(pc, out var breakpoint))
        {
            var hit = BreakpointHit(breakpoint, pc);
            if (hit.Stop || !_directives.Contains(pc))
                return hit;
        }

        if (_directives.Contains(pc) && !(_program.LineStartingAt(pc) is { } l && SameVisit(_lastStop, pc, l)))
            return DebugModeStop.Breakpoint("%breakpoint");

        return DebugModeStop.Continue;
    }

    /// <summary>BASIC is at READY after booting: load the program and RUN it.</summary>
    private DebugModeStop OnReady()
    {
        if (_loaded)
            return DebugModeStop.Continue;

        _loaded = true;
        BasicLauncher.Load(_memory, _prg);
        _launcher!.Run(_memory);
        SyncSystemBreakpoints(); // READY isn't needed any more
        return DebugModeStop.Continue;
    }

    /// <summary>
    /// The KERNAL's BRK handler: if the BRK was in the program, stop as an exception at its line. The
    /// KERNAL's IRQ entry has pushed A, X, Y and more on top of what the BRK pushed (P, then the return
    /// address, which is the BRK plus 2), so look for that: a P with the B flag, then an address just
    /// after a BRK in the program's code.
    /// </summary>
    private DebugModeStop OnBrk()
    {
        var sp = CpuSp;
        for (var s = sp + 1; s <= Math.Min(sp + 16, 0xfd); s++)
        {
            var p = _memory.ReadByte(0x100 + s);
            var brk = _memory.ReadWord(0x100 + s + 1) - 2;
            if ((p & 0x10) == 0 || brk < 0 || _memory.ReadByte(brk) != 0x00 || _program.SubroutineAt(brk) is null)
                continue;

            _brk = new BrkStop(brk, s + 2);
            var line = _program.LineAt(brk);
            var where = line is null ? $"{_program.SubroutineAt(brk)!.Name} (${brk:X4})" : $"{line.Subroutine?.Name}, line {line.Line}";
            return DebugModeStop.Exception($"BRK in {where}");
        }
        return DebugModeStop.Continue; // not the program's: let the KERNAL have it (the monitor)
    }

    /// <summary>The program has finished: it's in the library's exit code.</summary>
    private DebugModeStop ProgramEnded()
    {
        _programRunning = false;
        _step = null;
        SyncSystemBreakpoints();

        if (_settings.TerminateAtEnd)
            return DebugModeStop.End("The program has finished.");

        _host.Logger.LogLine("The program has finished.");
        return DebugModeStop.Continue;
    }

    private int CpuSp => _emulator.StackPointer & 0xff;

    private StopPoint CurrentStopPoint()
    {
        var pc = _emulator.Pc;
        return new StopPoint(pc, _program.SubroutineAt(pc), _program.LineAt(pc)?.Line ?? 0, CpuSp);
    }

    /// <summary>
    /// Whether arriving at a line start is the same visit to the line as <paramref name="from"/>: the
    /// same line in the same frame, further on (a line's code can be in more than one run).
    /// </summary>
    private bool SameVisit(StopPoint? from, int pc, LineRange line) =>
        from is not null && from.Subroutine == line.Subroutine && from.Line == line.Line && from.CpuSp == CpuSp && pc > from.Pc;

    private bool StepEnds(StepState step, int pc)
    {
        var sp = CpuSp;
        var from = step.From.CpuSp;

        // back in the caller, in the middle of its line
        if (pc == step.ReturnAddress && sp > from)
            return true;

        var line = _program.LineStartingAt(pc);
        if (line is null || !StopsIn(line))
            return false;

        return step.Kind switch
        {
            DebugModeStep.Into => !SameVisit(step.From, pc, line),
            DebugModeStep.Over => sp >= from && !SameVisit(step.From, pc, line),
            _ => sp > from, // out: anywhere in a caller
        };
    }

    private DebugModeStop BreakpointHit(LineBreakpoint breakpoint, int pc)
    {
        var line = _program.LineStartingAt(pc);
        if (line is not null && SameVisit(_lastStop, pc, line))
            return DebugModeStop.Continue;

        var requested = breakpoint.Requested;
        if (!string.IsNullOrWhiteSpace(requested.Condition))
        {
            try
            {
                if (!Evaluator.Evaluate(requested.Condition, TopScope()).IsTrue(_memory))
                    return DebugModeStop.Continue;
            }
            catch (EvaluationException e)
            {
                return DebugModeStop.Exception($"Breakpoint condition '{requested.Condition}' on line {breakpoint.Line} failed: {e.Message}");
            }
        }

        breakpoint.Hits++;
        if (!string.IsNullOrWhiteSpace(requested.HitCondition) && !HitConditionMet(requested.HitCondition, breakpoint.Hits))
            return DebugModeStop.Continue;

        if (!string.IsNullOrWhiteSpace(requested.LogMessage))
        {
            _host.SendEvent(new OutputEvent(Interpolate(requested.LogMessage) + Environment.NewLine) { Category = OutputEvent.CategoryValue.Console });
            return DebugModeStop.Continue;
        }

        return DebugModeStop.Breakpoint($"Breakpoint on line {breakpoint.Line}", breakpoint.Breakpoint.Id is int id ? [id] : null);
    }

    private static bool HitConditionMet(string condition, int hits)
    {
        condition = condition.Trim();
        var op = condition.StartsWith(">=") ? ">=" : condition.StartsWith('>') ? ">" : condition.StartsWith('%') ? "%" : condition.StartsWith("==") ? "==" : condition.StartsWith('=') ? "=" : "";
        if (!int.TryParse(condition[op.Length..].Trim(), out var n))
            return true;

        return op switch
        {
            ">=" => hits >= n,
            ">" => hits > n,
            "%" => n > 0 && hits % n == 0,
            _ => hits == n,
        };
    }

    /// <summary>A log point's message, with <c>{expression}</c> replaced by its value.</summary>
    private string Interpolate(string message) =>
        LogExpression().Replace(message, m =>
        {
            try
            {
                return ValueFormatter.Format(Evaluator.Evaluate(m.Groups[1].Value, TopScope()), _memory);
            }
            catch (EvaluationException e)
            {
                return $"<{e.Message}>";
            }
        });

    [GeneratedRegex(@"\{([^}]+)\}")]
    private static partial Regex LogExpression();

    /// <summary>Names as seen where the CPU is now.</summary>
    private ScopeContext TopScope() => new(_program, _memory, _program.SubroutineAt(_emulator.Pc)?.Name);

    private byte[]? _frame;

    /// <summary>
    /// Draws the whole screen from VERA as it is now and leaves it in the display, so the window shows it.
    /// Only the display is run, on a copy of the state, so the emulation itself is unchanged.
    /// </summary>
    private void RenderScreen()
    {
        if (_emulator.Headless)
            return;

        _frame ??= new byte[_emulator.DisplayRaw.Length];
        _emulator.RenderAhead(_emulator.RenderAheadCycles(Emulator.DisplayRenderMode.FromState), () => _emulator.DisplayRaw.CopyTo(_frame));
        _frame.CopyTo(_emulator.DisplayRaw);
        _emulator.RenderReady = true;
    }

    #endregion

    #region Execution control

    public bool Step(DebugModeStep step)
    {
        ClearReferences();

        // after a BRK the CPU is in the KERNAL's handler: X16D steps it from there
        if (_brk is not null)
        {
            _brk = null;
            return false;
        }

        if (step == DebugModeStep.Pause)
            return false; // pause the CPU wherever it is

        var pc = _emulator.Pc;
        var line = _program.LineAt(pc);
        if (line is null || !StopsIn(line))
            return false; // not on a line of ours (a prologue, the library, the ROM): X16D steps the CPU

        // the return address, when it's in the middle of a line we stop in (it usually is)
        var frames = CallStack.Walk(_program, _memory, pc, CpuSp, maxFrames: 2);
        var returnAddress = frames.Count > 1 && frames[1].Line is { } caller && StopsIn(caller) ? frames[1].Pc + 3 : -1;

        var addresses = new HashSet<int>(_stepLineStarts);
        if (returnAddress >= 0)
            addresses.Add(returnAddress);

        _step = new StepState(step, CurrentStopPoint(), returnAddress, addresses);
        SyncSystemBreakpoints();
        return true;
    }

    public void Continue()
    {
        _brk = null;
        _step = null;
        SyncSystemBreakpoints();
        ClearReferences();
    }

    #endregion

    #region Breakpoints

    private static bool IsProg8Source(string path) =>
        string.Equals(Path.GetExtension(path), ".p8", StringComparison.OrdinalIgnoreCase);

    public SetBreakpointsResponse? SetBreakpoints(SetBreakpointsArguments arguments)
    {
        var path = arguments.Source?.Path;
        if (path is null || !IsProg8Source(path))
            return null; // not Prog8: X16D's

        var response = new SetBreakpointsResponse();
        var requested = arguments.Breakpoints ?? [];
        var created = new List<LineBreakpoint>();
        var lines = _program.LinesWithCode(path).ToList();

        foreach (var b in requested)
        {
            if (lines.Count == 0)
            {
                response.Breakpoints.Add(new Breakpoint { Verified = false, Line = b.Line, Message = "This file isn't part of the program being debugged." });
                continue;
            }

            // the first line with code from here on
            var line = lines.FirstOrDefault(l => l >= b.Line);
            IReadOnlyList<LineRange> ranges = line == 0 ? [] : _program.RangesForLine(path, line);
            if (ranges.Count == 0)
            {
                response.Breakpoints.Add(new Breakpoint { Verified = false, Line = b.Line, Message = "There's no code here or after it." });
                continue;
            }

            var existing = created.FirstOrDefault(c => c.Line == line);
            if (existing is not null)
            {
                response.Breakpoints.Add(existing.Breakpoint);
                continue;
            }

            var breakpoint = new Breakpoint { Id = _host.NewId(), Verified = true, Line = line, Source = SourceFor(ranges[0].Source) };
            created.Add(new LineBreakpoint(breakpoint, b, path, line, ranges.Select(r => r.Start).ToList()));
            response.Breakpoints.Add(breakpoint);
        }

        lock (_breakpointsBySource)
        {
            _breakpointsBySource[Path.GetFullPath(path)] = created;

            var merged = new Dictionary<int, LineBreakpoint>();
            foreach (var b in _breakpointsBySource.Values.SelectMany(l => l))
                foreach (var address in b.Addresses)
                    merged.TryAdd(address, b);
            _breakpoints = merged;
        }

        SyncSystemBreakpoints();
        return response;
    }

    #endregion

    #region Sources

    /// <summary>A source for a path as the build gives it, or null if it isn't on this machine (eg the library without a library folder).</summary>
    private DapSource? SourceFor(string buildPath)
    {
        if (_program.ResolveSource(buildPath) is not { } path)
            return null;
        return new DapSource
        {
            Name = Path.GetFileName(path),
            Path = path,
            PresentationHint = buildPath.StartsWith("library:", StringComparison.Ordinal) ? DapSource.PresentationHintValue.Deemphasize : DapSource.PresentationHintValue.Normal,
        };
    }

    public SourceResponse? Source(SourceArguments arguments) => null;

    #endregion
}
