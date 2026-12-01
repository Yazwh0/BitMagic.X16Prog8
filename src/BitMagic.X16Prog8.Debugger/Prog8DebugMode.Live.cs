using BitMagic.X16Prog8.Values;
using Newtonsoft.Json.Linq;

namespace BitMagic.X16Prog8.Debugger;

// The x16Mode request, for the extension's live view: where the program is and its block variables, read
// straight from memory while it runs, so values can be a line out of step with each other.
public sealed partial class Prog8DebugMode
{
    public JToken? CustomRequest(string command, JObject? arguments) => command switch
    {
        "live" => Live(arguments?.Value<int?>("maxVariables") ?? 200),
        _ => null,
    };

    private JObject Live(int maxVariables)
    {
        var pc = _emulator.Pc;
        var sub = _program.SubroutineAt(pc);
        var line = _program.LineAt(pc);

        var result = new JObject
        {
            ["running"] = _programRunning,
            ["subroutine"] = sub?.Name,
            ["pc"] = pc,
        };

        if (_programRunning && line is { IsLibrary: false } && _program.ResolveSource(line.Source) is { } source)
        {
            result["source"] = source;
            result["sourceLine"] = line.Line;
        }

        var globals = new JArray();
        foreach (var g in _program.Globals.Where(g => !g.IsConstant).OrderBy(g => g.QualifiedName, StringComparer.Ordinal).Take(maxVariables))
        {
            string value;
            try
            {
                value = ValueFormatter.Format(g.Value, _memory);
            }
            catch (Exception e)
            {
                value = $"<{e.Message}>";
            }
            globals.Add(new JObject { ["name"] = g.QualifiedName, ["value"] = value, ["type"] = g.Type.DisplayName });
        }
        result["globals"] = globals;
        return result;
    }
}
