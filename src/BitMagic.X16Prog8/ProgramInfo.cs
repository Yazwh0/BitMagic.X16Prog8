using BitMagic.X16Prog8.Types;
using BitMagic.X16Prog8.Values;

namespace BitMagic.X16Prog8;

/// <summary>A Prog8 block (<c>main { }</c>), or one of the library's.</summary>
/// <param name="Name">as Prog8 names it, eg <c>main</c> or <c>txt</c></param>
/// <param name="AsmName">the assembler scope, eg <c>p8b_main</c></param>
/// <param name="IsLibrary">from the compiler's library (or its own internals), not the program</param>
public sealed record BlockInfo(string Name, string AsmName, bool IsLibrary);

/// <summary>
/// A subroutine: its code from <see cref="Start"/> to <see cref="End"/> (exclusive). Nested
/// subroutines are inside their parent's range; <see cref="ProgramInfo.SubroutineAt"/> gives the innermost.
/// </summary>
/// <param name="Name">qualified as Prog8 would write it, eg <c>main.outer.middle</c></param>
/// <param name="AsmName">the assembler scope, eg <c>p8b_main.p8s_outer.p8s_middle</c></param>
/// <param name="Source">where it's declared, as the .asm gives it, or null</param>
/// <param name="FirstLineAddress">the start of its first statement, after the prologue that stores register parameters; null if it has no statement lines (eg an asmsub)</param>
public sealed record SubroutineInfo(
    string Name,
    string AsmName,
    BlockInfo Block,
    int Start,
    int End,
    string? Source,
    int Line,
    string? Declaration,
    int? FirstLineAddress)
{
    /// <summary>The name without its block and parents.</summary>
    public string ShortName => Name[(Name.LastIndexOf('.') + 1)..];
    public bool IsLibrary => Block.IsLibrary;
    public bool Contains(int address) => address >= Start && address < End;
    public override string ToString() => Name;
}

/// <summary>
/// The code for a Prog8 line: one run of addresses from <see cref="Start"/> to <see cref="End"/>
/// (exclusive). A line can have several (loops, <c>when</c> branches placed elsewhere).
/// </summary>
/// <param name="Source">the file as the .asm gives it (relative to where the compiler ran, or <c>library:/...</c>)</param>
/// <param name="IsEntry">a subroutine's declaration line: its range is the prologue (storing register parameters), not a statement</param>
public sealed record LineRange(string Source, int Line, int Start, int End, SubroutineInfo? Subroutine, bool IsEntry, string Text)
{
    public bool IsLibrary => Source.StartsWith("library:", StringComparison.Ordinal);
}

/// <summary>
/// A variable or constant. Every Prog8 variable has one fixed address (subroutines aren't
/// re-entrant), so there's no frame to find it in. Constants have a value and no address.
/// </summary>
/// <param name="Name">its own name, eg <c>lWord</c></param>
/// <param name="Scope">the block or subroutine it's in, eg <c>main.start</c></param>
/// <param name="AsmName">eg <c>p8b_main.p8s_start.p8v_lWord</c></param>
/// <param name="Address">a <see cref="Memory.MemoryAddress"/>, or null for a constant</param>
public sealed record VariableInfo(
    string Name,
    string Scope,
    string AsmName,
    P8Type Type,
    int? Address,
    P8Value? Constant,
    bool IsLibrary,
    bool IsZeroPage,
    StringEncoding Encoding = StringEncoding.Petscii)
{
    public string QualifiedName => $"{Scope}.{Name}";
    public bool IsConstant => Constant is not null;

    /// <summary>The variable as a value: in memory, or the constant's value.</summary>
    public P8Value Value => Constant ?? P8Value.At(Type, Address!.Value, Encoding);

    public override string ToString() => QualifiedName;
}
