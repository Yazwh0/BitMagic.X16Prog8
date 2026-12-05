// Writes vscode/prog8Project.schema.json, the schema for prog8.bitmagic.json, from BitMagic's project schema
// and Prog8Settings. Run it after changing Prog8Settings or updating BitMagic:
//
//   dotnet run --project tools/BitMagic.X16Prog8.SchemaGenerator [-- --base <debugProject.schema.json>] [--output <file>] [--check]
//
// --check writes nothing and fails if the schema there is out of date.
using System.Text.Json.Nodes;
using BitMagic.X16Prog8.SchemaGenerator;

string? basePath = null, output = null;
var check = false;

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--base" when i + 1 < args.Length: basePath = args[++i]; break;
        case "--output" when i + 1 < args.Length: output = args[++i]; break;
        case "--check": check = true; break;
        default:
            Console.Error.WriteLine($"Unknown argument '{args[i]}'. Use --base <file>, --output <file> or --check.");
            return 1;
    }
}

var repository = ProjectSchema.RepositoryFolder();
basePath ??= ProjectSchema.FindBaseSchema(repository);
if (basePath == null)
{
    Console.Error.WriteLine("BitMagic's debugProject.schema.json isn't in ../BitMagic: give it with --base.");
    return 1;
}

output = Path.GetFullPath(output ?? ProjectSchema.DefaultOutput(repository));

var baseSchema = JsonNode.Parse(File.ReadAllText(basePath)) as JsonObject ?? throw new Exception($"'{basePath}' isn't a JSON object.");
var text = ProjectSchema.ToText(ProjectSchema.Generate(baseSchema));

if (check)
{
    var current = File.Exists(output) ? File.ReadAllText(output).Replace("\r\n", "\n") : "";
    if (current == text)
    {
        Console.WriteLine($"{output} is up to date.");
        return 0;
    }
    Console.Error.WriteLine($"{output} is out of date: run the schema generator.");
    return 1;
}

File.WriteAllText(output, text);
Console.WriteLine($"Wrote {output} (from {basePath}).");
return 0;
