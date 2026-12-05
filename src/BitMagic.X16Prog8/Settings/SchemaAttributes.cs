namespace BitMagic.X16Prog8.Settings;

// Hints for the project schema and BitMagic's settings page, read by the schema generator. They're named as
// BitMagic's own (BitMagic.X16Debugger/ProjectSchemaAttributes.cs), which this library doesn't reference.

/// <summary>How a setting is edited.</summary>
public enum EditorKind
{
    /// <summary>A file on the host.</summary>
    File,
    /// <summary>A folder on the host.</summary>
    Folder,
}

/// <summary>Written to the schema as <c>x-editor</c> (and <c>x-fileFilter</c>).</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class EditorHintAttribute(EditorKind kind) : Attribute
{
    public EditorKind Kind => kind;

    /// <summary>File extensions to offer in the file picker, without the dot, eg "p8".</summary>
    public string[] Filter { get; init; } = [];
}

/// <summary>The only values allowed for a string setting, written to the schema as <c>enum</c>.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class SchemaEnumAttribute(params string[] values) : Attribute
{
    public string[] Values => values;
}

/// <summary>The setting must be in a project file.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class SchemaRequiredAttribute : Attribute
{
}

/// <summary>Left out of the schema: set by the extension, not by hand.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class SchemaIgnoreAttribute : Attribute
{
}
