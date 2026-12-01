using BitMagic.X16Prog8.Expressions;
using BitMagic.X16Prog8.Memory;
using BitMagic.X16Prog8.Types;
using BitMagic.X16Prog8.Values;
using static BitMagic.X16Prog8.Tests.TestPrograms;

namespace BitMagic.X16Prog8.Tests;

[TestClass]
public sealed class ExpressionTests
{
    /// <summary>A context with a few variables in an otherwise empty memory.</summary>
    private sealed class TestContext : IEvaluationContext
    {
        private readonly Dictionary<string, P8Value> _names = [];
        public ArrayMemory Data { get; } = new();
        public IMemoryReader Memory => Data;

        public TestContext()
        {
            Data.WriteByte(0x10, 250);                       // b: ubyte 250
            _names["b"] = P8Value.At(P8Type.UByte, 0x10);
            Data.WriteByte(0x11, 0xfe);                       // sb: byte -2
            _names["sb"] = P8Value.At(P8Type.Byte, 0x11);
            Data.WriteBytes(0x12, [0x10, 0x27]);              // w: uword 10000
            _names["w"] = P8Value.At(P8Type.UWord, 0x12);
            Data.WriteBytes(0x14, Mflpt.Encode(2.5));         // f: float 2.5
            _names["f"] = P8Value.At(P8Type.Float, 0x14);
            Data.WriteByte(0x19, 1);                          // flag: bool true
            _names["flag"] = P8Value.At(P8Type.Bool, 0x19);
        }

        public P8Value? Lookup(string name) => _names.GetValueOrDefault(name);
        public P8Type? NamedType(string name) => null;
    }

    private static string Eval(string text, bool hex = false)
    {
        var c = new TestContext();
        return ValueFormatter.Format(Evaluator.Evaluate(text, c), c.Memory, hex);
    }

    private static string TypeOf(string text) => Evaluator.Evaluate(text, new TestContext()).Type.DisplayName;

    [TestMethod]
    [DataRow("1 + 2", "3")]
    [DataRow("255 + 1", "256")]
    [DataRow("$ff", "255")]
    [DataRow("%1010", "10")]
    [DataRow("0x10", "16")]
    [DataRow("10 % 3", "1")]
    [DataRow("7 / 2", "3")]
    [DataRow("-5 + 2", "-3")]
    [DataRow("1 << 10", "1024")]
    [DataRow("2.5 * 2", "5")]
    [DataRow("'a'", "65")]
    [DataRow("'A'", "193")]
    [DataRow("(1 + 2) * 3", "9")]
    [DataRow("1 + 2 * 3", "7")]
    public void Numbers(string text, string expected) => Assert.AreEqual(expected, Eval(text));

    [TestMethod]
    [DataRow("b + 1", "251")]
    [DataRow("b + 10", "4")]          // ubyte arithmetic wraps, as on the 6502
    [DataRow("b as uword + 10", "260")]
    [DataRow("b + w", "10250")]
    [DataRow("sb * 3", "-6")]
    [DataRow("w * 10", "34464")]      // uword wraps
    [DataRow("w / 3", "3333")]
    [DataRow("f * 2", "5")]
    [DataRow("f + b", "252.5")]
    [DataRow("-sb", "2")]
    [DataRow("~b", "5")]
    [DataRow("lsb(w)", "16")]
    [DataRow("msb(w)", "39")]
    [DataRow("mkword(1, 2)", "258")]
    [DataRow("sizeof(f)", "5")]
    [DataRow("abs(sb)", "2")]
    [DataRow("f as ubyte", "2")]
    [DataRow("w as ubyte", "16")]
    public void Variables(string text, string expected) => Assert.AreEqual(expected, Eval(text));

    [TestMethod]
    [DataRow("b > 200", "true")]
    [DataRow("b == 250 and flag", "true")]
    [DataRow("b < 10 or not flag", "false")]
    [DataRow("flag xor true", "false")]
    [DataRow("sb < 0", "true")]
    [DataRow("f >= 2.5", "true")]
    [DataRow("w != 10000", "false")]
    public void ComparisonsAndLogic(string text, string expected) => Assert.AreEqual(expected, Eval(text));

    [TestMethod]
    public void TypesFollowProg8()
    {
        Assert.AreEqual("ubyte", TypeOf("b + 1"));
        Assert.AreEqual("uword", TypeOf("b + w"));
        Assert.AreEqual("float", TypeOf("f * b"));
        Assert.AreEqual("bool", TypeOf("b > 1"));
        Assert.AreEqual("uword", TypeOf("&b"));
        Assert.AreEqual("uword", TypeOf("300"));
        Assert.AreEqual("byte", TypeOf("-5"));
    }

    [TestMethod]
    public void Hex() => Assert.AreEqual("$FA", Eval("b", hex: true));

    [TestMethod]
    [DataRow("nothere")]
    [DataRow("1 +")]
    [DataRow("b[0]")]
    [DataRow("b.x")]
    [DataRow("1 / 0")]
    [DataRow("b ^^")]
    [DataRow("f as thing")]
    public void Errors(string text) => Assert.ThrowsExactly<EvaluationException>(() => Eval(text));

    [TestMethod]
    public void ProgramScopes()
    {
        var program = Load("types_noopt");
        var s = Snapshot("types_end");
        Assert.AreEqual("202", s.Show(program, "gUbyte + 1"));
        Assert.AreEqual("301", s.Show(program, "gUbyte as uword + 100"));
        Assert.AreEqual("5", s.Show(program, "len(gBytes)"));
        Assert.AreEqual("5", s.Show(program, "len(gStr)"));
        Assert.AreEqual("-4.5", s.Show(program, "gFloats[1] * 2"));
        Assert.AreEqual("72", s.Show(program, "gStr[0]"));
        Assert.AreEqual("52", s.Show(program, "lsb(gBssWord)"));
        Assert.AreEqual("true", s.Show(program, "gPoint.x > 100 and gUbyte == 201"));
        Assert.AreEqual("3001", s.Show(program, "main.gWords[2]"));
        Assert.AreEqual("4", s.Show(program, "gBytePtr[1]"));
        Assert.AreEqual<long?>(program.Variable("main.gBytes")!.Address, s.Value(program, "&gBytes").AsInteger(s.Memory));
        Assert.AreEqual("^^main.Point", s.Value(program, "gBytePtr as ^^Point").Type.DisplayName);
        Assert.ThrowsExactly<EvaluationException>(() => s.Show(program, "gWords[4]"));
    }
}
