namespace BitMagic.X16Prog8.Types;

public enum TypeKind
{
    Bool,
    UByte,
    Byte,
    UWord,
    Word,
    Long,
    Float,
    /// <summary>A zero terminated string, stored in place (a <c>str</c> variable).</summary>
    Str,
    Array,
    /// <summary>A typed pointer, <c>^^type</c>.</summary>
    Pointer,
    Struct,
    /// <summary>Bytes of a type that isn't known; shown as hex.</summary>
    Unknown,
}

/// <summary>A struct field: its name, type and offset (fields are packed in declaration order).</summary>
public sealed record StructField(string Name, P8Type Type, int Offset);

/// <summary>
/// A Prog8 type with its size on the 6502: bool and bytes 1, words and pointers 2, long 4,
/// float 5 (the ROM's format). Arrays have an element type and a length; word arrays may be split
/// into an LSB array followed by an MSB array.
/// </summary>
public sealed class P8Type
{
    public TypeKind Kind { get; }
    /// <summary>The element of an array, or what a pointer points at.</summary>
    public P8Type? Element { get; }
    /// <summary>Array length (elements), or a str's storage length (with its terminator).</summary>
    public int Length { get; }
    /// <summary>A word array stored as an LSB array then an MSB array.</summary>
    public bool Split { get; }
    /// <summary>A struct's name, as Prog8 writes it (eg <c>main.Point</c>).</summary>
    public string? Name { get; }
    private IReadOnlyList<StructField> _fields;
    private readonly int _size;

    private P8Type(TypeKind kind, int size, P8Type? element = null, int length = 0, bool split = false, string? name = null, IReadOnlyList<StructField>? fields = null)
    {
        Kind = kind;
        _size = size;
        Element = element;
        Length = length;
        Split = split;
        Name = name;
        _fields = fields ?? [];
    }

    public static readonly P8Type Bool = new(TypeKind.Bool, 1);
    public static readonly P8Type UByte = new(TypeKind.UByte, 1);
    public static readonly P8Type Byte = new(TypeKind.Byte, 1);
    public static readonly P8Type UWord = new(TypeKind.UWord, 2);
    public static readonly P8Type Word = new(TypeKind.Word, 2);
    public static readonly P8Type Long = new(TypeKind.Long, 4);
    public static readonly P8Type Float = new(TypeKind.Float, 5);

    public static P8Type Str(int length) => new(TypeKind.Str, length, UByte, length);
    public static P8Type ArrayOf(P8Type element, int length, bool split = false) =>
        new(TypeKind.Array, element.Size * length, element, length, split && element.Size == 2);
    public static P8Type PointerTo(P8Type element) => new(TypeKind.Pointer, 2, element);
    public static P8Type Unknown(int size) => new(TypeKind.Unknown, size);

    /// <summary>A struct whose fields are filled in later (structs can point at themselves).</summary>
    public static P8Type Struct(string name) => new(TypeKind.Struct, 0, name: name);

    internal void SetFields(IReadOnlyList<StructField> fields) => _fields = fields;

    public int Size => Kind == TypeKind.Struct ? _fields.Sum(f => f.Type.Size) : _size;

    public IReadOnlyList<StructField> Fields => _fields;

    public StructField? Field(string name) => _fields.FirstOrDefault(f => f.Name == name);

    public bool IsInteger => Kind is TypeKind.UByte or TypeKind.Byte or TypeKind.UWord or TypeKind.Word or TypeKind.Long;
    public bool IsNumeric => IsInteger || Kind is TypeKind.Float or TypeKind.Bool;
    public bool IsSigned => Kind is TypeKind.Byte or TypeKind.Word or TypeKind.Long or TypeKind.Float;
    public bool IsPointer => Kind == TypeKind.Pointer;

    /// <summary>The integer type of a size and signedness: 1, 2 or 4 bytes.</summary>
    public static P8Type Integer(int size, bool signed) => (size, signed) switch
    {
        (1, false) => UByte,
        (1, true) => Byte,
        (2, false) => UWord,
        (2, true) => Word,
        _ => Long,
    };

    /// <summary>A basic type by its Prog8 name, or null.</summary>
    public static P8Type? Basic(string name) => name switch
    {
        "bool" => Bool,
        "ubyte" => UByte,
        "byte" => Byte,
        "uword" => UWord,
        "word" => Word,
        "long" => Long,
        "float" => Float,
        _ => null,
    };

    public string DisplayName => Kind switch
    {
        TypeKind.Bool => "bool",
        TypeKind.UByte => "ubyte",
        TypeKind.Byte => "byte",
        TypeKind.UWord => "uword",
        TypeKind.Word => "word",
        TypeKind.Long => "long",
        TypeKind.Float => "float",
        TypeKind.Str => "str",
        TypeKind.Array => $"{Element!.DisplayName}[{Length}]{(Split ? "" : Element.Size == 2 ? " @nosplit" : "")}",
        TypeKind.Pointer => $"^^{Element!.DisplayName}",
        TypeKind.Struct => Name ?? "struct",
        _ => $"?{_size}",
    };

    public override string ToString() => DisplayName;
}
