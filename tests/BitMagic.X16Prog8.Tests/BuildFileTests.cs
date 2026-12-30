using BitMagic.X16Prog8.Build;
using BitMagic.X16Prog8.Values;

namespace BitMagic.X16Prog8.Tests;

[TestClass]
public sealed class BuildFileTests
{
    [TestMethod]
    public void SourceCommentsAreRead()
    {
        var asm = new AsmFile(
        [
            "p8b_main\t.proc",
            "\t; source: types.p8:5   main {",
            "\t; source: library:/prog8lib/cx16/syslib.p8:2027   p8_sys_startup {",
            "\t; source: C:\\Work\\x.p8:12   x = 1",
            "\t; source: ..\\..\\y.p8:3",
            "\t.pend",
        ]);

        var c = asm.SourceComments;
        Assert.HasCount(4, c);
        Assert.AreEqual(("types.p8", 5, "main {"), (c[0].Source, c[0].Line, c[0].Text));
        Assert.AreEqual(("library:/prog8lib/cx16/syslib.p8", 2027), (c[1].Source, c[1].Line));
        Assert.AreEqual(("C:\\Work\\x.p8", 12, "x = 1"), (c[2].Source, c[2].Line, c[2].Text));
        Assert.AreEqual(("..\\..\\y.p8", 3, ""), (c[3].Source, c[3].Line, c[3].Text));
        Assert.AreEqual("p8b_main", asm.ScopeOf(2));
    }

    [TestMethod]
    public void ScopesSectionsAndData()
    {
        var asm = new AsmFile(
        [
            "p8b_main\t.proc",                          // 1
            "p8v_zp \t= 53 \t; zp word",                // 2
            "\tp8c_LIMIT = 10",                         // 3
            "p8v_bytes\t.byte  $01, $02, $03",          // 4
            "p8v_floats",                               // 5
            "\t.byte  $81, $40, $00, $00, $00  ; float", // 6
            "\t.byte  $82, $90, $00, $00, $00  ; float", // 7
            "p8v_str\t; PETSCII:\"hi\"",                // 8
            "\t.byte  $48, $49, $00",                   // 9
            "p8s_start\t.proc",                         // 10
            "\tlda  #1",                                // 11
            "\t.section BSS",                           // 12
            "p8v_f\t.fill  5",                          // 13
            "\t.send BSS",                              // 14
            "\t.pend",                                  // 15
            "\t.pend",                                  // 16
        ]);

        Assert.AreEqual("p8b_main.p8s_start", asm.ScopeOf(11));
        Assert.AreEqual("BSS", asm.SectionOf(13));
        Assert.IsNull(asm.SectionOf(11));
        Assert.IsNull(asm.SectionOf(15));

        var scopes = asm.Scopes;
        Assert.HasCount(2, scopes);
        Assert.AreEqual(("p8b_main", 1, 16, 0), (scopes[0].Path, scopes[0].StartLine, scopes[0].EndLine, scopes[0].Depth));
        Assert.AreEqual(("p8b_main.p8s_start", 10, 15, 1), (scopes[1].Path, scopes[1].StartLine, scopes[1].EndLine, scopes[1].Depth));

        var zp = asm.Equates.Single(e => e.Name == "p8v_zp");
        Assert.AreEqual(("53", "zp word"), (zp.Value, zp.Comment));
        Assert.AreEqual("10", asm.Equates.Single(e => e.Name == "p8c_LIMIT").Value);

        var data = asm.Data.ToDictionary(d => d.FullName);
        Assert.AreEqual(3, data["p8b_main.p8v_bytes"].Size);
        Assert.AreEqual(10, data["p8b_main.p8v_floats"].Size);
        Assert.AreEqual(3, data["p8b_main.p8v_str"].Size);
        Assert.AreEqual("PETSCII:\"hi\"", data["p8b_main.p8v_str"].Comment);
        Assert.AreEqual((5, "BSS"), (data["p8b_main.p8s_start.p8v_f"].Size, data["p8b_main.p8s_start.p8v_f"].Section));
    }

    [TestMethod]
    [DataRow("10", 10L)]
    [DataRow("$ff", 255L)]
    [DataRow("-$04d2", -1234L)]
    [DataRow("%1010", 10L)]
    [DataRow("-7", -7L)]
    public void IntegersIn64tassSyntax(string text, long expected)
    {
        Assert.IsTrue(AsmFile.TryParseInteger(text, out var value));
        Assert.AreEqual(expected, value);
    }

    [TestMethod]
    [DataRow("3", 3L)]
    [DataRow("3 * 1", 3L)]
    [DataRow("4 * 2", 8L)]
    [DataRow("$10 * 5 + 2", 82L)]
    public void FillSizesCanBeExpressions(string text, long expected)
    {
        Assert.IsTrue(AsmFile.TryEvaluate(text, out var value));
        Assert.AreEqual(expected, value);
        // and in a listing as Prog8 14 writes it
        var asm = new AsmFile(["p8b_main\t.proc", "p8v_a\t.fill  " + text + "    ; array of something", "\t.pend"]);
        Assert.AreEqual((int)expected, asm.Data.Single().Size);
    }

    [TestMethod]
    public void AScopeCanCloseAtTheStartOfTheLine()
    {
        // as 14.0's floats has them
        var asm = new AsmFile(["floats\t.proc", "FADDT_NZ .proc", "        jmp  FADDT", ".pend", "\t.pend", "p8b_after\t.proc", "p8v_a\t.byte  ?", "\t.pend"]);
        CollectionAssert.AreEqual(new[] { "floats", "floats.FADDT_NZ", "p8b_after" }, asm.Scopes.Select(s => s.Path).ToArray());
        Assert.AreEqual("p8b_after.p8v_a", asm.Data.Single().FullName);
    }

    [TestMethod]
    public void ArgumentsSplitAtTopLevelCommas()
    {
        var (items, comment) = AsmFile.SplitArguments("<(a, b), ',' , $03 ; note; more");
        CollectionAssert.AreEqual(new[] { "<(a, b)", "','", "$03" }, items);
        Assert.AreEqual("note; more", comment);
    }

    [TestMethod]
    public void TheListingGivesAddressesByAsmLine()
    {
        var listing = new Listing(
        [
            "86\t.0865\ta9 07\t\t\tlda  #7",
            "49\t>0840\t81 40 00 00\t\t.byte  $81, $40, $00, $00, $00",
            "\t>0844\t00",
            "75\t=53\t\t\tp8v_lWord = 53",
            "74\t.085f\t\t\tp8s_start",
        ]);

        Assert.AreEqual(new ListingLine(86, 0x865, 2, false), listing.At(86));
        Assert.AreEqual(new ListingLine(49, 0x840, 5, true), listing.At(49));
        Assert.IsNull(listing.At(75));
        Assert.AreEqual(0, listing.At(74)!.Bytes);
    }

    [TestMethod]
    public void Prog8sListingGivesThe64tassCommand()
    {
        var path = Path.Combine(TestPrograms.Folder, "out", "types_noopt", "types.list");
        var args = Listing.ArgumentsFromProg8Listing(path);
        Assert.IsNotNull(args);
        CollectionAssert.Contains(args.ToList(), "--cbm-prg");
        Assert.IsFalse(args.Any(a => a.StartsWith("--list", StringComparison.Ordinal) || a.EndsWith(".asm", StringComparison.Ordinal) || a == "--output"));
    }

    [TestMethod]
    public void TheLabelFileJoinsScopesWithDots()
    {
        var labels = new LabelFile(["al 85f .p8b_main:p8s_start", "al d0c .p8b_main:p8s_start:p8v_lFloat", "break $918"]);
        Assert.AreEqual(0x85f, labels.AddressOf("p8b_main.p8s_start"));
        Assert.AreEqual(0xd0c, labels.AddressOf("p8b_main.p8s_start.p8v_lFloat"));
        CollectionAssert.AreEqual(new[] { 0x918 }, labels.Breakpoints.ToArray());
    }

    [TestMethod]
    public void TheVarsDumpHasTypesAndZeroPageAddresses()
    {
        var dump = new VarsDump(
        [
            "# cwd: C:\\Work",
            "---- VARIABLES DUMP ----",
            "ZeroPage:",
            "  $35\tword\tp8b_main.p8s_start.p8v_lWord",
            "Static variables (not in ZeroPage):",
            "  uword[] (split)\tp8b_main.p8v_gWords\t",
            "Floats:",
            "  prog8_float_const_0 = -0.5",
            "Memory mapped:",
            "  $0300\tuword\tcbm.IERROR",
        ]);

        Assert.AreEqual("C:\\Work", dump.CompilerDirectory);
        CollectionAssert.AreEqual(new[]
        {
            new DumpedVariable("word", "p8b_main.p8s_start.p8v_lWord", 0x35, DumpSection.ZeroPage),
            new DumpedVariable("uword[] (split)", "p8b_main.p8v_gWords", null, DumpSection.Static),
            new DumpedVariable("uword", "cbm.IERROR", 0x300, DumpSection.MemoryMapped),
        }, dump.Variables.ToArray());
    }

    [TestMethod]
    public void OnlyAVarsHighBuildHasItsBank()
    {
        Assert.AreEqual(1, TestPrograms.Load("calls_high").VarsHighBank);
        Assert.IsNull(TestPrograms.Load("calls_noopt").VarsHighBank);
    }

    [TestMethod]
    [DataRow(0.0)]
    [DataRow(1.5)]
    [DataRow(-2.25)]
    [DataRow(100.0)]
    [DataRow(3.25)]
    [DataRow(-0.001)]
    [DataRow(1e30)]
    public void FloatsRoundTrip(double value)
    {
        var bytes = Mflpt.Encode(value);
        Assert.AreEqual(value, Mflpt.Decode(bytes), Math.Abs(value) * 1e-9);
    }

    [TestMethod]
    public void FloatsMatchWhatProg8Writes()
    {
        // from the .asm: 1.5 is $81 $40 $00 $00 $00, -2.25 is $82 $90 $00 $00 $00
        CollectionAssert.AreEqual(new byte[] { 0x81, 0x40, 0, 0, 0 }, Mflpt.Encode(1.5));
        CollectionAssert.AreEqual(new byte[] { 0x82, 0x90, 0, 0, 0 }, Mflpt.Encode(-2.25));
        CollectionAssert.AreEqual(new byte[] { 0x87, 0x48, 0, 0, 0 }, Mflpt.Encode(100));
    }

    [TestMethod]
    public void PetsciiAsProg8EncodesIt()
    {
        Assert.AreEqual("hello", TextEncoding.Decode([0x48, 0x45, 0x4c, 0x4c, 0x4f], StringEncoding.Petscii));
        Assert.AreEqual("Hi!", TextEncoding.Decode([0xc8, 0x49, 0x21], StringEncoding.Petscii));
        Assert.AreEqual("Iso Text", TextEncoding.Decode("Iso Text"u8, StringEncoding.Iso));
        Assert.AreEqual("a\\x0d", TextEncoding.Decode([0x41, 0x0d], StringEncoding.Petscii));
    }
}
