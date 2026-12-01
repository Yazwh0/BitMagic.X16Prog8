using System.Globalization;

namespace BitMagic.X16Prog8.Expressions;

public enum TokenKind
{
    End,
    Integer,
    Float,
    Identifier,
    Punctuator,
}

public readonly record struct Token(TokenKind Kind, string Text, int Position, long IntegerValue = 0, double FloatValue = 0);

public sealed class EvaluationException(string message) : Exception(message);

public abstract record Expr;
/// <summary>A number written in the expression; integers take the type of what they're used with, as in Prog8.</summary>
public sealed record NumberExpr(long Integer, double Float, bool IsFloat) : Expr;
public sealed record BoolExpr(bool Value) : Expr;
/// <summary>A dotted name: a variable (maybe qualified, <c>main.start.x</c>) and then struct fields.</summary>
public sealed record NameExpr(IReadOnlyList<string> Parts) : Expr
{
    public override string ToString() => string.Join('.', Parts);
}
public sealed record FieldExpr(Expr Target, string Field) : Expr;
public sealed record IndexExpr(Expr Target, Expr Index) : Expr;
/// <summary><c>p^^</c>: what a pointer points at.</summary>
public sealed record DerefExpr(Expr Target) : Expr;
public sealed record UnaryExpr(string Op, Expr Operand) : Expr;
public sealed record CastExpr(Expr Operand, string TypeName) : Expr;
public sealed record BinaryExpr(string Op, Expr Left, Expr Right) : Expr;
public sealed record CallExpr(string Function, IReadOnlyList<Expr> Arguments) : Expr;

/// <summary>Splits a Prog8 expression into tokens: numbers in decimal, <c>$</c> hex, <c>%</c> binary or <c>0x</c> hex, and <c>'c'</c> characters (PETSCII).</summary>
public static class Lexer
{
    private static readonly string[] Punctuators =
    [
        "^^", "<<", ">>", "<=", ">=", "==", "!=",
        "(", ")", "[", "]", ".", "*", "/", "%", "+", "-", "~", "&", "|", "^", "<", ">", ",",
    ];

    public static List<Token> Tokenise(string text)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            var start = i;
            var afterValue = tokens.Count > 0 && tokens[^1] is { Kind: TokenKind.Integer or TokenKind.Float or TokenKind.Identifier } or { Text: ")" or "]" or "^^" };

            if (char.IsDigit(c) || (c == '$' && i + 1 < text.Length && Uri.IsHexDigit(text[i + 1])) || (c == '%' && !afterValue && i + 1 < text.Length && text[i + 1] is '0' or '1'))
            {
                tokens.Add(Number(text, ref i));
                continue;
            }

            if (char.IsLetter(c) || c == '_')
            {
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                    i++;
                tokens.Add(new Token(TokenKind.Identifier, text[start..i], start));
                continue;
            }

            if (c == '\'')
            {
                if (i + 2 < text.Length && text[i + 2] == '\'')
                {
                    tokens.Add(new Token(TokenKind.Integer, text[i..(i + 3)], start, Petscii(text[i + 1])));
                    i += 3;
                    continue;
                }
                throw new EvaluationException($"Bad character at {i + 1}.");
            }

            var p = Punctuators.FirstOrDefault(p => string.CompareOrdinal(text, i, p, 0, p.Length) == 0)
                ?? throw new EvaluationException($"Unexpected '{c}' at {i + 1}.");
            tokens.Add(new Token(TokenKind.Punctuator, p, start));
            i += p.Length;
        }
        tokens.Add(new Token(TokenKind.End, "", text.Length));
        return tokens;
    }

    /// <summary>A character as Prog8 encodes it by default on the X16: lower case letters are $41 to $5A, upper case $C1 to $DA.</summary>
    private static long Petscii(char c) => c switch
    {
        >= 'a' and <= 'z' => 0x41 + c - 'a',
        >= 'A' and <= 'Z' => 0xc1 + c - 'A',
        _ => c,
    };

    private static Token Number(string text, ref int i)
    {
        var start = i;
        if (text[i] == '$' || (text[i] == '0' && i + 1 < text.Length && text[i + 1] is 'x' or 'X'))
        {
            i += text[i] == '$' ? 1 : 2;
            return Integer(text, ref i, start, 16, Uri.IsHexDigit);
        }
        if (text[i] == '%')
        {
            i++;
            return Integer(text, ref i, start, 2, ch => ch is '0' or '1');
        }

        while (i < text.Length && char.IsDigit(text[i]))
            i++;
        var isFloat = false;
        if (i + 1 < text.Length && text[i] == '.' && char.IsDigit(text[i + 1]))
        {
            isFloat = true;
            i++;
            while (i < text.Length && char.IsDigit(text[i]))
                i++;
        }
        if (i < text.Length && text[i] is 'e' or 'E')
        {
            isFloat = true;
            i++;
            if (i < text.Length && text[i] is '+' or '-')
                i++;
            while (i < text.Length && char.IsDigit(text[i]))
                i++;
        }
        if (i < text.Length && (char.IsLetter(text[i]) || text[i] == '_'))
            throw new EvaluationException($"Bad number at {start + 1}.");

        var number = text[start..i];
        if (isFloat)
        {
            if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                throw new EvaluationException($"Bad number '{number}'.");
            return new Token(TokenKind.Float, number, start, FloatValue: d);
        }
        if (!long.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var v))
            throw new EvaluationException($"Bad number '{number}'.");
        return new Token(TokenKind.Integer, number, start, v);
    }

    private static Token Integer(string text, ref int i, int start, int radix, Func<char, bool> digit)
    {
        var from = i;
        while (i < text.Length && digit(text[i]))
            i++;
        if (i == from || (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')))
            throw new EvaluationException($"Bad number at {start + 1}.");
        try
        {
            return new Token(TokenKind.Integer, text[start..i], start, (long)Convert.ToUInt64(text[from..i], radix));
        }
        catch (OverflowException)
        {
            throw new EvaluationException($"Number too big at {start + 1}.");
        }
    }
}

/// <summary>
/// A recursive descent parser for Prog8 expressions, what a watch, hover or breakpoint condition needs.
/// Precedence, loosest first: <c>or</c>, <c>xor</c>, <c>and</c>, <c>== !=</c>, <c>&lt; &gt; &lt;= &gt;=</c>,
/// <c>|</c>, <c>^</c>, <c>&amp;</c>, <c>&lt;&lt; &gt;&gt;</c>, <c>+ -</c>, <c>* / %</c>, <c>as</c>,
/// prefix <c>- ~ not &amp;</c>, then <c>[]</c>, <c>.field</c> and <c>^^</c>. No assignment or calls
/// other than a few builtins (<c>lsb</c>, <c>msb</c>, <c>len</c>, <c>sizeof</c>, <c>abs</c>, <c>mkword</c>),
/// so evaluating never changes anything.
/// </summary>
public sealed class Parser
{
    private readonly List<Token> _tokens;
    private int _pos;

    private static readonly string[][] BinaryLevels =
    [
        ["or"],
        ["xor"],
        ["and"],
        ["==", "!="],
        ["<", ">", "<=", ">="],
        ["|"],
        ["^"],
        ["&"],
        ["<<", ">>"],
        ["+", "-"],
        ["*", "/", "%"],
    ];

    public static readonly HashSet<string> Builtins = ["lsb", "msb", "len", "sizeof", "abs", "mkword"];

    private Parser(string text) => _tokens = Lexer.Tokenise(text);

    public static Expr Parse(string text)
    {
        var parser = new Parser(text);
        var expr = parser.Binary(0);
        if (parser.Peek.Kind != TokenKind.End)
            throw new EvaluationException($"Unexpected '{parser.Peek.Text}' at {parser.Peek.Position + 1}.");
        return expr;
    }

    private Token Peek => _tokens[_pos];
    private Token Next() => _tokens[_pos++];

    private bool IsOperator(string op) =>
        (Peek.Kind == TokenKind.Punctuator || (Peek.Kind == TokenKind.Identifier && char.IsLetter(op[0]))) && Peek.Text == op;

    private bool Accept(string punctuator)
    {
        if (!(Peek.Kind == TokenKind.Punctuator && Peek.Text == punctuator))
            return false;
        _pos++;
        return true;
    }

    private void Expect(string punctuator)
    {
        if (!Accept(punctuator))
            throw new EvaluationException(Peek.Kind == TokenKind.End ? $"Expected '{punctuator}'." : $"Expected '{punctuator}' at {Peek.Position + 1}.");
    }

    private Expr Binary(int level)
    {
        if (level == BinaryLevels.Length)
            return Cast();

        var left = Binary(level + 1);
        while (BinaryLevels[level].FirstOrDefault(IsOperator) is { } op)
        {
            Next();
            left = new BinaryExpr(op, left, Binary(level + 1));
        }
        return left;
    }

    private Expr Cast()
    {
        var expr = Unary();
        while (Peek is { Kind: TokenKind.Identifier, Text: "as" })
        {
            Next();
            expr = new CastExpr(expr, TypeName());
        }
        return expr;
    }

    private string TypeName()
    {
        var prefix = Accept("^^") ? "^^" : "";
        if (Peek.Kind != TokenKind.Identifier)
            throw new EvaluationException("Expected a type after 'as'.");
        var name = Next().Text;
        while (Accept("."))
        {
            if (Peek.Kind != TokenKind.Identifier)
                throw new EvaluationException("Expected a name after '.'.");
            name += "." + Next().Text;
        }
        return prefix + name;
    }

    private Expr Unary()
    {
        if (Peek.Kind == TokenKind.Punctuator && Peek.Text is "-" or "+" or "~" or "&")
        {
            var op = Next().Text;
            return new UnaryExpr(op, Unary());
        }
        if (Peek is { Kind: TokenKind.Identifier, Text: "not" })
        {
            Next();
            return new UnaryExpr("not", Unary());
        }
        return Postfix(Primary());
    }

    private Expr Postfix(Expr expr)
    {
        while (true)
        {
            if (Accept("["))
            {
                var index = Binary(0);
                Expect("]");
                expr = new IndexExpr(expr, index);
            }
            else if (Accept("^^"))
                expr = new DerefExpr(expr);
            else if (Accept("."))
            {
                if (Peek.Kind != TokenKind.Identifier)
                    throw new EvaluationException("Expected a field name after '.'.");
                var field = Next().Text;
                expr = expr is NameExpr n ? new NameExpr([.. n.Parts, field]) : new FieldExpr(expr, field);
            }
            else
                return expr;
        }
    }

    private Expr Primary()
    {
        var t = Next();
        switch (t.Kind)
        {
            case TokenKind.Integer:
                return new NumberExpr(t.IntegerValue, t.IntegerValue, false);
            case TokenKind.Float:
                return new NumberExpr((long)t.FloatValue, t.FloatValue, true);
            case TokenKind.Identifier when t.Text is "true" or "false":
                return new BoolExpr(t.Text == "true");
            case TokenKind.Identifier when Builtins.Contains(t.Text) && Peek is { Kind: TokenKind.Punctuator, Text: "(" }:
            {
                Next();
                var args = new List<Expr>();
                if (!Accept(")"))
                {
                    do args.Add(Binary(0));
                    while (Accept(","));
                    Expect(")");
                }
                return new CallExpr(t.Text, args);
            }
            case TokenKind.Identifier:
                return new NameExpr([t.Text]);
            case TokenKind.Punctuator when t.Text == "(":
                var inner = Binary(0);
                Expect(")");
                return inner;
            case TokenKind.End:
                throw new EvaluationException("Expected a value.");
            default:
                throw new EvaluationException($"Unexpected '{t.Text}' at {t.Position + 1}.");
        }
    }
}
