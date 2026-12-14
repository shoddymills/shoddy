// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Runtime;

namespace Shoddy.Tests;

/// <summary>
/// F01, the type checker: one test per criterion, named by its number.
/// Joins the "golden" collection because S6 runs programs that read the
/// process-global scribbler registry and console input.
/// </summary>
[Collection("golden")]
public class TypeCheckerTests
{
    // ---- helpers ---------------------------------------------------------

    static string Write(string src)
    {
        string dir = Path.Combine(Path.GetTempPath(), "shoddy-tc", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "prog.shoddy");
        File.WriteAllText(path, src);
        return path;
    }

    static string J(params string[] lines) => string.Join('\n', lines) + "\n";

    static (ShoddyProgram Prog, List<TypeMessage> Messages, string File) Check(string src)
    {
        string path = Write(src);
        ShoddyProgram prog = Parser.Parse(Lexer.ReadProgram(path));
        return (prog, TypeChecker.Check(prog, path), path);
    }

    /// <summary>The messages placed in the program's own file: a test about
    /// one rule is not about the machines it includes.</summary>
    static List<TypeMessage> Own(List<TypeMessage> ms, string file) =>
        ms.Where(m => m.File == file).ToList();

    static IEnumerable<Node> Walk(Quot q)
    {
        foreach (Node n in q.Items)
        {
            yield return n;
            if (n.Q != null) foreach (Node x in Walk(n.Q)) yield return x;
            if (n.ElseQ != null) foreach (Node x in Walk(n.ElseQ)) yield return x;
        }
    }

    static IEnumerable<Node> Words(ShoddyProgram prog, string def, string word) =>
        Walk(prog.Defs[def]).Where(n => n.T == NType.Word && n.Str == word);

    static string Run(string src, TextReader input)
    {
        string path = Write(src);
        ShoddyProgram prog = Parser.Parse(Lexer.ReadProgram(path));
        var output = new StringWriter();
        int exit = Weaver.Execute(prog, null, output, input, Array.Empty<string>());
        Assert.True(exit == 0, $"expected exit 0, got {exit}");
        return output.ToString().Replace("\r\n", "\n");
    }

    // ---- S1: every Def, value and field access has a known type ----------

    [Fact]
    public void S1_1_TwoRecursiveDefsWithNoReturnAnnotationAreTriedTogether()
    {
        // The lint knows no effect for either: WriteOne typed alone as
        // leaving one value checks, and Fields fails until both leave none.
        var (prog, ms, _) = Check(J(
            "Def Fields(n As Number)",
            "    If n > 0 Then",
            "        WriteOne(n)",
            "",
            "Def WriteOne(n As Number)",
            "    Print(n)",
            "    Fields(n - 1)",
            "",
            "Def Main()",
            "    Fields(3)"));
        Assert.Empty(ms);
        Assert.False(Lint.DefEffects(prog).ContainsKey("FIELDS"));
        Assert.Equal("[ Number -- ]", prog.DefTypes["FIELDS"]);
        Assert.Equal("[ Number -- ]", prog.DefTypes["WRITEONE"]);
    }


    [Fact]
    public void S1_1_ARecursiveDefWithNoReturnAnnotationLeavesNothing()
    {
        var (prog, ms, _) = Check(J(
            "Type Turn = Go(Steps As Number) | Halt",
            "",
            "Def Next(n As Number) As Turn",
            "    If n > 3 Then",
            "        Halt()",
            "    Else",
            "        Go(n + 1)",
            "",
            "Def Again(n As Number)",
            "    Print(n)",
            "    If n < 9 Then",
            "        Advance(n)",
            "",
            "Def Advance(n As Number)",
            "    Select Case Next(n)",
            "        Case Halt",
            "            Print(\"DONE\")",
            "        Case Go(k)",
            "            Again(k)",
            "",
            "Def Main()",
            "    Again(0)"));
        Assert.Empty(ms);
        Assert.Equal("[ Number -- ]", prog.DefTypes["AGAIN"]);
        Assert.Equal("[ Number -- ]", prog.DefTypes["ADVANCE"]);
    }

    [Fact]
    public void S1_1_ARecursiveDefWithNoEffectKnownIsTriedLeavingNothing()
    {
        // Reckon is no word, so the lint knows no effect for Again or
        // Advance and Again stays untyped; Advance is typed all the same.
        // The unknown word is the one message.
        var (prog, ms, _) = Check(J(
            "Def Again(n As Number)",
            "    If Reckon(n) Then",
            "        Advance(n)",
            "",
            "Def Advance(n As Number)",
            "    If n > 3 Then",
            "        Print(\"DONE\")",
            "    Else",
            "        Again(n + 1)",
            "",
            "Def Main()",
            "    Advance(0)"));
        Assert.Equal("unknown word: RECKON", Assert.Single(ms).Text);
        Assert.False(prog.DefTypes.ContainsKey("AGAIN"));
        Assert.Equal("[ Number -- ]", prog.DefTypes["ADVANCE"]);
    }

    [Fact]
    public void S1_1_AFullyAnnotatedDefHasTheTypeAsWritten()
    {
        var (prog, ms, _) = Check(J(
            "Def Add(a As Number, b As Number) As Number",
            "    a + b",
            "",
            "Def Main()",
            "    Print(Add(1, 2))"));
        Assert.Empty(ms);
        Assert.Equal("[ Number Number -- Number ]", prog.DefTypes["ADD"]);
    }

    [Fact]
    public void S1_2_AnOpenAnnotationOrAMissingReturnIsInferred()
    {
        var (prog, ms, _) = Check(J(
            "Def Size(xs As List)",
            "    Length(xs)",
            "",
            "Def OrElse(o As Option, d)",
            "    Select Case o",
            "        Case Some(v)",
            "            v",
            "        Case None()",
            "            d",
            "",
            "Def Why(r As Result)",
            "    Select Case r",
            "        Case Ok(v)",
            "            \"fine\"",
            "        Case Err(w, at)",
            "            w",
            "",
            "Def Main()",
            "    Print(Size({ 1, 2 }))",
            "    Print(OrElse(Some(3), 4))",
            "    Print(Why(Ok(1)))"));
        Assert.Empty(ms);
        Assert.Equal("[ List Of Any t1 -- Number ]", prog.DefTypes["SIZE"]);
        Assert.Equal("[ Option Of Any t1 Any t1 -- Any t1 ]", prog.DefTypes["ORELSE"]);
        Assert.Equal("[ Result Of Any t1 -- String ]", prog.DefTypes["WHY"]);
    }

    [Fact]
    public void S1_3_ANumberWhereStringIsAnnotatedIsReportedWithItsPlace()
    {
        var (_, ms, file) = Check(J(
            "Def Shout(s As String) As String",
            "    s & \"!\"",
            "",
            "Def Main()",
            "    Print(Shout(1))"));
        TypeMessage m = Assert.Single(ms);
        Assert.Equal(file, m.File);
        Assert.Equal(5, m.Line);
        Assert.Equal(11, m.Col);
        Assert.Equal("expected String, found Number", m.Text);
        Assert.Equal($"{file}:5:11: error: expected String, found Number", m.ToString());
    }

    [Fact]
    public void S1_4_AFieldInTwoTypesIsReadFromTheTypeOfAKnownArgument()
    {
        var (prog, ms, _) = Check(J(
            "Type Gauge",
            "    Tag As Number",
            "",
            "Type Badge",
            "    Tag As String",
            "",
            "Def Reading(g As Gauge)",
            "    Tag(g)",
            "",
            "Def Main()",
            "    Print(Reading(Gauge(3)) + 1)"));
        Assert.Empty(ms);
        Assert.Equal("[ Gauge -- Number ]", prog.DefTypes["READING"]);
        Assert.Equal("Gauge", Assert.Single(Words(prog, "READING", "TAG")).AccessorType);
    }

    [Fact]
    public void S1_5_AFieldInTwoTypesOnAnUnknownArgumentAsksForAnAnnotation()
    {
        var (_, ms, file) = Check(J(
            "Type Gauge",
            "    Tag As Number",
            "",
            "Type Badge",
            "    Tag As String",
            "",
            "Def Reading(g)",
            "    Tag(g)"));
        TypeMessage m = Assert.Single(ms);
        Assert.Equal(file, m.File);
        Assert.Equal(8, m.Line);
        Assert.Equal(5, m.Col);
        Assert.Equal("field Tag is declared in Types Gauge and Badge. Annotate the argument so its Type is known", m.Text);
    }

    static readonly string[] SeqCalls =
    {
        "    Print(Length(Map(xs, Fn(x) => x * 2)))",
        "    Print(Length(Filter(xs, Fn(x) => x > 1)))",
        "    Print(Fold(xs, 0, Fn(a, x) => a + x))",
        "    Each(xs, Print)",
        "    Print(Length(xs))",
        "    Print(IsEmpty(xs))",
        "    Print(First(xs))",
        "    Print(Nth(xs, 2))",
        "    Print(Length(SetNth(xs, 1, 5)))",
        "    Print(Length(Reverse(xs)))",
        "    Print(Length(Concat(xs, xs)))",
        "    Print(Length(Sort(xs)))",
        "    Print(Length(ZipWith(xs, xs, Fn(a, b) => a + b)))",
    };

    [Fact]
    public void S1_6_EachListOrArrayBuiltinTakesTheVersionItsArgumentNeeds()
    {
        var src = new List<string> { "Def OnList()", "    Let xs = { 3, 1, 2 }" };
        src.AddRange(SeqCalls);
        src.Add("");
        src.Add("Def OnArray()");
        src.Add("    Let xs = ToArray({ 3, 1, 2 })");
        src.AddRange(SeqCalls);
        var (prog, ms, _) = Check(J(src.ToArray()));
        Assert.Empty(ms);
        string[] words = { "MAP", "FILTER", "FOLD", "EACH", "LENGTH", "ISEMPTY", "FIRST", "NTH",
                           "SETNTH", "REVERSE", "CONCAT", "SORT", "ZIPWITH" };
        foreach (string w in words)
        {
            Assert.Equal("LIST", Words(prog, "ONLIST", w).First().SeqChoice);
            Assert.Equal("ARRAY", Words(prog, "ONARRAY", w).First().SeqChoice);
        }
    }

    [Fact]
    public void S1_7_PairIsGeneric()
    {
        var (prog, ms, file) = Check(J(
            "Include \"seq.shoddy\"",
            "",
            "Def FirstHalf()",
            "    Fst(Pair(1, \"a\"))",
            "",
            "Def SecondHalf()",
            "    Snd(Pair(1, \"a\"))"));
        Assert.Empty(Own(ms, file));
        Assert.Equal("[ -- Number ]", prog.DefTypes["FIRSTHALF"]);
        Assert.Equal("[ -- String ]", prog.DefTypes["SECONDHALF"]);
    }

    [Fact]
    public void S1_8_ACallOnAnAnnotatedQuotationHasItsResultType()
    {
        var (prog, ms, _) = Check(J(
            "Def Test(p As [ Any t -- Boolean ], x As Any t)",
            "    Call(p, x)"));
        Assert.Empty(ms);
        Assert.Equal("[ [ Any t -- Boolean ] Any t -- Boolean ]", prog.DefTypes["TEST"]);
        Assert.Equal("Boolean", Assert.Single(Words(prog, "TEST", "CALL")).TypeText);
    }

    [Fact]
    public void S1_9_APostfixDefHasTheTypeOfItsStackEffect()
    {
        var (prog, ms, _) = Check(J(
            "Def Square",
            "    DUP *",
            "",
            "Def Greet",
            "    \"hi \" SWAP &"));
        Assert.Empty(ms);
        Assert.Equal("[ Number -- Number ]", prog.DefTypes["SQUARE"]);
        Assert.Equal("[ String -- String ]", prog.DefTypes["GREET"]);
    }

    [Fact]
    public void S1_10_BytesImagesAndTheBitWordsHaveTypes()
    {
        var (prog, ms, _) = Check(J(
            "Def Work() As Number",
            "    Let b = BytesNew(4, 0)",
            "    Let i = ImageNew(2, 2, Color(1, 2, 3))",
            "    BitAnd(6, 3) + BitOr(1, 2) + BitXor(5, 1) + BitCount(7) + BytesLen(b) + ImageWidth(i)"));
        Assert.Empty(ms);
        Assert.Equal("[ -- Number ]", prog.DefTypes["WORK"]);
        Assert.Equal("Bytes", Assert.Single(Words(prog, "WORK", "BYTESNEW")).TypeText);
        Assert.Equal("Image", Assert.Single(Words(prog, "WORK", "IMAGENEW")).TypeText);
    }

    [Fact]
    public void S1_11_AnExpressionWithNoTypeIsReportedAndNotPassedOn()
    {
        var (prog, ms, file) = Check(J(
            "Def Apply",
            "    CALL"));
        TypeMessage m = Assert.Single(ms);
        Assert.Equal(file, m.File);
        Assert.Equal(2, m.Line);
        Assert.Equal(5, m.Col);
        Assert.Equal("cannot work out a type for this expression", m.Text);
        Assert.False(prog.DefTypes.ContainsKey("APPLY"));
    }

    [Fact]
    public void S1_12_ASeqDefTakesAListAndAnArrayAndEachCallSettlesTheChoice()
    {
        var (prog, ms, _) = Check(J(
            "Def Twice(xs As Seq Of Any t) As Number",
            "    Length(xs) * 2",
            "",
            "Def Main()",
            "    Print(Twice({ 1, 2 }))",
            "    Print(Twice(Dim(3, 0)))"));
        Assert.Empty(ms);
        Assert.Equal("[ Any s1 Of Any t -- Number ]", prog.DefTypes["TWICE"]);
        Assert.Equal("SEQ", Assert.Single(Words(prog, "TWICE", "LENGTH")).SeqChoice);
    }

    [Fact]
    public void S1_13_AStringOrBytesWhereSeqIsAnnotatedIsReported()
    {
        var (_, ms, file) = Check(J(
            "Def Twice(xs As Seq Of Any t) As Number",
            "    Length(xs) * 2",
            "",
            "Def Main()",
            "    Print(Twice(\"abc\"))",
            "",
            "Def Other()",
            "    Print(Twice(BytesNew(2, 0)))"));
        Assert.Equal(2, ms.Count);
        Assert.Equal((file, 5, 11, "expected Seq Of Any t, found String"), (ms[0].File, ms[0].Line, ms[0].Col, ms[0].Text));
        Assert.Equal((file, 8, 11, "expected Seq Of Any t, found Bytes"), (ms[1].File, ms[1].Line, ms[1].Col, ms[1].Text));
    }

    [Fact]
    public void S1_14_AnUnknownTypeIsReportedWithTheMachineThatDeclaresIt()
    {
        var (_, ms, file) = Check(J(
            "Def Across(p As Point) As Number",
            "    1",
            "",
            "Def Nowhere(q As Nonesuch) As Number",
            "    2"));
        Assert.Equal(2, ms.Count);
        Assert.Equal((file, 1, 17), (ms[0].File, ms[0].Line, ms[0].Col));
        Assert.Equal("unknown type: Point. It is declared in scribbler.shoddy. Add: Include \"scribbler.shoddy\"", ms[0].Text);
        Assert.Equal((file, 4, 18), (ms[1].File, ms[1].Line, ms[1].Col));
        Assert.Equal("unknown type: Nonesuch. For a type variable, write Any Nonesuch", ms[1].Text);
    }

    [Fact]
    public void S1_15_AnIncludeNamedOnlyInAnnotationsIsNotCalledUnused()
    {
        Lint.Result r = LintTests.LintAgainst("lidt", J(
            "Def Weigh(l As Lid) As Number",
            "    1",
            "",
            "Def Main()",
            "    Print(1)"));
        Assert.DoesNotContain(r.Warnings, w => w.Contains("no word or type from it is used"));
    }

    /// <summary>A machine woven to its own assembly, as mill machine does,
    /// and a program in the same folder that includes it. Each test names its
    /// own machine: assemblies load by path but resolve by simple name.</summary>
    static (string Dll, string Dir) WeaveCrate(string name) => WeaveSource(name, J(
        "Type " + name + "Crate",
        "    Weight As Number",
        "",
        "Def " + name + "Label(c As " + name + "Crate, tag As String) As String",
        "    tag & Str(Weight(c))"));

    /// <summary>A machine of the given source, woven as mill machine weaves
    /// it, in a folder of its own.</summary>
    static (string Dll, string Dir) WeaveSource(string name, string src)
    {
        string dir = Path.Combine(Path.GetTempPath(), "shoddy-tc-machine", Guid.NewGuid().ToString("N"), "machines");
        Directory.CreateDirectory(dir);
        string sb = Path.Combine(dir, name.ToLowerInvariant() + ".shoddy");
        File.WriteAllText(sb, src);
        var built = new MachineSet();
        ShoddyProgram mprog = Parser.Parse(Lexer.ReadProgram(sb, built.TryResolve));
        string dll = Weaver.WeaveMachine(mprog, sb, MillVerbs.MachineOut(sb, null, false), built.Machines);
        return (dll, dir);
    }

    static (ShoddyProgram Prog, List<TypeMessage> Messages, string File) CheckWith(MachineSet set, string dir, string src)
    {
        string f = Path.Combine(dir, "prog-" + Guid.NewGuid().ToString("N") + ".shoddy");
        File.WriteAllText(f, src);
        List<Line> lines = Lexer.ReadProgram(f, set.TryResolve);
        var prog = new ShoddyProgram();
        set.SeedInto(prog);
        Parser.Parse(lines, prog);
        return (prog, TypeChecker.Check(prog, f), f);
    }

    [Fact]
    public void S1_16_AWovenMachineIsCheckedFromItsManifest()
    {
        (string dll, string dir) = WeaveCrate("Tcsix");
        var set = new MachineSet(false, new[] { dll });
        var good = CheckWith(set, dir, J(
            "Include \"tcsix.shoddy\"",
            "",
            "Def Main()",
            "    Print(TcsixLabel(TcsixCrate(3), \"KG \"))"));
        Assert.Empty(good.Messages);

        var bad = CheckWith(set, dir, J(
            "Include \"tcsix.shoddy\"",
            "",
            "Def Main()",
            "    Print(TcsixLabel(TcsixCrate(3), 7))"));
        TypeMessage m = Assert.Single(Own(bad.Messages, bad.File));
        Assert.Equal(4, m.Line);
        Assert.Contains("expected String, found Number", m.Text);
    }

    [Fact]
    public void S1_17_AMachineWhoseManifestHasNoTypesIsRefused()
    {
        string dir = Path.Combine(Path.GetTempPath(), "shoddy-tc-untyped", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string sb = Path.Combine(dir, "oldbox.shoddy");
        File.WriteAllText(sb, J("Def OldBox(n As Number) As Number", "    n + 1"));
        MachineInfo info = Assert.Single(LibraryGen.Generate(new List<string> { sb }, false, null, "").Machines);
        info.Typed = false;
        var set = new MachineSet(false, null);
        set.Register(info);
        var r = CheckWith(set, dir, J(
            "Include \"oldbox.shoddy\"",
            "",
            "Def Main()",
            "    Print(OldBox(1))"));
        Assert.Contains(r.Messages, m =>
            m.Text == "machine oldbox.shoddy has no types in its manifest. Rebuild it with mill machine");
    }

    [Fact]
    public void S1_18_ABodyThatNeedsOneTypeIsRefusedAndTheDefKeepsTheTypeAsWritten()
    {
        var (prog, ms, file) = Check(J(
            "Def Inc(x As Any t) As Any t",
            "    x + 1",
            "",
            "Def Main()",
            "    Print(Inc(\"a\") & \"b\")"));
        TypeMessage m = Assert.Single(ms);
        Assert.Equal((file, 2, 7), (m.File, m.Line, m.Col));
        Assert.Equal("expected Number, found Any t", m.Text);
        Assert.Equal("[ Any t -- Any t ]", prog.DefTypes["INC"]);
    }

    [Fact]
    public void S1_18_AComparisonLimitsAnAnnotatedVariableToNumberOrString()
    {
        var (prog, ms, file) = Check(J(
            "Def Lesser(a As Any t, b As Any t) As Any t",
            "    If a < b Then",
            "        a",
            "    Else",
            "        b",
            "",
            "Def Main()",
            "    Print(Lesser(1, 2))",
            "    Print(Lesser(\"a\", \"b\"))",
            "",
            "Def Other()",
            "    Print(Lesser(True, False))"));
        TypeMessage m = Assert.Single(ms);
        Assert.Equal((file, 12, 11), (m.File, m.Line, m.Col));
        Assert.Equal("expected Number or String, found Boolean", m.Text);
        Assert.Equal("[ Any< t Any< t -- Any< t ]", prog.DefTypes["LESSER"]);
    }

    [Fact]
    public void S1_19_AListOnlyBuiltinOnASeqParameterIsReportedAtTheBuiltin()
    {
        var (_, ms, file) = Check(J(
            "Def Tail(xs As Seq Of Any t)",
            "    Rest(xs)",
            "",
            "Def Main()",
            "    Print(Length(Tail(Dim(2, 0))))"));
        TypeMessage m = Assert.Single(ms);
        Assert.Equal((file, 2, 5), (m.File, m.Line, m.Col));
        Assert.Equal("expected List Of Any t1, found Seq Of Any t", m.Text);
    }

    [Fact]
    public void S1_19_ASeqInAReturnTakesItsKindFromTheBody()
    {
        var (prog, ms, _) = Check(J(
            "Def Doubled(xs As Seq Of Number) As Seq Of Number",
            "    Map(xs, Fn(x) => x * 2)",
            "",
            "Def Main()",
            "    Print(Length(Doubled({ 1, 2 })))",
            "    Print(Length(Doubled(Dim(2, 0))))"));
        Assert.Empty(ms);
        Assert.Equal("[ Any s1 Of Number -- Any s1 Of Number ]", prog.DefTypes["DOUBLED"]);
    }

    [Fact]
    public void S1_20_ADefWithNoTypeHasAMessageAndItsCallersAreStillChecked()
    {
        var (prog, ms, file) = Check(J(
            "Def Spin",
            "    Spin CALL",
            "",
            "Def Main()",
            "    Spin()",
            "    Print(1 + \"a\")"));
        Assert.Equal(2, ms.Count);
        Assert.Equal((file, 1, 5, "cannot work out a type for Def Spin"), (ms[0].File, ms[0].Line, ms[0].Col, ms[0].Text));
        Assert.Equal((file, 6, 13, "expected Number, found String"), (ms[1].File, ms[1].Line, ms[1].Col, ms[1].Text));
        Assert.False(prog.DefTypes.ContainsKey("SPIN"));
    }

    const string UnknownBesideACall =
        "Def Run2(q)\n" +
        "    Call(q)\n" +
        "    Nowhere(1)\n" +
        "\n" +
        "Def Main()\n" +
        "    Run2([ \"x\" PRINT ])\n";

    [Fact]
    public void S1_21_AnUnknownWordBesideACallOfUnknownEffectIsReportedAndNothingIsBuilt()
    {
        var (_, ms, file) = Check(UnknownBesideACall);
        TypeMessage m = Assert.Single(ms);
        Assert.Equal((file, 3, 5, "unknown word: NOWHERE"), (m.File, m.Line, m.Col, m.Text));

        string f = Write(UnknownBesideACall);
        (int code, _, string err) = Mill("check", f);
        Assert.Equal(1, code);
        Assert.Equal($"{f}:3:5: error: unknown word: NOWHERE", Lines(err).Single());

        string outDir = Path.Combine(Path.GetDirectoryName(f)!, "out");
        (int built, _, string said) = Mill("weave", f, "-o", outDir);
        Assert.Equal(1, built);
        Assert.Contains("unknown word: NOWHERE", said);
        Assert.False(Directory.Exists(outDir), $"weave wrote {outDir}");
    }

    [Fact]
    public void S1_22_AWrongArgumentInACallADefMakesToItselfIsReportedAtTheCall()
    {
        var (_, ms, file) = Check(J(
            "Def Count(n As Number) As Number",
            "    If n > 0 Then",
            "        Count(\"a\")",
            "    Else",
            "        0"));
        TypeMessage m = Assert.Single(ms);
        Assert.Equal((file, 3, 9, "expected Number, found String"), (m.File, m.Line, m.Col, m.Text));
    }

    [Fact]
    public void S1_22_AWrongArgumentToAnUnannotatedReturnIsReportedAtTheCall()
    {
        var (_, ms, file) = Check(J(
            "Def Down(n As Number)",
            "    If n > 0 Then",
            "        Down(\"a\")"));
        TypeMessage m = Assert.Single(ms);
        Assert.Equal((file, 3, 9, "expected Number, found String"), (m.File, m.Line, m.Col, m.Text));
    }

    [Fact]
    public void S1_23_ACaseValueOfTheWrongTypeIsReportedAtTheValue()
    {
        var (_, ms, file) = Check(J(
            "Def Rank(s As String) As Number",
            "    Select Case s",
            "        Case \"a\"",
            "            1",
            "        Case 2",
            "            2",
            "        Case Else",
            "            0"));
        TypeMessage m = Assert.Single(ms);
        Assert.Equal((file, 5, 14, "expected String, found Number"), (m.File, m.Line, m.Col, m.Text));
    }

    [Fact]
    public void S1_24_AComparisonOfBooleansNamesTheTypesTheOperatorTakes()
    {
        var (_, ms, file) = Check(J(
            "Def Main()",
            "    Print(True < False)"));
        TypeMessage m = Assert.Single(ms);
        Assert.Equal((file, 2, 16, "expected Number or String, found Boolean"), (m.File, m.Line, m.Col, m.Text));

        var nested = Check(J(
            "Def Main()",
            "    Print(Length(Sort({ True, False })))"));
        Assert.Equal("expected List Of Number or List Of String, found List Of Boolean",
            Assert.Single(nested.Messages).Text);
    }

    const string StopProgram =
        "Include \"tcstop.shoddy\"\n" +
        "\n" +
        "Def Pick(n As Number) As Number\n" +
        "    If n > 0 Then\n" +
        "        n\n" +
        "    Else\n" +
        "        TcstopHalt(\"negative\")\n";

    [Fact]
    public void S1_25_AMachineWordThatAlwaysEndsInErrorIsOneBranchOfAnIf()
    {
        (string dll, string dir) = WeaveSource("Tcstop", J(
            "Def TcstopHalt(why As String)",
            "    Error(\"halt: \" & why)"));
        var woven = CheckWith(new MachineSet(false, new[] { dll }), dir, StopProgram);
        Assert.Empty(woven.Messages);
        Assert.Equal("[ String --! ]", woven.Prog.ExternalDefTypes["TCSTOPHALT"]);
        // And as when the machine is included as source.
        var spliced = CheckWith(new MachineSet(), dir, StopProgram);
        Assert.Empty(spliced.Messages);
    }

    /// <summary>The pages that describe the checker say where a message's
    /// column points and which names are type variables, as the checker
    /// has them: the criteria above hold each placement, and no page
    /// still gives the rule by case.</summary>
    [Fact]
    public void S1_26_ThePagesStateTheColumnAndTheTypeVariableRuleAsTheCheckerHasThem()
    {
        string docs = Path.Combine(RepoRoot.Dir, "docs");
        string Page(string name) => WebUtility.HtmlDecode(
            Regex.Replace(File.ReadAllText(Path.Combine(docs, name)), "<[^>]+>", ""));
        string errors = Page("errors.html"), spec = Page("spec.html"), quick = Page("quickref.html");

        foreach (string page in new[] { errors, spec, quick })
        {
            Assert.Contains("A type variable is written Any and a name", page);
            Assert.Contains("A bare Any is a type of its own each time it is written", page);
            Assert.Contains("read without regard to case", page);
        }
        foreach (string file in Directory.GetFiles(docs, "*.html", SearchOption.AllDirectories))
            Assert.DoesNotMatch("(?i)type variables?[^.]{0,80}lower-?case", File.ReadAllText(file));

        // Where the column points, each as a criterion above holds it.
        Assert.Contains("A wrong argument is placed at the word it is passed to", errors);
        Assert.Contains("A wrong value in an operator's place is placed at the operator", errors);
        Assert.Contains("A Case value of the wrong type is placed at the value", errors);
        Assert.Contains("A missing Case is placed at Select", errors);
        Assert.Contains("A Def that cannot be given a type is placed at the Def's name", errors);
        Assert.Contains("An annotation that cannot be read, an unknown type, and a type variable named for a Type are placed at the annotation", errors);
        Assert.Contains("A body that does not give what the return annotation says is placed at the return annotation", errors);
    }

    [Fact]
    public void S1_27_ATypeNameInAnyCaseIsThatType()
    {
        var (prog, ms, _) = Check(J(
            "Type Gauge",
            "    Level As number",
            "",
            "Def Shout(s As string) As STRING",
            "    s & \"!\"",
            "",
            "Def Total(xs As LIST Of number) As Number",
            "    Fold(xs, 0, Fn(a, x) => a + x)",
            "",
            "Def Reading(g As gauge) As NUMBER",
            "    Level(g)",
            "",
            "Def Declared(s As String, xs As List Of Number, g As Gauge) As Number",
            "    Len(Shout(s)) + Total(xs) + Reading(g)"));
        Assert.Empty(ms);
        Assert.Equal("[ String -- String ]", prog.DefTypes["SHOUT"]);
        Assert.Equal("[ List Of Number -- Number ]", prog.DefTypes["TOTAL"]);
        Assert.Equal("[ Gauge -- Number ]", prog.DefTypes["READING"]);
    }

    [Fact]
    public void S1_28_AnyAndANameIsATypeVariableWhateverItsCase()
    {
        var (prog, ms, _) = Check(J(
            "Def Head(xs As List Of Any item) As any ITEM",
            "    First(xs)",
            "",
            "Def Main()",
            "    Print(Head({ 1, 2 }) + 1)",
            "    Print(Head({ \"a\" }) & \"b\")"));
        Assert.Empty(ms);
        Assert.Equal("[ List Of Any item -- Any item ]", prog.DefTypes["HEAD"]);

        // Two names are two types.
        var two = Check(J(
            "Def Pick(a As Any x, b As Any y) As Any X",
            "    b"));
        Assert.Equal("expected Any x, found Any y", Assert.Single(two.Messages).Text);
    }

    [Fact]
    public void S1_29_ABareUnknownNameIsAnUnknownTypeAndSaysToWriteAny()
    {
        var (_, ms, file) = Check(J(
            "Def One(s As strng) As Number",
            "    1",
            "",
            "Def Two(x As t) As Number",
            "    2"));
        Assert.Equal(2, ms.Count);
        Assert.Equal((file, 1, 14, "unknown type: strng. For a type variable, write Any strng"),
            (ms[0].File, ms[0].Line, ms[0].Col, ms[0].Text));
        Assert.Equal((file, 4, 14, "unknown type: t. For a type variable, write Any t"),
            (ms[1].File, ms[1].Line, ms[1].Col, ms[1].Text));
    }

    [Fact]
    public void S1_30_EachBareAnyIsATypeOfItsOwn()
    {
        var (prog, ms, _) = Check(J(
            "Def Both(a As Any, b As Any) As Number",
            "    1",
            "",
            "Def Main()",
            "    Print(Both(1, \"a\"))"));
        Assert.Empty(ms);
        Assert.Equal("[ Any t1 Any t2 -- Number ]", prog.DefTypes["BOTH"]);

        // Held as a named variable is: one bare Any is not another.
        var held = Check(J(
            "Def Second(a As Any, b As Any) As Number",
            "    If a = b Then",
            "        1",
            "    Else",
            "        2"));
        Assert.Equal("expected Any, found Any", Assert.Single(held.Messages).Text);
    }

    [Fact]
    public void S1_31_AnyAndTheNameOfATypeIsRefused()
    {
        var (_, ms, file) = Check(J(
            "Type Gauge",
            "    Level As Number",
            "",
            "Def Bad(x As Any Number) As Number",
            "    1",
            "",
            "Def Worse(g As Any gauge) As Number",
            "    2"));
        Assert.Equal(2, ms.Count);
        Assert.Equal((file, 4, 14, "a type variable cannot be named Number, which is a Type"),
            (ms[0].File, ms[0].Line, ms[0].Col, ms[0].Text));
        Assert.Equal((file, 7, 16, "a type variable cannot be named gauge, which is a Type"),
            (ms[1].File, ms[1].Line, ms[1].Col, ms[1].Text));
    }

    [Fact]
    public void S1_32_AVariableInAMessageIsWrittenAnyAndAName()
    {
        var (_, ms, _) = Check(J(
            "Def Keep(x As Any item, n As Number) As Number",
            "    x + n",
            "",
            "Def Main()",
            "    Print(Length(1))"));
        Assert.Equal(2, ms.Count);
        Assert.Equal("expected Number, found Any item", ms[0].Text);
        Assert.Equal("expected Seq Of Any t1, found Number", ms[1].Text);
    }

    [Fact]
    public void S1_33_TheWordAnyAndAnAnnotationsAnyDoNotMeet()
    {
        var (prog, ms, file) = Check(J(
            "Include \"seq.shoddy\"",
            "",
            "Def Has(xs As List Of Any t, p As [ Any t -- Boolean ]) As Boolean",
            "    Any(xs, p)",
            "",
            "Def Main()",
            "    Print(Has({ 1, 2 }, Fn(x) => x > 1))"));
        Assert.Empty(Own(ms, file));
        Assert.Equal("[ List Of Any t [ Any t -- Boolean ] -- Boolean ]", prog.DefTypes["HAS"]);
    }

    [Fact]
    public void S1_34_ASumTypeWhoseUnannotatedFieldsHoldItselfIsWalked()
    {
        var (prog, ms, _) = Check(J(
            "Type Tree = Leaf | Node(L, V, R)",
            "",
            "Def Size(t)",
            "    Select Case t",
            "        Case Leaf",
            "            0",
            "        Case Node(l, v, r)",
            "            Size(l) + 1 + Size(r)",
            "",
            "Def Main()",
            "    Print(Size(Node(Node(Leaf(), 1, Leaf()), 2, Leaf())))"));
        Assert.Empty(ms);
        Assert.Equal("[ Tree Of Any t1 -- Number ]", prog.DefTypes["SIZE"]);
    }

    [Fact]
    public void S1_35_ALambdaBoundByALetInADefIsUsedAtTwoTypes()
    {
        var (_, ms, _) = Check(J(
            "Def Main()",
            "    Let same = Fn(x) => x",
            "    Print(Call(same, 1) + 1)",
            "    Print(Call(same, \"a\") & \"b\")"));
        Assert.Empty(ms);

        // A lambda that holds a value of the Def is general only in what
        // is its own.
        var (_, held, file) = Check(J(
            "Def Main()",
            "    Let n = 1",
            "    Let add = Fn(x) => x + n",
            "    Print(Call(add, \"a\"))"));
        TypeMessage m = Assert.Single(held);
        Assert.Equal((file, 4, "expected Number, found String"), (m.File, m.Line, m.Text));
    }

    [Fact]
    public void S1_36_ADefThatComparesPassedWhereBooleansGoIsReportedAtTheCall()
    {
        // The parameters a and b share their names with the Defs A and B,
        // and a parameter is not a call to the Def of its name.
        string[] lesser =
        {
            "Def Lesser(a, b)",
            "    If a < b Then",
            "        a",
            "    Else",
            "        b",
            "",
        };
        var alone = Check(J(lesser));
        Assert.Empty(alone.Messages);
        var (prog, ms, file) = Check(J(lesser.Concat(new[]
        {
            "Def OnBools(f As [ Boolean Boolean -- Boolean ]) As Boolean",
            "    Call(f, True, False)",
            "",
            "Def OnNumbers(f As [ Number Number -- Number ]) As Number",
            "    Call(f, 1, 2)",
            "",
            "Def A()",
            "    Print(OnBools(Lesser))",
            "",
            "Def B()",
            "    Print(OnNumbers(Lesser))",
        }).ToArray()));
        TypeMessage m = Assert.Single(ms);
        Assert.Equal((file, 14, 11, "expected Number or String, found Boolean"), (m.File, m.Line, m.Col, m.Text));
        Assert.Equal(alone.Prog.DefTypes["LESSER"], prog.DefTypes["LESSER"]);

        // The same, for a Def whose header holds the variable.
        string[] least =
        {
            "Def Least(x As Any t, y As Any t) As Any t",
            "    If x < y Then",
            "        x",
            "    Else",
            "        y",
            "",
        };
        var leastAlone = Check(J(least));
        Assert.Empty(leastAlone.Messages);
        var held = Check(J(least.Concat(new[]
        {
            "Def OnBools(f As [ Boolean Boolean -- Boolean ]) As Boolean",
            "    Call(f, True, False)",
            "",
            "Def Main()",
            "    Print(OnBools(Least))",
        }).ToArray()));
        TypeMessage h = Assert.Single(held.Messages);
        Assert.Equal((held.File, 11, 11, "expected Number or String, found Boolean"), (h.File, h.Line, h.Col, h.Text));
        Assert.Equal(leastAlone.Prog.DefTypes["LEAST"], held.Prog.DefTypes["LEAST"]);
    }

    [Fact]
    public void S1_37_ATypeCannotTakeANameAnAnnotationGivesAMeaning()
    {
        foreach (string name in new[] { "number", "STRING", "Boolean", "bytes", "IMAGE", "Scribbler", "list", "ARRAY", "seq", "any" })
        {
            var (_, ms, file) = Check(J(
                $"Type {name}",
                "    Inner As String",
                "",
                "Def Get(n As Number) As String",
                "    Inner(n)",
                "",
                "Def Main()",
                $"    Print(Get({name}(\"a\")))"));
            TypeMessage m = Assert.Single(ms);
            Assert.Equal((file, 1, 6, $"a Type cannot be named {name}, which an annotation already gives a meaning"),
                (m.File, m.Line, m.Col, m.Text));
        }

        // A constructor of a sum type is a Type.
        var ctor = Check(J(
            "Type Shape = Circle(R As Number) | String(Words As String)",
            "",
            "Def Main()",
            "    Print(Words(String(\"a\")))"));
        TypeMessage c = Assert.Single(ctor.Messages);
        Assert.Equal((ctor.File, 1, 36, "a Type cannot be named String, which an annotation already gives a meaning"),
            (c.File, c.Line, c.Col, c.Text));

        // The name as written decides, in a file included under a namespace.
        string main = Write(J(
            "Include \"kinds.shoddy\" As K",
            "",
            "Def Main()",
            "    Print(1)"));
        string kinds = Path.Combine(Path.GetDirectoryName(main)!, "kinds.shoddy");
        File.WriteAllText(kinds, J("Type Seq", "    Inner As Number"));
        List<TypeMessage> inc = TypeChecker.Check(Parser.Parse(Lexer.ReadProgram(main)), main);
        TypeMessage k = Assert.Single(inc);
        Assert.Equal((kinds, 1, 6, "a Type cannot be named Seq, which an annotation already gives a meaning"),
            (k.File, k.Line, k.Col, k.Text));

        // Option and Result are the language's own Types: a second
        // declaration of either is a duplicate, placed at its name.
        foreach (string decl in new[] { "Type Option = Yes | No", "Type result = Good | Bad" })
        {
            string p = Write(J(decl, "", "Def Main()", "    Print(1)"));
            var e = Assert.Throws<ShoddyError>(() => Parser.Parse(Lexer.ReadProgram(p)));
            Assert.StartsWith("duplicate definition of ", e.Message);
            Assert.Equal((p, 1, 6), (e.File, e.Line, e.Col));
        }
    }

    [Fact]
    public void S1_38_ALanguageTypeNameIsRefusedInAFileIncludedUnderANamespace()
    {
        string Refusal(string file)
        {
            (int code, _, string err) = Mill("check", file);
            Assert.Equal(1, code);
            return Lines(err).Single();
        }
        foreach (string name in new[] { "Option", "result", "SOME", "None", "ok", "Err", "InputText", "scribblerraw" })
            foreach ((string decl, int col) in new[] { ($"Type {name}", 6), ($"Type Kind = Other | {name}", 21) })
            {
                string body = decl.Contains('=') ? J(decl) : J(decl, "    Inner As Number");
                string text = $"duplicate definition of {name.ToUpperInvariant()}. It is already declared as Type";
                // In the main file, as before.
                string own = Write(body + J("", "Def Main()", "    Print(1)"));
                Assert.Equal($"{own}:1:{col}: error: {text}", Refusal(own));
                // In a file included under a namespace: the same, in that file.
                string main = Write(J("Include \"kinds.shoddy\" As K", "", "Def Main()", "    Print(1)"));
                string kinds = Path.Combine(Path.GetDirectoryName(main)!, "kinds.shoddy");
                File.WriteAllText(kinds, body);
                Assert.Equal($"{kinds}:1:{col}: error: {text}", Refusal(main));
            }

        // Only a Type or a constructor: a Def of one of these names in a
        // namespaced file is the namespace's own, as before.
        string m2 = Write(J("Include \"words.shoddy\" As W", "", "Def Main()", "    Print(1)"));
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(m2)!, "words.shoddy"),
            J("Def Some(n As Number) As Number", "    n"));
        (int ok, _, string okErr) = Mill("check", m2);
        Assert.Equal((0, ""), (ok, okErr));
    }

    [Fact]
    public void S1_39_ATypeCannotBeNamedOf()
    {
        foreach (string name in new[] { "Of", "of", "OF" })
        {
            var (_, ms, file) = Check(J($"Type {name}", "    Inner As Number", "", "Def Main()", "    Print(1)"));
            TypeMessage m = Assert.Single(ms);
            Assert.Equal((file, 1, 6, $"a Type cannot be named {name}, which an annotation already gives a meaning"),
                (m.File, m.Line, m.Col, m.Text));
        }

        // A constructor of a sum type is a Type.
        var ctor = Check(J(
            "Type Shape = Circle(R As Number) | Of(W As Number)",
            "",
            "Def Main()",
            "    Print(1)"));
        TypeMessage c = Assert.Single(ctor.Messages);
        Assert.Equal((ctor.File, 1, 36, "a Type cannot be named Of, which an annotation already gives a meaning"),
            (c.File, c.Line, c.Col, c.Text));
    }

    [Fact]
    public void S1_40_AnIfWithNoConditionInADefWithAParameterListIsRefused()
    {
        const string text = "IF needs a condition before THEN";
        string f = Write(J("Def M()", "    If Then", "        Print(1)", "    Print(2)", "", "Def Main()", "    M()"));
        (int code, _, string err) = Mill("check", f);
        Assert.Equal((1, $"{f}:2:5: error: {text}"), (code, Lines(err).Single()));

        // Nothing is built.
        string outDir = Path.Combine(Path.GetDirectoryName(f)!, "out");
        (int bc, _, string berr) = Mill("weave", f, "-o", outDir);
        Assert.Equal((1, $"ERROR (prog.shoddy:2): {text}"), (bc, Lines(berr).Single()));
        Assert.False(Directory.Exists(outDir), $"weave wrote {outDir}");

        // A value left on the line above is no condition either.
        string g = Write(J("Def M(n As Number)", "    n > 0", "    If Then", "        Print(1)", "", "Def Main()", "    M(3)"));
        (int gc, _, string gerr) = Mill("check", g);
        Assert.Equal((1, $"{g}:3:5: error: {text}"), (gc, Lines(gerr).Single()));

        // A condition between If and Then is read as before.
        Assert.Empty(Check(J("Def M(n As Number)", "    If n > 0 Then", "        Print(1)", "", "Def Main()", "    M(3)")).Messages);

        // A postfix Def takes its condition from the stack, as before.
        Assert.Empty(Check(J(
            "Def Sign",
            "    0 <",
            "    If Then",
            "        \"below\"",
            "    Else",
            "        \"not below\"",
            "",
            "Def Main()",
            "    Print(Sign(3))")).Messages);
    }

    [Fact]
    public void S1_42_ABareNameTwoNamespacesDeclareIsOneMessageThatNamesThem()
    {
        const string text = "unknown word: THING. It is declared in namespaces A and B. Write THING In A or THING In B";
        string Program(string use)
        {
            string main = Write(J("Include \"a.shoddy\" As A", "Include \"b.shoddy\" As B", "", "Def Main()", "    Print(" + use + ")"));
            string dir = Path.GetDirectoryName(main)!;
            File.WriteAllText(Path.Combine(dir, "a.shoddy"), J("Def Thing() As Number", "    1"));
            File.WriteAllText(Path.Combine(dir, "b.shoddy"), J("Def Thing() As Number", "    2"));
            return main;
        }

        // mill check: one line, at the name, and nothing else for it.
        string f = Program("Thing()");
        (int code, _, string err) = Mill("check", f);
        Assert.Equal((1, $"{f}:5:11: error: {text}"), (code, Lines(err).Single()));

        // A build prints the same line, counts it as an unknown word, and
        // writes nothing.
        string outDir = Path.Combine(Path.GetDirectoryName(f)!, "out");
        (int bc, _, string berr) = Mill("weave", f, "-o", outDir);
        Assert.Equal(1, bc);
        Assert.Equal(new[] { $"{f}:5:11: error: {text}" }, Lines(berr).Where(l => l.Contains(": error: ")));
        Assert.Equal("ERROR: 1 unknown word: nothing was built", Lines(berr).Last());
        Assert.False(Directory.Exists(outDir), $"weave wrote {outDir}");

        // Passed as a value, the same.
        string g = Program("Map({ 1 }, Thing)");
        (int gc, _, string gerr) = Mill("check", g);
        Assert.Equal((1, $"{g}:5:22: error: {text}"), (gc, Lines(gerr).Single()));

        // Written In one of them, it is that one's.
        foreach (string q in new[] { "A", "B" })
        {
            (int ok, _, string okErr) = Mill("check", Program($"Thing In {q}()"));
            Assert.Equal((0, ""), (ok, okErr));
        }
    }

    [Fact]
    public void S1_43_AVariantNamedEmptyIsRefusedAtItsName()
    {
        foreach (string name in new[] { "Empty", "empty", "EMPTY" })
        {
            string text = $"a Type cannot be named {name}: Case Empty is the empty-list pattern";
            RefusedInEveryKindOfFile(J($"Type Box = Full(Item) | {name}"), 1, 25, text);
            RefusedInEveryKindOfFile(J($"Type Box = {name}(Item) | Full"), 1, 12, text);
            RefusedInEveryKindOfFile(J($"Type {name}", "    Inner As Number"), 1, 6, text);
        }

        // The list pattern is read as before.
        Assert.Empty(Check(J(
            "Def Count(xs As List Of Number) As Number",
            "    Select Case xs",
            "        Case Empty",
            "            0",
            "        Case Prepend(h, t)",
            "            1 + Count(t)",
            "",
            "Def Main()",
            "    Print(Count({ 1, 2 }))")).Messages);
    }

    [Fact]
    public void S1_41_ATypeNamedTIsAcceptedBesideTheLanguagesOwnAnnotations()
    {
        string use = J(
            "Def Twice(v As T) As T",
            "    T(Level(v) * 2)",
            "",
            "Def Get(o As Option Of T) As Number",
            "    Select Case o",
            "        Case Some(v)",
            "            Level(v)",
            "        Case None()",
            "            0",
            "",
            "Def Main()",
            "    Print(Level(Twice(T(2))))",
            "    Print(Get(Some(T(1))))");
        void Clean(string main)
        {
            ShoddyProgram prog = Parser.Parse(Lexer.ReadProgram(main));
            Assert.Empty(TypeChecker.Check(prog, main));
            (int code, _, string err) = Mill("check", main);
            Assert.Equal((0, ""), (code, err));
        }
        foreach (string name in new[] { "T", "t" })
        {
            string decl = J($"Type {name}", "    Level As Number", "");

            // In the main file.
            Clean(Write(decl + use));

            // In an included file, plain and under a namespace.
            foreach (string ns in new[] { "", " As K" })
            {
                string main = Write(J($"Include \"part.shoddy\"{ns}", "") + use);
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(main)!, "part.shoddy"), decl);
                Clean(main);
            }
        }

        // A sum type of that name.
        Clean(Write(J(
            "Type T = Leaf | Node(V As Number)",
            "",
            "Def Weigh(x As T) As Number",
            "    Select Case x",
            "        Case Leaf()",
            "            0",
            "        Case Node(v)",
            "            v",
            "",
            "Def Main()",
            "    Print(Weigh(Node(3)) + Weigh(Leaf()))")));

        // The program's own annotation still may not name a variable for it.
        var (_, ms, file) = Check(J(
            "Type T",
            "    Level As Number",
            "",
            "Def Bad(x As Any t) As Number",
            "    1"));
        TypeMessage m = Assert.Single(ms);
        Assert.Equal((file, 4, 14, "a type variable cannot be named t, which is a Type"),
            (m.File, m.Line, m.Col, m.Text));
    }

    // ---- S2: a missing case in a match on a sum type ---------------------

    [Fact]
    public void S2_1_AnOptionMatchWithoutNoneIsReported()
    {
        var (_, ms, file) = Check(J(
            "Def Get(o As Option) As Number",
            "    Select Case o",
            "        Case Some(v)",
            "            v"));
        TypeMessage m = Assert.Single(ms);
        Assert.Equal((file, 2, 5), (m.File, m.Line, m.Col));
        Assert.Equal("Select Case on Option has no Case for None and no Case Else", m.Text);
    }

    [Fact]
    public void S2_2_AResultMatchWithoutErrIsReported()
    {
        var (_, ms, file) = Check(J(
            "Def Get(r As Result) As Number",
            "    Select Case r",
            "        Case Ok(v)",
            "            v"));
        TypeMessage m = Assert.Single(ms);
        Assert.Equal((file, 2, 5), (m.File, m.Line, m.Col));
        Assert.Equal("Select Case on Result has no Case for Err and no Case Else", m.Text);
    }

    [Fact]
    public void S2_3_AMatchWithEveryCaseOrACaseElseHasNoMessage()
    {
        var (_, ms, _) = Check(J(
            "Type Shape = Circle(R As Number) | Square(S As Number)",
            "",
            "Def Area(s As Shape) As Number",
            "    Select Case s",
            "        Case Circle(r)",
            "            3 * r * r",
            "        Case Square(side)",
            "            side * side",
            "",
            "Def Get(o As Option) As Number",
            "    Select Case o",
            "        Case Some(v)",
            "            v",
            "        Case Else",
            "            0"));
        Assert.Empty(ms);
    }

    [Fact]
    public void S2_4_AMatchMissingOneConstructorOfADeclaredTypeIsReported()
    {
        var (_, ms, file) = Check(J(
            "Type Shape = Circle(R As Number) | Square(S As Number) | Strip(W As Number, H As Number)",
            "",
            "Def Area(s As Shape) As Number",
            "    Select Case s",
            "        Case Circle(r)",
            "            3 * r * r",
            "        Case Square(side)",
            "            side * side"));
        TypeMessage m = Assert.Single(ms);
        Assert.Equal((file, 4, 5), (m.File, m.Line, m.Col));
        Assert.Equal("Select Case on Shape has no Case for Strip and no Case Else", m.Text);
    }

    [Fact]
    public void S2_5_AMatchThroughANestedPatternThatHasEveryCaseHasNoMessage()
    {
        var (_, ms, _) = Check(J(
            "Def Deep(o As Option Of Option Of Number) As Number",
            "    Select Case o",
            "        Case Some(Some(n))",
            "            n",
            "        Case Some(None())",
            "            0",
            "        Case None",
            "            0 - 1"));
        Assert.Empty(ms);
    }

    [Fact]
    public void S2_6_ACaseMissingInsideAPatternIsReported()
    {
        var (_, ms, file) = Check(J(
            "Type Holder",
            "    Slot As Option Of Number",
            "",
            "Def Peek(h As Holder) As Number",
            "    Select Case h",
            "        Case Holder(Some(n))",
            "            n"));
        TypeMessage m = Assert.Single(ms);
        Assert.Equal((file, 5, 5), (m.File, m.Line, m.Col));
        Assert.Equal("Select Case on Holder has no Case for Holder(None) and no Case Else", m.Text);

        // Inside a sum type's own case, beside a case missing whole.
        var both = Check(J(
            "Def Deep(o As Option Of Option Of Number) As Number",
            "    Select Case o",
            "        Case Some(Some(n))",
            "            n"));
        Assert.Equal("Select Case on Option has no Case for Some(None) and None and no Case Else",
            Assert.Single(both.Messages).Text);
    }

    // ---- S5: a program with any checker message is refused at build -----

    /// <summary>The mill, in process, as either build's entry point runs a
    /// pure verb: its exit code and what it printed.</summary>
    static (int Code, string Out, string Err) Mill(params string[] args)
    {
        var opt = new MillVerbs.Options();
        MillVerbs.Command cmd = MillVerbs.Parse(MillVerbs.StripFlags(args, opt))!;
        TextWriter oldOut = Console.Out, oldErr = Console.Error;
        var o = new StringWriter();
        var e = new StringWriter();
        Console.SetOut(o);
        Console.SetError(e);
        int code;
        try
        {
            try { code = MillVerbs.RunPure(cmd, opt); }
            catch (ShoddyError x) { code = MillVerbs.Report(x); }
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldErr);
        }
        return (code, o.ToString(), e.ToString());
    }

    /// <summary>Two checker messages, on lines 5 and 8: one in each Def.</summary>
    static readonly string TwoTypeErrors = J(
        "Def Named(s As String) As String",
        "    s",
        "",
        "Def One()",
        "    Print(Named(3))",
        "",
        "Def Main()",
        "    Print(Named(4))",
        "    One()");

    static string[] Lines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    [Fact]
    public void S5_1_ABuildOfAProgramWithACheckerMessageIsRefused()
    {
        string f = Write(TwoTypeErrors);
        string dir = Path.GetDirectoryName(f)!;
        foreach (string verb in new[] { "weave", "machine" })
        {
            string outDir = Path.Combine(dir, verb + "-out");
            (int code, _, string err) = Mill(verb, f, "-o", outDir);
            Assert.Equal(1, code);
            Assert.Contains($"{f}:5:", err);
            Assert.Contains($"{f}:8:", err);
            Assert.Contains("2 type errors: nothing was built", err);
            Assert.False(Directory.Exists(outDir), $"{verb} wrote {outDir}");
        }
        // mill run reads the program through the same pipeline, and runs
        // nothing when it refuses.
        TextWriter oldErr = Console.Error;
        Console.SetError(new StringWriter());
        try { Assert.Throws<ShoddyError>(() => MillVerbs.ParseWithMachines(f, new MillVerbs.Options())); }
        finally { Console.SetError(oldErr); }
        // And a library built from a folder holding it.
        (int libCode, string libOut, _) = Mill("gen", "--library", dir);
        Assert.Equal(1, libCode);
        Assert.Equal("", libOut);
    }

    [Fact]
    public void S5_2_CheckPrintsEveryMessageAsFileLineColumnAndFails()
    {
        string f = Write(TwoTypeErrors);
        (int code, string output, string err) = Mill("check", f);
        Assert.Equal(1, code);
        Assert.Equal("", output);
        string[] lines = Lines(err);
        Assert.Equal(2, lines.Length);
        Assert.Matches($"^{Regex.Escape(f)}:5:[0-9]+: error: .*expected String, found Number", lines[0]);
        Assert.Matches($"^{Regex.Escape(f)}:8:[0-9]+: error: .*expected String, found Number", lines[1]);
        Assert.Equal(new[] { f }, Directory.GetFileSystemEntries(Path.GetDirectoryName(f)!));
    }

    [Fact]
    public void S5_3_CheckOfACleanProgramPrintsNothingAndSucceeds()
    {
        string f = Write(J(
            "Def Named(s As String) As String",
            "    s",
            "",
            "Def Main()",
            "    Print(Named(\"three\"))"));
        (int code, string output, string err) = Mill("check", f);
        Assert.Equal(0, code);
        Assert.Equal("", output);
        Assert.Equal("", err);
        Assert.Equal(new[] { f }, Directory.GetFileSystemEntries(Path.GetDirectoryName(f)!));
    }

    [Fact]
    public void S5_5_CheckPrintsAnUnknownWordAtItsOwnLineAndColumn()
    {
        string f = Write(J(
            "Def Main()",
            "    Print(Nowhere(1))"));
        (int code, _, string err) = Mill("check", f);
        Assert.Equal(1, code);
        Assert.Equal($"{f}:2:11: error: unknown word: NOWHERE", Lines(err).Single());
    }

    [Fact]
    public void S5_6_CheckPrintsAParseErrorAtTheLineAndColumnTheParserRefused()
    {
        // One token at fault: the message is at that token.
        string f = Write(J(
            "Def Main(1)",
            "    Print(1)"));
        (int code, _, string err) = Mill("check", f);
        Assert.Equal(1, code);
        Assert.Equal($"{f}:1:10: error: expected parameter name, got '1'", Lines(err).Single());

        // No one token at fault: the first token of the line.
        string g = Write(J(
            "Def Main()",
            "    Print(1)",
            "  Let x = 2"));
        (int code2, _, string err2) = Mill("check", g);
        Assert.Equal(1, code2);
        Assert.StartsWith($"{g}:3:3: error: ", Lines(err2).Single());
    }

    [Fact]
    public void S5_7_CheckPrintsAnUnknownWordAndATypeMessageInOneFile()
    {
        string f = Write(J(
            "Def One()",
            "    Print(Nowhere(1))",
            "",
            "Def Two()",
            "    Print(1 + \"a\")"));
        (int code, _, string err) = Mill("check", f);
        Assert.Equal(1, code);
        Assert.Equal(new[]
        {
            $"{f}:2:11: error: unknown word: NOWHERE",
            $"{f}:5:13: error: expected Number, found String",
        }, Lines(err));
    }

    [Fact]
    public void S5_8_CheckPrintsARefusalOfOneTokenAtThatToken()
    {
        void At(string src, int line, int col, string text)
        {
            string f = Write(src);
            (int code, _, string err) = Mill("check", f);
            Assert.Equal(1, code);
            Assert.Equal($"{f}:{line}:{col}: error: {text}", Lines(err).Single());
        }
        // An unclosed bracket, at the end of the file and where the next
        // Def begins.
        At(J("Def Main()", "    Print(1 + 2"), 2, 10, "unclosed '('");
        At(J("Def One()", "    Print(1 + 2", "Def Main()", "    One()"), 2, 10, "unclosed '('");
        // An unterminated string, at its opening quote.
        At(J("Def Main()", "    Print(\"abc)"), 2, 11, "unterminated string literal");
        // A ] with no [.
        At(J("Def Main", "    1 2 ] +"), 2, 9, "] without matching [");
        // An unexpected token in an expression, on its own line and on a
        // line a bracket continues.
        At(J("Def Main()", "    Print(1 + )"), 2, 15, "unexpected ')' in expression");
        At(J("Def Main()", "    Print(1 +", "        )"), 3, 9, "unexpected ')' in expression");

        // A refusal in an included file is placed in that file.
        string main = Write(J("Include \"shout.shoddy\"", "", "Def Main()", "    Shout()"));
        string shout = Path.Combine(Path.GetDirectoryName(main)!, "shout.shoddy");
        File.WriteAllText(shout, J("Def Shout()", "    Print(\"abc)"));
        (int c2, _, string e2) = Mill("check", main);
        Assert.Equal(1, c2);
        Assert.Equal($"{shout}:2:11: error: unterminated string literal", Lines(e2).Single());
    }

    [Fact]
    public void S5_9_ABuildPrintsAnUnknownWordAndATypeMessageAndBuildsNothing()
    {
        string f = Write(J(
            "Def One()",
            "    Print(Nowhere(1))",
            "",
            "Def Two()",
            "    Print(1 + \"a\")"));
        string[] both =
        {
            $"{f}:2:11: error: unknown word: NOWHERE",
            $"{f}:5:13: error: expected Number, found String",
        };
        const string ending = "1 unknown word and 1 type error: nothing was built";
        string[] Errors(string err) => Lines(err).Where(l => !l.Contains(": warning: ")).ToArray();
        string dir = Path.GetDirectoryName(f)!;
        foreach (string verb in new[] { "weave", "machine" })
        {
            string outDir = Path.Combine(dir, verb + "-out");
            (int code, string output, string err) = Mill(verb, f, "-o", outDir);
            Assert.Equal(1, code);
            Assert.Equal("", output);
            Assert.Equal(both.Append("ERROR: " + ending), Errors(err));
            Assert.False(Directory.Exists(outDir), $"{verb} wrote {outDir}");
        }
        // mill run reads the program through the same gate, and runs
        // nothing when it refuses.
        TextWriter oldErr = Console.Error;
        var e = new StringWriter();
        Console.SetError(e);
        ShoddyError x;
        try { x = Assert.Throws<ShoddyError>(() => MillVerbs.ParseWithMachines(f, new MillVerbs.Options())); }
        finally { Console.SetError(oldErr); }
        Assert.Equal(both, Errors(e.ToString()));
        Assert.Equal(ending, x.Message);
        // So does a library built from the folder that holds it.
        (int libCode, string libOut, string libErr) = Mill("gen", "--library", dir);
        Assert.Equal(1, libCode);
        Assert.Equal("", libOut);
        Assert.Equal(both.Append("ERROR: " + ending), Errors(libErr));
    }

    /// <summary>The real mill, started as the terminal starts it: its exit
    /// code and what it printed on stderr. <paramref name="lib"/> names the
    /// machine sources' folder, the checkout's own when null.</summary>
    static (int Code, string Err) RealMill(string? lib, params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = Path.GetDirectoryName(args[^1])! };
        psi.ArgumentList.Add(TestHost.MillDll);
        foreach (string a in args) psi.ArgumentList.Add(a);
        psi.Environment["SHODDYLIB"] = lib ?? Path.Combine(RepoRoot.Dir, "machines");
        psi.Environment.Remove("SHODDYLIBBIN");
        (int code, _, string err) = ProcessRun.Capture(psi);
        return (code, err.Replace("\r\n", "\n"));
    }

    /// <summary>A debug launch through the real mill, as the editor's
    /// adapter starts it: whether it launched, and the message the editor
    /// shows when it did not.</summary>
    static (bool Launched, string? Message) DebugLaunch(string prog)
    {
        using var s = PerchSession.Start(Path.GetDirectoryName(prog)!, prog);
        s.Request("launch", new Dictionary<string, object?> { ["program"] = prog });
        bool launched;
        string? message;
        using (JsonDocument r = s.WaitForResponse("launch"))
        {
            launched = r.RootElement.GetProperty("success").GetBoolean();
            message = r.RootElement.TryGetProperty("message", out JsonElement m) ? m.GetString() : null;
        }
        s.Finish();
        return (launched, message);
    }

    [Fact]
    public void S5_10_CheckPrintsAMissingIncludeAtItsFileNameInTheFileThatHoldsIt()
    {
        // In the main file.
        string f = Write(J("' the parts", "Include \"nope.shoddy\"", "", "Def Main()", "    Print(1)"));
        string dir = Path.GetDirectoryName(f)!;
        string want = $"{f}:2:9: error: cannot open '{Path.Combine(dir, "nope.shoddy")}'";
        (int code, _, string err) = Mill("check", f);
        Assert.Equal(1, code);
        Assert.Equal(want, Lines(err).Single());

        // In an included file, under a namespace.
        string main = Write(J("Include \"part.shoddy\"", "", "Def Main()", "    Part()"));
        string d2 = Path.GetDirectoryName(main)!;
        string part = Path.Combine(d2, "part.shoddy");
        File.WriteAllText(part, J("Def Part()", "    Print(1)", "", "Include \"gone.shoddy\" As G"));
        (int c2, _, string e2) = Mill("check", main);
        Assert.Equal(1, c2);
        Assert.Equal($"{part}:4:9: error: cannot open '{Path.Combine(d2, "gone.shoddy")}'", Lines(e2).Single());

        // A name that is a folder cannot be opened either.
        string g = Write(J("Include \"sub.shoddy\"", "", "Def Main()", "    Print(1)"));
        string sub = Path.Combine(Path.GetDirectoryName(g)!, "sub.shoddy");
        Directory.CreateDirectory(sub);
        (int c3, _, string e3) = Mill("check", g);
        Assert.Equal(1, c3);
        Assert.Equal($"{g}:1:9: error: cannot open '{sub}'", Lines(e3).Single());

        // A build prints the place in its own form.
        (int bc, _, string berr) = Mill("weave", f, "-o", Path.Combine(dir, "out"));
        Assert.Equal(1, bc);
        Assert.Equal($"ERROR (prog.shoddy:2): cannot open '{Path.Combine(dir, "nope.shoddy")}'", Lines(berr).Single());

        // The real mill places it the same way.
        (int rc, string rerr) = RealMill(null, "check", f);
        Assert.Equal(1, rc);
        Assert.Equal(want, Lines(rerr).Single());

        // An Include of a machine in no compiled library is placed at its
        // file name too.
        string lib = Path.Combine(dir, "lib");
        Directory.CreateDirectory(lib);
        File.WriteAllText(Path.Combine(lib, "lonely.shoddy"), J("Def Lonely()", "    Print(1)"));
        string h = Path.Combine(dir, "machined.shoddy");
        File.WriteAllText(h, J("Def Main()", "    Lonely()", "", "Include \"lonely.shoddy\""));
        (int mc, string merr) = RealMill(lib, "check", h);
        Assert.Equal(1, mc);
        Assert.StartsWith($"{h}:4:9: error: machine lonely.shoddy is in no compiled library", Lines(merr).Single());
    }

    [Fact]
    public void S5_11_CheckPrintsARefusalThatOneTokenCausesAtThatToken()
    {
        const string include = "expected INCLUDE \"FILE\" or INCLUDE \"FILE\" AS NAMESPACE at left margin";
        const string let = "expected LET NAME = expression";
        const string type = "expected TYPE NAME or TYPE NAME = VARIANT | ...";
        void At(string main, string file, int line, int col, string text)
        {
            (int code, _, string err) = Mill("check", main);
            Assert.Equal(1, code);
            Assert.Equal($"{file}:{line}:{col}: error: {text}", Lines(err).Single());
        }
        (string Src, int Col, string Text)[] faults =
        {
            ("Include q.shoddy", 9, include),                // a file name not quoted
            ("Include \"q.shoddy\" Under Q", 20, include),   // a word where As goes
            ("Include \"q.shoddy\" Under", 20, include),
            ("Include \"q.shoddy\" As \"Q\"", 23, include),  // a namespace quoted
            ("Include \"q.shoddy\" As Q R", 25, include),    // a word after the namespace
            ("Let x 5 + 1", 7, let),                        // a top-level Let with no =
            ("Type P Q", 8, type),                          // a word after a Type's name
            ("Type P Q = A | B", 8, type),
        };
        foreach ((string src, int col, string text) in faults)
        {
            // In the main file.
            string f = Write(J(src, "", "Def Main()", "    Print(1)"));
            At(f, f, 1, col, text);
            // In an included file.
            string main = Write(J("Include \"part.shoddy\"", "", "Def Main()", "    Print(1)"));
            string part = Path.Combine(Path.GetDirectoryName(main)!, "part.shoddy");
            File.WriteAllText(part, J("Def Part()", "    Print(1)", "", src));
            At(main, part, 4, col, text);
        }

        // A Let with no = inside a Def, in the main file and in an included one.
        string inDef = J("Def Part()", "    Let x 5 + 1", "    Print(x)");
        string g = Write(inDef + J("", "Def Main()", "    Part()"));
        At(g, g, 2, 11, let);
        string m2 = Write(J("Include \"part.shoddy\"", "", "Def Main()", "    Part()"));
        string p2 = Path.Combine(Path.GetDirectoryName(m2)!, "part.shoddy");
        File.WriteAllText(p2, inDef);
        At(m2, p2, 2, 11, let);
    }

    [Fact]
    public void S5_12_ACaseWithNothingAfterItIsAMessageNotACrash()
    {
        string f = Write(J("Def Main()", "    Print(F(1))", "", "Def F(o)", "    Select Case o", "        Case", "            0"));
        string dir = Path.GetDirectoryName(f)!;
        string want = $"{f}:6:9: error: malformed CASE";

        // mill check, in process and the real mill.
        (int code, _, string err) = Mill("check", f);
        Assert.Equal((1, want), (code, Lines(err).Single()));
        (int rc, string rerr) = RealMill(null, "check", f);
        Assert.Equal((1, want), (rc, Lines(rerr).Single()));

        // A build, in process and the real mill's run.
        (int bc, _, string berr) = Mill("weave", f, "-o", Path.Combine(dir, "out"));
        Assert.Equal((1, "ERROR (prog.shoddy:6): malformed CASE"), (bc, Lines(berr).Single()));
        (int runc, string runerr) = RealMill(null, "run", f);
        Assert.Equal(1, runc);
        Assert.Contains("ERROR (prog.shoddy:6): malformed CASE", runerr);

        // A debug launch is refused with the message, and the mill lives
        // to answer it.
        Assert.Equal((false, want), DebugLaunch(f));

        // An Include with nothing after it is a message too.
        string g = Write(J("Include", "", "Def Main()", "    Print(1)"));
        string bare = $"{g}:1:1: error: expected INCLUDE \"FILE\" or INCLUDE \"FILE\" AS NAMESPACE at left margin";
        (int gc, _, string gerr) = Mill("check", g);
        Assert.Equal((1, bare), (gc, Lines(gerr).Single()));
        (int grc, string grerr) = RealMill(null, "check", g);
        Assert.Equal((1, bare), (grc, Lines(grerr).Single()));
        Assert.Equal((false, bare), DebugLaunch(g));
    }

    [Fact]
    public void S5_13_ADebugLaunchShowsTheProblemAsMillCheckPrintsIt()
    {
        // What a launch shows: the first line mill check prints, and how many
        // more there are.
        void Same(string prog, string? first = null)
        {
            (_, _, string err) = Mill("check", prog);
            string[] lines = Lines(err);
            if (first != null) Assert.Equal(first, lines[0]);
            string want = lines.Length == 1
                ? lines[0]
                : $"{lines[0]} (and {lines.Length - 1} more: mill check lists them)";
            Assert.Equal((false, want), DebugLaunch(prog));
        }

        // A type error in the main file.
        string a = Write(J("Def Main()", "    Print(1 + \"a\")"));
        Same(a, $"{a}:2:13: error: expected Number, found String");

        // A type error in an included file.
        string b = Write(J("Include \"typed.shoddy\"", "", "Def Main()", "    Print(1)"));
        string typed = Path.Combine(Path.GetDirectoryName(b)!, "typed.shoddy");
        File.WriteAllText(typed, J("Def Other()", "    Print(1)", "    Print(2)", "    Print(1 + \"a\")"));
        Same(b, $"{typed}:4:13: error: expected Number, found String");

        // A parse error in an included file.
        string c = Write(J("Include \"part.shoddy\"", "", "Def Main()", "    Print(1)"));
        string part = Path.Combine(Path.GetDirectoryName(c)!, "part.shoddy");
        File.WriteAllText(part, J("Def Other()", "    Print(1 + )"));
        Same(c, $"{part}:2:15: error: unexpected ')' in expression");

        // A refusal of a whole line, at its first token.
        string d = Write(J("Def Main()", "    Print(1)", "  Let x = 2"));
        Same(d);
        Assert.StartsWith($"{d}:3:3: error: ", DebugLaunch(d).Message);

        // Two problems: the first, and the count of the rest.
        string e = Write(J("Def Main()", "    Print(Nowhere(1))", "", "Def Two()", "    Print(1 + \"a\")"));
        Same(e, $"{e}:2:11: error: unknown word: NOWHERE");
    }

    /// <summary>What mill check prints for a fault written in the main file,
    /// in a plain include and in a file included As a namespace: one line,
    /// at the fault's own line and column, in the file that holds it.</summary>
    static void RefusedInEveryKindOfFile(string src, int line, int col, string text)
    {
        void At(string main, string file, int at)
        {
            (int code, _, string err) = Mill("check", main);
            Assert.Equal((1, $"{file}:{at}:{col}: error: {text}"), (code, Lines(err).Single()));
        }
        string tail = J("", "Def Main()", "    Print(1)");
        string f = Write(src + tail);
        At(f, f, line);
        foreach (string ns in new[] { "", " As K" })
        {
            string main = Write(J($"Include \"part.shoddy\"{ns}") + tail);
            string part = Path.Combine(Path.GetDirectoryName(main)!, "part.shoddy");
            File.WriteAllText(part, J("Def Part()", "    Print(1)", "") + src);
            At(main, part, line + 3);
        }
    }

    [Fact]
    public void S5_14_CheckPrintsAWordOutOfPlaceAfterSelectOrCaseElseAtThatWord()
    {
        // A word where Case goes, after Select.
        RefusedInEveryKindOfFile(
            J("Def F(o)", "    Select o", "        Case Else", "            0"), 2, 12, "expected 'CASE', got O");
        RefusedInEveryKindOfFile(
            J("Def F(o)", "    Select Cas o", "        Case Else", "            0"), 2, 12, "expected 'CASE', got CAS");

        // A token after Case Else.
        RefusedInEveryKindOfFile(
            J("Def F(o)", "    Select Case o", "        Case Else 1", "            0"), 3, 19, "unexpected '1' after CASE ELSE");
        RefusedInEveryKindOfFile(
            J("Def F(o)", "    Select Case o", "        Case Else Print(1)", "            0"), 3, 19, "unexpected 'PRINT' after CASE ELSE");
        RefusedInEveryKindOfFile(
            J("Def F(o)", "    Select Case o", "        Case Else,", "            0"), 3, 18, "unexpected ',' after CASE ELSE");

        // A Select with nothing after it, or nothing after its Case, is the
        // line's own refusal.
        foreach (string head in new[] { "Select", "Select Case" })
            RefusedInEveryKindOfFile(
                J("Def F(o)", "    " + head, "        Case Else", "            0"), 2, 5, "expected SELECT CASE expression");
    }

    [Fact]
    public void S5_15_ATypeLineWithNoNameIsRefusedAtItsEqualsInEveryKindOfFile()
    {
        foreach (string src in new[] { "Type =", "Type = A", "Type = A | B" })
            RefusedInEveryKindOfFile(J(src), 1, 6, "TYPE has no name");

        // A Type with nothing after its = is the line's own refusal.
        RefusedInEveryKindOfFile(J("Type P ="), 1, 1, "expected TYPE NAME or TYPE NAME = VARIANT | ...");
    }

    [Fact]
    public void S5_17_ANameThatIsNotAWordIsRefusedAtThatToken()
    {
        // The name of a Let inside a Def.
        RefusedInEveryKindOfFile(J("Def F()", "    Let 5 = 1", "    Print(1)"), 2, 9, "LET expects a name, got '5'");
        RefusedInEveryKindOfFile(J("Def F()", "    Let \"x\" = 1", "    Print(1)"), 2, 9, "LET expects a name, got 'x'");

        // The name of a Def.
        RefusedInEveryKindOfFile(J("Def 5()", "    Print(1)"), 1, 5, "DEF expects a name, got '5'");
        RefusedInEveryKindOfFile(J("Def \"F\"()", "    Print(1)"), 1, 5, "DEF expects a name, got 'F'");
        RefusedInEveryKindOfFile(J("Def ,()", "    Print(1)"), 1, 5, "DEF expects a name, got ','");

        // The name of a Type.
        RefusedInEveryKindOfFile(J("Type 5", "    X As Number"), 1, 6, "TYPE expects a name, got '5'");
        RefusedInEveryKindOfFile(J("Type \"P\"", "    X As Number"), 1, 6, "TYPE expects a name, got 'P'");
        RefusedInEveryKindOfFile(J("Type 5 = A | B"), 1, 6, "TYPE expects a name, got '5'");

        // A trailing comma in a constructor pattern, refused at the ) where
        // the next pattern should stand.
        RefusedInEveryKindOfFile(J(
            "Def F(o As Option Of Number) As Number",
            "    Select Case o",
            "        Case Some(n,)",
            "            n",
            "        Case Else",
            "            0"), 3, 21, "pattern expects names or TYPE(...), got ')'");

        // Names that are words are read as before.
        Assert.Empty(Check(J(
            "Type P",
            "    X As Number",
            "",
            "Def F(o As Option Of P) As Number",
            "    Let n = 1",
            "    Select Case o",
            "        Case Some(P(x))",
            "            x + n",
            "        Case Else",
            "            n",
            "",
            "Def Main()",
            "    Print(F(Some(P(2))))")).Messages);
    }

    [Fact]
    public void S5_18_ATypeNamedAsAKeywordIsRefusedAtItsName()
    {
        foreach (string kw in new[] { "As", "then", "DEF", "Redef", "If", "Else", "Case", "Select", "Where",
                                      "Let", "Fn", "In", "With", "Take", "Type", "Include" })
        {
            string text = $"a Type cannot be named {kw}, which is a keyword";
            RefusedInEveryKindOfFile(J($"Type {kw}", "    Inner As Number"), 1, 6, text);
            RefusedInEveryKindOfFile(J($"Type Kind = Other | {kw}"), 1, 21, text);
            RefusedInEveryKindOfFile(J($"Type Kind = {kw}(Inner) | Other"), 1, 13, text);
        }
    }

    [Fact]
    public void S5_19_ATypeNamedInThatAnAnnotationNamesIsRefusedAtItsName()
    {
        foreach (string name in new[] { "In", "in", "IN" })
        {
            string text = $"a Type cannot be named {name}, which is a keyword";
            foreach (string ann in new[] { name, $"List Of {name}", $"Option Of {name}",
                                           $"[ {name} -- {name} ]", $"[ Number {name} -- ]" })
            {
                // The Type above the annotation, and below it.
                RefusedInEveryKindOfFile(J($"Type {name}", "    Inner As Number", "",
                    $"Def F(x As {ann}) As Number", "    1"), 1, 6, text);
                RefusedInEveryKindOfFile(J($"Def F(x As {ann}) As Number", "    1", "",
                    $"Type {name}", "    Inner As Number"), 4, 6, text);
                // A constructor of that name.
                RefusedInEveryKindOfFile(J($"Type Kind = Other | {name}", "",
                    $"Def F(x As {ann}) As Number", "    1"), 1, 21, text);
            }
        }

        // With no Type of that name, In in an annotation is an unknown
        // type, and the type variable its message names is read.
        Assert.Equal("unknown type: In. For a type variable, write Any In",
            Assert.Single(Check(J("Def F(x As In) As Number", "    1")).Messages).Text);
        Assert.Empty(Check(J("Def F(x As Any In) As Any In", "    x", "",
                             "Def Main()", "    Print(F(1))")).Messages);

        // A qualified name is read as before, in an annotation and in a
        // stack effect.
        string main = Write(J("Include \"g.shoddy\" As K", "",
            "Def F(g As Gauge In K) As Gauge In K", "    g", "",
            "Def H(f As [ Gauge In K -- Gauge In K ], g As Gauge In K) As Gauge In K", "    Call(f, g)"));
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(main)!, "g.shoddy"), J("Type Gauge", "    Level As Number"));
        ShoddyProgram prog = Parser.Parse(Lexer.ReadProgram(main));
        Assert.Empty(TypeChecker.Check(prog, main));
    }

    [Fact]
    public void S5_20_ALibraryBuildPrintsTheMessagesOfEverySource()
    {
        string prog = Write(J("Include \"part.shoddy\"", "", "Def Three()", "    Print(1 + \"a\")"));
        string dir = Path.GetDirectoryName(prog)!;
        File.WriteAllText(Path.Combine(dir, "part.shoddy"), J("Def One()", "    Print(Nowhere(1))"));
        string other = Path.Combine(dir, "other.shoddy");
        File.WriteAllText(other, J("Def Four()", "    Print(\"b\" & 2)"));
        string[] Errors(string err) => Lines(err).Where(l => !l.Contains(": warning: ")).ToArray();

        // What mill check prints for each source: other.shoddy's, then
        // prog.shoddy's, which holds part.shoddy's unknown word.
        var want = new List<string>();
        foreach (string f in new[] { other, prog })
        {
            (int code, _, string err) = Mill("check", f);
            Assert.Equal(1, code);
            want.AddRange(Errors(err));
        }
        Assert.Equal(3, want.Count);
        want.Add("ERROR: 1 unknown word and 2 type errors: nothing was built");

        string outDir = Path.Combine(dir, "out");
        foreach (string[] args in new[]
        {
            new[] { "gen", "--library", "-o", Path.Combine(outDir, "lib.cs"), dir },
            new[] { "gen", "--library", "--debug", "-o", Path.Combine(outDir, "libd.cs"), dir },
            new[] { "library", "-o", Path.Combine(outDir, "lib.dll"), dir },
            new[] { "library", "--debug", "-o", Path.Combine(outDir, "libd.dll"), dir },
        })
        {
            (int code, string output, string err) = Mill(args);
            Assert.Equal(1, code);
            Assert.Equal("", output);
            Assert.Equal(want, Errors(err));
            Assert.False(Directory.Exists(outDir), $"{string.Join(' ', args)} wrote {outDir}");
        }

        // The real mill prints the same.
        foreach (string[] args in new[]
        {
            new[] { "gen", "--library", "-o", Path.Combine(outDir, "lib.cs"), dir },
            new[] { "library", "-o", Path.Combine(outDir, "lib.dll"), dir },
        })
        {
            (int code, string err) = RealMill(null, args);
            Assert.Equal(1, code);
            Assert.Equal(want, Errors(err));
            Assert.False(Directory.Exists(outDir), $"the real {args[0]} wrote {outDir}");
        }
    }

    /// <summary>The VS Code page says what a real window showed: a
    /// SHODDYLIB set only in a workspace's terminal.integrated.env reaches
    /// none of the mills the extension starts, Weave File's among them, and
    /// no statement on the page, the troubleshooting table's included, says
    /// otherwise.</summary>
    [Fact]
    public void S3_7_TheVsCodePageAgreesWithTheLibraryEachCommandLinks()
    {
        string page = Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(
            File.ReadAllText(Path.Combine(RepoRoot.Dir, "docs", "vscode.html")), "<[^>]+>", "")), @"\s+", " ");
        Assert.Contains("A SHODDYLIB set in a workspace's terminal.integrated.env reaches none of them.", page);
        Assert.Contains("Setting it only in a workspace's terminal.integrated.env changes none of the six", page);
        Assert.DoesNotMatch("(?i)works on Weave File but fails", page);
        Assert.Equal(2, Regex.Matches(page, @"terminal\.integrated\.env").Count);
    }

    [Fact]
    public void S5_16_ALibraryFolderHoldingAFileThatCannotBeReadIsAMessageNotACrash()
    {
        string dir = Path.GetDirectoryName(Write(J("Def Fine() As Number", "    1")))!;
        string locked = Path.Combine(dir, "locked.shoddy");
        File.WriteAllText(locked, J("Def Locked() As Number", "    1"));
        // Windows has no mode to take away: the file is held open, unshared.
        using FileStream? held = OperatingSystem.IsWindows()
            ? new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None)
            : null;
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(locked, UnixFileMode.None);
        try
        {
            // A user who may read every file has none it cannot read.
            try { File.ReadAllText(locked); return; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            string outDir = Path.Combine(dir, "out");
            foreach (string[] args in new[]
            {
                new[] { "gen", "--library", "-o", Path.Combine(outDir, "lib.cs"), dir },
                new[] { "library", "-o", Path.Combine(outDir, "lib.dll"), dir },
            })
            {
                (int code, string err) = RealMill(null, args);
                Assert.Equal((1, $"ERROR: cannot open '{locked}'"), (code, Lines(err).Single()));
                Assert.False(Directory.Exists(outDir), $"{args[0]} wrote {outDir}");
            }
        }
        finally
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Fact]
    public void S5_4_ALinterWarningIsPrintedAndTheBuildStands()
    {
        string f = Write(J(
            "Type Census",
            "    Aloft As Number",
            "    Landed As Number",
            "",
            "Def Show(c As Census)",
            "    Print(Landed(c))",
            "",
            "Def Bad(f As Number) As Number",
            "    Let landed = f + 1",
            "    landed",
            "",
            "Def Main()",
            "    Print(Bad(1))",
            "    Show(Census(1, 2))"));
        string outDir = Path.Combine(Path.GetDirectoryName(f)!, "out");
        (int code, _, string err) = Mill("weave", f, "-o", outDir);
        Assert.Equal(0, code);
        Assert.Contains("shadows", err);
        Assert.DoesNotContain("error:", err);
        Assert.True(File.Exists(Path.Combine(outDir, "prog.dll")));
    }

    // ---- the errors page: each type error is what the checker says -------

    /// <summary>A program as a build reads it: the checker's messages in its
    /// own file, and the words the linter finds unknown.</summary>
    static (List<TypeMessage> Messages, List<string> Unknown) CheckAsBuilt(string src)
    {
        string path = Write(src);
        List<Line> lines = Lexer.ReadProgram(path);
        ShoddyProgram prog = Parser.Parse(lines);
        Lint.Result lint = Lint.Run(prog, lines);
        return (Own(TypeChecker.Check(prog, path), path), lint.UnknownWords.Select(u => u.Item1).ToList());
    }

    /// <summary>Each entry under Types on the errors page: its broken program
    /// gives that entry's message and no other, and its fixed program
    /// passes. An entry whose programs are shell commands is not a
    /// program to check.</summary>
    [Fact]
    public void TheErrorsPageTypeEntriesAreWhatTheCheckerSays()
    {
        string page = File.ReadAllText(Path.Combine(RepoRoot.Dir, "docs", "errors.html"));
        int from = page.IndexOf("<h3 id=\"types\">", StringComparison.Ordinal);
        int to = page.IndexOf("<h2 id=\"lint\">", from, StringComparison.Ordinal);
        Assert.True(from >= 0 && to > from, "the errors page has a Types section");
        string[] entries = page[from..to].Split("<div class=\"err\">")[1..];
        Assert.True(entries.Length >= 7, $"{entries.Length} entries");
        int checkedPairs = 0;
        foreach (string entry in entries)
        {
            string emsg = Regex.Match(entry, "<p class=\"emsg\">(.*?)</p>", RegexOptions.Singleline).Groups[1].Value;
            Regex[] says = Regex.Matches(emsg, "<code>(.*?)</code>", RegexOptions.Singleline)
                .Select(m => new Regex("^" + string.Join(".+",
                    Regex.Split(WebUtility.HtmlDecode(m.Groups[1].Value), @"\{[^}]*\}").Select(Regex.Escape)) + "$"))
                .ToArray();
            string Code(string kind) => WebUtility.HtmlDecode(Regex.Match(entry,
                $"<div class=\"{kind}\"><b>\\w+</b><pre><code>(.*?)</code></pre>", RegexOptions.Singleline).Groups[1].Value) + "\n";
            string bad = Code("bad"), good = Code("good");
            if (bad.StartsWith('$')) continue;

            (List<TypeMessage> badMs, List<string> badUnknown) = CheckAsBuilt(bad);
            Assert.True(badMs.Count > 0, $"no message for:\n{bad}");
            foreach (TypeMessage m in badMs)
                Assert.True(says.Any(r => r.IsMatch(m.Text)), $"'{m.Text}' is not the entry's message, for:\n{bad}");
            Assert.Empty(badUnknown);

            (List<TypeMessage> goodMs, List<string> goodUnknown) = CheckAsBuilt(good);
            Assert.True(goodMs.Count == 0, $"'{string.Join("; ", goodMs.Select(m => m.Text))}' for the fix:\n{good}");
            Assert.Empty(goodUnknown);
            checkedPairs++;
        }
        Assert.Equal(entries.Length - 1, checkedPairs);
    }

    /// <summary>A program on a page: Fragment when it is not a whole
    /// program (it does not parse, or names a word it does not define),
    /// else the checker's first message, or null when it is clean.</summary>
    static (bool Fragment, string? First) Judge(string src)
    {
        try
        {
            var (ms, unknown) = CheckAsBuilt(src);
            return unknown.Count > 0 ? (true, null) : (false, ms.Count == 0 ? null : ms[0].Text);
        }
        catch (ShoddyError) { return (true, null); }
    }

    /// <summary>S4, for the examples the document gates compile: every
    /// whole program on the errors page that is a fix passes the checker,
    /// and a Broken one the checker refuses has an entry that names the
    /// refusal, so the page never shows a stop a build no longer reaches.
    /// The Types entries are held to their messages above. The worked
    /// examples on the bytes page pass too.</summary>
    [Fact]
    public void S4_2_EveryExampleTheDocumentGatesCompileIsWhatTheCheckerSays()
    {
        string page = File.ReadAllText(Path.Combine(RepoRoot.Dir, "docs", "errors.html"));
        int typesAt = page.IndexOf("<h3 id=\"types\">", StringComparison.Ordinal);
        int lintAt = page.IndexOf("<h2 id=\"lint\">", StringComparison.Ordinal);
        var wrong = new List<string>();
        int pairs = 0, at = 0;
        foreach (string entry in page.Split("<div class=\"err\""))
        {
            int start = at;
            at += entry.Length + "<div class=\"err\"".Length;
            if (start > typesAt && start < lintAt) continue;
            string text = WebUtility.HtmlDecode(entry);
            var bads = Regex.Matches(entry, "<div class=\"bad\"><b>Broken</b><pre><code>(.*?)</code></pre>", RegexOptions.Singleline);
            var goods = Regex.Matches(entry, "<div class=\"good\"><b>Fixed</b><pre><code>(.*?)</code></pre>", RegexOptions.Singleline);
            for (int k = 0; k < Math.Min(bads.Count, goods.Count); k++)
            {
                string bad = WebUtility.HtmlDecode(bads[k].Groups[1].Value) + "\n";
                string good = WebUtility.HtmlDecode(goods[k].Groups[1].Value) + "\n";
                var b = Judge(bad);
                var g = Judge(good);
                if (b.Fragment || g.Fragment) continue;
                pairs++;
                if (g.First != null) wrong.Add($"the fix gives '{g.First}':\n{good}");
                if (b.First != null && !text.Contains($"refused at build with <code>{b.First}</code>"))
                    wrong.Add($"the entry does not say this program is refused at build with '{b.First}':\n{bad}");
            }
        }
        string bytes = File.ReadAllText(Path.Combine(RepoRoot.Dir, "docs", "machines", "bytes.html"));
        foreach (string id in new[] { "bytes-example", "bytes-whole-example" })
        {
            string src = WebUtility.HtmlDecode(Regex.Match(bytes,
                $"<pre id=\"{id}\"><code>(.*?)</code></pre>", RegexOptions.Singleline).Groups[1].Value) + "\n";
            var j = Judge(src);
            if (j.Fragment || j.First != null) wrong.Add($"bytes.html {id}: {(j.Fragment ? "not a whole program" : j.First)}");
        }
        Assert.True(wrong.Count == 0, string.Join("\n\n", wrong));
        Assert.True(pairs >= 50, $"only {pairs} whole-program pairs were checked");
    }



    // ---- S6: InputLine and the scribbler event words return records ------

    [Fact]
    public void S6_1_InputLineReturnsABooleanAndAStringField()
    {
        var (prog, ms, _) = Check(J(
            "Def Ended() As Boolean",
            "    InEnded(InputLine(\"> \"))",
            "",
            "Def Line() As String",
            "    InText(InputLine(\"> \"))"));
        Assert.Empty(ms);
        Assert.Equal("InputText", Assert.Single(Words(prog, "ENDED", "INPUTLINE")).TypeText);
    }

    const string InputProgram =
        "Def Main()\n" +
        "    Let r = InputLine(\"\")\n" +
        "    If InEnded(r) Then\n" +
        "        Print(\"end\")\n" +
        "    Else\n" +
        "        Print(\"more\")\n" +
        "    Print(Len(InText(r)))\n";

    [Fact]
    public void S6_2_AtEndOfStreamTheFieldIsTrueAndTheTextEmpty()
    {
        Assert.Equal("end\n0\n", Run(InputProgram, new StringReader("")));
    }

    [Fact]
    public void S6_3_ABlankLineIsNotTheEndAndItsTextIsEmpty()
    {
        Assert.Equal("more\n0\n", Run(InputProgram, new StringReader("\n")));
    }

    [Fact]
    public void S6_4_TheScribblerEventWordsReturnARecordWithTheCharacterAString()
    {
        var (prog, ms, _) = Check(J(
            "Def Typed(sc As Scribbler) As String",
            "    EvChar(ScribblerPoll(sc))",
            "",
            "Def Where(sc As Scribbler) As Number",
            "    EvKind(ScribblerWait(sc)) + EvX(ScribblerPoll(sc)) + EvY(ScribblerPoll(sc)) + EvButton(ScribblerPoll(sc)) + EvKey(ScribblerPoll(sc)) + EvMods(ScribblerPoll(sc)) + EvAt(ScribblerPoll(sc))"));
        Assert.Empty(ms);
        Assert.Equal("ScribblerRaw", Assert.Single(Words(prog, "TYPED", "SCRIBBLERPOLL")).TypeText);
    }

    [Fact]
    public void S6_5_EachKindOfEventCarriesItsFieldsThroughNextEventAndPeekEvent()
    {
        string ws = ScribblerTests.MachineWorkspace();
        string program = Path.Combine(ws, "events.shoddy");
        File.WriteAllText(program, J(
            "Include \"machines/scribbler.shoddy\"",
            "",
            "Def Show(e As ScribblerEvent)",
            "    Select Case e",
            "        Case ScribblerMouseDown(x, y, b, m, at)",
            "            Print(\"down \" & Str(x) & \" \" & Str(y) & \" \" & Str(b) & \" \" & Str(m) & \" \" & Str(at))",
            "        Case ScribblerMouseMove(x, y, m, at)",
            "            Print(\"move \" & Str(x) & \" \" & Str(y) & \" \" & Str(m) & \" \" & Str(at))",
            "        Case ScribblerMouseUp(x, y, b, m, at)",
            "            Print(\"up \" & Str(x) & \" \" & Str(y) & \" \" & Str(b) & \" \" & Str(m) & \" \" & Str(at))",
            "        Case ScribblerKeyDown(k, m, at)",
            "            Print(\"keydown \" & Str(k) & \" \" & Str(m) & \" \" & Str(at))",
            "        Case ScribblerKeyUp(k, m, at)",
            "            Print(\"keyup \" & Str(k) & \" \" & Str(m) & \" \" & Str(at))",
            "        Case ScribblerTyped(c, m, at)",
            "            Print(\"typed \" & c & \" \" & Str(m) & \" \" & Str(at))",
            "        Case ScribblerTick(at)",
            "            Print(\"tick \" & Str(at))",
            "        Case ScribblerQuit()",
            "            Print(\"quit\")",
            "        Case ScribblerNone()",
            "            Print(\"none\")",
            "",
            "Def Main()",
            "    Let sc = ScribblerOpen(4, 4)",
            "    Show(NextEvent(sc))",
            "    Show(PeekEvent(sc))",
            "    Show(NextEvent(sc))",
            "    Show(PeekEvent(sc))",
            "    Show(NextEvent(sc))",
            "    Show(PeekEvent(sc))",
            "    Show(NextEvent(sc))",
            "    Show(PeekEvent(sc))",
            "    Show(PeekEvent(sc))"));
        string output = ScribblerTests.RunFile(program, preloaded: h =>
        {
            void Add(ScribblerEvent e) => h.Events.Enqueue(e);
            Add(new ScribblerEvent { Type = ScribblerEvent.Kind.MouseDown, X = 10, Y = 20, Button = 1, Mods = ScribblerEvent.Mod.Shift, At = 5 });
            Add(new ScribblerEvent { Type = ScribblerEvent.Kind.MouseMove, X = 11, Y = 21, Mods = ScribblerEvent.Mod.Ctrl, At = 6 });
            Add(new ScribblerEvent { Type = ScribblerEvent.Kind.MouseUp, X = 12, Y = 22, Button = 2, At = 7 });
            Add(new ScribblerEvent { Type = ScribblerEvent.Kind.KeyDown, Key = 262, Mods = ScribblerEvent.Mod.Alt, At = 8 });
            Add(new ScribblerEvent { Type = ScribblerEvent.Kind.KeyUp, Key = 65, At = 9 });
            Add(new ScribblerEvent { Type = ScribblerEvent.Kind.Typed, KeyChar = "q", Mods = ScribblerEvent.Mod.Super, At = 10 });
            Add(new ScribblerEvent { Type = ScribblerEvent.Kind.Tick, At = 11 });
            Add(new ScribblerEvent { Type = ScribblerEvent.Kind.Quit, At = 12 });
        });
        Assert.Equal(J(
            "down 10 20 1 1 5",
            "move 11 21 2 6",
            "up 12 22 2 0 7",
            "keydown 262 4 8",
            "keyup 65 0 9",
            "typed q 8 10",
            "tick 11",
            "quit",
            "none"), output.Replace("\r\n", "\n"));
    }

    // ---- the builtin type table ------------------------------------------

    [Fact]
    public void EveryBuiltinHasATypeOrIsOneOfTheFourThatRunAQuotation()
    {
        var missing = Engine.BuiltinWords
            .Where(w => !TypeChecker.Builtins.ContainsKey(w) && !TypeChecker.Special.Contains(w))
            .OrderBy(w => w, StringComparer.Ordinal).ToList();
        Assert.Empty(missing);
        var extra = TypeChecker.Builtins.Keys.Concat(TypeChecker.Special)
            .Where(w => !Engine.BuiltinWords.Contains(w)).ToList();
        Assert.Empty(extra);
        foreach ((string w, string t) in TypeChecker.Builtins)
            Assert.True(TypeExpr.Parse(t).IsEffect, $"{w}: {t}");
    }

    /// <summary>The checkout's machines and seeds as the library build
    /// generates them: each manifest as the compiled machine carries it.
    /// Generated, not loaded, because one process loads the standard
    /// library's name once, and MachineTests weaves its own under that
    /// name.</summary>
    static readonly Lazy<List<MachineInfo>> Library = new(() =>
    {
        string lib = Path.Combine(RepoRoot.Dir, "machines");
        List<string> sources = LibraryGen.SourcesIn(new[] { lib, Path.Combine(lib, "seeds") });
        return LibraryGen.Generate(sources, false, null, "").Machines;
    });

    /// <summary>A source read as the build reads it: an Include of a
    /// machine is the compiled machine, seeded; a sibling file splices.
    /// The mills' builds set SHODDYLIB to the checkout's machines, so a
    /// file there is a machine however it is reached; the process-wide
    /// setting is left alone for the tests running beside this one.</summary>
    static ShoddyProgram Load(string file)
    {
        var machines = new MachineSet();
        foreach (MachineInfo m in Library.Value) machines.Register(m);
        string lib = Path.Combine(RepoRoot.Dir, "machines");
        bool InLib(string p)
        {
            string d = Path.GetDirectoryName(Path.GetFullPath(p))!;
            return d == lib || d == Path.Combine(lib, "seeds");
        }
        List<Line> lines = Lexer.ReadProgram(file, (p, q) =>
            !InLib(p) ? MachineResolve.Resolve(machines, p, q)
            : machines.TryResolve(p, q) ? true
            : throw new ShoddyError(0, $"machine {Path.GetFileName(p)} is in no compiled library"));
        var prog = new ShoddyProgram();
        machines.SeedInto(prog);
        return Parser.Parse(lines, prog);
    }

    // ---- S4.1: the library survey -----------------------------------------

    /// <summary>Every Shoddy source the build compiles: each machine and
    /// seed, and each mill, tutorial and test source no other file
    /// includes.</summary>
    static List<string> BuildSources()
    {
        string root = RepoRoot.Dir;
        var machines = new List<string>();
        var others = new List<string>();
        void Add(List<string> into, string dir, SearchOption opt)
        {
            string d = Path.Combine(root, dir);
            if (Directory.Exists(d)) into.AddRange(Directory.GetFiles(d, "*.shoddy", opt));
        }
        Add(machines, "machines", SearchOption.TopDirectoryOnly);
        Add(machines, Path.Combine("machines", "seeds"), SearchOption.TopDirectoryOnly);
        Add(others, "mills", SearchOption.AllDirectories);
        Add(others, "tutorials", SearchOption.AllDirectories);
        Add(others, "tst", SearchOption.TopDirectoryOnly);

        // A part file is checked with the file that includes it: every
        // machine and seed is an entry point, and so is every other source
        // no file includes.
        var include = new System.Text.RegularExpressions.Regex(
            "^\\s*Include\\s+\"([^\"]+)\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var included = new HashSet<string>(StringComparer.Ordinal);
        foreach (string f in others)
            foreach (string line in File.ReadLines(f))
            {
                var m = include.Match(line);
                if (!m.Success) continue;
                string name = m.Groups[1].Value;
                if (!name.EndsWith(".shoddy", StringComparison.OrdinalIgnoreCase)) name += ".shoddy";
                included.Add(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(f)!, name)));
            }
        var files = machines.Concat(others.Where(f => !included.Contains(Path.GetFullPath(f)))).ToList();
        files.Sort(StringComparer.Ordinal);
        return files;
    }

    /// <summary>Every Shoddy source the build compiles, checked one by one:
    /// the count of clean files, every failure by kind, the Defs the
    /// checker left untyped without a message, and the time the largest
    /// sources take. Written to artifacts/f01-survey.txt.</summary>
    [Fact]
    public void S4_1_TheSurveyReportsCleanFilesAndEveryFailureByKind()
    {
        string root = RepoRoot.Dir;
        List<string> files = BuildSources();

        var all = new Dictionary<string, (string Text, string Entry)>(StringComparer.Ordinal);
        var untyped = new Dictionary<(string Def, string Why), string>();
        var parse = new List<string>();
        var timing = new List<(string File, long Ms, long Bytes)>();
        int clean = 0;
        foreach (string f in files)
        {
            var sw = Stopwatch.StartNew();
            long count = 0;
            try
            {
                // The build's own reading: an Include of a machine is the
                // machine, seeded, as mill run and mill machine read it.
                ShoddyProgram prog = Load(f);
                count = File.ReadLines(f).LongCount();
                List<TypeMessage> ms = TypeChecker.Check(prog, f);
                foreach (TypeMessage m in ms)
                    if (!Rel(m.File ?? "").StartsWith("artifacts/", StringComparison.Ordinal)) all.TryAdd($"{Rel(m.File ?? "?")}:{m.Line}:{m.Col}: {m.Text}", (m.Text, Rel(f)));
                var quiet = TypeChecker.Untyped(Load(f), f);
                foreach (var u in quiet) untyped.TryAdd((u.Def, u.Why), Rel(f));
                if (ms.Count == 0) clean++;
            }
            catch (ShoddyError e)
            {
                parse.Add($"{Rel(f)}: {e.Message}");
            }
            sw.Stop();
            timing.Add((Rel(f), sw.ElapsedMilliseconds, count));
        }

        string Rel(string p) => Path.GetRelativePath(root, p).Replace('\\', '/');
        static string KindOf(string text) =>
            text.StartsWith("expected ") ? "expected T, found U"
            : text.StartsWith("field ") ? "field in two Types"
            : text.StartsWith("cannot work out") ? "cannot work out a type"
            : text.StartsWith("Select Case") ? "missing Case"
            : text.StartsWith("unknown type") ? "unknown type"
            : text.StartsWith("machine ") ? "untyped machine"
            : text.StartsWith("cannot read") ? "unreadable annotation"
            : "other";

        var sb = new StringBuilder();
        sb.AppendLine($"F01 library survey: {files.Count} files, {clean} clean, " +
                      $"{files.Count - clean - parse.Count} with messages, {parse.Count} that do not parse alone.");
        sb.AppendLine($"Distinct messages: {all.Count}. Defs untyped with no message: {untyped.Count}.");
        sb.AppendLine();
        foreach (var g in all.GroupBy(m => KindOf(m.Value.Text)).OrderByDescending(g => g.Count()))
        {
            sb.AppendLine($"== {g.Key}: {g.Count()}");
            foreach (var m in g.OrderBy(m => m.Key, StringComparer.Ordinal))
                sb.AppendLine($"{m.Key}   [checking {m.Value.Entry}]");
            sb.AppendLine();
        }
        // Untyped Defs by their first cause: a Def that calls an untyped
        // Def is counted, not listed, so each cause shows once.
        int cascade = untyped.Keys.Count(u => u.Why.StartsWith("calls ", StringComparison.Ordinal));
        sb.AppendLine($"== untyped with no message: {untyped.Count} ({cascade} only because they call an untyped Def)");
        static string Cause(string why) =>
            System.Text.RegularExpressions.Regex.Replace(why, "\\b[A-Z][A-Z0-9_.]*\\b", "X");
        foreach (var g in untyped.Where(u => !u.Key.Why.StartsWith("calls ", StringComparison.Ordinal))
                     .GroupBy(u => Cause(u.Key.Why)).OrderByDescending(g => g.Count()))
        {
            sb.AppendLine($"-- {g.Key}: {g.Count()}");
            foreach (var u in g.OrderBy(u => u.Value).ThenBy(u => u.Key.Def))
                sb.AppendLine($"   {u.Value}: {u.Key.Def}: {u.Key.Why}");
        }
        sb.AppendLine();
        sb.AppendLine($"== do not parse alone: {parse.Count}");
        foreach (string p in parse) sb.AppendLine(p);
        sb.AppendLine();
        sb.AppendLine("== slowest checks (lex, parse and check, ms; logical lines)");
        foreach (var t in timing.OrderByDescending(t => t.Ms).Take(15))
            sb.AppendLine($"{t.Ms,6} ms  {t.Bytes,6} lines  {t.File}");

        string outDir = Path.Combine(root, "artifacts");
        Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(outDir, "f01-survey.txt"), sb.ToString());
        Assert.True(files.Count > 0);
    }

    // ---- S4.5: every type variable is written Any and a name --------------

    /// <summary>The annotations in a piece of Shoddy that write a type
    /// variable as a bare lower-case letter: after As or Of, or inside the
    /// stack effect an As gives.</summary>
    static List<string> BareVariables(string code)
    {
        var found = new List<string>();
        foreach (Match m in Regex.Matches(code, @"\b(?:As|Of)[ \t]+[a-z](?=[ \t]*(?:[,)\]\r\n]|$|--))", RegexOptions.Multiline))
            found.Add(m.Value);
        foreach (Match m in Regex.Matches(code, @"\bAs[ \t]+\["))
        {
            int depth = 1, i = m.Index + m.Length, start = i;
            while (i < code.Length && depth > 0 && code[i] != '\n')
            {
                if (code[i] == '[') depth++;
                else if (code[i] == ']') depth--;
                i++;
            }
            string inside = code[start..i];
            if (!inside.Contains("--")) continue;
            string[] toks = inside.Split(new[] { ' ', '\t', '[', ']' }, StringSplitOptions.RemoveEmptyEntries);
            for (int k = 0; k < toks.Length; k++)
                if (Regex.IsMatch(toks[k], "^[a-z]$") && (k == 0 || !toks[k - 1].Equals("Any", StringComparison.OrdinalIgnoreCase)))
                    found.Add(m.Value + inside);
        }
        return found;
    }

    /// <summary>Every source the build compiles passes with no message.
    /// No Shoddy source, a Rem that gives a signature included, and no
    /// example on any page writes a type variable without Any, and no
    /// whole program on a page is refused for one. A Broken example on
    /// the errors page shows the mistake on purpose.</summary>
    [Fact]
    public void S4_5_EveryTypeVariableIsWrittenAnyAndANameAndEverySourcePasses()
    {
        string root = RepoRoot.Dir;
        string Rel(string p) => Path.GetRelativePath(root, p).Replace('\\', '/');
        var wrong = new List<string>();

        List<string> files = BuildSources();
        foreach (string f in files)
        {
            try
            {
                foreach (TypeMessage m in TypeChecker.Check(Load(f), f))
                    wrong.Add($"{Rel(m.File ?? f)}:{m.Line}:{m.Col}: {m.Text}");
            }
            catch (ShoddyError e) { wrong.Add($"{Rel(f)}: {e.Message}"); }
        }

        foreach (string dir in new[] { "machines", "mills", "tutorials", "tst" })
        {
            string d = Path.Combine(root, dir);
            if (!Directory.Exists(d)) continue;
            foreach (string f in Directory.GetFiles(d, "*.shoddy", SearchOption.AllDirectories))
                foreach (string v in BareVariables(File.ReadAllText(f)))
                    wrong.Add($"{Rel(f)}: {v}");
        }

        int examples = 0;
        foreach (string page in Directory.GetFiles(Path.Combine(root, "docs"), "*.html", SearchOption.AllDirectories))
        {
            string html = Regex.Replace(File.ReadAllText(page), "<div class=\"bad\">.*?</div>", "", RegexOptions.Singleline);
            foreach (Match c in Regex.Matches(html, "<code[^>]*>(.*?)</code>", RegexOptions.Singleline))
            {
                string code = WebUtility.HtmlDecode(Regex.Replace(c.Groups[1].Value, "<[^>]+>", ""));
                foreach (string v in BareVariables(code)) wrong.Add($"{Rel(page)}: {v}");
            }
            foreach (Match p in Regex.Matches(html, "<pre[^>]*><code[^>]*>(.*?)</code></pre>", RegexOptions.Singleline))
            {
                examples++;
                string src = WebUtility.HtmlDecode(Regex.Replace(p.Groups[1].Value, "<[^>]+>", "")) + "\n";
                try
                {
                    var (ms, unknown) = CheckAsBuilt(src);
                    if (unknown.Count > 0) continue;
                    foreach (TypeMessage m in ms)
                        if (Regex.IsMatch(m.Text, @"^unknown type: \w\. For a type variable") ||
                            m.Text.StartsWith("a type variable cannot be named", StringComparison.Ordinal))
                            wrong.Add($"{Rel(page)}: {m.Text}:\n{src}");
                }
                catch (ShoddyError) { }
            }
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Assert.True(files.Count > 100, $"only {files.Count} sources were checked");
        Assert.True(examples > 100, $"only {examples} examples were read");
    }
}
