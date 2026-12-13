// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Diagnostics;
using System.Net;
using System.Text;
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
        Assert.Empty(ms);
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
        Assert.Equal("[ List Of t1 -- Number ]", prog.DefTypes["SIZE"]);
        Assert.Equal("[ Option Of t1 t1 -- t1 ]", prog.DefTypes["ORELSE"]);
        Assert.Equal("[ Result Of t1 -- String ]", prog.DefTypes["WHY"]);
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
            "Def Test(p As [ t -- Boolean ], x As t)",
            "    Call(p, x)"));
        Assert.Empty(ms);
        Assert.Equal("[ [ t1 -- Boolean ] t1 -- Boolean ]", prog.DefTypes["TEST"]);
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
            "Def Twice(xs As Seq Of t) As Number",
            "    Length(xs) * 2",
            "",
            "Def Main()",
            "    Print(Twice({ 1, 2 }))",
            "    Print(Twice(Dim(3, 0)))"));
        Assert.Empty(ms);
        Assert.Equal("[ s1 Of t2 -- Number ]", prog.DefTypes["TWICE"]);
        Assert.Equal("SEQ", Assert.Single(Words(prog, "TWICE", "LENGTH")).SeqChoice);
    }

    [Fact]
    public void S1_13_AStringOrBytesWhereSeqIsAnnotatedIsReported()
    {
        var (_, ms, file) = Check(J(
            "Def Twice(xs As Seq Of t) As Number",
            "    Length(xs) * 2",
            "",
            "Def Main()",
            "    Print(Twice(\"abc\"))",
            "",
            "Def Other()",
            "    Print(Twice(BytesNew(2, 0)))"));
        Assert.Equal(2, ms.Count);
        Assert.Equal((file, 5, 11, "expected Seq Of t1, found String"), (ms[0].File, ms[0].Line, ms[0].Col, ms[0].Text));
        Assert.Equal((file, 8, 11, "expected Seq Of t1, found Bytes"), (ms[1].File, ms[1].Line, ms[1].Col, ms[1].Text));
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
        Assert.Equal("unknown type: Nonesuch", ms[1].Text);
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
    static (string Dll, string Dir) WeaveCrate(string name)
    {
        string dir = Path.Combine(Path.GetTempPath(), "shoddy-tc-machine", Guid.NewGuid().ToString("N"), "machines");
        Directory.CreateDirectory(dir);
        string sb = Path.Combine(dir, name.ToLowerInvariant() + ".shoddy");
        File.WriteAllText(sb, J(
            "Type " + name + "Crate",
            "    Weight As Number",
            "",
            "Def " + name + "Label(c As " + name + "Crate, tag As String) As String",
            "    tag & Str(Weight(c))"));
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
    public void S5_3_CheckGivesAnUnknownWordTheSameForm()
    {
        string f = Write(J(
            "Def Main()",
            "    Print(Nowhere(1))"));
        (int code, _, string err) = Mill("check", f);
        Assert.Equal(1, code);
        Assert.StartsWith($"{f}:2:1: error: ", Lines(err).Single());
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

    /// <summary>Every Shoddy source the build compiles, checked one by one:
    /// the count of clean files, every failure by kind, the Defs the
    /// checker left untyped without a message, and the time the largest
    /// sources take. Written to artifacts/f01-survey.txt.</summary>
    [Fact]
    public void S4_1_TheSurveyReportsCleanFilesAndEveryFailureByKind()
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
}
