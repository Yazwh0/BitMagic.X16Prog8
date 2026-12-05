using System.ComponentModel;

namespace BitMagic.X16Prog8.Settings;

/// <summary>
/// The <c>settings</c> of a project's <c>debugMode</c>: in a prog8.bitmagic.json, or what the VS Code extension
/// sends. The build settings are the extension's; the debugger only uses <see cref="Source"/> and
/// <see cref="OutputFolder"/> to find the .prg when <see cref="Program"/> isn't given. Keys are matched
/// ignoring case, so <c>stopOnEntry</c> sets <see cref="StopOnEntry"/>.
/// </summary>
public sealed class Prog8Settings
{
    public const string BuildCategory = "Build";
    public const string DebuggingCategory = "Debugging";

    [Category(BuildCategory)]
    [Description("The Prog8 file to compile: the main module, with main.start in it. Relative to the project's folder.")]
    [EditorHint(EditorKind.File, Filter = ["p8"])]
    [SchemaRequired]
    public string? Source { get; set; }

    [Category(BuildCategory)]
    [Description("Where the .prg and the rest of the build go. A build folder next to the source if not given.")]
    [EditorHint(EditorKind.Folder)]
    public string? OutputFolder { get; set; }

    [Category(BuildCategory)]
    [Description("Let Prog8 optimise. Off, the build follows the source more closely: optimised code inlines subroutines and loses lines.")]
    public bool Optimise { get; set; }

    [Category(BuildCategory)]
    [Description("Extra arguments for prog8c, eg -D NAME=VALUE.")]
    public string[] CompilerArgs { get; set; } = [];

    [Category(DebuggingCategory)]
    [Description("The .prg to debug, with the .asm, .vice-mon-list and .p8vars the build made next to it. Worked out from the source and output folder if not given.")]
    [EditorHint(EditorKind.File, Filter = ["prg"])]
    public string? Program { get; set; }

    [Category(DebuggingCategory)]
    [Description("Stop on main.start's first line.")]
    public bool StopOnEntry { get; set; }

    [Category(DebuggingCategory)]
    [Description("Load the program at BASIC's READY and RUN it. If off, it's debugged once something else runs it.")]
    public bool Run { get; set; } = true;

    [Category(DebuggingCategory)]
    [Description("What happens when the program ends: carry on at BASIC's READY, or end the debug session.")]
    [SchemaEnum("ready", "terminate")]
    public string OnProgramEnd { get; set; } = "ready";

    [Category(DebuggingCategory)]
    [Description("Draw the whole screen when stopping, so output shows straight away rather than when the beam next gets to it.")]
    public bool RenderOnStop { get; set; } = true;

    [Category(DebuggingCategory)]
    [Description("Step into the Prog8 library's subroutines rather than running through them.")]
    public bool StepIntoLibrary { get; set; }

    [Category(DebuggingCategory)]
    [Description("Stop at %breakpoint in the program.")]
    public bool BreakpointDirectives { get; set; } = true;

    [Category(DebuggingCategory)]
    [Description("Where to find sources the build's paths don't find (a program built elsewhere): by relative path, then by file name.")]
    [EditorHint(EditorKind.Folder)]
    public string? SourceFolder { get; set; }

    /// <summary>Where <c>prog8c -libdump</c> wrote the library's sources, to show and step through them. Set by the extension.</summary>
    [SchemaIgnore]
    public string? LibraryFolder { get; set; }

    /// <summary>64tass, to make the listing the debugger needs for a build that hasn't one. Found on the PATH if left out. Set by the extension.</summary>
    [SchemaIgnore]
    public string? Tass64 { get; set; }

    public bool TerminateAtEnd => string.Equals(OnProgramEnd, "terminate", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The .prg to debug: <see cref="Program"/>, or what building <see cref="Source"/> makes, which is
    /// <c>&lt;stem&gt;.prg</c> in <see cref="OutputFolder"/> (a build folder next to the source if not given).
    /// Null if neither is set. Relative paths stay relative, to the same folder as the settings'.
    /// </summary>
    public string? ProgramFile()
    {
        if (!string.IsNullOrWhiteSpace(Program))
            return Program;

        if (string.IsNullOrWhiteSpace(Source))
            return null;

        var folder = string.IsNullOrWhiteSpace(OutputFolder)
            ? Path.Combine(Path.GetDirectoryName(Source) ?? "", "build")
            : OutputFolder;

        return Path.Combine(folder, Path.GetFileNameWithoutExtension(Source) + ".prg");
    }
}
