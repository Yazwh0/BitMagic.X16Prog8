using System.Globalization;
using System.Text.RegularExpressions;

namespace BitMagic.X16Prog8.Build;

/// <summary>A <c>; source: file:line   text</c> comment: the Prog8 statement the code after it is for.</summary>
/// <param name="AsmLine">its line in the .asm (1 based)</param>
/// <param name="Source">the file as the compiler wrote it: relative to where it ran, or <c>library:/...</c></param>
public sealed record SourceComment(int AsmLine, string Source, int Line, string Text);

/// <summary>A <c>.proc</c> or <c>.block</c>: a Prog8 block or subroutine, or one of the compiler's own.</summary>
/// <param name="Path">the assembler scope path, eg <c>p8b_main.p8s_start</c></param>
/// <param name="StartLine">the line with the label</param>
/// <param name="EndLine">the <c>.pend</c> or <c>.bend</c></param>
public sealed record AsmScope(string Path, string Label, int StartLine, int EndLine, int Depth, bool IsProc);

/// <summary>A symbol given a value with <c>=</c>: a zero page variable (<c>p8v_x = 53 ; zp word</c>) or a const.</summary>
public sealed record AsmEquate(string Scope, string Name, string Value, string? Comment, int AsmLine)
{
    public string FullName => Scope.Length == 0 ? Name : $"{Scope}.{Name}";
}

/// <summary>A label with data after it: a variable in memory, its size in bytes from its data directives.</summary>
public sealed record AsmData(string Scope, string Name, int Size, int Count, string? Comment, int AsmLine, string? Section)
{
    public string FullName => Scope.Length == 0 ? Name : $"{Scope}.{Name}";
}

/// <summary>A <c>.struct</c>: the fields as the assembler lays them out, with their directives.</summary>
public sealed record AsmStruct(string Name, IReadOnlyList<(string Field, string Directive)> Fields, int AsmLine);

/// <summary>
/// A struct instance, which Prog8 14 lays down together at the end, away from the block or subroutine it's
/// declared in: <c>p8b_main_p8s_start_p8i_n  .fill 5  ; struct p8b_main.p8t_Node</c>, or a <c>.dstruct</c> if
/// it has initial values.
/// </summary>
/// <param name="Block"><c>prog8_struct_instances_bss</c>, or <c>prog8_struct_instances</c> with initial values</param>
/// <param name="Name">the scopes and the variable's name joined with <c>_</c>; one that a pointer was set to has a made up name</param>
/// <param name="Struct">eg <c>p8b_main.p8t_Node</c></param>
public sealed record AsmStructInstance(string Block, string Name, string Struct, int AsmLine)
{
    public string FullName => $"{Block}.{Name}";
}

/// <summary>
/// Reads what a debugger needs from the 64tass assembly Prog8 writes: the source comments, the scope
/// of every line (<c>.proc</c>/<c>.block</c>), which lines are moved into a section (variables), the
/// equates, data labels with their sizes, struct definitions and the RAM bank for <c>-varshigh</c>.
/// </summary>
public sealed partial class AsmFile
{
    public IReadOnlyList<string> Lines { get; }
    public IReadOnlyList<SourceComment> SourceComments { get; }
    public IReadOnlyList<AsmScope> Scopes { get; }
    public IReadOnlyList<AsmEquate> Equates { get; }
    public IReadOnlyList<AsmData> Data { get; }
    public IReadOnlyList<AsmStruct> Structs { get; }
    public IReadOnlyList<AsmStructInstance> StructInstances { get; }
    /// <summary>The bank the variables are in with <c>-varshigh</c>, or null.</summary>
    public int? VarsHighBank { get; }

    private readonly string[] _scopeOf;     // by line index: the scope path
    private readonly string?[] _sectionOf;  // by line index: the section it's in, or null

    [GeneratedRegex(@"^\s*; source: (?<file>.+?):(?<line>\d+)(?:   (?<text>.*))?$")]
    private static partial Regex SourceCommentPattern();

    [GeneratedRegex(@"^(?<label>[A-Za-z_][\w.]*)\s+\.(?<kind>proc|block)\b")]
    private static partial Regex ScopeOpenPattern();

    // not always indented: 14.0's floats has some at the start of the line
    [GeneratedRegex(@"^\s*\.(?<kind>pend|bend|endproc|endblock)\b")]
    private static partial Regex ScopeClosePattern();

    [GeneratedRegex(@"^\s+\.section\s+(?<name>\w+)")]
    private static partial Regex SectionPattern();

    [GeneratedRegex(@"^\s+\.send\b")]
    private static partial Regex SectionEndPattern();

    [GeneratedRegex(@"^\s*(?<name>[A-Za-z_]\w*)\s*:?=\s*(?<value>[^;]*?)\s*(?:;\s*(?<comment>.*))?$")]
    private static partial Regex EquatePattern();

    [GeneratedRegex(@"^(?<name>[A-Za-z_]\w*)(?:\s+\.(?<dir>\w+)(?:\s+(?<args>.*))?|\s*(?:;\s*(?<comment>.*))?)$")]
    private static partial Regex LabelPattern();

    [GeneratedRegex(@"^\s+\.(?<dir>\w+)(?:\s+(?<args>.*))?$")]
    private static partial Regex DirectivePattern();

    [GeneratedRegex(@"^(?<name>[A-Za-z_][\w.]*)\s+\.struct\b")]
    private static partial Regex StructPattern();

    [GeneratedRegex(@"^(?<name>[A-Za-z_]\w*)\s+\.(?:dstruct\s+(?<struct>[\w.]+)|fill\s+\d+\s*;\s*struct\s+(?<struct>[\w.]+))")]
    private static partial Regex StructInstancePattern();

    public AsmFile(IReadOnlyList<string> lines)
    {
        Lines = lines;
        _scopeOf = new string[lines.Count];
        _sectionOf = new string?[lines.Count];

        var comments = new List<SourceComment>();
        var scopes = new List<AsmScope>();
        var equates = new List<AsmEquate>();
        var structs = new List<AsmStruct>();
        var instances = new List<AsmStructInstance>();
        var open = new Stack<(string Label, int Line, bool IsProc)>();
        var sections = new Stack<string>();

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var scope = string.Join('.', open.Reverse().Select(o => o.Label));

            if (ScopeOpenPattern().Match(line) is { Success: true } so)
            {
                // the label itself belongs to the scope it opens
                open.Push((so.Groups["label"].Value, i + 1, so.Groups["kind"].Value == "proc"));
                scope = string.Join('.', open.Reverse().Select(o => o.Label));
            }
            else if (ScopeClosePattern().IsMatch(line) && open.Count > 0)
            {
                var o = open.Pop();
                scopes.Add(new AsmScope(scope, o.Label, o.Line, i + 1, open.Count, o.IsProc));
            }

            if (SectionPattern().Match(line) is { Success: true } sec)
                sections.Push(sec.Groups["name"].Value);

            _scopeOf[i] = scope;
            _sectionOf[i] = sections.Count > 0 ? sections.Peek() : null;

            if (SectionEndPattern().IsMatch(line) && sections.Count > 0)
                sections.Pop();

            if (SourceCommentPattern().Match(line) is { Success: true } sc)
            {
                comments.Add(new SourceComment(i + 1, sc.Groups["file"].Value, int.Parse(sc.Groups["line"].Value, CultureInfo.InvariantCulture), sc.Groups["text"].Value.Trim()));
                continue;
            }

            if (StructPattern().Match(line) is { Success: true } st)
            {
                var fields = new List<(string, string)>();
                var j = i + 1;
                for (; j < lines.Count && !lines[j].TrimStart().StartsWith(".endstruct", StringComparison.Ordinal); j++)
                {
                    if (LabelPattern().Match(lines[j]) is { Success: true } f && f.Groups["dir"].Success)
                        fields.Add((f.Groups["name"].Value, f.Groups["dir"].Value));
                }
                structs.Add(new AsmStruct(st.Groups["name"].Value, fields, i + 1));
                for (var k = i; k <= Math.Min(j, lines.Count - 1); k++)
                {
                    _scopeOf[k] = scope;
                    _sectionOf[k] = _sectionOf[i];
                }
                i = j;
                continue;
            }

            if (scope is ("prog8_struct_instances" or "prog8_struct_instances_bss") && StructInstancePattern().Match(line) is { Success: true } si)
            {
                instances.Add(new AsmStructInstance(scope, si.Groups["name"].Value, si.Groups["struct"].Value, i + 1));
                continue;
            }

            if (!line.TrimStart().StartsWith(';') && EquatePattern().Match(line) is { Success: true } eq && !line.TrimStart().StartsWith('.'))
            {
                var comment = eq.Groups["comment"].Success ? eq.Groups["comment"].Value.Trim() : null;
                equates.Add(new AsmEquate(scope, eq.Groups["name"].Value, eq.Groups["value"].Value.Trim(), comment, i + 1));
            }
        }

        SourceComments = comments;
        Scopes = scopes.OrderBy(s => s.StartLine).ToList();
        Equates = equates;
        Structs = structs;
        StructInstances = instances;
        Data = ReadData();

        // every program has the equate (startup selects that bank); with -varshigh the variables are also
        // placed at $A000 after it
        var bank = equates.FirstOrDefault(e => e.Name == "PROG8_VARSHIGH_RAMBANK");
        var high = bank is not null && lines.Skip(bank.AsmLine).Take(8).Any(l => l.Trim().Replace(" ", "") is "*=$a000" or "*=$A000");
        VarsHighBank = high && TryParseInteger(bank!.Value, out var b) ? (int)b : null;
    }

    public static AsmFile Load(string path) => new(File.ReadAllLines(path));

    /// <summary>The scope path of a line (1 based).</summary>
    public string ScopeOf(int asmLine) => _scopeOf[asmLine - 1];

    /// <summary>The section a line (1 based) is moved into, or null if it stays where it is.</summary>
    public string? SectionOf(int asmLine) => _sectionOf[asmLine - 1];

    /// <summary>Whether a line opens or closes a scope.</summary>
    public bool IsScopeBoundary(int asmLine) =>
        ScopeOpenPattern().IsMatch(Lines[asmLine - 1]) || ScopeClosePattern().IsMatch(Lines[asmLine - 1]);

    // ---- data labels

    private List<AsmData> ReadData()
    {
        var data = new List<AsmData>();
        for (var i = 0; i < Lines.Count; i++)
        {
            if (LabelPattern().Match(Lines[i]) is not { Success: true } m)
                continue;
            var name = m.Groups["name"].Value;
            if (ScopeOpenPattern().IsMatch(Lines[i]) || StructPattern().IsMatch(Lines[i]))
                continue;

            var size = 0;
            var count = 0;
            var any = false;
            string? comment = m.Groups["comment"].Success ? m.Groups["comment"].Value.Trim() : null;

            if (m.Groups["dir"].Success)
            {
                if (!Measure(m.Groups["dir"].Value, m.Groups["args"].Value, ref size, ref count, ref comment))
                    continue;
                any = true;
            }

            // data carries on over the following directive lines
            for (var j = i + 1; j < Lines.Count; j++)
            {
                if (DirectivePattern().Match(Lines[j]) is not { Success: true } d || !Measure(d.Groups["dir"].Value, d.Groups["args"].Value, ref size, ref count, ref comment))
                    break;
                any = true;
            }

            if (any)
                data.Add(new AsmData(_scopeOf[i], name, size, count, comment, i + 1, _sectionOf[i]));
        }
        return data;
    }

    /// <summary>Adds a data directive's size; false if it isn't one that lays down data.</summary>
    private static bool Measure(string directive, string args, ref int size, ref int count, ref string? comment)
    {
        var (items, lineComment) = SplitArguments(args);
        comment ??= lineComment;
        switch (directive)
        {
            case "byte" or "char":
                size += items.Count;
                count += items.Count;
                return true;
            case "word" or "sint" or "addr" or "rta":
                size += items.Count * 2;
                count += items.Count;
                return true;
            case "long" or "lint":
                size += items.Count * 3;
                count += items.Count;
                return true;
            case "dint" or "dword":
                size += items.Count * 4;
                count += items.Count;
                return true;
            case "fill":
                // 12.3 writes ".fill 3", 14.0 ".fill  3 * 1    ; array of 3 byte"
                if (items.Count > 0 && TryEvaluate(items[0], out var n))
                {
                    size += (int)n;
                    count += (int)n;
                    return true;
                }
                return false;
            default:
                return false;
        }
    }

    /// <summary>A directive's arguments split at top level commas, and the comment after them.</summary>
    internal static (List<string> Items, string? Comment) SplitArguments(string args)
    {
        var items = new List<string>();
        var depth = 0;
        var quote = '\0';
        var start = 0;
        for (var i = 0; i < args.Length; i++)
        {
            var c = args[i];
            if (quote != '\0')
            {
                if (c == quote)
                    quote = '\0';
                continue;
            }
            switch (c)
            {
                case '"' or '\'':
                    quote = c;
                    break;
                case '(' or '[':
                    depth++;
                    break;
                case ')' or ']':
                    depth--;
                    break;
                case ',' when depth == 0:
                    items.Add(args[start..i].Trim());
                    start = i + 1;
                    break;
                case ';' when depth == 0:
                    if (args[start..i].Trim() is { Length: > 0 } last)
                        items.Add(last);
                    return (items, args[(i + 1)..].Trim());
            }
        }
        if (args[start..].Trim() is { Length: > 0 } tail)
            items.Add(tail);
        return (items, null);
    }

    // ---- numbers as 64tass writes them

    /// <summary>An integer in 64tass syntax: decimal, <c>$</c> hex, <c>%</c> binary, with an optional sign.</summary>
    public static bool TryParseInteger(string text, out long value)
    {
        value = 0;
        text = text.Trim();
        var negative = false;
        if (text.StartsWith('-'))
        {
            negative = true;
            text = text[1..].Trim();
        }
        else if (text.StartsWith('+'))
            text = text[1..].Trim();

        bool ok;
        if (text.StartsWith('$'))
            ok = long.TryParse(text[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        else if (text.StartsWith('%'))
        {
            ok = text.Length > 1 && text[1..].All(c => c is '0' or '1');
            if (ok)
                value = Convert.ToInt64(text[1..], 2);
        }
        else
            ok = text.Length > 0 && text.All(char.IsDigit) && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

        if (negative)
            value = -value;
        return ok;
    }

    /// <summary>A simple integer expression: numbers in 64tass syntax joined by <c>*</c> and <c>+</c>, eg <c>3 * 2</c>.</summary>
    public static bool TryEvaluate(string text, out long value)
    {
        value = 0;
        foreach (var term in text.Split('+'))
        {
            long product = 1;
            foreach (var factor in term.Split('*'))
            {
                if (!TryParseInteger(factor, out var f))
                    return false;
                product *= f;
            }
            value += product;
        }
        return true;
    }

    /// <summary>A number in 64tass syntax: an integer or a decimal float.</summary>
    public static bool TryParseNumber(string text, out double value, out bool isFloat)
    {
        isFloat = false;
        if (TryParseInteger(text, out var i))
        {
            value = i;
            return true;
        }
        isFloat = true;
        return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}
