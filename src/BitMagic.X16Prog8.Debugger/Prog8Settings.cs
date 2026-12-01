using Newtonsoft.Json;

namespace BitMagic.X16Prog8.Debugger;

/// <summary>The <c>settings</c> of the project's <c>debugMode</c>, or what the VS Code extension sends.</summary>
public sealed class Prog8Settings
{
    /// <summary>
    /// The .prg Prog8 built, with its .asm, .vice-mon-list and (from the debugger's build) .p8vars next to
    /// it. Relative to the project's base path.
    /// </summary>
    [JsonProperty("program")]
    public string? Program { get; set; }

    /// <summary>
    /// Load the program at BASIC's READY and RUN it (the default). If false the program is left for
    /// you (or the project) to load, and is debugged once it runs.
    /// </summary>
    [JsonProperty("run")]
    public bool Run { get; set; } = true;

    /// <summary>Stop on <c>main.start</c>'s first line.</summary>
    [JsonProperty("stopOnEntry")]
    public bool StopOnEntry { get; set; }

    /// <summary>
    /// <c>ready</c> (the default): when the program ends, carry on at BASIC's READY.
    /// <c>terminate</c>: end the debug session.
    /// </summary>
    [JsonProperty("onProgramEnd")]
    public string OnProgramEnd { get; set; } = "ready";

    /// <summary>Draw the whole screen when stopping, so output shows straight away rather than when the beam next gets to it.</summary>
    [JsonProperty("renderOnStop")]
    public bool RenderOnStop { get; set; } = true;

    /// <summary>
    /// Where to look for sources the build's paths don't find (eg built on another machine): by relative
    /// path, then by file name. Relative to the project's base path.
    /// </summary>
    [JsonProperty("sourceFolder")]
    public string? SourceFolder { get; set; }

    /// <summary>Where <c>prog8c -libdump</c> wrote the library's sources, to show and step through them.</summary>
    [JsonProperty("libraryFolder")]
    public string? LibraryFolder { get; set; }

    /// <summary>Step into the library's subroutines (needs <see cref="LibraryFolder"/> to show their source). Off by default: they're run through.</summary>
    [JsonProperty("stepIntoLibrary")]
    public bool StepIntoLibrary { get; set; }

    /// <summary>Stop at <c>%breakpoint</c>s in the program (the default).</summary>
    [JsonProperty("breakpointDirectives")]
    public bool BreakpointDirectives { get; set; } = true;

    /// <summary>64tass, to make the listing the debugger needs for a build that hasn't one. Found on the PATH if left out.</summary>
    [JsonProperty("tass64")]
    public string? Tass64 { get; set; }

    internal bool TerminateAtEnd => string.Equals(OnProgramEnd, "terminate", StringComparison.OrdinalIgnoreCase);
}
