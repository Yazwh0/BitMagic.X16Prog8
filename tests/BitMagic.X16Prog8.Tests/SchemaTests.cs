using System.Text.Json.Nodes;
using BitMagic.X16Prog8.SchemaGenerator;
using BitMagic.X16Prog8.Settings;
using Newtonsoft.Json.Linq;

namespace BitMagic.X16Prog8.Tests;

[TestClass]
public sealed class SchemaTests
{
    private static JsonObject BaseSchema() => new()
    {
        ["$schema"] = "http://json-schema.org/draft-07/schema#",
        ["title"] = "BitMagic debug project",
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["source"] = new JsonObject { ["type"] = "string" },
            ["files"] = new JsonObject { ["type"] = "array" },
            ["sdCardFiles"] = new JsonObject { ["type"] = "array", ["x-category"] = "SD Card" },
            ["memoryFillValue"] = new JsonObject { ["type"] = "integer", ["default"] = 0 },
            ["debugMode"] = new JsonObject
            {
                ["type"] = new JsonArray("object", "null"),
                ["properties"] = new JsonObject
                {
                    ["package"] = new JsonObject { ["type"] = new JsonArray("string", "null") },
                    ["assembly"] = new JsonObject { ["type"] = "string" },
                    ["type"] = new JsonObject { ["type"] = new JsonArray("string", "null") },
                    ["settings"] = new JsonObject { ["type"] = new JsonArray("object", "null") },
                },
            },
        },
    };

    private static JsonObject Settings(JsonObject schema) => (JsonObject)schema["properties"]!["debugMode"]!["properties"]!["settings"]!;

    [TestMethod]
    public void SettingsBitMagicLooksAfterAreKept()
    {
        var properties = (JsonObject)ProjectSchema.Generate(BaseSchema())["properties"]!;

        Assert.IsTrue(properties.ContainsKey("sdCardFiles"));
        Assert.IsTrue(properties.ContainsKey("memoryFillValue"));
        Assert.AreEqual("SD Card", (string?)properties["sdCardFiles"]!["x-category"]);
    }

    [TestMethod]
    public void SettingsProg8LooksAfterAreDropped()
    {
        var properties = (JsonObject)ProjectSchema.Generate(BaseSchema())["properties"]!;

        Assert.IsFalse(properties.ContainsKey("source"));
        Assert.IsFalse(properties.ContainsKey("files"));

        var debugMode = (JsonObject)properties["debugMode"]!["properties"]!;
        Assert.IsTrue(debugMode.ContainsKey("package"));
        Assert.IsTrue(debugMode.ContainsKey("assembly"));
        Assert.IsFalse(debugMode.ContainsKey("type"));
    }

    [TestMethod]
    public void DebugModeAndSourceAreRequired()
    {
        var schema = ProjectSchema.Generate(BaseSchema());

        CollectionAssert.AreEqual(new[] { "debugMode" }, ((JsonArray)schema["required"]!).Select(i => (string?)i).ToArray());
        CollectionAssert.AreEqual(new[] { "settings" }, ((JsonArray)schema["properties"]!["debugMode"]!["required"]!).Select(i => (string?)i).ToArray());
        CollectionAssert.AreEqual(new[] { "source" }, ((JsonArray)Settings(schema)["required"]!).Select(i => (string?)i).ToArray());
        Assert.IsFalse(((JsonObject)Settings(schema)["properties"]!["source"]!).ContainsKey("default"));
    }

    /// <summary>The settings page shows the Prog8 settings at the top, in their own categories, Prog8's first.</summary>
    [TestMethod]
    public void TheSettingsPageShowsProg8sSettingsFirst()
    {
        var schema = ProjectSchema.Generate(BaseSchema());
        var debugMode = schema["properties"]!["debugMode"]!;

        Assert.IsTrue((bool)debugMode["x-flatten"]!);
        Assert.IsTrue((bool)Settings(schema)["x-flatten"]!);
        Assert.AreEqual(ProjectSchema.DebuggerCategory, (string?)debugMode["properties"]!["package"]!["x-category"]);
        Assert.AreEqual(Prog8Settings.BuildCategory, (string?)schema["x-categoryOrder"]![0]);
    }

    [TestMethod]
    public void SettingsHaveTheirHints()
    {
        var properties = (JsonObject)Settings(ProjectSchema.Generate(BaseSchema()))["properties"]!;

        var source = properties["source"]!;
        Assert.AreEqual("file", (string?)source["x-editor"]);
        Assert.AreEqual("p8", (string?)source["x-fileFilter"]![0]);
        Assert.AreEqual(Prog8Settings.BuildCategory, (string?)source["x-category"]);

        CollectionAssert.AreEqual(new[] { "ready", "terminate" }, ((JsonArray)properties["onProgramEnd"]!["enum"]!).Select(i => (string?)i).ToArray());
        Assert.IsFalse(properties.ContainsKey("tass64"));
        Assert.IsFalse(properties.ContainsKey("libraryFolder"));
        Assert.IsFalse(properties.ContainsKey("terminateAtEnd"));
    }

    /// <summary>The schema's defaults are what the debugger uses when a setting is left out.</summary>
    [TestMethod]
    public void DefaultsAreTheDebuggers()
    {
        var properties = (JsonObject)ProjectSchema.SettingsSchema()["properties"]!;
        var defaults = new JObject();
        foreach (var (name, value) in properties)
        {
            if (value!["default"] is { } d)
                defaults[name] = JToken.Parse(d.ToJsonString());
        }

        var read = defaults.ToObject<Prog8Settings>()!;
        var expected = new Prog8Settings();
        Assert.AreEqual(expected.Run, read.Run);
        Assert.AreEqual(expected.RenderOnStop, read.RenderOnStop);
        Assert.AreEqual(expected.BreakpointDirectives, read.BreakpointDirectives);
        Assert.AreEqual(expected.OnProgramEnd, read.OnProgramEnd);
        Assert.IsTrue((bool)properties["run"]!["default"]!);
        Assert.IsFalse((bool)properties["optimise"]!["default"]!);
    }

    /// <summary>Settings are read ignoring case, as X16D gives them to the debugger.</summary>
    [TestMethod]
    public void SettingsAreReadByTheirSchemaNames()
    {
        var settings = JObject.Parse("""{ "source": "main.p8", "stopOnEntry": true, "onProgramEnd": "terminate", "compilerArgs": ["-D", "X=1"] }""").ToObject<Prog8Settings>()!;

        Assert.AreEqual("main.p8", settings.Source);
        Assert.IsTrue(settings.StopOnEntry);
        Assert.IsTrue(settings.TerminateAtEnd);
        CollectionAssert.AreEqual(new[] { "-D", "X=1" }, settings.CompilerArgs);
    }

    [TestMethod]
    public void ProgramIsWorkedOutFromTheSource()
    {
        Assert.AreEqual(Path.Combine("build", "main.prg"), new Prog8Settings { Source = "main.p8" }.ProgramFile());
        Assert.AreEqual(Path.Combine("src", "build", "game.prg"), new Prog8Settings { Source = "src/game.p8" }.ProgramFile());
        Assert.AreEqual(Path.Combine("out", "game.prg"), new Prog8Settings { Source = "src/game.p8", OutputFolder = "out" }.ProgramFile());
        Assert.AreEqual("x.prg", new Prog8Settings { Source = "main.p8", Program = "x.prg" }.ProgramFile());
        Assert.IsNull(new Prog8Settings().ProgramFile());
    }

    /// <summary>vscode/prog8Project.schema.json is what the generator makes now. Needs BitMagic checked out next to this repository.</summary>
    [TestMethod]
    public void SchemaIsUpToDate()
    {
        var repository = ProjectSchema.RepositoryFolder();
        var basePath = ProjectSchema.FindBaseSchema(repository);
        if (basePath == null)
            Assert.Inconclusive("No BitMagic checkout next to this repository.");

        var expected = ProjectSchema.ToText(ProjectSchema.Generate((JsonObject)JsonNode.Parse(File.ReadAllText(basePath))!));
        var actual = File.ReadAllText(ProjectSchema.DefaultOutput(repository)).Replace("\r\n", "\n");

        Assert.AreEqual(expected, actual, "vscode/prog8Project.schema.json is out of date: run dotnet run --project tools/BitMagic.X16Prog8.SchemaGenerator");
    }
}
