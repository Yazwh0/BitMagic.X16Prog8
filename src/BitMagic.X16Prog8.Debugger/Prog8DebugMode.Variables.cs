using System.Globalization;
using BitMagic.X16Prog8.Expressions;
using BitMagic.X16Prog8.Memory;
using BitMagic.X16Prog8.Types;
using BitMagic.X16Prog8.Values;
using Microsoft.VisualStudio.Shared.VSCodeDebugProtocol;
using Microsoft.VisualStudio.Shared.VSCodeDebugProtocol.Messages;
using DapFrame = Microsoft.VisualStudio.Shared.VSCodeDebugProtocol.Messages.StackFrame;
using P8Frame = BitMagic.X16Prog8.StackFrame;

namespace BitMagic.X16Prog8.Debugger;

// The call stack, scopes, variables, watches and hovers. References (frame and variable ids) last until
// the program next runs.
public sealed partial class Prog8DebugMode
{
    private readonly object _referencesLock = new();
    private readonly Dictionary<int, P8Frame> _frames = [];
    private readonly Dictionary<int, VariableList> _lists = [];

    /// <summary>The rows behind a variables reference, worked out when they're asked for.</summary>
    private sealed class VariableList(ScopeContext scope, Func<VariablesArguments, IEnumerable<Row>> rows)
    {
        public ScopeContext Scope { get; } = scope;
        public Func<VariablesArguments, IEnumerable<Row>> Rows { get; } = rows;
        /// <summary>The values shown, by name, for SetVariable.</summary>
        public Dictionary<string, P8Value> Shown { get; } = [];
    }

    /// <summary>One row: a value, or text instead (registers).</summary>
    private sealed record Row(string Name, P8Value? Value, string? EvaluateName, string? Text = null, string? Type = null);

    private void ClearReferences()
    {
        lock (_referencesLock)
        {
            _frames.Clear();
            _lists.Clear();
        }
    }

    private int AddList(VariableList list)
    {
        var id = _host.NewId();
        _lists[id] = list;
        return id;
    }

    #region Stack

    /// <summary>The call stack from where the CPU is, or from the BRK the program stopped on.</summary>
    private IReadOnlyList<P8Frame> WalkStack() =>
        _brk is { } brk ? CallStack.Walk(_program, _memory, brk.Address, brk.CpuSp) : CallStack.Walk(_program, _memory, _emulator.Pc, CpuSp);

    public StackTraceResponse? StackTrace(StackTraceArguments arguments)
    {
        if (!_programRunning)
            return null;

        var frames = WalkStack();
        if (!frames.Any(f => f.IsSource))
            return null; // nothing of the program's: X16D's own CPU stack

        lock (_referencesLock)
        {
            var all = new List<DapFrame>();
            foreach (var frame in frames)
            {
                var id = _host.NewId();
                _frames[id] = frame;
                all.Add(MakeFrame(id, frame));
            }

            var start = arguments.StartFrame ?? 0;
            var levels = arguments.Levels is > 0 ? arguments.Levels.Value : int.MaxValue;
            var response = new StackTraceResponse { TotalFrames = all.Count };
            response.StackFrames.AddRange(all.Skip(start).Take(levels));
            return response;
        }
    }

    private DapFrame MakeFrame(int id, P8Frame frame)
    {
        var reference = $"0x{frame.Pc:X6}";
        if (frame.Line is { } line && SourceFor(line.Source) is { } source)
        {
            return new DapFrame(id, frame.Subroutine?.Name ?? "?", line.Line, 1)
            {
                Source = source,
                InstructionPointerReference = reference,
                PresentationHint = line.IsLibrary ? DapFrame.PresentationHintValue.Subtle : DapFrame.PresentationHintValue.Normal,
            };
        }

        // the library without its source, a prologue, the ROM: no source, but the disassembly works
        var name = frame.Subroutine is { } s ? $"{s.Name} +${frame.Pc - s.Start:X}"
            : frame.Pc == _program.EntryPoint || (_program.EntryPoint is int e && frame.Pc > e && frame.Pc < e + 0x40) ? "(entry point)"
            : $"${frame.Pc:X4}";

        return new DapFrame(id, name, 0, 0)
        {
            InstructionPointerReference = reference,
            PresentationHint = DapFrame.PresentationHintValue.Subtle,
        };
    }

    /// <summary>A frame by id, or the top frame if no frame is given.</summary>
    private P8Frame? Frame(int? frameId)
    {
        lock (_referencesLock)
        {
            if (frameId is int id && _frames.TryGetValue(id, out var frame))
                return frame;
        }
        return frameId is null ? WalkStack().FirstOrDefault() : null;
    }

    #endregion

    #region Scopes and variables

    public ScopesResponse? Scopes(ScopesArguments arguments)
    {
        P8Frame? frame;
        lock (_referencesLock)
        {
            if (!_frames.TryGetValue(arguments.FrameId, out frame))
                return null;
        }

        var scope = new ScopeContext(_program, _memory, frame);
        var response = new ScopesResponse();

        lock (_referencesLock)
        {
            if (frame.Subroutine is { } sub)
            {
                // the subroutine's own, then those of the subroutines it's nested in
                var locals = new List<VariableInfo>();
                for (var s = sub.Name; s.Contains('.'); s = s[..s.LastIndexOf('.')])
                {
                    if (_program.Blocks.Any(b => b.Name == s))
                        break;
                    locals.AddRange(_program.VariablesIn(s).Where(v => !locals.Any(l => l.Name == v.Name)));
                }
                response.Scopes.Add(new Scope("Locals", AddList(new VariableList(scope, _ => Variables(locals))), false)
                {
                    PresentationHint = Scope.PresentationHintValue.Locals,
                });

                var block = sub.Block;
                var blockVariables = _program.VariablesIn(block.Name).OrderBy(v => v.IsConstant).ThenBy(v => v.Name, StringComparer.Ordinal).ToList();
                response.Scopes.Add(new Scope($"Block {block.Name}", AddList(new VariableList(scope, _ => Variables(blockVariables))), false));
            }

            var others = _program.Blocks.Where(b => !b.IsLibrary && b.Name != frame.Subroutine?.Block.Name).ToList();
            if (others.Count > 0)
                response.Scopes.Add(new Scope("Other blocks", AddList(new VariableList(scope, _ => OtherBlocks(others))), false));

            response.Scopes.Add(new Scope("Registers", AddList(new VariableList(scope, _ => Registers(frame))), true)
            {
                PresentationHint = Scope.PresentationHintValue.Registers,
            });
        }

        return response;
    }

    private static IEnumerable<Row> Variables(IEnumerable<VariableInfo> variables) =>
        variables.Select(v => new Row(v.Name, v.Value, v.QualifiedName));

    /// <summary>The other blocks' variables, qualified.</summary>
    private IEnumerable<Row> OtherBlocks(IEnumerable<BlockInfo> blocks) =>
        blocks.SelectMany(b => _program.VariablesIn(b.Name).OrderBy(v => v.IsConstant).ThenBy(v => v.Name, StringComparer.Ordinal))
            .Select(v => new Row(v.QualifiedName, v.Value, v.QualifiedName));

    private IEnumerable<Row> Registers(P8Frame frame)
    {
        static Row Hex(string name, int value, int digits) =>
            new(name, null, null, $"${value.ToString("X" + digits, CultureInfo.InvariantCulture)}");

        var top = frame.Pc == _emulator.Pc || _brk is { } brk && frame.Pc == brk.Address;
        yield return Hex("PC", frame.Pc, 4);
        if (top)
        {
            yield return Hex("A", _emulator.A, 2);
            yield return Hex("X", _emulator.X, 2);
            yield return Hex("Y", _emulator.Y, 2);
        }
        yield return Hex("SP", frame.CpuStackPointer, 2);
        if (top)
            yield return Hex("RAM bank", _emulator.Memory[0], 2);

        // the cx16 virtual registers, as words
        for (var r = 0; r < 16; r++)
        {
            var v = _program.Variable($"cx16.r{r}");
            if (v is not null)
                yield return new Row($"r{r}", v.Value, $"cx16.r{r}");
        }
    }

    public VariablesResponse? Variables(VariablesArguments arguments)
    {
        lock (_referencesLock)
        {
            if (!_lists.TryGetValue(arguments.VariablesReference, out var list))
                return null;

            var hex = arguments.Format?.Hex == true;
            var response = new VariablesResponse();
            foreach (var row in list.Rows(arguments))
                response.Variables.Add(MakeVariable(row, list, hex));
            return response;
        }
    }

    private Variable MakeVariable(Row row, VariableList list, bool hex)
    {
        if (row.Value is not { } value)
            return new Variable(row.Name, row.Text ?? "", 0) { Type = row.Type, EvaluateName = row.EvaluateName };

        list.Shown[row.Name] = value;

        string display;
        try
        {
            display = ValueFormatter.Format(value, _memory, hex);
        }
        catch (Exception e)
        {
            display = $"<{e.Message}>";
        }

        var variable = new Variable(row.Name, display, 0)
        {
            Type = value.Type.DisplayName,
            EvaluateName = row.EvaluateName,
            MemoryReference = value.Address is int a ? MemoryReference(a) : null,
        };
        if (value.Address is null && row.EvaluateName is not null)
            variable.PresentationHint = new VariablePresentationHint { Attributes = VariablePresentationHint.AttributesValue.ReadOnly | VariablePresentationHint.AttributesValue.Constant };

        if (ValueFormatter.HasChildren(value))
        {
            variable.VariablesReference = AddList(new VariableList(list.Scope, args => Children(value, row.EvaluateName, args)));
            if (value.Type.Kind is TypeKind.Array or TypeKind.Str)
                variable.IndexedVariables = value.Type.Length;
            else
                variable.NamedVariables = ValueFormatter.ChildCount(value);
        }

        return variable;
    }

    /// <summary>A memory reference as X16D takes them: the address, with a RAM bank above the 16 bits.</summary>
    private static string MemoryReference(int address) =>
        MemoryAddress.BankOf(address) is int bank ? $"0x{(bank << 16) | (address & 0xffff):X6}" : $"0x{address & 0xffff:X4}";

    private IEnumerable<Row> Children(P8Value value, string? evaluateName, VariablesArguments arguments)
    {
        var start = arguments.Start ?? 0;
        var count = arguments.Count is > 0 ? arguments.Count.Value : int.MaxValue;
        var parent = evaluateName is null ? null : Wrap(evaluateName);

        foreach (var child in ValueFormatter.Children(value, _memory, start, count))
        {
            string? childName = parent is null ? null : child.Name switch
            {
                "^^" => $"{parent}^^",
                ['[', ..] => $"{parent}{child.Name}",
                _ => $"{parent}.{child.Name}", // a struct field, or through a pointer to one
            };
            yield return new Row(child.Name, child.Value, childName);
        }
    }

    /// <summary>An expression in brackets, unless it's a simple name or path that doesn't need them.</summary>
    private static string Wrap(string expression) =>
        expression.All(c => char.IsLetterOrDigit(c) || c is '_' or '.' or '[' or ']' or '^') ? expression : $"({expression})";

    public SetVariableResponse? SetVariable(SetVariableArguments arguments)
    {
        VariableList? list;
        P8Value? target;
        lock (_referencesLock)
        {
            if (!_lists.TryGetValue(arguments.VariablesReference, out list))
                return null;

            // shown already, or (if the client didn't ask for the list first) worked out now
            if (!list.Shown.TryGetValue(arguments.Name, out target))
                target = list.Rows(new VariablesArguments { VariablesReference = arguments.VariablesReference }).FirstOrDefault(r => r.Name == arguments.Name)?.Value;
        }

        if (target is null)
            throw new ProtocolException($"'{arguments.Name}' can't be changed.");

        try
        {
            Evaluator.Assign(target, Evaluator.Evaluate(arguments.Value, list.Scope), _memory);
        }
        catch (EvaluationException e)
        {
            throw new ProtocolException(e.Message);
        }

        return new SetVariableResponse { Value = ValueFormatter.Format(target, _memory, arguments.Format?.Hex == true) };
    }

    #endregion

    #region Evaluate

    public EvaluateResponse? Evaluate(EvaluateArguments arguments)
    {
        if (!_programRunning)
            return null;

        var text = arguments.Expression?.Trim() ?? "";
        if (text.Length == 0)
            return null;

        var frame = Frame(arguments.FrameId);
        var scope = frame is null ? new ScopeContext(_program, _memory, (string?)null) : new ScopeContext(_program, _memory, frame);
        try
        {
            var value = Evaluator.Evaluate(text, scope);
            lock (_referencesLock)
            {
                var list = new VariableList(scope, _ => []);
                var variable = MakeVariable(new Row(text, value, text), list, arguments.Format?.Hex == true);
                return new EvaluateResponse(variable.Value, variable.VariablesReference)
                {
                    Type = variable.Type,
                    IndexedVariables = variable.IndexedVariables,
                    NamedVariables = variable.NamedVariables,
                    MemoryReference = variable.MemoryReference,
                };
            }
        }
        catch (EvaluationException) when (arguments.Context is EvaluateArguments.ContextValue.Hover or EvaluateArguments.ContextValue.Repl)
        {
            return null; // not Prog8 (or not here): let X16D try
        }
        catch (EvaluationException e)
        {
            throw new ProtocolException(e.Message);
        }
    }

    #endregion
}
