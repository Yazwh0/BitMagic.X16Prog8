using System.ComponentModel;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using BitMagic.X16Prog8.Settings;

namespace BitMagic.X16Prog8.SchemaGenerator;

/// <summary>
/// The schema for prog8.bitmagic.json: BitMagic's project schema (debugProject.schema.json) without the
/// settings the Prog8 debugger and the extension look after themselves, with <c>debugMode.settings</c> made
/// from <see cref="Prog8Settings"/>. It's written in the same style as BitMagic's, with the same hints
/// (x-category, x-editor, x-fileFilter), so its settings page can show it.
/// </summary>
public static class ProjectSchema
{
    public const string Package = "BitMagic.X16Prog8.Debugger";

    /// <summary>
    /// BitMagic settings a Prog8 project doesn't use: the debugger loads and runs the program itself, and the
    /// extension builds it.
    /// </summary>
    public static readonly string[] Dropped =
    [
        "source", "directRun", "autobootRun", "autobootFile", "startStepping", "startAddress",
        "files", "compileOptions", "outputFolder", "machine",
    ];

    /// <summary>The settings of BitMagic's debugMode a Prog8 project uses.</summary>
    public static readonly string[] DebugModeKept = ["package", "version", "assembly"];

    public const string DebuggerCategory = "Debugger";

    /// <summary>The order of the settings page's categories: Prog8's first, then the machine's, then which debugger.</summary>
    public static readonly string[] CategoryOrder =
    [
        Prog8Settings.BuildCategory, Prog8Settings.DebuggingCategory, "SD Card", "Startup", "Display and Audio", "Hardware",
        "ROM and Symbols", "Program", DebuggerCategory,
    ];

    public static JsonObject Generate(JsonObject baseSchema)
    {
        var baseProperties = baseSchema["properties"] as JsonObject ?? throw new Exception("BitMagic's schema has no properties.");
        var baseDebugMode = baseProperties["debugMode"]?["properties"] as JsonObject ?? throw new Exception("BitMagic's schema has no debugMode.");

        var debugModeProperties = new JsonObject();
        foreach (var name in DebugModeKept)
        {
            if (baseDebugMode[name]?.DeepClone() is JsonObject p)
            {
                p["x-category"] = DebuggerCategory;
                debugModeProperties[name] = p;
            }
        }

        if (debugModeProperties["package"] is JsonObject package)
            package["examples"] = new JsonArray(Package);

        var settings = SettingsSchema();
        settings["x-flatten"] = true;
        debugModeProperties["settings"] = settings;

        // the settings page shows debugMode's settings, and those in its settings, as if they were at the top
        var debugMode = new JsonObject
        {
            ["description"] = "The Prog8 debugger, and its settings: what to build and how to debug it.",
            ["x-category"] = DebuggerCategory,
            ["x-flatten"] = true,
            ["type"] = "object",
            ["additionalProperties"] = true,
            ["properties"] = debugModeProperties,
            ["required"] = new JsonArray("settings"),
        };

        var properties = new JsonObject { ["debugMode"] = debugMode };
        foreach (var (name, value) in baseProperties)
        {
            if (name == "debugMode" || Dropped.Contains(name))
                continue;
            properties[name] = value?.DeepClone();
        }

        return new JsonObject
        {
            ["$schema"] = baseSchema["$schema"]?.DeepClone() ?? "http://json-schema.org/draft-07/schema#",
            ["title"] = "BitMagic Prog8 project",
            ["description"] = "A Prog8 program for the Commander X16: how to build it, how to debug it, and the machine it runs on. A BitMagic project file, so X16D can run it too.",
            ["type"] = "object",
            ["additionalProperties"] = true,
            ["properties"] = properties,
            ["required"] = new JsonArray("debugMode"),
            ["x-categoryOrder"] = new JsonArray(CategoryOrder.Select(i => (JsonNode?)i).ToArray()),
        };
    }

    /// <summary>The schema for <see cref="Prog8Settings"/>, from its properties and their attributes.</summary>
    public static JsonObject SettingsSchema()
    {
        var defaults = new Prog8Settings();
        var properties = new JsonObject();
        var required = new JsonArray();

        foreach (var info in typeof(Prog8Settings).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!info.CanWrite || info.GetCustomAttribute<SchemaIgnoreAttribute>() != null)
                continue;

            var name = JsonNamingPolicy.CamelCase.ConvertName(info.Name);
            var isRequired = info.GetCustomAttribute<SchemaRequiredAttribute>() != null;
            if (isRequired)
                required.Add(name);

            properties[name] = PropertySchema(info, info.GetValue(defaults), isRequired);
        }

        return new JsonObject
        {
            ["description"] = "What the Prog8 debugger and the extension are told: the program, how to build it and how to debug it.",
            ["type"] = "object",
            ["additionalProperties"] = true,
            ["properties"] = properties,
            ["required"] = required,
        };
    }

    private static JsonObject PropertySchema(PropertyInfo info, object? value, bool isRequired)
    {
        var schema = new JsonObject();

        if (info.GetCustomAttribute<DescriptionAttribute>() is { } description)
            schema["description"] = description.Description;
        if (info.GetCustomAttribute<CategoryAttribute>() is { } category)
            schema["x-category"] = category.Category;

        if (info.GetCustomAttribute<EditorHintAttribute>() is { } hint)
        {
            schema["x-editor"] = hint.Kind.ToString().ToLowerInvariant();
            if (hint.Filter.Length > 0)
                schema["x-fileFilter"] = new JsonArray(hint.Filter.Select(i => (JsonNode?)i).ToArray());
        }

        var type = info.PropertyType;
        JsonNode? defaultValue;

        if (type == typeof(string))
        {
            schema["type"] = "string";
            // null and empty both mean not set
            defaultValue = value as string ?? "";
        }
        else if (type == typeof(bool))
        {
            schema["type"] = "boolean";
            defaultValue = (bool)value!;
        }
        else if (type == typeof(string[]))
        {
            schema["type"] = "array";
            schema["items"] = new JsonObject { ["type"] = "string" };
            defaultValue = new JsonArray(((string[]?)value ?? []).Select(i => (JsonNode?)i).ToArray());
        }
        else
        {
            throw new Exception($"{nameof(Prog8Settings)}.{info.Name}: the schema doesn't know a {type.Name}.");
        }

        // required settings have no default, so the settings page always writes them
        if (!isRequired)
            schema["default"] = defaultValue;

        if (info.GetCustomAttribute<SchemaEnumAttribute>() is { } values)
            schema["enum"] = new JsonArray(values.Values.Select(i => (JsonNode?)i).ToArray());

        return schema;
    }

    public static string ToText(JsonNode schema) =>
        schema.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).Replace("\r\n", "\n") + "\n";

    /// <summary>The repository's folder, found by going up from <paramref name="start"/> to the solution.</summary>
    public static string RepositoryFolder(string? start = null)
    {
        var folder = new DirectoryInfo(start ?? AppContext.BaseDirectory);
        while (folder != null)
        {
            if (File.Exists(Path.Combine(folder.FullName, "BitMagic.X16Prog8.sln")))
                return folder.FullName;
            folder = folder.Parent;
        }
        throw new Exception("Cannot find BitMagic.X16Prog8.sln above the generator.");
    }

    public static string DefaultOutput(string repository) => Path.Combine(repository, "vscode", "prog8Project.schema.json");

    /// <summary>BitMagic's schema, in a BitMagic checkout next to this repository, if there is one.</summary>
    public static string? FindBaseSchema(string repository)
    {
        var file = Path.GetFullPath(Path.Combine(repository, "..", "BitMagic", "BitMagic.VSC", "Bitmagic.VscExtension", "debugProject.schema.json"));
        return File.Exists(file) ? file : null;
    }
}
