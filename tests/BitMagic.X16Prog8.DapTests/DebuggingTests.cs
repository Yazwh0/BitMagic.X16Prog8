using Microsoft.VisualStudio.Shared.VSCodeDebugProtocol.Messages;
using Newtonsoft.Json.Linq;

namespace BitMagic.X16Prog8.DapTests;

[TestClass]
public sealed class DebuggingTests
{
    private static int LineOf(string file, string text)
    {
        var lines = File.ReadAllLines(DapClient.Source(file));
        var index = Array.FindIndex(lines, l => l.Contains(text));
        Assert.IsGreaterThanOrEqualTo(0, index, $"'{text}' isn't in {file}");
        return index + 1;
    }

    private static void AssertAt(DapClient dap, string subroutine, string file, string lineText)
    {
        var top = dap.StackTrace()[0];
        Assert.AreEqual(subroutine, top.Name, dap.OutputText);
        Assert.AreEqual(LineOf(file, lineText), top.Line, $"in {subroutine}");
    }

    [TestMethod]
    public void BreakpointStopsWithTheStackAndVariables()
    {
        using var dap = DapClient.Start();
        dap.Launch("calls_noopt", breakpoints: [LineOf("calls.p8", "uword i = x as uword + 100")]);

        Assert.AreEqual(StoppedEvent.ReasonValue.Breakpoint, dap.WaitForStop().Reason);
        var stack = dap.StackTrace();
        CollectionAssert.AreEqual(new[] { "main.inner", "main.outer.middle", "main.outer", "main.start", "(entry point)" }, stack.Select(f => f.Name).ToArray(), dap.OutputText);
        Assert.AreEqual(LineOf("calls.p8", "uword i = x as uword + 100"), stack[0].Line);
        Assert.AreEqual(DapClient.Source("calls.p8"), stack[0].Source.Path, ignoreCase: true);
        Assert.AreEqual(LineOf("calls.p8", "uword m = inner(d * 2)"), stack[1].Line);
        Assert.IsNull(stack[4].Source);

        Assert.AreEqual("8", dap.ScopeVariables("Locals")["x"].Value);
        // a nested subroutine's locals include its parent's
        var middle = dap.ScopeVariables("Locals", frame: 1);
        Assert.AreEqual("4", middle["d"].Value);
        Assert.AreEqual("3", middle["depth"].Value);
        Assert.AreEqual("ubyte", middle["d"].Type);

        Assert.IsTrue(dap.ScopeVariables("Block main").ContainsKey("total"));
        Assert.AreEqual("9", dap.ScopeVariables("Other blocks")["other.otherVar"].Value);
    }

    [TestMethod]
    public void StepOverRunsCalls()
    {
        using var dap = DapClient.Start();
        dap.Launch("calls_noopt", breakpoints: [LineOf("calls.p8", "total = withReturn(10)")]);
        dap.WaitForStop();

        dap.StepOver();
        Assert.AreEqual(StoppedEvent.ReasonValue.Step, dap.WaitForStop().Reason);
        AssertAt(dap, "main.start", "calls.p8", "total = total + outer(3)");
        Assert.AreEqual("30", dap.Evaluate("total"));
    }

    [TestMethod]
    public void StepIntoAndOut()
    {
        using var dap = DapClient.Start();
        dap.Launch("calls_noopt", breakpoints: [LineOf("calls.p8", "total = total + outer(3)")]);
        dap.WaitForStop();

        dap.StepIn();
        dap.WaitForStop();
        AssertAt(dap, "main.outer", "calls.p8", "uword o = middle(depth + 1)");
        Assert.AreEqual("3", dap.Evaluate("depth"));

        dap.StepIn();
        dap.WaitForStop();
        AssertAt(dap, "main.outer.middle", "calls.p8", "uword m = inner(d * 2)");

        // out: back in the caller, in the middle of its line
        dap.StepOut();
        dap.WaitForStop();
        AssertAt(dap, "main.outer", "calls.p8", "uword o = middle(depth + 1)");

        dap.StepOver();
        dap.WaitForStop();
        AssertAt(dap, "main.outer", "calls.p8", "return o + 1");
        Assert.AreEqual("109", dap.Evaluate("o"));
    }

    [TestMethod]
    public void StepIntoRunsThroughTheLibrary()
    {
        using var dap = DapClient.Start();
        dap.Launch("calls_noopt", breakpoints: [LineOf("calls.p8", "txt.print_uw(total)")]);
        dap.WaitForStop();

        dap.StepIn();
        dap.WaitForStop();
        AssertAt(dap, "main.start", "calls.p8", "txt.nl()");
    }

    [TestMethod]
    public void StopOnEntry()
    {
        using var dap = DapClient.Start();
        dap.Launch("calls_noopt", new JObject { ["stopOnEntry"] = true });

        Assert.AreEqual(StoppedEvent.ReasonValue.Entry, dap.WaitForStop().Reason);
        AssertAt(dap, "main.start", "calls.p8", "noParams()");
    }

    [TestMethod]
    public void BreakpointDirectivesStopAndEveryTypeShows()
    {
        using var dap = DapClient.Start();
        dap.Launch("types_noopt");

        var stop = dap.WaitForStop();
        Assert.AreEqual(StoppedEvent.ReasonValue.Breakpoint, stop.Reason);
        Assert.AreEqual("%breakpoint", stop.Description);
        AssertAt(dap, "main.start", "types.p8", "txt.print(\"done\")");

        var block = dap.ScopeVariables("Block main");
        Assert.AreEqual("201", block["gUbyte"].Value);
        Assert.AreEqual("4.25", block["gFloat"].Value);
        Assert.AreEqual("\"hello\"", block["gStr"].Value);
        Assert.AreEqual("\"Iso Text\"", block["gIso"].Value);
        Assert.AreEqual("[1000, 2000, 3001, 4000]", block["gWords"].Value);
        Assert.AreEqual("-30000", block["gWord"].Value);
        Assert.AreEqual("10", block["LIMIT"].Value);
        Assert.AreEqual("^^main.Point", block["gPoint"].Type);

        // a pointer to a struct expands to the struct's fields
        var point = dap.Variables(block["gPoint"].VariablesReference).ToDictionary(v => v.Name);
        Assert.AreEqual("101", point["x"].Value);
        Assert.AreEqual("main.gPoint.x", point["x"].EvaluateName);

        // arrays page
        Assert.AreEqual(4, block["gWords"].IndexedVariables);
        var page = dap.Variables(block["gWords"].VariablesReference, start: 2, count: 2);
        CollectionAssert.AreEqual(new[] { "[2]", "[3]" }, page.Select(v => v.Name).ToArray());
        Assert.AreEqual("main.gWords[2]", page[0].EvaluateName);

        var locals = dap.ScopeVariables("Locals");
        Assert.AreEqual("1.125", locals["lFloat"].Value);
        Assert.AreEqual("-31234", locals["lWord"].Value);

        var registers = dap.ScopeVariables("Registers");
        Assert.IsTrue(registers.ContainsKey("PC") && registers.ContainsKey("r0"));
    }

    [TestMethod]
    public void WatchesAndChangingVariables()
    {
        using var dap = DapClient.Start();
        dap.Launch("types_noopt");
        dap.WaitForStop();

        Assert.AreEqual("102", dap.Evaluate("gPoint.x + 1"));
        Assert.AreEqual("true", dap.Evaluate("gUbyte > 200 and gBool == false"));

        var reference = dap.Scopes(dap.StackTrace()[0].Id).Single(s => s.Name == "Block main").VariablesReference;
        dap.Variables(reference);
        Assert.AreEqual("12", dap.SetVariable(reference, "gUbyte", "12").Value);
        Assert.AreEqual("12", dap.Evaluate("gUbyte"));
        Assert.AreEqual("-2.5", dap.SetVariable(reference, "gFloat", "-2.5").Value);

        var words = dap.ScopeVariables("Block main")["gWords"];
        dap.Variables(words.VariablesReference);
        Assert.AreEqual("777", dap.SetVariable(words.VariablesReference, "[0]", "777").Value);
        Assert.AreEqual("[777, 2000, 3001, 4000]", dap.Evaluate("gWords"));
    }

    [TestMethod]
    public void ConditionsHitCountsAndLogPoints()
    {
        using var dap = DapClient.Start();
        dap.Launch("flow_noopt", new JObject { ["onProgramEnd"] = "terminate", ["breakpointDirectives"] = false });
        dap.SetBreakpoints(DapClient.Source("flow.p8"), new SourceBreakpoint(LineOf("flow.p8", "sum = sum + i")) { Condition = "i == 3" });
        dap.WaitForStop();
        Assert.AreEqual("3", dap.Evaluate("i"));

        dap.SetBreakpoints(DapClient.Source("flow.p8"),
            new SourceBreakpoint(LineOf("flow.p8", "counter++")) { HitCondition = "2" },
            new SourceBreakpoint(LineOf("flow.p8", "txt.print_uw(sum)")) { LogMessage = "sum is {sum}" });
        dap.Continue();
        dap.WaitForStop();
        Assert.AreEqual("1", dap.Evaluate("counter"));

        dap.Continue();
        Assert.IsTrue(dap.WaitForTerminate(), dap.OutputText);
        StringAssert.Contains(dap.OutputText, "sum is 25");
    }

    [TestMethod]
    public void StepOverStaysOnALoopLineForEachTime()
    {
        using var dap = DapClient.Start();
        dap.Launch("flow_noopt", breakpoints: [LineOf("flow.p8", "sum = sum + i")]);
        dap.WaitForStop();
        Assert.AreEqual("0", dap.Evaluate("i"));

        for (var i = 1; i <= 4; i++)
        {
            dap.StepOver();
            dap.WaitForStop();
            AssertAt(dap, "main.start", "flow.p8", "sum = sum + i");
            Assert.AreEqual(i.ToString(), dap.Evaluate("i"));
        }

        dap.StepOver();
        dap.WaitForStop();
        AssertAt(dap, "main.start", "flow.p8", "while counter < 3");
        Assert.AreEqual("10", dap.Evaluate("sum"));
    }

    [TestMethod]
    public void StepIntoTheLibraryWithItsSource()
    {
        using var dap = DapClient.Start();
        var library = Path.Combine(DapClient.Programs, "out", "lib");
        dap.Launch("calls_noopt", new JObject { ["libraryFolder"] = library, ["stepIntoLibrary"] = true },
            breakpoints: [LineOf("calls.p8", "txt.print_uw(total)")]);
        dap.WaitForStop();

        dap.StepIn();
        dap.WaitForStop();
        var top = dap.StackTrace()[0];
        Assert.AreEqual("txt.print_uw", top.Name, dap.OutputText);
        // print_uw is in the library's shared textio functions
        StringAssert.StartsWith(top.Source.Path, library, StringComparison.OrdinalIgnoreCase);
        // it's an asmsub, so its one line is the %asm block just after its declaration
        var lines = File.ReadAllLines(top.Source.Path);
        var declaration = Array.FindIndex(lines, l => System.Text.RegularExpressions.Regex.IsMatch(l, @"asmsub\s+print_uw\s*\(")) + 1;
        Assert.IsTrue(top.Line > declaration && top.Line <= declaration + 3, $"line {top.Line}, declared on {declaration}");
        StringAssert.Contains(lines[top.Line - 1], "%asm");
        Assert.AreEqual(Source.PresentationHintValue.Deemphasize, top.Source.PresentationHint);

        // out: back in the program; the call was the last thing on its line, so that is the next line
        dap.StepOut();
        dap.WaitForStop();
        AssertAt(dap, "main.start", "calls.p8", "txt.nl()");
    }

    [TestMethod]
    public void BrkStopsAsAnExceptionAtItsLine()
    {
        using var dap = DapClient.Start();
        dap.Launch("brk_noopt");

        var stop = dap.WaitForStop();
        Assert.AreEqual(StoppedEvent.ReasonValue.Exception, stop.Reason, dap.OutputText);
        StringAssert.Contains(stop.Description, "main.crash");
        var stack = dap.StackTrace();
        Assert.AreEqual("main.crash", stack[0].Name);
        Assert.AreEqual(LineOf("brk.p8", "%asm {{"), stack[0].Line);
        Assert.AreEqual("main.start", stack[1].Name);
        Assert.AreEqual(LineOf("brk.p8", "crash()"), stack[1].Line);
        Assert.AreEqual("16", dap.Evaluate("value"));
    }

    [TestMethod]
    public void VariablesInHighRam()
    {
        using var dap = DapClient.Start();
        dap.Launch("calls_high", breakpoints: [LineOf("calls.p8", "uword i = x as uword + 100")]);
        dap.WaitForStop();

        Assert.AreEqual("2.5", dap.Evaluate("main.oneFloat.f"));
        var full = dap.EvaluateFull("main.many.d");
        Assert.AreEqual("4.5", full.Result);
        StringAssert.StartsWith(full.MemoryReference, "0x01A0");
    }

    [TestMethod]
    public void StructVariablesShowAndChange()
    {
        using var dap = DapClient.Start();
        dap.Launch("instances_noopt", breakpoints: [LineOf("instances.p8", "txt.print_ub(local.id)")]);
        dap.WaitForStop();
        AssertAt(dap, "main.start", "instances.p8", "txt.print_ub(local.id)");

        var local = dap.ScopeVariables("Locals")["local"];
        Assert.AreEqual("main.Node", local.Type);
        Assert.AreEqual("9", dap.Variables(local.VariablesReference).Single(v => v.Name == "id").Value);

        var node = dap.ScopeVariables("Block main")["gNode"];
        var fields = dap.Variables(node.VariablesReference).ToDictionary(v => v.Name);
        Assert.AreEqual("-1234", fields["value"].Value);
        Assert.AreEqual("main.gNode.value", fields["value"].EvaluateName);
        Assert.AreEqual("50", dap.SetVariable(node.VariablesReference, "value", "50").Value);
        Assert.AreEqual("50", dap.Evaluate("gNode.value"));
        Assert.AreEqual("8", dap.Evaluate("gNode.next.id"));
    }

    [TestMethod]
    public void BreakpointsMoveToCodeAndOtherFilesAreRefused()
    {
        using var dap = DapClient.Start();
        dap.Launch("types_noopt");

        var response = dap.SetBreakpoints(DapClient.Source("types.p8"), LineOf("types.p8", "ubyte gBss"), LineOf("types.p8", "gBss = 99"));
        Assert.IsTrue(response.Breakpoints.All(b => b.Verified));
        // a declaration has no code: the breakpoint goes to the next line with some
        Assert.AreEqual(LineOf("types.p8", "sub start()") + 1, response.Breakpoints[0].Line);

        var other = dap.SetBreakpoints(DapClient.Source("flow.p8"), 10);
        Assert.IsFalse(other.Breakpoints.Single().Verified);
        dap.WaitForStop();
    }
}
