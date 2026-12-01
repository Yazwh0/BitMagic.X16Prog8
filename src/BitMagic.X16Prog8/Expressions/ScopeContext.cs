using BitMagic.X16Prog8.Memory;
using BitMagic.X16Prog8.Types;
using BitMagic.X16Prog8.Values;

namespace BitMagic.X16Prog8.Expressions;

/// <summary>
/// Names as Prog8 code in a scope sees them: the subroutine's own, then each enclosing subroutine's and
/// the block's; a name can also be qualified from the top (<c>txt.x</c>, <c>cx16.r0</c>).
/// </summary>
public sealed class ScopeContext(Prog8Program program, IMemoryReader memory, string? scope) : IEvaluationContext
{
    public IMemoryReader Memory { get; } = memory;
    public string? Scope { get; } = scope;

    /// <summary>For a frame from <see cref="CallStack"/>: its subroutine's scope.</summary>
    public ScopeContext(Prog8Program program, IMemoryReader memory, StackFrame frame)
        : this(program, memory, frame.Subroutine?.Name)
    {
    }

    public P8Value? Lookup(string name) => program.Lookup(name, Scope)?.Value;

    public P8Type? NamedType(string name) =>
        program.Structs.Values.FirstOrDefault(s => s.Name == name)
        ?? (Scope is not null ? program.Structs.Values.FirstOrDefault(s => s.Name == $"{Scope.Split('.')[0]}.{name}") : null)
        ?? program.Structs.Values.FirstOrDefault(s => s.Name!.EndsWith("." + name, StringComparison.Ordinal));
}
