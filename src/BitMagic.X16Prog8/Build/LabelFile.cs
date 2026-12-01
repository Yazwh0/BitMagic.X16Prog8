using System.Globalization;

namespace BitMagic.X16Prog8.Build;

/// <summary>
/// The VICE monitor list 64tass writes for Prog8 (<c>.vice-mon-list</c>): labels as
/// <c>al 85f .p8b_main:p8s_start</c> (scopes joined with <c>:</c>, given here joined with <c>.</c>)
/// and the <c>%breakpoint</c>s as <c>break $918</c>. Equates (zero page variables) aren't in it.
/// </summary>
public sealed class LabelFile
{
    public IReadOnlyDictionary<string, int> Labels { get; }
    public IReadOnlyList<int> Breakpoints { get; }

    public LabelFile(IEnumerable<string> lines)
    {
        var labels = new Dictionary<string, int>(StringComparer.Ordinal);
        var breakpoints = new List<int>();
        foreach (var line in lines)
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 3 && parts[0] == "al" && parts[2].StartsWith('.') &&
                int.TryParse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var address))
                labels.TryAdd(parts[2][1..].Replace(':', '.'), address);
            else if (parts.Length == 2 && parts[0] == "break" &&
                int.TryParse(parts[1].TrimStart('$'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
                breakpoints.Add(b);
        }
        Labels = labels;
        Breakpoints = breakpoints;
    }

    public static LabelFile Load(string path) => new(File.ReadLines(path));

    public int? AddressOf(string scopedName) => Labels.TryGetValue(scopedName, out var a) ? a : null;
}
