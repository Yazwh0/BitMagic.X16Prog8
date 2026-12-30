using BitMagic.X16Prog8.Types;
using BitMagic.X16Prog8.Values;
using static BitMagic.X16Prog8.Tests.TestPrograms;

namespace BitMagic.X16Prog8.Tests;

/// <summary>What <see cref="Prog8Program"/> makes of the test programs' builds.</summary>
[TestClass]
public sealed class ProgramTests
{
    private static Prog8Program Types => Load("types_noopt");
    private static Prog8Program Calls => Load("calls_noopt");
    private static Prog8Program Flow => Load("flow_noopt");

    [TestMethod]
    public void StartIsMainStartAndItsFirstLineIsAfterTheSetup()
    {
        var start = Types.Start;
        Assert.IsNotNull(start);
        Assert.AreEqual(("main.start", "p8b_main.p8s_start"), (start.Name, start.AsmName));
        Assert.IsFalse(start.IsLibrary);
        Assert.AreEqual(LineOf("types.p8", "sub start()"), start.Line);
        Assert.AreEqual(AddressOfLine(Types, "types.p8", "ubyte lUbyte = 7"), start.FirstLineAddress);
        // the BSS clearing and variable setup come first, in the prologue, which has no line
        Assert.IsGreaterThan(start.Start, start.FirstLineAddress!.Value);
        Assert.IsNull(Types.LineAt(start.Start));
    }

    [TestMethod]
    public void LinesMapBothWays()
    {
        var line = LineOf("types.p8", "gBss = 99");
        var address = AddressOfLine(Types, "types.p8", "gBss = 99");
        var found = Types.LineAt(address);
        Assert.IsNotNull(found);
        Assert.AreEqual((line, "gBss = 99"), (found.Line, found.Text));
        Assert.AreEqual(Types.Start, found.Subroutine);
        Assert.AreEqual(found, Types.LineAt(found.End - 1));
        Assert.AreNotEqual(found, Types.LineAt(found.End));
        Assert.AreEqual(found, Types.LineStartingAt(address));
        Assert.IsNull(Types.LineStartingAt(address + 1));
    }

    [TestMethod]
    public void DeclarationsHaveNoCode()
    {
        var lines = Types.LinesWithCode(Source("types.p8")).ToHashSet();
        Assert.IsFalse(lines.Contains(LineOf("types.p8", "struct Point {")));
        Assert.IsFalse(lines.Contains(LineOf("types.p8", "ubyte gBss")));
        Assert.IsFalse(lines.Contains(LineOf("types.p8", "%breakpoint")));
        Assert.IsTrue(lines.Contains(LineOf("types.p8", "gBss = 99")));
        Assert.IsFalse(Flow.LinesWithCode(Source("flow.p8")).Contains(LineOf("flow.p8", "ubyte i")));
    }

    [TestMethod]
    public void BreakpointDirectivesAreAtTheNextLine()
    {
        Assert.HasCount(1, Types.Breakpoints);
        Assert.AreEqual(AddressOfLine(Types, "types.p8", "txt.print(\"done\")"), Types.Breakpoints[0]);
    }

    [TestMethod]
    public void TheEntryPointIsWhereTheStubGoes()
    {
        var prg = File.ReadAllBytes(PrgOf("types_noopt"));
        // the stub: link, line number, SYS token $9E, then the address in decimal
        var stub = System.Text.Encoding.ASCII.GetString(prg, 2 + 4, 12);
        var digits = new string(stub.SkipWhile(c => !char.IsDigit(c)).TakeWhile(char.IsDigit).ToArray());
        Assert.AreEqual(int.Parse(digits), Types.EntryPoint);
    }

    [TestMethod]
    public void SubroutinesNestAndTheInnermostIsFound()
    {
        var outer = Calls.Subroutines.Single(s => s.Name == "main.outer");
        var middle = Calls.Subroutines.Single(s => s.Name == "main.outer.middle");
        Assert.IsTrue(outer.Contains(middle.Start));
        Assert.AreEqual(middle, Calls.SubroutineAt(middle.FirstLineAddress!.Value));
        Assert.AreEqual(outer, Calls.SubroutineAt(outer.FirstLineAddress!.Value));
        Assert.AreEqual("middle", middle.ShortName);
        Assert.AreEqual("other.inOther", Calls.Subroutines.Single(s => s.ShortName == "inOther").Name);
    }

    [TestMethod]
    public void LibrarySubroutinesAndLinesAreMarked()
    {
        var print = Types.Subroutines.Single(s => s.Name == "txt.print");
        Assert.IsTrue(print.IsLibrary);
        Assert.IsTrue(Types.Lines.Any(l => l.IsLibrary && l.Subroutine?.Block.IsLibrary == true));
        Assert.IsTrue(Types.SourceFiles.All(f => !f.StartsWith("library:", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void ParametersPassedInRegistersAreStoredBeforeTheFirstLine()
    {
        var oneByte = Calls.Subroutines.Single(s => s.Name == "main.oneByte");
        // the prologue (sta p8v_b) is the declaration line's code, then the first statement
        var entry = Calls.Lines.Single(l => l.IsEntry && l.Subroutine == oneByte);
        Assert.AreEqual(oneByte.Start, entry.Start);
        Assert.AreEqual(entry.End, oneByte.FirstLineAddress);
        Assert.AreEqual(LineOf("calls.p8", "sub oneByte"), entry.Line);
    }

    [TestMethod]
    public void LoopsAndWhenGiveLinesSeveralRanges()
    {
        // a while's condition and its jump back are both its line
        Assert.HasCount(2, Flow.RangesForLine(Source("flow.p8"), LineOf("flow.p8", "while counter < 3")));
        // when's branches come after the else, so out of source order
        var one = AddressOfLine(Flow, "flow.p8", "1 -> txt.print");
        var other = AddressOfLine(Flow, "flow.p8", "else -> txt.print");
        Assert.IsGreaterThan(other, one);
    }

    [TestMethod]
    public void InlineSubroutinesVanishWhenOptimised()
    {
        Assert.IsTrue(Flow.Subroutines.Any(s => s.Name == "main.tiny"));
        Assert.IsFalse(Load("flow_opt").Subroutines.Any(s => s.Name == "main.tiny"));
    }

    [TestMethod]
    [DataRow("instances_noopt")]
    [DataRow("instances_opt")]
    [DataRow("instances_high")]
    public void StructVariablesAreInTheirScopes(string build)
    {
        var program = Load(build);
        CollectionAssert.AreEquivalent(
            new[] { "main.gNode", "main.my_node", "main.gDot", "main.start.local", "shapes.spot", "shapes.go_now.spot", "shapes.go_now.inner.deep", "plain.both", "plain.go.mine" },
            program.Variables.Where(v => v.Type.Kind == TypeKind.Struct).Select(v => v.QualifiedName).ToArray());

        Assert.AreEqual("main.Node", program.Variable("shapes.go_now.inner.deep")!.Type.DisplayName);
        Assert.AreEqual("shapes.Dot", program.Variable("main.gDot")!.Type.DisplayName);
        Assert.AreEqual(11, program.Variable("main.gNode")!.Type.Size);
        Assert.IsFalse(program.Variable("main.gNode")!.IsLibrary);
        Assert.AreEqual("main.Node[3]", program.Variable("main.gNodes")!.Type.DisplayName);
    }

    [TestMethod]
    public void VariablesHaveTheirTypes()
    {
        string TypeOf(string name) => Types.Variable(name)!.Type.DisplayName;

        Assert.AreEqual("bool", TypeOf("main.gBool"));
        Assert.AreEqual("ubyte", TypeOf("main.gUbyte"));
        Assert.AreEqual("byte", TypeOf("main.gByte"));
        Assert.AreEqual("uword", TypeOf("main.gUword"));
        Assert.AreEqual("long", TypeOf("main.gLong"));
        Assert.AreEqual("float", TypeOf("main.gFloat"));
        Assert.AreEqual("str", TypeOf("main.gStr"));
        Assert.AreEqual("ubyte[5]", TypeOf("main.gBytes"));
        Assert.AreEqual("uword[4]", TypeOf("main.gWords"));
        Assert.AreEqual("uword[4] @nosplit", TypeOf("main.gWordsNoSplit"));
        Assert.AreEqual("float[3]", TypeOf("main.gFloats"));
        Assert.AreEqual("byte[3]", TypeOf("main.gSigned"));
        Assert.AreEqual("^^main.Point", TypeOf("main.gPoint"));
        Assert.AreEqual("^^ubyte", TypeOf("main.gBytePtr"));
        Assert.AreEqual("float", TypeOf("main.start.lFloat"));
        Assert.AreEqual("str", TypeOf("main.start.lStr"));

        Assert.AreEqual(6, Types.Variable("main.gStr")!.Type.Length);
        Assert.IsTrue(Types.Variable("main.gWords")!.Type.Split);
        Assert.IsTrue(Types.Variable("main.gZp")!.IsZeroPage);
        Assert.IsFalse(Types.Variable("main.gBytes")!.IsZeroPage);
        Assert.AreEqual(StringEncoding.Iso, Types.Variable("main.gIso")!.Encoding);
        Assert.AreEqual(StringEncoding.Petscii, Types.Variable("main.gStr")!.Encoding);
    }

    [TestMethod]
    public void ConstantsHaveValues()
    {
        var limit = Types.Variable("main.LIMIT")!;
        Assert.IsTrue(limit.IsConstant);
        Assert.AreEqual(("ubyte", 10L), (limit.Type.DisplayName, limit.Constant!.AsInteger(new Memory.ArrayMemory())));

        // never written, so the compiler made it a constant
        var gWord = Types.Variable("main.gWord")!;
        Assert.IsTrue(gWord.IsConstant);
        Assert.AreEqual(("word", -30000L), (gWord.Type.DisplayName, gWord.Constant!.AsInteger(new Memory.ArrayMemory())));
    }

    [TestMethod]
    public void StructsHaveTheirFields()
    {
        var point = Types.Structs.Values.Single(s => s.Name == "main.Point");
        var fields = point.Fields.Select(f => (f.Name, f.Type.DisplayName, f.Offset)).ToArray();
        CollectionAssert.AreEqual(new[] { ("x", "word", 0), ("y", "word", 2), ("colour", "ubyte", 4), ("visible", "bool", 5) }, fields);
        Assert.AreEqual(6, point.Size);
    }

    [TestMethod]
    public void LookupFollowsScopes()
    {
        Assert.AreEqual("main.start.lWord", Types.Lookup("lWord", "main.start")?.QualifiedName);
        Assert.AreEqual("main.gUbyte", Types.Lookup("gUbyte", "main.start")?.QualifiedName);
        Assert.IsNull(Types.Lookup("lWord", "main"));
        Assert.AreEqual("main.start.lWord", Types.Lookup("main.start.lWord", null)?.QualifiedName);
        Assert.AreEqual("cx16.r0", Types.Lookup("cx16.r0", "main.start")?.QualifiedName);
        // a nested subroutine sees its parent's variables
        Assert.AreEqual("main.outer.depth", Calls.Lookup("depth", "main.outer.middle")?.QualifiedName);
    }

    [TestMethod]
    public void GlobalsAreTheProgramsBlockVariables()
    {
        var globals = Types.Globals.Select(v => v.QualifiedName).ToHashSet();
        Assert.IsTrue(globals.Contains("main.gUbyte"));
        Assert.IsTrue(globals.Contains("main.LIMIT"));
        Assert.IsFalse(globals.Contains("main.start.lWord"));
        Assert.IsFalse(globals.Any(g => g.StartsWith("txt.", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void VariablesInHighRamAreBanked()
    {
        var program = Load("calls_high");
        var f = program.Variable("main.oneFloat.f")!;
        Assert.AreEqual(1, Memory.MemoryAddress.BankOf(f.Address!.Value));
        Assert.IsGreaterThanOrEqualTo(0xa000, f.Address!.Value & 0xffff);
        // zero page ones aren't
        Assert.IsNull(Memory.MemoryAddress.BankOf(program.Variable("main.total")!.Address!.Value));
    }

    [TestMethod]
    public void SourcePathsResolveFromWhereTheCompilerRan()
    {
        Assert.IsTrue(Prog8Program.SamePath(Source("types.p8"), Types.ResolveSource("types.p8")!));
        Assert.IsNull(Types.ResolveSource("library:/prog8lib/cx16/textio.p8"));
    }
}

[TestClass]
public sealed class EveryBuildTests
{
    public static IEnumerable<object[]> Builds =>
        Directory.GetDirectories(Path.Combine(TestPrograms.Folder, "out")).Select(Path.GetFileName).Where(d => d!.Contains('_')).Select(d => new object[] { d! });

    [TestMethod]
    [DynamicData(nameof(Builds))]
    public void LinesDontOverlapAndBelongToSubroutines(string build)
    {
        var program = TestPrograms.Load(build);
        var statements = program.Lines.Where(l => !l.IsEntry).OrderBy(l => l.Start).ToList();
        Assert.IsNotEmpty(statements);
        for (var i = 1; i < statements.Count; i++)
            Assert.IsGreaterThanOrEqualTo(statements[i - 1].End, statements[i].Start, $"{statements[i - 1]} overlaps {statements[i]}");

        foreach (var line in statements.Where(l => !l.IsLibrary))
        {
            Assert.IsNotNull(line.Subroutine, $"{line} has no subroutine");
            Assert.IsTrue(line.Subroutine.Contains(line.Start), $"{line} is outside {line.Subroutine}");
            Assert.AreEqual(line, program.LineAt(line.Start));
        }
        Assert.IsNotNull(program.Start?.FirstLineAddress);
    }

    [TestMethod]
    [DynamicData(nameof(Builds))]
    public void LoadsQuickly(string build)
    {
        var files = Build.Prog8BuildFiles.For(TestPrograms.PrgOf(build));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        _ = Prog8Program.Load(files.Prg, new ProgramOptions([TestPrograms.Folder]));
        Assert.IsLessThan(2000, clock.ElapsedMilliseconds, $"{build} took {clock.ElapsedMilliseconds}ms to load");
    }
}
