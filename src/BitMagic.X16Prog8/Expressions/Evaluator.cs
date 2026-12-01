using BitMagic.X16Prog8.Memory;
using BitMagic.X16Prog8.Types;
using BitMagic.X16Prog8.Values;

namespace BitMagic.X16Prog8.Expressions;

/// <summary>What an expression's names mean and where memory is.</summary>
public interface IEvaluationContext
{
    IMemoryReader Memory { get; }
    /// <summary>A variable or constant by name (maybe qualified), or null.</summary>
    P8Value? Lookup(string name);
    /// <summary>A struct by name, for casts to pointers.</summary>
    P8Type? NamedType(string name);
}

/// <summary>
/// Evaluates Prog8 expressions with Prog8's rules: no promotion, so the result of arithmetic has the
/// larger of its operands' types and wraps as the 6502 would; a number written in the expression takes
/// the type of what it's used with (or the smallest that holds it); comparisons and logic give bools.
/// </summary>
public static class Evaluator
{
    public static P8Value Evaluate(string text, IEvaluationContext context) =>
        Evaluate(Parser.Parse(text), context);

    public static P8Value Evaluate(Expr expr, IEvaluationContext context)
    {
        var m = context.Memory;
        switch (expr)
        {
            case NumberExpr n:
                return n.IsFloat ? P8Value.Float(n.Float) : P8Value.Integer(SmallestType(n.Integer), n.Integer);

            case BoolExpr b:
                return P8Value.Boolean(b.Value);

            case NameExpr name:
                return Name(name, context);

            case FieldExpr f:
                return Field(Evaluate(f.Target, context), f.Field, m);

            case IndexExpr index:
                return Index(Evaluate(index.Target, context), Evaluate(index.Index, context), m);

            case DerefExpr d:
                return Dereference(Evaluate(d.Target, context), m);

            case UnaryExpr u:
                return Unary(u.Op, u.Operand, context);

            case CastExpr c:
                return Convert(Evaluate(c.Operand, context), TypeNamed(c.TypeName, context), m);

            case CallExpr call:
                return Call(call, context);

            case BinaryExpr b:
                if (b.Op is "and" or "or")
                {
                    var left = Evaluate(b.Left, context).IsTrue(m);
                    return P8Value.Boolean(b.Op == "and" ? left && Evaluate(b.Right, context).IsTrue(m) : left || Evaluate(b.Right, context).IsTrue(m));
                }
                if (b.Op == "xor")
                    return P8Value.Boolean(Evaluate(b.Left, context).IsTrue(m) ^ Evaluate(b.Right, context).IsTrue(m));
                return Binary(b, context);

            default:
                throw new EvaluationException("Can't evaluate that.");
        }
    }

    // ---- names and access

    /// <summary>The longest leading part of a dotted name that's a variable; the rest are struct fields.</summary>
    private static P8Value Name(NameExpr name, IEvaluationContext context)
    {
        for (var take = name.Parts.Count; take >= 1; take--)
        {
            if (context.Lookup(string.Join('.', name.Parts.Take(take))) is not { } value)
                continue;
            foreach (var field in name.Parts.Skip(take))
                value = Field(value, field, context.Memory);
            return value;
        }
        throw new EvaluationException($"'{name}' isn't known here.");
    }

    private static P8Value Field(P8Value target, string field, IMemoryReader m)
    {
        // a pointer to a struct is dereferenced by '.', as in Prog8
        if (target.Type.IsPointer && target.Type.Element is { Kind: TypeKind.Struct })
            target = Dereference(target, m);
        if (target.Type.Kind != TypeKind.Struct)
            throw new EvaluationException($"'.{field}' needs a struct, not '{target.Type.DisplayName}'.");
        var f = target.Type.Field(field) ?? throw new EvaluationException($"'{target.Type.DisplayName}' has no field '{field}'.");
        return target.Part(f.Type, f.Offset);
    }

    private static P8Value Index(P8Value target, P8Value index, IMemoryReader m)
    {
        if (!index.Type.IsInteger)
            throw new EvaluationException("An index has to be an integer.");
        var i = index.AsInteger(m);
        switch (target.Type.Kind)
        {
            case TypeKind.Array or TypeKind.Str:
                if (i < 0 || i >= target.Type.Length)
                    throw new EvaluationException($"Index {i} is outside {target.Type.DisplayName}.");
                return target.Element((int)i);
            case TypeKind.Pointer:
                var element = target.Type.Element!;
                return P8Value.At(element, (int)((target.AsInteger(m) + i * element.Size) & 0xffff));
            case TypeKind.UWord:
                // an untyped pointer: indexing reads bytes
                return P8Value.At(P8Type.UByte, (int)((target.AsInteger(m) + i) & 0xffff));
            default:
                throw new EvaluationException($"'[]' needs an array or pointer, not '{target.Type.DisplayName}'.");
        }
    }

    private static P8Value Dereference(P8Value value, IMemoryReader m)
    {
        if (!value.Type.IsPointer)
            throw new EvaluationException($"'^^' needs a pointer, not '{value.Type.DisplayName}'.");
        return P8Value.At(value.Type.Element!, (int)(value.AsInteger(m) & 0xffff));
    }

    private static P8Type TypeNamed(string name, IEvaluationContext context)
    {
        if (name.StartsWith("^^", StringComparison.Ordinal))
            return P8Type.PointerTo(TypeNamed(name[2..], context));
        return P8Type.Basic(name) ?? context.NamedType(name) ?? throw new EvaluationException($"Unknown type '{name}'.");
    }

    // ---- assignment

    /// <summary>Writes <paramref name="value"/>, converted to the target's type, into the target.</summary>
    public static void Assign(P8Value target, P8Value value, IMemoryWriter memory)
    {
        if (!target.IsLValue)
            throw new EvaluationException("That can't be assigned to.");
        if (target.Type.Kind is TypeKind.Array or TypeKind.Struct)
            throw new EvaluationException($"A whole {target.Type.DisplayName} can't be assigned to.");
        if (target.Type.Kind == TypeKind.Str)
            throw new EvaluationException("A str can't be assigned to here; change its characters.");
        target.Write(memory, Convert(value, target.Type, memory).Bytes(memory));
    }

    // ---- conversions

    public static P8Value Convert(P8Value value, P8Type target, IMemoryReader m)
    {
        var source = value.Type;
        if (!(source.IsNumeric || source.IsPointer))
        {
            // the address of a str or array, as Prog8 gives it when one is used as a value
            if (source.Kind is TypeKind.Str or TypeKind.Array && value.Address is int a && (target.IsPointer || target.Kind == TypeKind.UWord))
                return P8Value.Integer(target, a & 0xffff);
            throw new EvaluationException($"Can't convert '{source.DisplayName}' to '{target.DisplayName}'.");
        }

        return target.Kind switch
        {
            TypeKind.Float => P8Value.Float(value.AsDouble(m)),
            TypeKind.Bool => P8Value.Boolean(value.IsTrue(m)),
            TypeKind.UByte or TypeKind.Byte or TypeKind.UWord or TypeKind.Word or TypeKind.Long or TypeKind.Pointer =>
                P8Value.Integer(target, source.Kind == TypeKind.Float ? (long)value.AsDouble(m) : value.AsInteger(m)),
            _ => throw new EvaluationException($"Can't convert '{source.DisplayName}' to '{target.DisplayName}'."),
        };
    }

    /// <summary>The smallest type that holds a number written in an expression.</summary>
    private static P8Type SmallestType(long v) => v switch
    {
        >= 0 and <= 255 => P8Type.UByte,
        >= -128 and < 0 => P8Type.Byte,
        >= 0 and <= 65535 => P8Type.UWord,
        >= -32768 and < 0 => P8Type.Word,
        _ => P8Type.Long,
    };

    /// <summary>An integer value converted to <paramref name="type"/>'s size and signedness.</summary>
    private static long Fit(long v, P8Type type)
    {
        var bits = type.Size * 8;
        if (bits >= 64)
            return v;
        var mask = (1L << bits) - 1;
        v &= mask;
        if (type.IsSigned && (v & (1L << (bits - 1))) != 0)
            v |= ~mask;
        return v;
    }

    private static bool Fits(long v, P8Type type) => Fit(v, type) == v;

    /// <summary>The type an operand is used as in arithmetic: bools as ubytes, pointers as uwords.</summary>
    private static P8Type Arithmetic(P8Type t) => t.Kind switch
    {
        TypeKind.Bool => P8Type.UByte,
        TypeKind.Pointer => P8Type.UWord,
        _ => t,
    };

    /// <summary>The type two operands are worked out in: float if either is, otherwise the larger (signed if either is, at the same size).</summary>
    private static P8Type Common(P8Type a, P8Type b)
    {
        a = Arithmetic(a);
        b = Arithmetic(b);
        if (a.Kind == TypeKind.Float || b.Kind == TypeKind.Float)
            return P8Type.Float;
        if (a.Size != b.Size)
            return a.Size > b.Size ? a : b;
        return P8Type.Integer(a.Size, a.IsSigned || b.IsSigned);
    }

    // ---- operators

    private static P8Value Unary(string op, Expr operandExpr, IEvaluationContext context)
    {
        var m = context.Memory;
        if (op == "&")
        {
            var target = Evaluate(operandExpr, context);
            if (target.Address is not int address)
                throw new EvaluationException("'&' needs something in memory.");
            return P8Value.Integer(P8Type.UWord, address & 0xffff);
        }

        // a negative number written in the expression keeps its value
        if (op == "-" && operandExpr is NumberExpr n)
            return Evaluate(n.IsFloat ? n with { Float = -n.Float } : new NumberExpr(-n.Integer, -n.Integer, false), context);

        var operand = Evaluate(operandExpr, context);
        if (op == "not")
            return P8Value.Boolean(!operand.IsTrue(m));

        var type = Arithmetic(operand.Type);
        if (!type.IsNumeric)
            throw new EvaluationException($"'{op}' needs a number, not '{operand.Type.DisplayName}'.");

        if (type.Kind == TypeKind.Float)
        {
            if (op == "~")
                throw new EvaluationException("'~' needs an integer.");
            var d = operand.AsDouble(m);
            return P8Value.Float(op == "-" ? -d : d);
        }

        var v = Fit(operand.AsInteger(m), type);
        return P8Value.Integer(type, op switch
        {
            "-" => -v,
            "~" => ~v,
            _ => v,
        });
    }

    private static P8Value Binary(BinaryExpr b, IEvaluationContext context)
    {
        var m = context.Memory;
        var left = Evaluate(b.Left, context);
        var right = Evaluate(b.Right, context);
        var leftLiteral = IsLiteral(b.Left);
        var rightLiteral = IsLiteral(b.Right);

        // numbers written in the expression are worked out at full size, as Prog8 folds constants
        if (leftLiteral && rightLiteral && left.Type.IsInteger && right.Type.IsInteger)
        {
            left = P8Value.Integer(P8Type.Long, left.AsInteger(m));
            right = P8Value.Integer(P8Type.Long, right.AsInteger(m));
            var folded = Binary(b.Op, left, right, m);
            return folded.Type.Kind == TypeKind.Long ? P8Value.Integer(SmallestType(folded.AsInteger(m)), folded.AsInteger(m)) : folded;
        }

        // a written number takes the other side's type when it fits
        if (leftLiteral && !rightLiteral && left.Type.IsInteger && right.Type.IsNumeric)
            left = Retype(left.AsInteger(m), Arithmetic(right.Type), left);
        if (rightLiteral && !leftLiteral && right.Type.IsInteger && left.Type.IsNumeric)
            right = Retype(right.AsInteger(m), Arithmetic(left.Type), right);

        return Binary(b.Op, left, right, m);
    }

    /// <summary>Numbers written in the expression and arithmetic on only them.</summary>
    private static bool IsLiteral(Expr e) => e switch
    {
        NumberExpr => true,
        UnaryExpr { Op: "-" or "+" or "~" } u => IsLiteral(u.Operand),
        BinaryExpr { Op: not ("and" or "or" or "xor") } b => IsLiteral(b.Left) && IsLiteral(b.Right) && !IsComparison(b.Op),
        _ => false,
    };

    private static bool IsComparison(string op) => op is "==" or "!=" or "<" or ">" or "<=" or ">=";

    private static P8Value Binary(string op, P8Value left, P8Value right, IMemoryReader m)
    {
        left = AsValue(left);
        right = AsValue(right);
        if (!(left.Type.IsNumeric || left.Type.IsPointer) || !(right.Type.IsNumeric || right.Type.IsPointer))
            throw new EvaluationException($"'{op}' can't be used with '{left.Type.DisplayName}' and '{right.Type.DisplayName}'.");

        if (op is "<<" or ">>")
        {
            var t = Arithmetic(left.Type);
            if (t.Kind == TypeKind.Float || Arithmetic(right.Type).Kind == TypeKind.Float)
                throw new EvaluationException($"'{op}' needs integers.");
            var v = Fit(left.AsInteger(m), t);
            var by = (int)Math.Clamp(right.AsInteger(m), 0, 63);
            if (op == "<<")
                return P8Value.Integer(t, v << by);
            return P8Value.Integer(t, t.IsSigned ? v >> by : (long)((ulong)(v & Mask(t)) >> by));
        }

        var type = Common(left.Type, right.Type);
        if (type.Kind == TypeKind.Float)
        {
            var x = left.AsDouble(m);
            var y = right.AsDouble(m);
            return op switch
            {
                "+" => P8Value.Float(x + y),
                "-" => P8Value.Float(x - y),
                "*" => P8Value.Float(x * y),
                "/" => y == 0 ? throw new EvaluationException("Division by zero.") : P8Value.Float(x / y),
                "<" => P8Value.Boolean(x < y),
                ">" => P8Value.Boolean(x > y),
                "<=" => P8Value.Boolean(x <= y),
                ">=" => P8Value.Boolean(x >= y),
                "==" => P8Value.Boolean(x == y),
                "!=" => P8Value.Boolean(x != y),
                _ => throw new EvaluationException($"'{op}' needs integers."),
            };
        }

        var a = Fit(left.AsInteger(m), type);
        var c = Fit(right.AsInteger(m), type);
        if (op is "/" or "%" && c == 0)
            throw new EvaluationException("Division by zero.");

        return op switch
        {
            "+" => P8Value.Integer(type, a + c),
            "-" => P8Value.Integer(type, a - c),
            "*" => P8Value.Integer(type, a * c),
            "/" => P8Value.Integer(type, a / c),
            "%" => P8Value.Integer(type, a % c),
            "&" => P8Value.Integer(type, a & c),
            "|" => P8Value.Integer(type, a | c),
            "^" => P8Value.Integer(type, a ^ c),
            "<" => P8Value.Boolean(a < c),
            ">" => P8Value.Boolean(a > c),
            "<=" => P8Value.Boolean(a <= c),
            ">=" => P8Value.Boolean(a >= c),
            "==" => P8Value.Boolean(a == c),
            "!=" => P8Value.Boolean(a != c),
            _ => throw new EvaluationException($"Unknown operator '{op}'."),
        };
    }

    private static long Mask(P8Type t) => t.Size >= 8 ? -1L : (1L << (t.Size * 8)) - 1;

    private static P8Value Retype(long v, P8Type type, P8Value fallback) =>
        type.IsInteger && Fits(v, type) ? P8Value.Integer(type, v) : fallback;

    /// <summary>A str or array used as a value is its address.</summary>
    private static P8Value AsValue(P8Value v) =>
        v.Type.Kind is TypeKind.Str or TypeKind.Array && v.Address is int a ? P8Value.Integer(P8Type.UWord, a & 0xffff) : v;

    private static P8Value Call(CallExpr call, IEvaluationContext context)
    {
        var m = context.Memory;
        var args = call.Arguments;
        P8Value Arg(int i) => i < args.Count ? Evaluate(args[i], context) : throw new EvaluationException($"{call.Function} needs {i + 1} argument{(i == 0 ? "" : "s")}.");

        switch (call.Function)
        {
            case "lsb":
                return P8Value.Integer(P8Type.UByte, Arg(0).AsInteger(m) & 0xff);
            case "msb":
                return P8Value.Integer(P8Type.UByte, (Arg(0).AsInteger(m) >> 8) & 0xff);
            case "mkword":
                return P8Value.Integer(P8Type.UWord, ((Arg(0).AsInteger(m) & 0xff) << 8) | (Arg(1).AsInteger(m) & 0xff));
            case "sizeof":
                return P8Value.Integer(P8Type.UWord, Arg(0).Type.Size);
            case "len":
            {
                var v = Arg(0);
                if (v.Type.Kind == TypeKind.Array)
                    return P8Value.Integer(P8Type.UWord, v.Type.Length);
                if (v.Type.Kind == TypeKind.Str)
                    return P8Value.Integer(P8Type.UWord, Math.Max(0, Array.IndexOf(v.Bytes(m), (byte)0) is var z and >= 0 ? z : v.Type.Length));
                throw new EvaluationException($"len needs an array or str, not '{v.Type.DisplayName}'.");
            }
            case "abs":
            {
                var v = Arg(0);
                if (v.Type.Kind == TypeKind.Float)
                    return P8Value.Float(Math.Abs(v.AsDouble(m)));
                return P8Value.Integer(v.Type, Math.Abs(v.AsInteger(m)));
            }
            default:
                throw new EvaluationException($"Unknown function '{call.Function}'.");
        }
    }
}
