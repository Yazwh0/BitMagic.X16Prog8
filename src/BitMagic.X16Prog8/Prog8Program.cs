using System.Text.RegularExpressions;
using BitMagic.X16Prog8.Build;
using BitMagic.X16Prog8.Memory;
using BitMagic.X16Prog8.Types;
using BitMagic.X16Prog8.Values;

namespace BitMagic.X16Prog8;

/// <summary>Where to find things a build doesn't say: source folders, and the library's sources.</summary>
/// <param name="SourceFolders">more folders to find source files in (by relative path, then by name)</param>
/// <param name="LibraryFolder">where <c>prog8c -libdump</c> wrote the library's sources, for <c>library:/...</c> paths</param>
public sealed record ProgramOptions(IReadOnlyList<string>? SourceFolders = null, string? LibraryFolder = null);

/// <summary>
/// Everything the debugger knows about a compiled Prog8 program, put together from the build's files:
/// the line table (source comments in the .asm, addresses from the listing), subroutines (the .asm's
/// scopes), variables (the vars dump, with addresses from the label file and sizes from the .asm;
/// struct variables, which aren't in the dump, from the .asm), constants and structs.
/// </summary>
public sealed partial class Prog8Program
{
    public IReadOnlyList<BlockInfo> Blocks { get; }
    public IReadOnlyList<SubroutineInfo> Subroutines { get; }
    public IReadOnlyList<LineRange> Lines { get; }
    public IReadOnlyList<VariableInfo> Variables { get; }
    public IReadOnlyDictionary<string, P8Type> Structs { get; }
    /// <summary>The <c>%breakpoint</c> addresses.</summary>
    public IReadOnlyList<int> Breakpoints { get; }
    /// <summary>Where the BASIC stub's SYS goes.</summary>
    public int? EntryPoint { get; }
    /// <summary><c>main.start</c>.</summary>
    public SubroutineInfo? Start { get; }
    public int? VarsHighBank { get; }
    /// <summary>The folder the compiler ran in, which relative source paths are from.</summary>
    public string? CompilerDirectory { get; }

    private readonly LineRange[] _byAddress;          // statement ranges, sorted by start
    private readonly SubroutineInfo[] _subsByStart;
    private readonly Dictionary<string, VariableInfo> _variablesByName;
    private readonly ProgramOptions _options;
    private readonly Dictionary<string, string?> _resolved = new(StringComparer.Ordinal);
    private readonly AsmFile _asm;

    public Prog8Program(AsmFile asm, Listing listing, LabelFile labels, VarsDump vars, ProgramOptions? options = null)
    {
        _asm = asm;
        _options = options ?? new ProgramOptions();
        CompilerDirectory = vars.CompilerDirectory;
        VarsHighBank = asm.VarsHighBank;
        Breakpoints = ReadBreakpoints(asm, listing, labels);
        EntryPoint = labels.AddressOf("prog8_entrypoint");

        // ---- blocks and subroutines
        var blocks = new Dictionary<string, BlockInfo>(StringComparer.Ordinal);
        foreach (var scope in asm.Scopes.Where(s => s.Depth == 0))
            blocks.TryAdd(scope.Label, new BlockInfo(Prog8Name(scope.Label), scope.Label, !scope.Label.StartsWith("p8b_", StringComparison.Ordinal)));
        Blocks = blocks.Values.ToList();

        var subs = new List<SubroutineInfo>();
        foreach (var scope in asm.Scopes.Where(s => s.Depth > 0))
        {
            var blockLabel = scope.Path.Split('.')[0];
            if (!blocks.TryGetValue(blockLabel, out var block))
                continue;
            if (CodeRange(asm, listing, scope, labels) is not var (start, end))
                continue;
            var declaration = DeclarationBefore(asm, scope.StartLine);
            subs.Add(new SubroutineInfo(Prog8Name(scope.Path), scope.Path, block, start, end, declaration?.Source, declaration?.Line ?? 0, declaration?.Text, null));
        }
        _subsByStart = subs.OrderBy(s => s.Start).ThenByDescending(s => s.End).ToArray();

        // ---- lines
        var lines = ReadLines(asm, listing);
        // first statement address of each subroutine
        var firstLines = lines.Where(l => !l.IsEntry && l.Subroutine is not null)
            .GroupBy(l => l.Subroutine!.AsmName)
            .ToDictionary(g => g.Key, g => g.Min(l => l.Start));
        subs = subs.Select(s => s with { FirstLineAddress = firstLines.TryGetValue(s.AsmName, out var f) ? f : null }).ToList();
        _subsByStart = subs.OrderBy(s => s.Start).ThenByDescending(s => s.End).ToArray();
        lines = lines.Select(l => l.Subroutine is null ? l : l with { Subroutine = _subsByStart.First(s => s.AsmName == l.Subroutine.AsmName) }).ToList();
        Subroutines = _subsByStart;
        Lines = lines;
        _byAddress = lines.Where(l => !l.IsEntry).OrderBy(l => l.Start).ToArray();
        Start = Subroutines.FirstOrDefault(s => s.Name == "main.start");

        // ---- structs, then variables and constants
        Structs = ReadStructs(asm);
        var variables = ReadVariables(asm, labels, vars);
        variables.AddRange(ReadStructInstances(asm, labels, variables));
        variables.AddRange(ReadConstants(asm, variables));
        Variables = variables;
        _variablesByName = new Dictionary<string, VariableInfo>(StringComparer.Ordinal);
        foreach (var v in variables)
            _variablesByName.TryAdd(v.QualifiedName, v);
    }

    /// <summary>Loads a build from its files (<see cref="Prog8BuildFiles"/>), making the listing with line numbers first if needed (which needs 64tass).</summary>
    public static Prog8Program Load(string programPath, ProgramOptions? options = null, string? tass64 = null)
    {
        var files = Prog8BuildFiles.For(programPath);
        Prog8Compiler.EnsureLineListing(files, tass64);
        foreach (var path in new[] { files.Asm, files.Labels, files.Vars })
        {
            if (!File.Exists(path))
                throw new BuildException(path.EndsWith(".p8vars", StringComparison.Ordinal)
                    ? $"{path} isn't there: compile with the debugger's build (it saves prog8c's -dumpvars output there)."
                    : $"{path} isn't there: the debugger needs it from the Prog8 build.");
        }
        return new Prog8Program(AsmFile.Load(files.Asm), Listing.Load(files.LineListing), LabelFile.Load(files.Labels), VarsDump.Load(files.Vars), options);
    }

    // ---- names

    [GeneratedRegex(@"^p8[bsvcti]_")]
    private static partial Regex PrefixPattern();

    /// <summary>An assembler name as Prog8 writes it: <c>p8b_main.p8s_start.p8v_x</c> is <c>main.start.x</c>.</summary>
    public static string Prog8Name(string asmName) =>
        string.Join('.', asmName.Split('.').Select(part => PrefixPattern().Replace(part, "")));

    // ---- lookups

    /// <summary>The innermost subroutine whose code holds <paramref name="address"/>.</summary>
    public SubroutineInfo? SubroutineAt(int address)
    {
        SubroutineInfo? best = null;
        foreach (var s in _subsByStart)
        {
            if (s.Start > address)
                break;
            if (s.Contains(address) && (best is null || s.End - s.Start <= best.End - best.Start))
                best = s;
        }
        return best;
    }

    /// <summary>The statement line whose code holds <paramref name="address"/>, or null (prologues, code without lines).</summary>
    public LineRange? LineAt(int address)
    {
        int lo = 0, hi = _byAddress.Length - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            var r = _byAddress[mid];
            if (address < r.Start)
                hi = mid - 1;
            else if (address >= r.End)
                lo = mid + 1;
            else
                return r;
        }
        return null;
    }

    /// <summary>The line starting exactly at <paramref name="address"/>, or null.</summary>
    public LineRange? LineStartingAt(int address) => LineAt(address) is { } l && l.Start == address ? l : null;

    /// <summary>The statement ranges of a line in a local source file.</summary>
    public IReadOnlyList<LineRange> RangesForLine(string localPath, int line) =>
        _byAddress.Where(r => r.Line == line && ResolveSource(r.Source) is { } p && SamePath(p, localPath)).OrderBy(r => r.Start).ToList();

    /// <summary>The lines of a local source file that have code.</summary>
    public IEnumerable<int> LinesWithCode(string localPath) =>
        _byAddress.Where(r => ResolveSource(r.Source) is { } p && SamePath(p, localPath)).Select(r => r.Line).Distinct().Order();

    /// <summary>The source files of the program (not the library), as local paths where they're found.</summary>
    public IEnumerable<string> SourceFiles =>
        Lines.Where(l => !l.IsLibrary).Select(l => l.Source).Distinct().Select(s => ResolveSource(s) ?? s);

    /// <summary>
    /// A source path from the .asm as a local file: as is if it's absolute, otherwise from the compiler's
    /// folder, then the source folders, then by name in the source folders. <c>library:/x</c> is found
    /// in the library folder if there is one. Null if it isn't found.
    /// </summary>
    public string? ResolveSource(string source)
    {
        if (_resolved.TryGetValue(source, out var cached))
            return cached;

        string? found = null;
        if (source.StartsWith("library:", StringComparison.Ordinal))
        {
            // library:/prog8lib/cx16/textio.p8; -libdump writes prog8lib-<version>/cx16/textio.p8
            var relative = source["library:".Length..].TrimStart('/', '\\');
            var withinLibrary = relative.StartsWith("prog8lib/", StringComparison.Ordinal) ? relative["prog8lib/".Length..] : relative;
            if (_options.LibraryFolder is { } lib && Directory.Exists(lib))
            {
                found = Existing(Path.Combine(lib, relative)) ?? Existing(Path.Combine(lib, withinLibrary));
                found ??= Directory.GetDirectories(lib, "prog8lib*")
                    .Select(d => Existing(Path.Combine(d, withinLibrary)))
                    .FirstOrDefault(p => p is not null);
            }
        }
        else if (Path.IsPathRooted(source))
            found = Existing(source);

        if (found is null && !source.StartsWith("library:", StringComparison.Ordinal))
        {
            var folders = new List<string>();
            if (CompilerDirectory is not null)
                folders.Add(CompilerDirectory);
            folders.AddRange(_options.SourceFolders ?? []);
            found = folders.Select(f => Existing(Path.Combine(f, source))).FirstOrDefault(p => p is not null);
            found ??= (_options.SourceFolders ?? []).Select(f => FindByName(f, Path.GetFileName(source))).FirstOrDefault(p => p is not null);
        }

        _resolved[source] = found;
        return found;
    }

    private static string? Existing(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            return File.Exists(full) ? full : null;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string? FindByName(string folder, string name)
    {
        if (!Directory.Exists(folder))
            return null;
        try
        {
            return Directory.EnumerateFiles(folder, name, SearchOption.AllDirectories).FirstOrDefault();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).Replace('\\', '/'), Path.GetFullPath(b).Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>A variable or constant by its qualified name (<c>main.start.x</c>, <c>cx16.r0</c>).</summary>
    public VariableInfo? Variable(string qualifiedName) => _variablesByName.GetValueOrDefault(qualifiedName);

    /// <summary>
    /// A name as code in <paramref name="scope"/> (a subroutine or block name) would see it: in the scope,
    /// then each enclosing one; a dotted name can also be qualified from the top (<c>txt.x</c>).
    /// </summary>
    public VariableInfo? Lookup(string name, string? scope)
    {
        if (scope is not null)
        {
            var s = scope;
            while (true)
            {
                if (Variable($"{s}.{name}") is { } v)
                    return v;
                var dot = s.LastIndexOf('.');
                if (dot < 0)
                    break;
                s = s[..dot];
            }
        }
        return name.Contains('.') ? Variable(name) : null;
    }

    /// <summary>The variables declared directly in a scope (a subroutine or block).</summary>
    public IEnumerable<VariableInfo> VariablesIn(string scope) => Variables.Where(v => v.Scope == scope);

    /// <summary>The program's block level variables (not the library's).</summary>
    public IEnumerable<VariableInfo> Globals =>
        Variables.Where(v => !v.IsLibrary && Blocks.Any(b => b.Name == v.Scope));

    // ---- reading the build

    /// <summary>
    /// The <c>%breakpoint</c>s: <c>_prog8_breakpoint_N</c> labels in the .asm, at their addresses in the
    /// listing. The label file only has them when the label before isn't one of the compiler's own (they're
    /// 64tass local labels), so it's only used as well, not instead.
    /// </summary>
    private static IReadOnlyList<int> ReadBreakpoints(AsmFile asm, Listing listing, LabelFile labels)
    {
        var found = new SortedSet<int>(labels.Breakpoints);
        for (var line = 1; line <= asm.Lines.Count; line++)
        {
            if (asm.Lines[line - 1].StartsWith("_prog8_breakpoint_", StringComparison.Ordinal) && listing.At(line) is { } l)
                found.Add(l.Address);
        }
        return found.ToList();
    }

    /// <summary>A scope's code: from its label to the end of the bytes laid down in it outside sections.</summary>
    private static (int Start, int End)? CodeRange(AsmFile asm, Listing listing, AsmScope scope, LabelFile labels)
    {
        int? start = labels.AddressOf(scope.Path) ?? listing.At(scope.StartLine)?.Address;
        int? end = null;
        for (var line = scope.StartLine; line <= scope.EndLine; line++)
        {
            if (asm.SectionOf(line) is not null || listing.At(line) is not { } l)
                continue;
            start ??= l.Address;
            var e = l.Address + l.Bytes;
            if (end is null || e > end)
                end = e;
        }
        return start is int s && end is int en && en > s ? (s, en) : null;
    }

    /// <summary>The <c>sub</c> comment just before a scope's label: where it's declared.</summary>
    private static SourceComment? DeclarationBefore(AsmFile asm, int scopeLine)
    {
        for (var line = scopeLine - 1; line >= 1 && line >= scopeLine - 4; line--)
        {
            var text = asm.Lines[line - 1].Trim();
            if (text.Length == 0)
                continue;
            var comment = asm.SourceComments.FirstOrDefault(c => c.AsmLine == line);
            return comment is not null && IsDeclaration(comment.Text) ? comment : null;
        }
        return null;
    }

    private static bool IsDeclaration(string text) =>
        Regex.IsMatch(text, @"^(inline\s+)?(sub|asmsub|extsub)\b");

    private List<LineRange> ReadLines(AsmFile asm, Listing listing)
    {
        var result = new List<LineRange>();
        var comments = asm.SourceComments;
        for (var k = 0; k < comments.Count; k++)
        {
            var c = comments[k];
            if (asm.SectionOf(c.AsmLine) is not null)
                continue;
            // block variables' initial values are set by the compiler's setup before main.start's first
            // line; those aren't lines a breakpoint or step should stop on
            if (asm.ScopeOf(c.AsmLine).EndsWith(".prog8_init_vars", StringComparison.Ordinal))
                continue;

            var stop = k + 1 < comments.Count ? comments[k + 1].AsmLine : asm.Lines.Count + 1;
            var isEntry = IsDeclaration(c.Text);
            int? runStart = null, runEnd = null;
            SubroutineInfo? runSub = null;

            for (var line = c.AsmLine + 1; line < stop; line++)
            {
                var text = asm.Lines[line - 1];
                // a statement's code ends at a scope boundary or the variables after a subroutine's code;
                // a declaration's carries on into the scope it opens (the prologue)
                if (text.StartsWith("; variables", StringComparison.Ordinal))
                    break;
                if (asm.IsScopeBoundary(line) && !(isEntry && line == c.AsmLine + 1 + CountBlank(asm, c.AsmLine + 1)))
                    break;
                if (asm.SectionOf(line) is not null || listing.At(line) is not { Bytes: > 0, IsData: false } l)
                    continue;

                if (runEnd == l.Address)
                {
                    runEnd = l.Address + l.Bytes;
                    continue;
                }
                if (runStart is int rs)
                    result.Add(new LineRange(c.Source, c.Line, rs, runEnd!.Value, runSub, isEntry, c.Text));
                runStart = l.Address;
                runEnd = l.Address + l.Bytes;
                runSub = SubroutineAt(l.Address);
            }
            if (runStart is int s)
                result.Add(new LineRange(c.Source, c.Line, s, runEnd!.Value, runSub, isEntry, c.Text));
        }
        return result;
    }

    private static int CountBlank(AsmFile asm, int from)
    {
        var n = 0;
        while (from + n <= asm.Lines.Count && asm.Lines[from + n - 1].Trim().Length == 0)
            n++;
        return n;
    }

    // ---- structs

    private Dictionary<string, P8Type> ReadStructs(AsmFile asm)
    {
        var structs = new Dictionary<string, P8Type>(StringComparer.Ordinal);
        foreach (var s in asm.Structs)
            structs[s.Name] = P8Type.Struct(Prog8Name(s.Name));

        foreach (var s in asm.Structs)
        {
            var type = structs[s.Name];
            var declared = DeclaredFields(asm, s, structs);
            var fields = new List<StructField>();
            var offset = 0;
            for (var i = 0; i < s.Fields.Count; i++)
            {
                var name = Prog8Name(s.Fields[i].Field);
                var fieldType = declared?.GetValueOrDefault(name) ?? DirectiveType(s.Fields[i].Directive);
                fields.Add(new StructField(name, fieldType, offset));
                offset += fieldType.Size;
            }
            type.SetFields(fields);
        }
        return structs;
    }

    /// <summary>The field types from the struct's declaration in the source, which says more than the .asm's directives (bool, float).</summary>
    private Dictionary<string, P8Type>? DeclaredFields(AsmFile asm, AsmStruct s, Dictionary<string, P8Type> structs)
    {
        var shortName = Prog8Name(s.Name).Split('.')[^1];
        var blockScope = s.Name[..Math.Max(0, s.Name.LastIndexOf('.'))];
        var comment = asm.SourceComments.FirstOrDefault(c =>
            Regex.IsMatch(c.Text, $@"^struct\s+{Regex.Escape(shortName)}\b") && asm.ScopeOf(c.AsmLine).StartsWith(blockScope, StringComparison.Ordinal));
        if (comment is null || ResolveSource(comment.Source) is not { } path)
            return null;

        var lines = File.ReadAllLines(path);
        var fields = new Dictionary<string, P8Type>(StringComparer.Ordinal);
        for (var i = comment.Line; i < lines.Length; i++)
        {
            var text = lines[i];
            var semicolon = text.IndexOf(';');
            if (semicolon >= 0)
                text = text[..semicolon];
            text = text.Trim();
            if (text.StartsWith('}'))
                break;
            if (text.Length == 0 || text.EndsWith('{'))
                continue;
            var m = Regex.Match(text, @"^(?<type>\^\^\s*[\w.]+|[\w.]+)(?:\s*\[(?<len>\d+)\])?\s+(?<names>[\w\s,]+)$");
            if (!m.Success)
                continue;
            var elementType = ParseTypeName(m.Groups["type"].Value.Replace(" ", ""), structs, blockScope);
            if (elementType is null)
                return null;
            var type = m.Groups["len"].Success ? P8Type.ArrayOf(elementType, int.Parse(m.Groups["len"].Value), split: false) : elementType;
            foreach (var name in m.Groups["names"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                fields[name] = type;
        }
        return fields;
    }

    private static P8Type DirectiveType(string directive) => directive switch
    {
        "char" => P8Type.Byte,
        "word" or "addr" => P8Type.UWord,
        "sint" => P8Type.Word,
        "dint" => P8Type.Long,
        "dword" => P8Type.Long,
        _ => P8Type.UByte,
    };

    /// <summary>A type name as in source or the dump: <c>ubyte</c>, <c>^^ubyte</c>, <c>^^Point</c>, <c>^^p8b_main.p8t_Point</c>.</summary>
    private static P8Type? ParseTypeName(string name, IReadOnlyDictionary<string, P8Type> structs, string? blockScope = null)
    {
        if (name.StartsWith("^^", StringComparison.Ordinal))
            return ParseTypeName(name[2..], structs, blockScope) is { } target ? P8Type.PointerTo(target) : P8Type.PointerTo(P8Type.UByte);
        if (P8Type.Basic(name) is { } basic)
            return basic;
        if (name == "str")
            return P8Type.UByte;
        if (structs.TryGetValue(name, out var s))
            return s;
        // a struct by its Prog8 name, qualified or within the block
        return structs.Values.FirstOrDefault(t => t.Name == name)
            ?? (blockScope is not null ? structs.Values.FirstOrDefault(t => t.Name == $"{Prog8Name(blockScope)}.{name}") : null)
            ?? structs.Values.FirstOrDefault(t => t.Name!.EndsWith("." + name, StringComparison.Ordinal));
    }

    // ---- variables

    private List<VariableInfo> ReadVariables(AsmFile asm, LabelFile labels, VarsDump vars)
    {
        var dataByName = new Dictionary<string, AsmData>(StringComparer.Ordinal);
        foreach (var d in asm.Data)
            dataByName.TryAdd(d.FullName, d);

        // a split array with initial values is laid down as ".byte <name_words" from "name_words := a, b, c"
        var wordLists = asm.Equates
            .Where(e => e.Name.EndsWith("_words", StringComparison.Ordinal))
            .GroupBy(e => e.FullName)
            .ToDictionary(g => g.Key, g => AsmFile.SplitArguments(g.First().Value).Items.Count, StringComparer.Ordinal);

        var result = new List<VariableInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var v in vars.Variables)
        {
            var dot = v.AsmName.LastIndexOf('.');
            if (dot < 0)
                continue; // the compiler's own (P8ZP_SCRATCH_REG) and the bare aliases of cx16.r0 and so on
            var last = v.AsmName[(dot + 1)..];
            if (last.StartsWith("prog8_", StringComparison.Ordinal) || last.StartsWith("p8_", StringComparison.Ordinal))
                continue;
            if (!seen.Add(v.AsmName))
                continue;

            var scope = Prog8Name(v.AsmName[..dot]);
            var name = Prog8Name(last);
            var isLibrary = !v.AsmName.StartsWith("p8b_", StringComparison.Ordinal);

            var typeText = v.Type;
            var split = typeText.EndsWith("(split)", StringComparison.Ordinal);
            if (split)
                typeText = typeText[..^"(split)".Length].Trim();
            typeText = typeText.Replace("@nosplit", "").Trim();
            var isArray = typeText.EndsWith("[]", StringComparison.Ordinal);
            if (isArray)
                typeText = typeText[..^2];

            // the address and the data that says how big it is
            var dataName = split ? v.AsmName + "_lsb" : v.AsmName;
            dataByName.TryGetValue(dataName, out var data);
            int? address = v.Address ?? labels.AddressOf(dataName);
            if (address is null)
                continue;

            P8Type type;
            if (typeText == "str")
                type = P8Type.Str(data?.Size ?? 1);
            else
            {
                var element = ParseTypeName(typeText, Structs) ?? P8Type.Unknown(1);
                if (isArray)
                {
                    var length = data is null ? 1
                        : split ? wordLists.TryGetValue(v.AsmName + "_words", out var listed) ? listed : data.Size
                        : Math.Max(1, data.Size / Math.Max(1, element.Size));
                    type = P8Type.ArrayOf(element, length, split);
                }
                else
                    type = element;
            }

            var encoding = StringEncoding.Petscii;
            if (data?.Comment is { } comment && comment.IndexOf(':') is var colon and > 0 && TextEncoding.Parse(comment[..colon]) is { } e)
                encoding = e;

            var isZeroPage = v.Section == DumpSection.ZeroPage;
            var a = address.Value;
            if (v.Section == DumpSection.Static)
                a = InVarsHighBank(a);

            result.Add(new VariableInfo(name, scope, v.AsmName, type, a, null, isLibrary, isZeroPage, encoding));
        }
        return result;
    }

    /// <summary>A variable's address, in the <c>-varshigh</c> bank if that's where it is.</summary>
    private int InVarsHighBank(int address) =>
        VarsHighBank is int bank && address is >= 0xa000 and < 0xc000 ? MemoryAddress.Banked(bank, address) : address;

    /// <summary>What Prog8 calls an instance that only a pointer was set to (<c>^^Node p = ^^Node : [1, 2]</c>), after its block: the struct, two hashes and where it is.</summary>
    [GeneratedRegex(@"^\w+_[0-9a-f]+_[0-9a-f]+_\d+_\d+$")]
    private static partial Regex UnnamedInstancePattern();

    /// <summary>
    /// Struct variables (<c>Node n</c>, new in Prog8 14). They aren't in the vars dump, and the .asm has them all
    /// in one place, named after their scope: <c>p8b_main_p8s_start_p8i_n</c> is <c>main.start.n</c>. Without
    /// Prog8's prefixes (<c>%option no_symbol_prefixing</c>) that's <c>lib_go_n</c>, so the scope is the longest
    /// one it can be.
    /// </summary>
    private List<VariableInfo> ReadStructInstances(AsmFile asm, LabelFile labels, List<VariableInfo> variables)
    {
        var known = variables.Select(v => v.QualifiedName).ToHashSet(StringComparer.Ordinal);
        var scopes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var s in asm.Scopes)
            scopes.TryAdd(s.Path.Replace('.', '_'), s.Path);

        var result = new List<VariableInfo>();
        foreach (var instance in asm.StructInstances)
        {
            string? scope = null;
            var end = instance.Name.Length;
            while (scope is null && end > 0 && (end = instance.Name.LastIndexOf('_', end - 1)) > 0)
                scopes.TryGetValue(instance.Name[..end], out scope);
            if (scope is null)
                continue;

            var last = instance.Name[(end + 1)..];
            var isPrefixed = scope.StartsWith("p8b_", StringComparison.Ordinal);
            if (isPrefixed ? !last.StartsWith("p8i_", StringComparison.Ordinal) : UnnamedInstancePattern().IsMatch(last))
                continue;
            if (!Structs.TryGetValue(instance.Struct, out var type) || labels.AddressOf(instance.FullName) is not int address)
                continue;

            var variable = new VariableInfo(Prog8Name(last), Prog8Name(scope), instance.FullName, type, InVarsHighBank(address), null, !isPrefixed, false);
            if (known.Add(variable.QualifiedName))
                result.Add(variable);
        }
        return result;
    }

    // ---- constants

    [GeneratedRegex(@"^(?:const\s+)?(?<type>\^\^[\w.]+|[\w.]+)(?:\[\d*\])?(?:\s+@\w+)*\s+(?<name>\w+)\s*=")]
    private static partial Regex DeclarationPattern();

    private IEnumerable<VariableInfo> ReadConstants(AsmFile asm, List<VariableInfo> variables)
    {
        var known = variables.Select(v => v.QualifiedName).ToHashSet(StringComparer.Ordinal);

        // declarations from the source comments, by scope and name, for the constants' types
        var declared = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var c in asm.SourceComments)
        {
            if (DeclarationPattern().Match(c.Text) is { Success: true } m)
                declared.TryAdd($"{Prog8Name(asm.ScopeOf(c.AsmLine))}.{m.Groups["name"].Value}", m.Groups["type"].Value);
        }

        foreach (var eq in asm.Equates)
        {
            if (!eq.Name.StartsWith("p8c_", StringComparison.Ordinal) || eq.Scope.Length == 0)
                continue;
            var scope = Prog8Name(eq.Scope);
            var name = eq.Name[4..];
            if (!known.Add($"{scope}.{name}"))
                continue;
            if (!AsmFile.TryParseNumber(eq.Value, out var number, out var isFloat))
                continue;

            var type = declared.TryGetValue($"{scope}.{name}", out var typeName) ? ParseTypeName(typeName, Structs) : null;
            type ??= isFloat ? P8Type.Float : SmallestType((long)number);
            var value = type.Kind == TypeKind.Float ? P8Value.Float(number) : P8Value.Integer(type, (long)number);
            yield return new VariableInfo(name, scope, eq.FullName, type, null, value, !eq.Scope.StartsWith("p8b_", StringComparison.Ordinal), false);
        }
    }

    private static P8Type SmallestType(long v) => v switch
    {
        >= 0 and <= 255 => P8Type.UByte,
        >= -128 and < 0 => P8Type.Byte,
        >= 0 and <= 65535 => P8Type.UWord,
        >= -32768 and < 0 => P8Type.Word,
        _ => P8Type.Long,
    };
}
