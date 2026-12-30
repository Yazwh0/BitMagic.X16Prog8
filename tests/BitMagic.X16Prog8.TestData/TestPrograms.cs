namespace BitMagic.X16Prog8.TestData;

/// <summary>A program to compile: the output folder's name (in out/), the source in tests/programs, and prog8c's options.</summary>
internal sealed record ProgramBuild(string Name, string Source, string Options);

/// <summary>
/// A memory snapshot: run <see cref="Program"/> and save memory the <see cref="Hit"/>th time it
/// reaches the start of the line containing <see cref="LineText"/>.
/// </summary>
internal sealed record SnapshotSpec(string Name, string Program, string LineText, int Hit);

internal static class TestPrograms
{
    public static readonly ProgramBuild[] Builds =
    [
        new("types_noopt", "types.p8", "-noopt"),
        new("types_opt", "types.p8", ""),
        new("calls_noopt", "calls.p8", "-noopt"),
        new("calls_opt", "calls.p8", ""),
        new("calls_high", "calls.p8", "-noopt -varshigh 1"),
        new("flow_noopt", "flow.p8", "-noopt"),
        new("flow_opt", "flow.p8", ""),
        new("structs_noopt", "structs.p8", "-noopt"),
        new("instances_noopt", "instances.p8", "-noopt"),
        new("instances_opt", "instances.p8", ""),
        new("instances_high", "instances.p8", "-noopt -varshigh 1"),
        new("brk_noopt", "brk.p8", "-noopt"),
    ];

    public static readonly SnapshotSpec[] Snapshots =
    [
        new("types_end", "types_noopt", "txt.print(\"done\")", 1),
        new("calls_inner", "calls_noopt", "uword i = x as uword + 100", 1),
        new("calls_high_inner", "calls_high", "uword i = x as uword + 100", 1),
        new("flow_loop3", "flow_noopt", "sum = sum + i", 4),
        new("structs_end", "structs_noopt", "txt.print_ub(gPoint.colour)", 1),
        new("instances_inner", "instances_noopt", "txt.print_ub(deep.id)", 1),
        new("instances_opt_inner", "instances_opt", "txt.print_ub(deep.id)", 1),
        new("instances_high_inner", "instances_high", "txt.print_ub(deep.id)", 1),
    ];
}
