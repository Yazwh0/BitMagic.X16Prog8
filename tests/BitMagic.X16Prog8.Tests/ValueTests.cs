using BitMagic.X16Prog8.Expressions;
using BitMagic.X16Prog8.Values;
using static BitMagic.X16Prog8.Tests.TestPrograms;

namespace BitMagic.X16Prog8.Tests;

/// <summary>Values read from memory snapshots taken on the emulator, checked against the source.</summary>
[TestClass]
public sealed class ValueTests
{
    private static Prog8Program Types => Load("types_noopt");

    [TestMethod]
    public void EveryTypeAtTheEndOfTypes()
    {
        var s = Snapshot("types_end");
        Assert.AreEqual(AddressOfLine(Types, "types.p8", "txt.print(\"done\")"), s.Pc);

        Assert.AreEqual("false", s.Show(Types, "gBool"));
        Assert.AreEqual("201", s.Show(Types, "gUbyte"));
        Assert.AreEqual("-101", s.Show(Types, "gByte"));
        Assert.AreEqual("60001", s.Show(Types, "gUword"));
        Assert.AreEqual("-30000", s.Show(Types, "gWord"));
        Assert.AreEqual("-1999999999", s.Show(Types, "gLong"));
        Assert.AreEqual("4.25", s.Show(Types, "gFloat"));
        Assert.AreEqual("\"hello\"", s.Show(Types, "gStr"));
        Assert.AreEqual("\"Iso Text\"", s.Show(Types, "gIso"));
        Assert.AreEqual("[1, 2, 3, 4, 5]", s.Show(Types, "gBytes"));
        Assert.AreEqual("[1000, 2000, 3001, 4000]", s.Show(Types, "gWords"));
        Assert.AreEqual("[1111, 2223, 3333, 4444]", s.Show(Types, "gWordsNoSplit"));
        Assert.AreEqual("[1.5, -2.25, 100]", s.Show(Types, "gFloats"));
        Assert.AreEqual("[0, -5, 0]", s.Show(Types, "gSigned"));
        Assert.AreEqual("43", s.Show(Types, "gZp"));
        Assert.AreEqual("99", s.Show(Types, "gBss"));
        Assert.AreEqual("$1234", s.Show(Types, "gBssWord", hex: true));
        Assert.AreEqual("10", s.Show(Types, "LIMIT"));

        Assert.AreEqual("10", s.Show(Types, "lUbyte"));
        Assert.AreEqual("-31234", s.Show(Types, "lWord"));
        Assert.AreEqual("1.125", s.Show(Types, "lFloat"));
        Assert.AreEqual("\"local\"", s.Show(Types, "lStr"));
    }

    [TestMethod]
    public void PointersAndStructs()
    {
        var s = Snapshot("types_end");
        Assert.AreEqual("3", s.Show(Types, "gBytePtr^^"));
        Assert.AreEqual<long?>(Types.Variable("main.gBytes")!.Address + 2, s.Value(Types, "gBytePtr").AsInteger(s.Memory));
        Assert.AreEqual("101", s.Show(Types, "gPoint.x"));
        Assert.AreEqual("-200", s.Show(Types, "gPoint.y"));
        Assert.AreEqual("true", s.Show(Types, "gPoint.visible"));
        Assert.AreEqual("{x=101, y=-200, colour=7, visible=true}", s.Show(Types, "gPoint^^"));
        Assert.AreEqual("7", s.Show(Types, "main.gPoint.colour"));
    }

    [TestMethod]
    public void ChildrenOfArraysStrsAndPointers()
    {
        var s = Snapshot("types_end");
        var words = Types.Variable("main.gWords")!.Value;
        Assert.IsTrue(ValueFormatter.HasChildren(words));
        Assert.AreEqual(4, ValueFormatter.ChildCount(words));
        var page = ValueFormatter.Children(words, s.Memory, 2, 10);
        CollectionAssert.AreEqual(new[] { "[2]", "[3]" }, page.Select(c => c.Name).ToArray());
        Assert.AreEqual("3001", ValueFormatter.Format(page[0].Value, s.Memory));
        // a split array's element is an lvalue in two places
        Assert.IsNotNull(page[0].Value.MsbAddress);

        var point = Types.Variable("main.gPoint")!.Value;
        CollectionAssert.AreEqual(new[] { "x", "y", "colour", "visible" }, ValueFormatter.Children(point, s.Memory).Select(c => c.Name).ToArray());

        var ptr = ValueFormatter.Children(Types.Variable("main.gBytePtr")!.Value, s.Memory);
        Assert.AreEqual(("^^", "3"), (ptr.Single().Name, ValueFormatter.Format(ptr.Single().Value, s.Memory)));

        var str = ValueFormatter.Children(Types.Variable("main.gStr")!.Value, s.Memory);
        Assert.AreEqual(6, str.Count);
        Assert.AreEqual("72", ValueFormatter.Format(str[0].Value, s.Memory));
    }

    [TestMethod]
    public void AssigningWritesInTheVariablesType()
    {
        var s = Snapshot("types_end");
        var scope = s.Scope(Types);

        Evaluator.Assign(Evaluator.Evaluate("gWords[1]", scope), Evaluator.Evaluate("54321", scope), s.Memory);
        Assert.AreEqual("[1000, 54321, 3001, 4000]", s.Show(Types, "gWords"));

        Evaluator.Assign(Evaluator.Evaluate("lFloat", scope), Evaluator.Evaluate("-7.5", scope), s.Memory);
        Assert.AreEqual("-7.5", s.Show(Types, "lFloat"));

        Evaluator.Assign(Evaluator.Evaluate("gByte", scope), Evaluator.Evaluate("-3", scope), s.Memory);
        Assert.AreEqual("-3", s.Show(Types, "gByte"));

        Evaluator.Assign(Evaluator.Evaluate("gPoint.colour", scope), Evaluator.Evaluate("300", scope), s.Memory);
        Assert.AreEqual("44", s.Show(Types, "gPoint.colour"));

        Assert.ThrowsExactly<EvaluationException>(() => Evaluator.Assign(Evaluator.Evaluate("LIMIT", scope), Evaluator.Evaluate("1", scope), s.Memory));
        Assert.ThrowsExactly<EvaluationException>(() => Evaluator.Assign(Evaluator.Evaluate("gBytes", scope), Evaluator.Evaluate("1", scope), s.Memory));
    }

    [TestMethod]
    public void ALoopVariable()
    {
        var program = Load("flow_noopt");
        var s = Snapshot("flow_loop3");
        Assert.AreEqual("3", s.Show(program, "i"));
        Assert.AreEqual("3", s.Show(program, "sum"));
    }

    [TestMethod]
    public void StructInstances()
    {
        var program = Load("structs_noopt");
        var s = Snapshot("structs_end");
        Assert.AreEqual("101", s.Show(program, "gOther.x"));
        Assert.AreEqual("9", s.Show(program, "gOther.colour"));
        Assert.AreEqual("{x=100, y=-200, colour=7, visible=true}", s.Show(program, "gPoint^^"));
    }

    [TestMethod]
    [DataRow("instances_noopt", "instances_inner")]
    [DataRow("instances_opt", "instances_opt_inner")]
    [DataRow("instances_high", "instances_high_inner")]
    public void StructVariables(string build, string snapshot)
    {
        var program = Load(build);
        var s = Snapshot(snapshot);
        Assert.AreEqual("7", s.Show(program, "main.gNode.id"));
        Assert.AreEqual("-1234", s.Show(program, "main.gNode.value"));
        Assert.AreEqual("true", s.Show(program, "main.gNode.on"));
        Assert.AreEqual("2.5", s.Show(program, "main.gNode.f"));
        Assert.AreEqual("8", s.Show(program, "main.gNode.next.id"));
        Assert.AreEqual("8", s.Show(program, "main.my_node.id"));
        Assert.AreEqual("10", s.Show(program, "main.gNodes[1].id"));
        Assert.AreEqual("9", s.Show(program, "main.start.local.id"));
        Assert.AreEqual("{x=4, y=4}", s.Show(program, "main.gDot"));
        // shapes.spot and go_now's own
        Assert.AreEqual("11", s.Show(program, "shapes.spot.y"));
        Assert.AreEqual("12", s.Show(program, "spot.y"));
        Assert.AreEqual("13", s.Show(program, "deep.id"));
        // and as before, through a pointer
        Assert.AreEqual("2", s.Show(program, "main.gPtr.id"));
        Assert.AreEqual("6", s.Show(program, "main.gEmpty.id"));
        Assert.AreEqual("{a=5, b=6}", s.Show(program, "plain.both"));
    }

    [TestMethod]
    public void VariablesInHighRam()
    {
        var program = Load("calls_high");
        var s = Snapshot("calls_high_inner");
        Assert.AreEqual("2.5", s.Show(program, "main.oneFloat.f"));
        Assert.AreEqual("4.5", s.Show(program, "main.many.d"));
        Assert.AreEqual("8", s.Show(program, "x"));
    }
}
