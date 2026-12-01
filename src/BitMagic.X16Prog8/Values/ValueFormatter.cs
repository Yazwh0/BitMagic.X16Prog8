using System.Globalization;
using System.Text;
using BitMagic.X16Prog8.Memory;
using BitMagic.X16Prog8.Types;

namespace BitMagic.X16Prog8.Values;

public sealed record ValueChild(string Name, P8Value Value);

/// <summary>Turns values into display text and children, the way a debugger's variables view shows them.</summary>
public static class ValueFormatter
{
    private const int PreviewLength = 80;
    private const int StringLength = 80;

    public static string Format(P8Value value, IMemoryReader memory, bool hex = false) =>
        Format(value, memory, hex, depth: 0);

    private static string Format(P8Value value, IMemoryReader memory, bool hex, int depth)
    {
        var type = value.Type;
        switch (type.Kind)
        {
            case TypeKind.UByte or TypeKind.Byte or TypeKind.UWord or TypeKind.Word or TypeKind.Long:
                return FormatInteger(value, memory, hex);

            case TypeKind.Bool:
                return value.IsTrue(memory) ? "true" : "false";

            case TypeKind.Float:
                return FormatFloat(value.AsDouble(memory));

            case TypeKind.Str:
                return Quote(value.Bytes(memory), value.Encoding);

            case TypeKind.Pointer:
                return FormatPointer(value, memory);

            case TypeKind.Array:
                return depth > 0 ? "{...}" : FormatArray(value, memory, hex);

            case TypeKind.Struct:
                return depth > 0 ? "{...}" : FormatStruct(value, memory, hex);

            default:
                var bytes = value.Bytes(memory);
                var shown = string.Join(" ", bytes.Take(16).Select(b => b.ToString("X2")));
                return $"[{shown}{(bytes.Length > 16 ? " ..." : "")}]";
        }
    }

    private static string FormatInteger(P8Value value, IMemoryReader memory, bool hex)
    {
        var type = value.Type;
        var v = value.AsInteger(memory);
        return hex ? Hex(v, type.Size) : type.IsSigned ? v.ToString(CultureInfo.InvariantCulture) : (v & Mask(type.Size)).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>A float as Prog8 would print it, to the ROM format's precision (about 9 digits).</summary>
    public static string FormatFloat(double v) =>
        double.IsNaN(v) ? "NaN" : v.ToString("G9", CultureInfo.InvariantCulture);

    private static string FormatPointer(P8Value value, IMemoryReader memory)
    {
        var address = (int)(value.AsInteger(memory) & 0xffff);
        var text = $"${address:X4}";
        if (address == 0)
            return text;
        if (value.Type.Element is { Kind: TypeKind.UByte })
            text += " " + ReadString(memory, address, StringLength, value.Encoding);
        return text;
    }

    private static string FormatArray(P8Value value, IMemoryReader memory, bool hex)
    {
        var type = value.Type;
        var sb = new StringBuilder("[");
        for (var i = 0; i < type.Length; i++)
        {
            var part = Format(value.Element(i), memory, hex, 1);
            if (sb.Length + part.Length > PreviewLength)
            {
                sb.Append(i > 0 ? ", ..." : "...");
                break;
            }
            if (i > 0) sb.Append(", ");
            sb.Append(part);
        }
        return sb.Append(']').ToString();
    }

    private static string FormatStruct(P8Value value, IMemoryReader memory, bool hex)
    {
        var sb = new StringBuilder("{");
        var first = true;
        foreach (var f in value.Type.Fields)
        {
            var part = $"{f.Name}={Format(value.Part(f.Type, f.Offset), memory, hex, 1)}";
            if (sb.Length + part.Length > PreviewLength)
            {
                sb.Append(first ? "..." : ", ...");
                break;
            }
            if (!first) sb.Append(", ");
            sb.Append(part);
            first = false;
        }
        return sb.Append('}').ToString();
    }

    /// <summary>A zero terminated string at an address, quoted.</summary>
    public static string ReadString(IMemoryReader memory, int address, int max, StringEncoding encoding = StringEncoding.Petscii)
    {
        var bytes = new List<byte>();
        for (var i = 0; i < max; i++)
        {
            var b = memory.ReadByte(MemoryAddress.Add(address, i));
            if (b == 0)
                return Quote(bytes.ToArray(), encoding);
            bytes.Add(b);
        }
        return Quote(bytes.ToArray(), encoding) + "...";
    }

    /// <summary>String bytes up to the terminator, decoded and quoted.</summary>
    private static string Quote(byte[] bytes, StringEncoding encoding)
    {
        var length = Array.IndexOf(bytes, (byte)0);
        if (length < 0)
            length = bytes.Length;
        var truncated = length > StringLength;
        var text = TextEncoding.Decode(bytes.AsSpan(0, Math.Min(length, StringLength)), encoding);
        return $"\"{text}\"{(truncated ? "..." : "")}";
    }

    private static long Mask(int size) => size >= 8 ? -1L : (1L << (size * 8)) - 1;

    private static string Hex(long v, int size) => "$" + (v & Mask(size)).ToString("X" + Math.Max(2, size * 2), CultureInfo.InvariantCulture);

    // ---- children

    /// <summary>Whether the value expands: structs, arrays, strs, and pointers to something with a size.</summary>
    public static bool HasChildren(P8Value value) => value.Type.Kind switch
    {
        TypeKind.Struct => value.Type.Fields.Count > 0,
        TypeKind.Array => value.Type.Length > 0,
        TypeKind.Str => value.IsLValue && value.Type.Length > 0,
        TypeKind.Pointer => value.Type.Element is { Size: > 0 },
        _ => false,
    };

    /// <summary>How many children <see cref="Children"/> would give: array elements are paged, so this can be large.</summary>
    public static int ChildCount(P8Value value) => value.Type.Kind switch
    {
        TypeKind.Struct => value.Type.Fields.Count,
        TypeKind.Array or TypeKind.Str => value.Type.Length,
        _ => HasChildren(value) ? value.Type.Element is { Kind: TypeKind.Struct } s ? s.Fields.Count : 1 : 0,
    };

    /// <summary>
    /// The children: struct fields, array elements (from <paramref name="start"/>, for paging), a str's
    /// bytes, or for a pointer the fields of the struct it points at, or the one value it points at (<c>^^</c>).
    /// </summary>
    public static IReadOnlyList<ValueChild> Children(P8Value value, IMemoryReader memory, int start = 0, int count = int.MaxValue)
    {
        var type = value.Type;
        switch (type.Kind)
        {
            case TypeKind.Struct:
                return type.Fields.Skip(start).Take(count).Select(f => new ValueChild(f.Name, value.Part(f.Type, f.Offset))).ToList();

            case TypeKind.Array or TypeKind.Str:
            {
                var end = (int)Math.Min((long)start + count, type.Length);
                var list = new List<ValueChild>();
                for (var i = Math.Max(0, start); i < end; i++)
                    list.Add(new ValueChild($"[{i}]", value.Element(i)));
                return list;
            }

            case TypeKind.Pointer:
            {
                if (type.Element is not { Size: > 0 } element)
                    return [];
                var address = (int)(value.AsInteger(memory) & 0xffff);
                if (address == 0)
                    return [];
                var target = P8Value.At(element, address);
                if (element.Kind == TypeKind.Struct)
                    return Children(target, memory, start, count);
                return start == 0 && count > 0 ? [new ValueChild("^^", target)] : [];
            }

            default:
                return [];
        }
    }
}
