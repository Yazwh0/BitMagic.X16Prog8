using BitMagic.X16Prog8.Expressions;
using BitMagic.X16Prog8.Values;
using static BitMagic.X16Prog8.Tests.TestPrograms;

namespace BitMagic.X16Prog8.Tests;

[TestClass]
public sealed class CallStackTests
{
    [TestMethod]
    public void ThreeCallsDeep()
    {
        var program = Load("calls_noopt");
        var s = Snapshot("calls_inner");
        var frames = CallStack.Walk(program, s.Memory, s.Pc, s.Sp);

        CollectionAssert.AreEqual(
            new[] { "main.inner", "main.outer.middle", "main.outer", "main.start", null },
            frames.Select(f => f.Subroutine?.Name).ToArray());

        Assert.AreEqual(LineOf("calls.p8", "uword i = x as uword + 100"), frames[0].Line!.Line);
        Assert.AreEqual(LineOf("calls.p8", "uword m = inner(d * 2)"), frames[1].Line!.Line);
        Assert.AreEqual(LineOf("calls.p8", "uword o = middle(depth + 1)"), frames[2].Line!.Line);
        Assert.AreEqual(LineOf("calls.p8", "total = total + outer(3)"), frames[3].Line!.Line);
        Assert.IsTrue(frames.Take(4).All(f => f.IsUserSource));

        // the last is the entry point, which called main.start
        Assert.IsNull(frames[4].Line);
        Assert.IsGreaterThanOrEqualTo(program.EntryPoint!.Value, frames[4].Pc);
    }

    [TestMethod]
    public void EachFrameSeesItsOwnVariables()
    {
        var program = Load("calls_noopt");
        var s = Snapshot("calls_inner");
        var frames = CallStack.Walk(program, s.Memory, s.Pc, s.Sp);

        string Show(int frame, string expression) =>
            ValueFormatter.Format(Evaluator.Evaluate(expression, new ScopeContext(program, s.Memory, frames[frame])), s.Memory);

        Assert.AreEqual("8", Show(0, "x"));
        Assert.AreEqual("4", Show(1, "d"));
        Assert.AreEqual("3", Show(1, "depth"));
        Assert.AreEqual("3", Show(2, "depth"));
        Assert.ThrowsExactly<EvaluationException>(() => Show(2, "d"));
        // variables of subroutines that have returned keep their values
        Assert.AreEqual("5", Show(3, "oneByte.b"));
        Assert.AreEqual("30", Show(3, "withReturn.result"));
    }
}
