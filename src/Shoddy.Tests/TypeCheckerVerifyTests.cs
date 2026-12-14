// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Runtime;

namespace Shoddy.Tests;

/// <summary>
/// F01 Verify: the edge cases tried beyond the criteria. Each probe is a
/// small program read as a build reads it; what the linter and the checker
/// said is written to artifacts/f01-verify.txt, which the Verify section
/// of the feature file is written from. The probes record. They assert
/// nothing about the checker, so a gap they show does not fail the suite.
/// </summary>
[Collection("golden")]
public class TypeCheckerVerifyTests
{
    readonly StringBuilder report = new();

    void Say(string line) { lock (report) report.AppendLine(line); }

    void Head(string name) { Say(""); Say("=== " + name); }

    static string NewDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "shoddy-tc-verify", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    void Listing(string src)
    {
        string[] lines = src.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        for (int i = 0; i < lines.Length; i++) Say($"{i + 1,3} | {lines[i]}");
    }

    /// <summary>Run one probe step; a refusal, a crash or a hang is a
    /// result to record, not a failure of the suite.</summary>
    void Guard(Action a)
    {
        Task t = Task.Run(() =>
        {
            try { a(); }
            catch (ShoddyError e) { Say($"  refused before the checker: {e.Message} (line {e.Line})"); }
            catch (Exception e) { Say($"  CRASH: {e.GetType().Name}: {e.Message}"); }
        });
        if (!t.Wait(TimeSpan.FromSeconds(120))) Say("  TIMEOUT");
    }

    static string Rel(string? file, string dir) =>
        file == null ? "?" : Path.GetRelativePath(dir, file).Replace('\\', '/');

    /// <summary>A source as a build reads it: the linter's unknown words
    /// and warnings, every checker message, each Def's type, and each Def
    /// the checker left untyped without a message.</summary>
    void Judge(string path, string dir, MachineSet? set)
    {
        ShoddyProgram Read(out List<Line> lines)
        {
            if (set == null)
            {
                lines = Lexer.ReadProgram(path);
                return Parser.Parse(lines);
            }
            lines = Lexer.ReadProgram(path, set.TryResolve);
            var seeded = new ShoddyProgram();
            set.SeedInto(seeded);
            return Parser.Parse(lines, seeded);
        }

        ShoddyProgram prog = Read(out List<Line> ls);
        Lint.Result lint = Lint.Run(prog, ls);
        foreach ((string msg, string? f, int line, _) in lint.UnknownWords)
            Say($"  unknown word: {Rel(f, dir)}:{line}: {msg}");
        foreach (string w in lint.Warnings) Say($"  lint: {w}");
        List<TypeMessage> ms = TypeChecker.Check(prog, path);
        List<TypeMessage> own = ms.Where(m => m.File == null || Rel(m.File, dir).StartsWith("..") == false).ToList();
        if (own.Count == 0) Say("  no message");
        foreach (TypeMessage m in own) Say($"  {Rel(m.File, dir)}:{m.Line}:{m.Col}: {m.Text}");
        if (own.Count != ms.Count) Say($"  ({ms.Count - own.Count} more in files outside the probe)");
        foreach ((string name, string t) in prog.DefTypes.OrderBy(d => d.Key, StringComparer.Ordinal))
            if (prog.DefSigs.TryGetValue(name, out DefSig? sig) && sig.File != null && !Rel(sig.File, dir).StartsWith(".."))
                Say($"  type {name} : {t}");
            else if (!prog.DefSigs.ContainsKey(name))
                Say($"  type {name} : {t}");
        ShoddyProgram again = Read(out _);
        foreach ((string def, string why) in TypeChecker.Untyped(again, path))
            Say($"  UNTYPED WITH NO MESSAGE: {def}: {why}");
    }

    void Probe(string name, string src) => ProbeFiles(name, ("prog.shoddy", src));

    void ProbeFiles(string name, params (string Name, string Src)[] files)
    {
        string dir = NewDir();
        Head(name);
        foreach ((string f, string s) in files)
        {
            File.WriteAllText(Path.Combine(dir, f), s.EndsWith('\n') ? s : s + "\n");
            if (files.Length > 1) Say("--- " + f);
            Listing(s);
        }
        Guard(() => Judge(Path.Combine(dir, files[0].Name), dir, null));
    }

    void ProbeBytes(string name, string shown, byte[] bytes)
    {
        string dir = NewDir();
        Head(name);
        Listing(shown);
        string path = Path.Combine(dir, "prog.shoddy");
        File.WriteAllBytes(path, bytes);
        Guard(() => Judge(path, dir, null));
    }

    /// <summary>The mill, in process, as either build's entry point runs
    /// a pure verb.</summary>
    void Mill(string label, params string[] args)
    {
        Guard(() =>
        {
            var opt = new MillVerbs.Options();
            MillVerbs.Command? cmd = MillVerbs.Parse(MillVerbs.StripFlags(args, opt));
            if (cmd == null) { Say($"  {label}: usage (exit 2)"); return; }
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
            Say($"  {label}: exit {code}; stdout {o.ToString().Length} chars");
            foreach (string line in e.ToString().Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
                Say("    stderr: " + line);
        });
    }

    string RunProgram(string src, string input)
    {
        string path = Path.Combine(NewDir(), "prog.shoddy");
        File.WriteAllText(path, src);
        ShoddyProgram prog = Parser.Parse(Lexer.ReadProgram(path));
        var output = new StringWriter();
        int exit = Weaver.Execute(prog, null, output, new StringReader(input), Array.Empty<string>());
        return $"exit {exit}: " + output.ToString().Replace("\r\n", "\n").TrimEnd('\n').Replace("\n", " | ");
    }

    void Time(string rel)
    {
        Guard(() =>
        {
            string f = Path.Combine(RepoRoot.Dir, rel);
            for (int pass = 1; pass <= 2; pass++)
            {
                var sw = Stopwatch.StartNew();
                List<Line> lines = Lexer.ReadProgram(f);
                ShoddyProgram prog = Parser.Parse(lines);
                long parse = sw.ElapsedMilliseconds;
                sw.Restart();
                Lint.Run(prog, lines);
                long lintMs = sw.ElapsedMilliseconds;
                sw.Restart();
                List<TypeMessage> ms = TypeChecker.Check(prog, f);
                long check = sw.ElapsedMilliseconds;
                string note = "";
                if (pass == 2 && prog.Defs.ContainsKey("MAIN"))
                {
                    sw.Restart();
                    Weaver.Weave(prog, Path.Combine(NewDir(), "timed.dll"));
                    note = $", weave {sw.ElapsedMilliseconds} ms";
                }
                Say($"  {rel} pass {pass}: lex and parse {parse} ms, lint {lintMs} ms, check {check} ms " +
                    $"({ms.Count} messages, {lines.Count} lines with every Include spliced){note}");
            }
        });
    }

    [Fact]
    public void F01_Verify_TheProbesWriteTheirReport()
    {
        Generics();
        Quotations();
        SumTypes();
        Includes();
        Case();
        Placement();
        Others();
        Untyped();
        More();
        Third();
        Fourth();
        Fifth();
        Machines();
        Records();
        Gate();
        Timing();

        string outDir = Path.Combine(RepoRoot.Dir, "artifacts");
        Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(outDir, "f01-verify.txt"), report.ToString());
    }

    // ---- generic Defs, recursion, Defs that call each other ---------------

    void Generics()
    {
        Probe("generic Def used at three types", """
            Def Same(x)
                x

            Def Main()
                Print(Same(1) + 1)
                Print(Same("a") & "b")
                Print(Not Same(True))
            """);

        Probe("an annotated type variable the body narrows to Number", """
            Def Inc(x As Any t) As Any t
                x + 1

            Def Main()
                Print(Inc(1))
            """);

        Probe("two annotated type variables the body makes one", """
            Def Pick(a As Any t, b As Any u) As Any t
                b

            Def Main()
                Print(Pick(1, 2))
            """);

        Probe("a recursive generic Def used at two types", """
            Def Count(xs As List Of Any t) As Number
                If IsEmpty(xs) Then
                    0
                Else
                    1 + Count(Rest(xs))

            Def Main()
                Print(Count({ 1, 2 }))
                Print(Count({ "a" }))
            """);

        Probe("a recursive Def with no annotation, its result misused", """
            Def Fact(n)
                If n <= 1 Then
                    1
                Else
                    n * Fact(n - 1)

            Def Main()
                Print(Fact(5) & "x")
            """);

        Probe("two Defs that call each other, the result misused", """
            Def IsEven(n)
                If n = 0 Then
                    True
                Else
                    IsOdd(n - 1)

            Def IsOdd(n)
                If n = 0 Then
                    False
                Else
                    IsEven(n - 1)

            Def Main()
                Print(IsEven(4) + 1)
            """);

        Probe("a recursive call with a wrong argument", """
            Def Down(n As Number) As Number
                If n <= 0 Then
                    0
                Else
                    Down("x")
            """);

        Probe("a local lambda used at two types", """
            Def Main()
                Let same = Fn(x) => x
                Print(Call(same, 1) + 1)
                Print(Call(same, "a") & "b")
            """);

        Probe("a Def passed as a value at two types", """
            Def Same(x)
                x

            Def Main()
                Print(Length(Map({ 1, 2 }, Same)))
                Print(Length(Map({ "a" }, Same)))
            """);

        Probe("a top-level Let used at two types", """
            Let nothing = { }

            Def Main()
                Print(Length(Prepend(1, nothing)))
                Print(Length(Prepend("a", nothing)))
            """);
    }

    // ---- postfix bodies, quotations and Call ------------------------------

    void Quotations()
    {
        Probe("a postfix body with a wrong type", """
            Def Bad
                "a" 1 +
            """);

        Probe("a postfix Def that leaves two values", """
            Def Both
                DUP 1 +

            Def Use
                3 Both + PRINT
            """);

        Probe("Call on a raw quotation, right and wrong", """
            Def Main()
                Print(Call([ 1 + ], 2))

            Def Wrong()
                Print(Call([ 1 + ], "a"))
            """);

        Probe("a quotation of the wrong stack effect for its annotation", """
            Def Twice(f As [ Number -- Number ], x As Number) As Number
                Call(f, Call(f, x))

            Def Good()
                Print(Twice(Fn(n) => n + 1, 1))

            Def WrongType()
                Print(Twice(Fn(s) => s & "!", 1))

            Def WrongCount()
                Print(Twice(Fn(a, b) => a + b, 1))
            """);

        Probe("Ifte whose branches differ", """
            Def Main()
                Print(Ifte(1 > 0, 1, "a"))
            """);

        Probe("Times and Each", """
            Def Good()
                Times(3, [ "x" PRINT ])
                Each({ 1, 2 }, Print)

            Def TimesWrong()
                Times("3", [ "x" PRINT ])

            Def EachLeaves()
                Each({ 1, 2 }, Fn(x) => x + 1)
            """);

        Probe("Fold with an operator, and a section", """
            Def Good()
                Print(Fold({ 1, 2 }, 0, +))
                Print(Length(Filter({ 1, 2 }, >=(2))))

            Def Wrong()
                Print(Fold({ "a" }, 0, +))
            """);

        Probe("a stack effect annotation with two results", """
            Def Split2(f As [ Number -- Number Number ], x As Number) As Number
                Call(f, x) + 1
            """);

        Probe("an annotation that cannot be read", """
            Def NoArg(x As List Of) As Number
                1

            Def NoDash(x As [ Number ]) As Number
                1

            Def TwoNames(x As Number String) As Number
                1
            """);
    }

    // ---- sum types --------------------------------------------------------

    void SumTypes()
    {
        Probe("a nested match that has every case", """
            Def Deep(o As Option Of Option Of Number) As Number
                Select Case o
                    Case Some(Some(n))
                        n
                    Case Some(None())
                        0
                    Case None
                        0 - 1
            """);

        Probe("a sum type inside a record pattern, one case missing", """
            Type Holder
                Slot As Option Of Number

            Def Peek(h As Holder) As Number
                Select Case h
                    Case Holder(Some(n))
                        n

            Def Main()
                Print(Peek(Holder(None())))
            """);

        Probe("a sum type inside a sum pattern, the inner case missing", """
            Def Deep(o As Option Of Option Of Number) As Number
                Select Case o
                    Case Some(Some(n))
                        n
                    Case None
                        0
            """);

        Probe("a constructor covered only by a guarded Case", """
            Def Sign(o As Option Of Number) As Number
                Select Case o
                    Case Some(n) Where n > 0
                        1
                    Case None
                        0
            """);

        Probe("a value Case on a sum type", """
            Def IsOne(o As Option Of Number) As Boolean
                Select Case o
                    Case = Some(1)
                        True
                    Case None
                        False
            """);

        Probe("constructors in any case, and two missing", """
            Type Light = Red | Amber | Green

            Def Go(l As Light) As Boolean
                Select Case l
                    Case RED
                        False
                    Case amber
                        False
                    Case Green
                        True

            Def Stop(l As Light) As Boolean
                Select Case l
                    Case Red
                        True
            """);

        Probe("a Select Case inside an If", """
            Def F(o As Option Of Number, b As Boolean) As Number
                If b Then
                    Select Case o
                        Case Some(v)
                            v
                Else
                    0
            """);

        Probe("a Select Case on the result of a call", """
            Def Find(n As Number) As Option Of Number
                If n > 0 Then
                    Some(n)
                Else
                    None()

            Def Use(n As Number) As Number
                Select Case Find(n)
                    Case Some(v)
                        v
            """);

        Probe("constructor fields with and without a type", """
            Type Shape = Circle(R As Number) | Square(S)

            Def Good()
                Print(R(Circle(1)) + 1)
                Print(S(Square("x")) & "!")
                Print(S(Square(2)) + 1)

            Def WrongField()
                Print(Circle("x"))

            Def Mixed()
                Print(Length({ Square("x"), Square(1) }))
            """);

        Probe("Option and Result carry their item types", """
            Def Take(o As Option Of Number) As Number
                Select Case o
                    Case Some(v)
                        v
                    Case None
                        0

            Def Wrong()
                Print(Take(Some("a")))

            Def WrongErr()
                Print(Err(1, "x"))
            """);

        Probe("a constructor pattern on a Number", """
            Def Odd(n As Number) As Number
                Select Case n
                    Case Some(x)
                        x
                    Case Else
                        0
            """);

        Probe("an accessor of one constructor given another", """
            Type Shape = Circle(R As Number) | Square(S As Number)

            Def Radius(s As Shape) As Number
                R(s)

            Def Main()
                Print(Radius(Square(2)))
            """);

        Probe("list patterns", """
            Def Sum(xs As List Of Number) As Number
                Select Case xs
                    Case Empty
                        0
                    Case Prepend(x, more)
                        x + Sum(more)

            Def Wrong(xs As List Of String) As Number
                Select Case xs
                    Case Empty
                        0
                    Case Prepend(x, more)
                        x + 1
            """);

        Probe("a value Case of another type than the value", """
            Def Kind(s As String) As Number
                Select Case s
                    Case 1
                        1
                    Case Else
                        0
            """);
    }

    // ---- Includes ---------------------------------------------------------

    void Includes()
    {
        ProbeFiles("a message in an included file",
            ("prog.shoddy", """
            Include "part.shoddy"

            Def Main()
                Print(Shout("a"))
            """),
            ("part.shoddy", """
            Def Shout(s As String) As String
                s & "!"

            Def Broken()
                Print(Shout(1))
            """));

        const string geo = """
            Type Point
                X As Number
                Y As Number

            Def Origin() As Point
                Point(0, 0)
            """;

        ProbeFiles("Include As: the qualified Type name in an annotation",
            ("prog.shoddy", """
            Include "geo.shoddy" As Geo

            Def Across(p As GeoPoint) As Number
                X(p)

            Def Wrong()
                Print(Across("a"))

            Def Main()
                Print(Across(GeoOrigin()))
            """),
            ("geo.shoddy", geo));

        ProbeFiles("Include As: the bare Type name in an annotation",
            ("prog.shoddy", """
            Include "geo.shoddy" As Geo

            Def Across(p As Point) As Number
                X(p)

            Def Main()
                Print(Across(GeoOrigin()))
            """),
            ("geo.shoddy", geo));

        ProbeFiles("Include As: Name In Q in an annotation",
            ("prog.shoddy", """
            Include "geo.shoddy" As Geo

            Def Across(p As Point In Geo) As Number
                X(p)

            Def Main()
                Print(Across(GeoOrigin()))
            """),
            ("geo.shoddy", geo));

        ProbeFiles("one bare name declared in two namespaces",
            ("prog.shoddy", """
            Include "a.shoddy" As A
            Include "b.shoddy" As B

            Def Main()
                Print(Thing(1))
                Print(1 + "a")
            """),
            ("a.shoddy", """
            Def Thing(n As Number) As Number
                n + 1
            """),
            ("b.shoddy", """
            Def Thing(s As String) As String
                s & "!"
            """));
    }

    // ---- case -------------------------------------------------------------

    void Case()
    {
        Probe("keywords and words in any case", """
            def shout(s as String) as String
                s & "!"

            DEF MAIN()
                PRINT(SHOUT(1))
            """);

        Probe("type names written in lower case", """
            Def Show(x As string) As number
                x

            Def Main()
                Print(Show(True))
            """);

        Probe("a container written in lower case", """
            Def Size(xs As list Of number) As Number
                Length(xs)

            Def OnStrings()
                Print(Size({ "a" }))

            Def OnOption()
                Print(Size(Some(1)))
            """);

        Probe("a declared Type named in lower case and in upper case", """
            Type Gauge
                Tag As Number

            Type Badge
                Tag As String

            Def Quiet(g As gauge)
                Tag(g)

            Def Loud(g As GAUGE)
                Tag(g)
            """);

        Probe("a type variable written in upper case", """
            Def Same(x As T) As T
                x
            """);
    }

    // ---- line and column --------------------------------------------------

    const string Shout = "Def Shout(s As String) As String\n    s & \"!\"\n\nDef Main()\n    Print(Shout(1))\n";

    void Placement()
    {
        Probe("where each kind of fault is placed", """
            Def Shout(s As String) As String
                s & "!"

            Def Join2(a As String, b As String) As String
                a & b

            Def Operator()
                Print(1 + "a")

            Def SecondArgument()
                Print(Join2("a", 2))

            Def Continued()
                Print(Join2("a",
                            2))

            Def Condition()
                If 1 Then
                    Print("x")

            Def ListItem()
                Print(Length({ 1, "a" }))

            Def InLambda()
                Print(Length(Map({ 1, 2 }, Fn(x) => x & "a")))

            Def AfterWideText()
                Print("héllo → wörld 😀" & Shout(1))

            Def Returned() As String
                1

            Def Branches(b As Boolean)
                If b Then
                    1
                Else
                    "a"
            """);

        Probe("a fault in a top-level Let", """
            Let limit = 1 + "a"

            Def Main()
                Print(limit)
            """);

        Probe("With given a value of the wrong type", """
            Type Person
                Name As String
                Age As Number

            Def Older(p As Person) As Person
                With(p, Age = "x")
            """);

        Probe("a constructor with named fields", """
            Type Person
                Name As String
                Age As Number

            Def Wrong()
                Print(Person(Name = "ann", Age = "x"))

            Def Swapped()
                Print(Person(Age = 3, Name = "ann"))
            """);

        ProbeBytes("CRLF line endings", Shout, Encoding.UTF8.GetBytes(Shout.Replace("\n", "\r\n")));

        const string unknown = "Def Across(p As Nonesuch) As Number\n    1\n";
        ProbeBytes("no byte-order mark, a fault on line 1", unknown, Encoding.UTF8.GetBytes(unknown));
        ProbeBytes("a byte-order mark, a fault on line 1", unknown,
            new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(unknown)).ToArray());
        ProbeBytes("a byte-order mark and CRLF", Shout,
            new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(Shout.Replace("\n", "\r\n"))).ToArray());

        const string tabbed = "Def Shout(s As String) As String\n    s & \"!\"\n\nDef Main()\n    Print( \t Shout(1))\n";
        ProbeBytes("a tab before the fault", tabbed, Encoding.UTF8.GetBytes(tabbed));
    }

    // ---- other rules ------------------------------------------------------

    void Others()
    {
        Probe("comparisons across types", """
            Def Equal()
                Print(1 = "a")

            Def Joined()
                Print("n=" & 1)

            Def Ordered()
                Print(True < False)
            """);

        Probe("a field in three Types", """
            Type A1
                Tag As Number

            Type B1
                Tag As String

            Type C1
                Tag As Boolean

            Def Reading(g)
                Tag(g)
            """);

        Probe("a List field and an array field of one name", """
            Type A1
                Items As List Of Number

            Type B1
                Items As Array Of Number

            Def Count(x)
                Length(Items(x))
            """);

        Probe("a record with a field that has no type", """
            Type Box
                Item

            Def Main()
                Print(Item(Box(1)) + 1)
                Print(Item(Box("a")) & "b")
            """);

        Probe("InputLine used as the array it was", """
            Def Old()
                Let r = InputLine("")
                Print(Nth(r, 1))

            Def AsString()
                If InputLine("") = "" Then
                    Print("blank")
            """);

        Probe("the record Types in an annotation", """
            Def Text(r As InputText) As String
                InText(r)

            Def Kind(e As ScribblerRaw) As Number
                EvKind(e)

            Def Main()
                Print(Text(InputLine("")))
            """);
    }

    // ---- Defs the checker might leave untyped without a message -----------

    void Untyped()
    {
        Probe("a field of Option read as a word", """
            Def Peek(o As Option Of Number) As Number
                Value(o)

            Def Main()
                Print(Peek(Some(1)) & "x")
            """);

        Probe("a field of Result read as a word", """
            Def Where(r As Result Of Number) As String
                At(r)

            Def Main()
                Print(Where(Ok(1)) + 1)
            """);

        Probe("a recursive postfix Def of no known effect", """
            Def Spin
                Spin CALL

            Def Main()
                Spin()
                Print(1 + "a")
            """);

        Probe("a recursive postfix Def that runs a quotation", """
            Def Repeat ( n q -- )
                OVER 0 > [ DUP CALL SWAP 1 - SWAP Repeat ] [ DROP DROP ] IFTE

            Def Main()
                Repeat(3, [ "x" PRINT ])
                Print(1 + "a")
            """);

        Probe("an unknown word beside a Call", """
            Def Run2(q)
                Call(q)
                Nowhere(1)

            Def Main()
                Run2([ "x" PRINT ])
            """);

        Probe("a caller of a Def that has a message", """
            Def Broken(n As Number) As Number
                n & "a"

            Def Main()
                Print(Broken(1) & "x")
                Print(1 + "a")
            """);
    }

    // ---- a second round, from what the first showed -----------------------

    void More()
    {
        const string holder = """
            Type Holder
                Slot As Option Of Number

            Def Peek(h As Holder) As Number
                Select Case h
                    Case Holder(Some(n))
                        n

            Def Main()
                Print(Peek(Holder(Some(7))))
                Print(Peek(Holder(None())))
            """;
        Head("at run time: a sum type inside a record pattern, the missing case arriving");
        Listing(holder);
        Guard(() => Say("  run: " + RunProgram(holder + "\n", "")));

        const string deep = """
            Def Deep(o As Option Of Option Of Number) As Number
                Select Case o
                    Case Some(Some(n))
                        n
                    Case Some(None())
                        0
                    Case None
                        0 - 1

            Def Main()
                Print(Deep(Some(Some(5))))
                Print(Deep(Some(None())))
                Print(Deep(None()))
            """;
        Head("at run time: the nested match that has every case");
        Listing(deep);
        Guard(() => Say("  run: " + RunProgram(deep + "\n", "")));

        Probe("a fault on a continuation line", """
            Def Continued2()
                Print(Length({ 1,
                               "a" }))
            """);

        Probe("a Seq annotation the body narrows to List", """
            Def Tail(xs As Seq Of Any t)
                Rest(xs)

            Def Main()
                Print(Length(Tail(Dim(2, 0))))
            """);

        const string bump = """
            Def Bump(first As Number) As Number
                first + 1

            Def Main()
                Print(Bump(1))
            """;
        Probe("a parameter named as a builtin", bump);
        Guard(() => Say("  run: " + RunProgram(bump + "\n", "")));

        const string census = """
            Type Census
                Landed As Number

            Def Count(landed As Number) As Number
                landed + 1

            Def Main()
                Print(Count(1))
            """;
        Probe("a parameter named as a field", census);
        Guard(() => Say("  run: " + RunProgram(census + "\n", "")));

        Probe("a Type field annotated with a Type that is not declared", """
            Type Parcel
                Inside As Nonesuch

            Def Main()
                Print(1)
            """);

        const string tree = """
            Type Tree = Leaf | Node(L As Tree, V As Number, R As Tree)

            Def Size(t As Tree) As Number
                Select Case t
                    Case Leaf
                        0
                    Case Node(l, v, r)
                        Size(l) + 1 + Size(r)

            Def Main()
                Print(Size(Node(Node(Leaf(), 1, Leaf()), 2, Leaf())))
            """;
        Probe("a recursive sum type, every field annotated", tree);

        const string bare = """
            Type Tree = Leaf | Node(L, V, R)

            Def Size(t)
                Select Case t
                    Case Leaf
                        0
                    Case Node(l, v, r)
                        Size(l) + 1 + Size(r)

            Def Main()
                Print(Size(Node(Node(Leaf(), 1, Leaf()), 2, Leaf())))
            """;
        Probe("a recursive sum type, no field annotated", bare);
        Guard(() => Say("  run: " + RunProgram(bare + "\n", "")));

        Probe("a recursive sum type, generic in its item", """
            Type Tree = Leaf | Node(L As Tree Of Any t, V As Any t, R As Tree Of Any t)

            Def Size(t As Tree Of Any u) As Number
                Select Case t
                    Case Leaf
                        0
                    Case Node(l, v, r)
                        Size(l) + 1 + Size(r)

            Def Main()
                Print(Size(Node(Leaf(), 1, Leaf())))
                Print(Size(Node(Leaf(), "a", Leaf())))

            Def Mixed()
                Print(Size(Node(Node(Leaf(), 1, Leaf()), "a", Leaf())))
            """);

        Probe("an If with no Else whose branch leaves a value", """
            Def Half(n As Number) As Number
                If n > 0 Then
                    n / 2
            """);

        Probe("a builtin passed as a value", """
            Def Main()
                Print(Join(Map({ 1, 2 }, Str), ","))

            Def Wrong()
                Print(Join(Map({ "a" }, Str), ","))
            """);

        Probe("Error in a branch that should give a value", """
            Def Half(n As Number) As Number
                If n > 0 Then
                    n / 2
                Else
                    Error("negative")

            Def Fail(msg As String)
                Error(msg)

            Def Third(n As Number) As Number
                If n > 0 Then
                    n / 3
                Else
                    Fail("negative")
            """);

        Probe("two faults in one Def, and a fault in each of two Defs", """
            Def Two()
                Print(1 + "a")
                Print("b" & 2)

            Def Other()
                Print(3 & "c")
            """);
    }

    // ---- a third round: the second Verify ----------------------------------

    void Third()
    {
        Probe("S1.32: messages that show a limited, a Seq and an always-failing type", """
            Def Lesser(a, b)
                If a < b Then
                    a
                Else
                    b

            Def Len2(xs As Seq Of Any t) As Number
                Length(xs)

            Def Stop(msg As String)
                Error(msg)

            Def OnBools(f As [ Boolean Boolean -- Boolean ]) As Boolean
                Call(f, True, False)

            Def OnString(f As [ String -- Number ]) As Number
                Call(f, "a")

            Def OnNumber(f As [ Number -- Number ]) As Number
                Call(f, 1)

            Def A()
                Print(OnBools(Lesser))

            Def B()
                Print(OnString(Len2))

            Def C()
                Print(OnNumber(Stop))
            """);

        Probe("a comparison limits a held variable", """
            Def Max2(a As Any t, b As Any t) As Any t
                If a < b Then
                    b
                Else
                    a

            Def Good()
                Print(Max2(1, 2))
                Print(Max2("a", "b") & "!")

            Def OnBooleans()
                Print(Max2(True, False))

            Def Mixed()
                Print(Max2(1, "a"))

            Def ResultMisused()
                Print(Max2(1, 2) & "x")

            Def ComparedThenAdded(a As Any t, b As Any t) As Any t
                If a < b Then
                    a + 1
                Else
                    b

            Def Same(a As Any t, b As Any t) As Boolean
                a = b

            Def SameOnBooleans()
                Print(Same(True, False))
            """);

        Probe("a held variable passed to a Def that compares", """
            Def Lt(a As Any t, b As Any t) As Boolean
                a < b

            Def Pass2(a As Any u, b As Any u) As Boolean
                Lt(a, b)

            Def Use()
                Print(Pass2(True, False))
            """);

        Probe("a bare Any on a parameter and on a return", """
            Def Id(x As Any) As Any
                x

            Def UseId()
                Print(Id(1) + 1)
                Print(Id("a") & "b")

            Def AddAny(x As Any) As Number
                x + 1

            Def FromBody(x As Number) As Any
                x

            Def UseFromBody()
                Print(FromBody(1) & "a")

            Def Two(x As Any, y As Any) As Any
                y

            Def UseTwo()
                Print(Two(1, "a") & "b")
            """);

        Probe("Any before a Type name, in any case", """
            Type Gauge
                Level As Number

            Def N1(x As Any number) As Number
                1

            Def N2(x As Any gauge) As Number
                1

            Def N3(x As Any OPTION) As Number
                1

            Def N4(x As Any list) As Number
                1

            Def N5(x As Any InputText) As Number
                1

            Def N6(x As Any seq) As Number
                1

            Def N7(x As Any Of) As Number
                1
            """);

        Probe("Seq with an item Type, bare, and in any case", """
            Def S1(xs As Seq Of Number) As Number
                Length(xs)

            Def UseS1()
                Print(S1({ 1 }) + S1(Dim(2, 0)))

            Def WrongS1()
                Print(S1({ "a" }))

            Def S2(xs As Seq) As Number
                Length(xs)

            Def S3(xs As seq of any T) As Number
                Length(xs)

            Def UseS3()
                Print(S3("abc"))
            """);

        Probe("a Type named Any", """
            Type Any
                Inner As Number

            Def Get(a As Any) As Number
                Inner(a)

            Def Main()
                Print(Get(Any(1)))
            """);

        Probe("a Type named Seq", """
            Type Seq
                Inner As Number

            Def Get(s As Seq) As Number
                Inner(s)

            Def Main()
                Print(Get(Seq(1)))
            """);

        Probe("a Type named Number", """
            Type Number
                Inner As String

            Def Get(n As Number) As String
                Inner(n)

            Def Main()
                Print(Get(Number("a")))
            """);

        Probe("a Type named Scribbler", """
            Type Scribbler
                Inner As String

            Def Get(n As Scribbler) As String
                Inner(n)

            Def Main()
                Print(Get(Scribbler("a")))
            """);

        Probe("the forms only a manifest writes, written in a source", """
            Def F1(xs As Any s Of Number) As Number
                Length(xs)

            Def UseF1()
                Print(F1({ 1 }) + F1(Dim(2, 0)))
                Print(F1("abc"))
            """);

        Probe("--! written in a source", """
            Def F3(f As [ String --! ]) As Number
                1
            """);

        Probe("Any< written in a source", """
            Def F2(a As Any< t, b As Any< t) As Boolean
                a < b
            """);

        Probe("an unknown type a machine declares, in its own case and in lower case", """
            Def Rows(d As CsvDoc) As Number
                1

            Def Rows2(d As csvdoc) As Number
                1
            """);

        Probe("an annotation names a Type declared further down", """
            Def Across(p As Pt) As Number
                Px(p)

            Def Main()
                Print(Across(Pt(1)))

            Type Pt
                Px As Number
            """);

        Probe("one field name in two Types, written in different case", """
            Type A1
                tag As Number

            Type B1
                TAG As String

            Def Reading(g)
                Tag(g)

            Def Known(g As B1) As String
                tag(g)
            """);

        Probe("two Types whose names differ only in case", """
            Type Gauge
                Level As Number

            Type GAUGE
                Name As String

            Def Main()
                Print(Level(Gauge(1)))
            """);

        Probe("constructors and patterns in any case, nested", """
            Def Deep(o As option of OPTION of number) As NUMBER
                Select Case o
                    Case some(SOME(n))
                        n
                    Case Some(none())
                        0
                    Case NONE
                        1

            Def Short(o As option of option of number) As number
                Select Case o
                    Case some(some(n))
                        n
                    Case none
                        1
            """);

        ProbeFiles("Include As: a qualified Type name in lower case",
            ("prog.shoddy", """
            Include "geo.shoddy" As Geo

            Def Across(p As geopoint) As Number
                X(p)

            Def Down(p As point in GEO) As Number
                Y(p)

            Def Main()
                Print(Across(GeoOrigin()) + Down(GeoOrigin()))
            """),
            ("geo.shoddy", """
            Type Point
                X As Number
                Y As Number

            Def Origin() As Point
                Point(0, 0)
            """));

        Probe("an unknown type a machine declares, and Call given a value", """
            Def Lookup(d As Dict) As Number
                1

            Def NotAQuotation()
                Call(5)
            """);

        Probe("two postfix Defs that call each other, of no known effect", """
            Def Ping
                Pong CALL

            Def Pong
                Ping CALL

            Def Main()
                Ping()
                Print(1 + "a")
            """);

        Probe("a postfix Def that calls itself inside a quotation", """
            Def Again
                [ Again ] CALL

            Def Main()
                Again()
                Print(1 + "a")
            """);

        Probe("a Def that calls a Def with no type, and the caller of that", """
            Def Spin
                Spin CALL

            Def Middle(n As Number) As Number
                Spin()
                n + 1

            Def Main()
                Print(Middle(1) & "x")
            """);

        string longLine = "Def Main()\n    Print(" + string.Concat(Enumerable.Repeat("1 + ", 70)) + "\"a\")\n";
        ProbeBytes("a fault far along a long line: the last + is at column 289", longLine, Encoding.UTF8.GetBytes(longLine));

        Head("mill check: where each refusal before the checker is placed");
        foreach ((string what, string src) in new[]
        {
            ("an unclosed bracket, at column 10", "Def Main()\n    Print(Length({ 1, 2 })\n"),
            ("an unterminated string, at column 11", "Def Main()\n    Print(\"abc)\n"),
            ("a ] with no [, at column 9", "Def Main\n    1 2 ] DROP\n"),
            ("an unexpected ) in an expression, at column 15", "Def Main()\n    Print(1 + )\n"),
            ("a field the Type does not have, at column 13", "Type P\n    X As Number\n\nDef Main()\n    Print(P(Y = 1))\n"),
            ("a duplicate field, at column 5", "Type P\n    X As Number\n    X As String\n\nDef Main()\n    Print(1)\n"),
            ("an unknown Type in a pattern, at column 14", "Def F(o)\n    Select Case o\n        Case Nonesuch(x)\n            x\n        Case Else\n            0\n"),
            ("a bare name passed as a function, at column 29", "Def Main()\n    Print(Length(Map({ 1 }, Nonesuch)))\n"),
        })
        {
            Say("  -- " + what);
            Listing(src);
            string fp = Path.Combine(NewDir(), "prog.shoddy");
            File.WriteAllText(fp, src);
            Mill("check", "check", fp);
        }

        Head("mill check and mill weave: an unknown word in one Def and a type error in another");
        const string split = "Def One()\n    Print(Nowhere(1))\n\nDef Two()\n    Print(1 + \"a\")\n";
        Listing(split);
        string fsp = Path.Combine(NewDir(), "prog.shoddy");
        File.WriteAllText(fsp, split);
        Mill("check", "check", fsp);
        Mill("weave", "weave", fsp, "-o", Path.Combine(Path.GetDirectoryName(fsp)!, "out"));
        Mill("machine", "machine", fsp, "-o", Path.Combine(Path.GetDirectoryName(fsp)!, "out"));

        Head("mill check and mill weave: a bare name two namespaces declare");
        Guard(() =>
        {
            string d = NewDir();
            File.WriteAllText(Path.Combine(d, "prog.shoddy"),
                "Include \"a.shoddy\" As A\nInclude \"b.shoddy\" As B\n\nDef Main()\n    Print(Thing(1))\n\nDef Other()\n    Print(1 + \"a\")\n");
            File.WriteAllText(Path.Combine(d, "a.shoddy"), "Def Thing(n As Number) As Number\n    n + 1\n");
            File.WriteAllText(Path.Combine(d, "b.shoddy"), "Def Thing(s As String) As String\n    s & \"!\"\n");
            Mill("check", "check", Path.Combine(d, "prog.shoddy"));
            Mill("weave", "weave", Path.Combine(d, "prog.shoddy"), "-o", Path.Combine(d, "out"));
        });
    }

    // ---- a fourth round: the third Verify ----------------------------------

    void Fourth()
    {
        FourthNames();
        FourthLimited();
        FourthPlacement();
        FourthBuilds();
        FourthDebug();
    }

    /// <summary>One line for a program: every problem a build would print,
    /// or the refusal before the checker, each with its place.</summary>
    void Brief(string label, string dir, string main)
    {
        Guard(() =>
        {
            try
            {
                List<Line> ls = Lexer.ReadProgram(main);
                ShoddyProgram prog = Parser.Parse(ls);
                Lint.Result lint = Lint.Run(prog, ls);
                List<TypeMessage> ms = TypeChecker.Problems(prog, lint, main);
                Say($"  {label}: " + (ms.Count == 0 ? "no message"
                    : string.Join(" | ", ms.Select(m => $"{Rel(m.File, dir)}:{m.Line}:{m.Col}: {m.Text}"))));
            }
            catch (ShoddyError e)
            {
                Say($"  {label}: refused before the checker: {Rel(e.File, dir)}:{e.Line}:{e.Col}: {e.Message}");
            }
        });
    }

    /// <summary>The mill in process, as <see cref="Mill"/> runs it, with
    /// what it printed on stderr handed back.</summary>
    static (int Code, List<string> Err) MillRun(params string[] args)
    {
        var opt = new MillVerbs.Options();
        MillVerbs.Command? cmd = MillVerbs.Parse(MillVerbs.StripFlags(args, opt));
        if (cmd == null) return (2, new List<string> { "usage" });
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
        catch (Exception x)
        {
            code = -1;
            e.WriteLine($"CRASH: {x.GetType().Name}: {x.Message}");
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldErr);
        }
        return (code, e.ToString().Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList());
    }

    static readonly Regex Placed = new(@"^(.*):(\d+):(\d+): error: (.*)$");

    // S1.37: every name, in three cases, as a Type and as a constructor,
    // in the main file, an included file and a namespaced one; Option and
    // Result, and the other names the language declares, the same way.
    void FourthNames()
    {
        string[] names =
        {
            "Number", "String", "Boolean", "Bytes", "Image", "Scribbler", "List", "Array", "Seq", "Any",
            "Option", "Result", "Some", "None", "Ok", "Err", "InputText", "ScribblerRaw", "Pair", "Of",
        };
        Head("S1.37: each name in three cases, as a Type and as a constructor, in the main file, an included file and one included As K");
        Say("  Type:  Type N / Inner As Number / Def Use() / Print(Inner(N(1)))");
        Say("  ctor:  Type Holder = N(Inner As Number) | Vacant, a Select Case on it with Case N(k), and Size(N(1))");
        foreach (string n0 in names)
            foreach (string n in new[] { n0, n0.ToLowerInvariant(), n0.ToUpperInvariant() })
                foreach (bool ctor in new[] { false, true })
                    foreach (string where in new[] { "main", "include", "include As K" })
                    {
                        string decl = ctor
                            ? $"Type Holder = {n}(Inner As Number) | Vacant\n\nDef Size(h As Holder) As Number\n    Select Case h\n        Case {n}(k)\n            k\n        Case Vacant\n            0\n\nDef Use()\n    Print(Size({n}(1)))\n"
                            : $"Type {n}\n    Inner As Number\n\nDef Use()\n    Print(Inner({n}(1)))\n";
                        string d = NewDir();
                        string main = Path.Combine(d, "prog.shoddy");
                        if (where == "main")
                            File.WriteAllText(main, decl);
                        else
                        {
                            File.WriteAllText(Path.Combine(d, "part.shoddy"), decl);
                            File.WriteAllText(main, where == "include"
                                ? "Include \"part.shoddy\"\n\nDef Main()\n    Print(1)\n"
                                : "Include \"part.shoddy\" As K\n\nDef Main()\n    Print(1)\n");
                        }
                        Brief($"{n,-12} {(ctor ? "ctor" : "Type")} {where,-12}", d, main);
                    }

        Probe("S1.37: a refused Type does not hide a wrong argument elsewhere", """
            Type Number
                Inner As String

            Def Add1(x As Number) As Number
                x + 1

            Def Main()
                Print(Add1("a"))
                Print(Add1(2))
            """);

        Probe("S1.37: a value of a refused Type passed where its name is annotated", """
            Type String
                Inner As Number

            Def Shout(s As String) As String
                s & "!"

            Def Main()
                Print(Shout("a"))
                Print(Shout(String(1)))
            """);

        Probe("S1.37: two refused Types in one program", """
            Type Seq
                Inner As Number

            Type Holder = Number(N As Number) | Empty

            Def Main()
                Print(Inner(Seq(1)))
            """);

        Probe("a variant named Empty or Prepend, the list patterns' words", """
            Type Slot = Full(N As Number) | Empty

            Type Link = Prepend(H As Number, T As Number) | Stop

            Def Size(s As Slot) As Number
                Select Case s
                    Case Full(n)
                        n
                    Case Empty
                        0

            Def Head(l As Link) As Number
                Select Case l
                    Case Prepend(h, t)
                        h
                    Case Stop
                        0

            Def Main()
                Print(Size(Empty()))
                Print(Head(Prepend(1, 2)))
            """);

        Probe("a Type named Of, read in annotations", """
            Type Of
                Inner As Number

            Def F(x As Of) As Number
                Inner(x)

            Def G(xs As List Of Of) As Number
                Length(xs)

            Def Main()
                Print(F(Of(1)) + G({ Of(2) }))
            """);

        ProbeFiles("S1.37: Type Option in a file included As K, and a bare As Option in the main file",
            ("prog.shoddy", """
            Include "k.shoddy" As K

            Def Get(o As Option Of Number) As Number
                Select Case o
                    Case Some(n)
                        n
                    Case None
                        0

            Def Main()
                Print(Get(Some(1)))
                Print(Inner(KOption(2)))
            """),
            ("k.shoddy", """
            Type Option
                Inner As Number
            """));

        ProbeFiles("S1.37: a constructor Some in a file included As K, and a bare Some in the main file",
            ("prog.shoddy", """
            Include "k.shoddy" As K

            Def Get(o As Option Of Number) As Number
                Select Case o
                    Case Some(n)
                        n
                    Case None
                        0

            Def Main()
                Print(Get(Some(1)))
            """),
            ("k.shoddy", """
            Type Box = Some(V As Number) | Nothing
            """));

        ProbeFiles("S1.37: Type Result in a file included As K, with a Def there that reads it",
            ("prog.shoddy", """
            Include "k.shoddy" As K

            Def Main()
                Print(KRead(KResult(1)))
            """),
            ("k.shoddy", """
            Type Result
                Inner As Number

            Def Read(r As Result) As Number
                Inner(r)
            """));
    }

    // S1.36 through a held variable, a recursive Def, Defs that call each
    // other, and every kind of local named like a Def.
    void FourthLimited()
    {
        Probe("S1.36: a Def that compares, beside a Def named as its parameter, passed where Booleans go and called", """
            Def A() As Number
                1

            Def Lim(a As Any t, b As Any t) As Boolean
                a < b

            Def OnBools(f As [ Boolean Boolean -- Boolean ]) As Boolean
                Call(f, True, False)

            Def Main()
                Print(OnBools(Lim))
                Print(Lim(1, 2))
                Print(Lim("a", "b"))
            """);

        Probe("S1.36: through a held variable, passed on to a Def that compares", """
            Def Lt(a As Any t, b As Any t) As Boolean
                a < b

            Def Via(x As Any u, y As Any u) As Boolean
                Lt(x, y)

            Def OnBools(f As [ Boolean Boolean -- Boolean ]) As Boolean
                Call(f, True, False)

            Def Main()
                Print(OnBools(Via))
                Print(Via(1, 2))
            """);

        Probe("S1.36: a recursive Def that compares, annotated and not", """
            Def LessRec(a As Any t, b As Any t) As Boolean
                If a < b Then
                    True
                Else
                    LessRec(b, b)

            Def LessU(a, b)
                If a < b Then
                    True
                Else
                    LessU(b, b)

            Def OnBools(f As [ Boolean Boolean -- Boolean ]) As Boolean
                Call(f, True, False)

            Def Main()
                Print(OnBools(LessRec))
                Print(OnBools(LessU))
                Print(LessRec(1, 2))
                Print(LessU("a", "b"))
            """);

        Probe("S1.36: two Defs that call each other and compare", """
            Def Ping2(a, b)
                If a < b Then
                    True
                Else
                    Pong2(b, a)

            Def Pong2(a, b)
                Ping2(a, a)

            Def OnBools(f As [ Boolean Boolean -- Boolean ]) As Boolean
                Call(f, True, False)

            Def Main()
                Print(OnBools(Ping2))
                Print(OnBools(Pong2))
                Print(Ping2(1, 2))
            """);

        Probe("S1.36: passed to a builtin, and inside a lambda", """
            Def Big(x As Any t) As Boolean
                x > x

            Def Lim(a As Any t, b As Any t) As Boolean
                a < b

            Def OnBools(f As [ Boolean Boolean -- Boolean ]) As Boolean
                Call(f, True, False)

            Def UseFilter()
                Print(Length(Filter({ True, False }, Big)))

            Def UseLambda()
                Print(OnBools(Fn(p, q) => Lim(p, q)))

            Def Good()
                Print(Length(Filter({ 1, 2 }, Big)))
            """);

        Probe("S1.36: a Let, a lambda parameter and a pattern binder named like a Def", """
            Def A2() As Number
                1

            Def B2() As Number
                2

            Def C2() As Number
                3

            Def ByLet(x As Any t, y As Any t) As Boolean
                Let a2 = x
                a2 < y

            Def ByLambda(x As Any t, y As Any t) As Boolean
                Call(Fn(b2) => b2 < y, x)

            Def ByBinder(o As Option Of Any t, y As Any t) As Boolean
                Select Case o
                    Case Some(c2)
                        c2 < y
                    Case None
                        False

            Def OnBools(f As [ Boolean Boolean -- Boolean ]) As Boolean
                Call(f, True, False)

            Def Main()
                Print(OnBools(ByLet))
                Print(OnBools(ByLambda))
                Print(ByBinder(Some(True), False))
                Print(ByLet(1, 2))
                Print(ByBinder(Some(1), 2))
            """);

        Probe("S1.36: a parameter in upper case beside a Def in lower case", """
            Def lo() As Number
                1

            Def Cmp(LO As Any t, hi As Any t) As Boolean
                LO < hi

            Def OnBools(f As [ Boolean Boolean -- Boolean ]) As Boolean
                Call(f, True, False)

            Def Main()
                Print(OnBools(Cmp))
                Print(Cmp(1, 2) & lo())
            """);

        Probe("grouping: a pattern binder a in one Case, and the Def A called in the next, declared below", """
            Def F(o As Option Of Number) As Number
                Select Case o
                    Case Some(a)
                        a
                    Case None
                        A()

            Def A() As String
                "x"

            Def Main()
                Print(F(None()))
            """);

        Probe("grouping: a pattern binder a, and the Def A called after the Select, declared below", """
            Def G(o As Option Of Number) As Number
                Select Case o
                    Case Some(a)
                        Print(a)
                    Case Else
                        Print(0)
                A() + 1

            Def A() As String
                "x"

            Def Main()
                Print(G(None()))
            """);

        Probe("grouping: the same with the binder in the Case Else's place, so no binder is in scope", """
            Def H(o As Option Of Number) As Number
                Select Case o
                    Case Some(n)
                        n
                    Case None
                        A()

            Def A() As String
                "x"

            Def Main()
                Print(H(None()))
            """);
    }

    /// <summary>S5.8: one refusal before the checker, given to mill check in
    /// the main file, in an included file and in one included As K. ¦ marks
    /// the token at fault.</summary>
    void Place(string what, string marked, Func<string, byte[]>? encode = null)
    {
        int at = marked.IndexOf('¦');
        string src = marked.Remove(at, 1);
        string before = src[..at];
        int line = before.Count(c => c == '\n') + 1;
        int col = at - (before.LastIndexOf('\n') + 1) + 1;
        Say("  -- " + what);
        Listing(marked);
        foreach (string where in new[] { "main", "include", "include As K" })
        {
            Guard(() =>
            {
                string d = NewDir();
                File.WriteAllText(Path.Combine(d, "q.shoddy"), "Def Qq() As Number\n    1\n");
                string holder = where == "main" ? "prog.shoddy" : "part.shoddy";
                byte[] bytes = encode != null ? encode(src) : Encoding.UTF8.GetBytes(src);
                File.WriteAllBytes(Path.Combine(d, holder), bytes);
                if (where != "main")
                    File.WriteAllText(Path.Combine(d, "prog.shoddy"),
                        where == "include" ? "Include \"part.shoddy\"\n" : "Include \"part.shoddy\" As K\n");
                (int code, List<string> err) = MillRun("check", Path.Combine(d, "prog.shoddy"));
                string want = $"{holder}:{line}:{col}";
                if (err.Count == 0) Say($"    {where}: exit {code}: NO LINE, the token is at {want}");
                foreach (string e in err)
                {
                    Match m = Placed.Match(e);
                    if (!m.Success) { Say($"    {where}: exit {code}: {e}"); continue; }
                    string got = $"{Rel(m.Groups[1].Value, d)}:{m.Groups[2].Value}:{m.Groups[3].Value}";
                    Say($"    {where}: exit {code}: {got}: {m.Groups[4].Value} -- " +
                        (got == want ? "at the token" : $"MISPLACED, the token is at {want}"));
                }
            });
        }
    }

    void FourthPlacement()
    {
        Head("S5.8: every refusal before the checker, by mill check, in the main file, an included file and one included As K");
        // The lexer.
        Place("unclosed (", "Def Main()\n    Print¦(Length({ 1, 2 })\n");
        Place("unclosed (, then a Def at the margin", "Def Main()\n    Print¦(1\n\nDef Other()\n    Print(2)\n");
        Place("unclosed { at the end of the file", "Let xs = ¦{ 1, 2\n");
        Place("unterminated string", "Def Main()\n    Print(¦\"abc)\n");
        Place("a reserved character in a word", "Def Main()\n    Print(¦a$b)\n");
        Place("a ; in a word", "Def Main()\n    Print(¦a;b)\n");
        Place("an operator hard against a name", "Def Main()\n    Print(¦count+1)\n");
        Place("In with a string on one side", "Def Main()\n    Print(\"a\" ¦In Msg)\n");
        Place("a namespace that is not a plain word", "Include \"q.shoddy\" As ¦K-Y\n");
        Place("an Include whose file is not quoted", "Include ¦q.shoddy\n");
        Place("an Include with a stray word where As goes", "Include \"q.shoddy\" ¦Ass K\n");
        Place("an Include of a file that does not exist", "Def Other()\n    Print(1)\n\nInclude ¦\"nope.shoddy\"\n");
        Place("an Include indented (the whole line)", "Def Other()\n    Print(1)\n¦    Include \"q.shoddy\"\n".Replace("¦    ", "    ¦"));
        Place("one file included under two namespaces (two lines conflict)", "Include \"q.shoddy\" As A\n¦Include \"q.shoddy\" As B\n");
        // The parser, refusing one token.
        Place("a duplicate Def", "Def F()\n    Print(1)\n\nDef ¦F()\n    Print(2)\n");
        Place("a Def named as a builtin", "Def ¦Print(x)\n    x\n");
        Place("a Type named Option", "Type ¦Option\n    Inner As Number\n");
        Place("expected '=>', got another token", "Def Main()\n    Let f = Fn(x) ¦+ x\n");
        Place("expected '=>' at the end of the line", "Def Main()\n    Let f = Fn(x¦)\n");
        Place("If inside [ ]", "Def M\n    [ ¦IF 1 ] CALL\n");
        Place("a [ with no ]", "Def M\n    ¦[ 1 2\n");
        Place("Else with no If", "Def M()\n    ¦Else\n        Print(1)\n");
        Place("TAKE given a number", "Def M\n    TAKE ¦1\n");
        Place("TAKE given nothing", "Def M\n    ¦TAKE\n");
        Place("a ] with no [", "Def M\n    1 2 ¦] DROP\n");
        Place("a postfix IF not at the end of its line", "Def M\n    1 IF ¦2\n        3\n");
        Place("Else not alone on its line", "Def M()\n    If True Then\n        Print(1)\n    Else ¦Print(2)\n");
        Place("Fn given a number as a parameter", "Def Main()\n    Let f = Fn(¦1) => 1\n");
        Place("With given a number for a field", "Type P\n    X As Number\n\nDef M(p As P) As P\n    With(p, ¦1)\n");
        Place("With given no field", "Type P\n    X As Number\n\nDef M(p As P) As P\n    ¦With(p)\n");
        Place("a field the Type does not have", "Type P\n    X As Number\n\nDef Main()\n    Print(P(¦Y = 1))\n");
        Place("a field named twice in a constructor", "Type P\n    X As Number\n\nDef Main()\n    Print(P(X = 1, ¦X = 2))\n");
        Place("a field missing from a constructor", "Type P\n    X As Number\n    Y As Number\n\nDef Main()\n    Print(¦P(X = 1))\n");
        Place("a constructor given too many values", "Type P\n    X As Number\n\nDef Main()\n    Print(¦P(1, 2))\n");
        Place("an expression that ends at an operator", "Def Main()\n    Let x = 1 ¦+\n");
        Place("an expression that starts with an operator", "Def Main()\n    Let x = ¦* 2\n");
        Place("an unexpected )", "Def Main()\n    Print(1 + ¦)\n");
        Place("Case with nothing after it", "Def F(o)\n    Select Case o\n        ¦Case\n            0\n");
        Place("a pattern that is an operator", "Def F(o)\n    Select Case o\n        Case ¦+\n            0\n");
        Place("Prepend with one name", "Def F(o)\n    Select Case o\n        Case ¦Prepend(a)\n            0\n        Case Else\n            1\n");
        Place("an unknown Type in a pattern", "Def F(o)\n    Select Case o\n        Case ¦Nonesuch(x)\n            x\n        Case Else\n            0\n");
        Place("a pattern with too many names", "Def F(o)\n    Select Case o\n        Case ¦Some(a, b)\n            0\n        Case Else\n            1\n");
        Place("a stray word after Select Case's value", "Def F(o, p)\n    Select Case o ¦p\n        Case Else\n            0\n");
        Place("Case after Case Else", "Def F(o)\n    Select Case o\n        Case Else\n            0\n        ¦Case 1\n            1\n");
        Place("a stray word after a Case pattern", "Def F(o)\n    Select Case o\n        Case Some(n) ¦n\n            0\n        Case Else\n            1\n");
        Place("TAKE in an applicative Def", "Def M()\n    ¦Take x\n");
        Place("a stray value after a Let", "Def M()\n    Let x = 1 ¦2\n    Print(x)\n");
        Place("If with no Then", "Def M()\n    If ¦True\n        Print(1)\n");
        Place("a stray value in an If condition", "Def M()\n    If 1 ¦2 Then\n        Print(1)\n");
        Place("a number as a parameter", "Def M(¦1)\n    Print(1)\n");
        Place("a Def with no body", "Def ¦M()\n");
        Place("a postfix Def with no body", "Def ¦M\n");
        Place("a top-level Let of a number", "Let ¦1 = 2\n");
        Place("a stray word after a Def's name", "Def M ¦x\n    1\n");
        Place("a number as a variant", "Type T = ¦1\n");
        Place("a number as a variant's field", "Type T = V(¦1)\n");
        Place("a variant's field named twice", "Type T = V(A, ¦A)\n");
        Place("two variants with no |", "Type T = A ¦B\n");
        Place("a trailing |", "Type T = A ¦|\n");
        Place("a record Type with no fields", "Type ¦P\n");
        Place("a number as a field", "Type P\n    ¦1 As Number\n");
        Place("a field declared twice", "Type P\n    X As Number\n    ¦X As String\n");
        Place("a field with no As", "Type P\n    X ¦Number\n");
        Place("a Let in a Def with a word where = goes", "Def M()\n    Let x ¦5 + 1\n");
        Place("a top-level Let with a word where = goes", "Let x ¦5 + 1\n");
        Place("a Type with a stray word after its name", "Type P ¦Q\n    X As Number\n");
        Place("an annotation that cannot be read", "Def F(x As List ¦+) As Number\n    1\n");
        // The parser, refusing a whole line.
        Place("an unexpected indent (the whole line)", "Def M()\n    Print(1)\n        ¦Print(2)\n");
        Place("a statement at the top level (the whole line)", "¦Print(1)\n");
        Place("Select Case with no value (the whole line)", "Def F(o)\n    ¦Select Case\n");
        Place("If with no block (the whole line)", "Def M()\n    ¦If True Then\n");
        // Tabs, CRLF and a byte order mark.
        Place("unterminated string after a tab", "Def Main()\n\tPrint(¦\"abc)\n");
        Place("an unexpected ) after a tab", "Def Main()\n\tPrint(1 + ¦)\n");
        Place("unterminated string, CRLF", "Def Main()\n    Print(¦\"abc)\n", s => Encoding.UTF8.GetBytes(s.Replace("\n", "\r\n")));
        Place("an unexpected ), CRLF", "Def Main()\n    Print(1 + ¦)\n", s => Encoding.UTF8.GetBytes(s.Replace("\n", "\r\n")));
        Place("unterminated string, byte order mark", "Def Main()\n    Print(¦\"abc)\n", s => Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(s)).ToArray());
        Place("an unexpected ), byte order mark", "Def Main()\n    Print(1 + ¦)\n", s => Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(s)).ToArray());

        Head("S5.8 and S5.9: a refusal before the checker, given to each build verb");
        foreach ((string what, string src, string holder) in new[]
        {
            ("an unexpected ) in the main file", "Def Main()\n    Print(1 + )\n", "prog.shoddy"),
            ("an unexpected ) in an included file", "Def Other()\n    Print(1 + )\n", "part.shoddy"),
            ("an Include of a file that does not exist, in an included file", "Def Other()\n    Print(1)\n\nInclude \"nope.shoddy\"\n", "part.shoddy"),
            ("a Case with nothing after it", "Def F(o)\n    Select Case o\n        Case\n            0\n", "prog.shoddy"),
        })
        {
            Guard(() =>
            {
                string d = NewDir();
                File.WriteAllText(Path.Combine(d, holder), src);
                if (holder != "prog.shoddy")
                    File.WriteAllText(Path.Combine(d, "prog.shoddy"), "Include \"part.shoddy\"\n\nDef Main()\n    Print(1)\n");
                string f = Path.Combine(d, "prog.shoddy");
                Say("  -- " + what);
                foreach ((string label, string[] args) in new[]
                {
                    ("check", new[] { "check", f }),
                    ("weave", new[] { "weave", f, "-o", Path.Combine(d, "out") }),
                    ("machine", new[] { "machine", f, "-o", Path.Combine(d, "out") }),
                    ("gen", new[] { "gen", f }),
                })
                {
                    (int code, List<string> err) = MillRun(args);
                    foreach (string e in err) Say($"    {label}: exit {code}: {e.Replace(d + Path.DirectorySeparatorChar, "")}");
                }
            });
        }
    }

    // S5.9: every build path, with the closing line counted for each mix
    // of kinds, against what mill check prints for the same file.
    void FourthBuilds()
    {
        const string u1 = "Def One()\n    Print(Nowhere(1))\n";
        const string u2 = "Def Two()\n    Print(Elsewhere(2))\n";
        const string t1 = "Def Three()\n    Print(1 + \"a\")\n";
        const string t2 = "Def Four()\n    Print(Length(5))\n";
        (string What, string Src)[] mixes =
        {
            ("one unknown word", u1),
            ("two unknown words", u1 + "\n" + u2),
            ("one type error", t1),
            ("two type errors", t1 + "\n" + t2),
            ("one of each", u1 + "\n" + t1),
            ("one unknown word and two type errors", u1 + "\n" + t1 + "\n" + t2),
            ("two unknown words and one type error", u1 + "\n" + u2 + "\n" + t1),
            ("two of each", u1 + "\n" + u2 + "\n" + t1 + "\n" + t2),
            ("one unknown word written twice in one Def", "Def One()\n    Print(Nowhere(1))\n    Print(Nowhere(2))\n"),
            ("a type error then an unknown word, in one Def", "Def One()\n    Print(1 + \"a\")\n    Print(Nowhere(1))\n"),
            ("an unknown word on a continued line, and a type error", "Def One()\n    Print(Length({ 1,\n        Nowhere(2) }))\n\n" + t1),
            ("an unknown word passed as a function, and a type error", "Def One()\n    Print(Length(Map({ 1 }, Nowhere)))\n\n" + t1),
            ("one unknown word in two cases, in two Defs", "Def One()\n    Print(nowhere(1))\n\nDef Two()\n    Print(NOWHERE(2))\n"),
            ("a Type named Seq, and an unknown word", "Type Seq\n    Inner As Number\n\n" + u1),
            ("a Def with no type, a type error after a call to it, and an unknown word", "Def Spin\n    Spin CALL\n\nDef Main()\n    Spin()\n    Print(1 + \"a\")\n\n" + u1),
        };
        Head("S5.9: each mix of kinds, given to mill check and to every build verb");
        foreach ((string what, string src) in mixes)
            Build(what, ("prog.shoddy", src));
        Build("an unknown word in an included file, and a type error in the main file",
            ("prog.shoddy", "Include \"part.shoddy\"\n\n" + t1),
            ("part.shoddy", u1));
    }

    void Build(string what, params (string Name, string Src)[] files)
    {
        Guard(() =>
        {
            Say("  -- " + what);
            string d = NewDir();
            foreach ((string name, string src) in files)
            {
                if (files.Length > 1) Say("  --- " + name);
                Listing(src);
                File.WriteAllText(Path.Combine(d, name), src);
            }
            string f = Path.Combine(d, files[0].Name);
            string o = Path.Combine(d, "out");
            string Short(string s) => s.Replace(d + Path.DirectorySeparatorChar, "");
            (int cc, List<string> check) = MillRun("check", f);
            Say($"    check: exit {cc}");
            foreach (string l in check) Say("      " + Short(l));
            List<string> want = check.Where(l => l.Contains(": error: ")).ToList();
            foreach ((string label, string[] args) in new[]
            {
                ("weave", new[] { "weave", f, "-o", o }),
                ("weave --no-lint", new[] { "weave", "--no-lint", f, "-o", o }),
                ("machine", new[] { "machine", f, "-o", o }),
                ("machine --debug", new[] { "machine", "--debug", f, "-o", o }),
                ("gen", new[] { "gen", f }),
                ("gen --library", new[] { "gen", "--library", d, "-o", Path.Combine(o, "lib.cs") }),
                ("gen --library --debug", new[] { "gen", "--library", "--debug", d, "-o", Path.Combine(o, "libd.cs") }),
                ("library", new[] { "library", d, "-o", Path.Combine(o, "lib.dll") }),
                ("library --debug", new[] { "library", "--debug", d, "-o", Path.Combine(o, "libd.dll") }),
            })
            {
                (int code, List<string> err) = MillRun(args);
                List<string> listed = err.Where(l => l.Contains(": error: ")).ToList();
                string last = err.Count > 0 ? Short(err[^1]) : "(nothing)";
                string same = listed.SequenceEqual(want)
                    ? "the same list as check"
                    : "A DIFFERENT LIST: " + string.Join(" | ", listed.Select(Short));
                Say($"    {label}: exit {code}; {same}; last line: {last}");
            }
            string[] written = Directory.Exists(o) ? Directory.GetFiles(o, "*", SearchOption.AllDirectories) : Array.Empty<string>();
            Say("    files written: " + (written.Length == 0 ? "none" : string.Join(", ", written.Select(p => Rel(p, d)))));
        });
    }

    // S5.9's two debug paths, through the mill as the editor starts it.
    void FourthDebug()
    {
        Head("a debug launch, through mill run --perch as the adapter starts it, given each mix");
        foreach ((string what, string src) in new[]
        {
            ("one unknown word", "Def Main()\n    Print(Nowhere(1))\n"),
            ("one type error", "Def Main()\n    Print(1 + \"a\")\n"),
            ("one of each", "Def Main()\n    Print(1)\n\nDef One()\n    Print(Nowhere(1))\n\nDef Two()\n    Print(1 + \"a\")\n"),
            ("two of each", "Def Main()\n    Print(1)\n\nDef One()\n    Print(Nowhere(1))\n\nDef Two()\n    Print(Elsewhere(2))\n\nDef Three()\n    Print(1 + \"a\")\n\nDef Four()\n    Print(Length(5))\n"),
            ("an unexpected ) in an included file", "Include \"part.shoddy\"\n\nDef Main()\n    Print(1)\n"),
            ("a type error in an included file", "Include \"typed.shoddy\"\n\nDef Main()\n    Print(1)\n"),
            ("a Case with nothing after it", "Def Main()\n    Print(1)\n\nDef F(o)\n    Select Case o\n        Case\n            0\n"),
        })
        {
            Guard(() =>
            {
                string d = NewDir();
                string prog = Path.Combine(d, "prog.shoddy");
                File.WriteAllText(prog, src);
                File.WriteAllText(Path.Combine(d, "part.shoddy"), "Def Other()\n    Print(1 + )\n");
                File.WriteAllText(Path.Combine(d, "typed.shoddy"), "Def Other()\n    Print(1)\n    Print(2)\n    Print(1 + \"a\")\n");
                using var s = PerchSession.Start(d, prog);
                s.Request("launch", new Dictionary<string, object?> { ["program"] = prog });
                using JsonDocument r = s.WaitForResponse("launch");
                Say($"  {what}: {r.RootElement.ToString().Replace(d + Path.DirectorySeparatorChar, "")}");
                s.Finish();
            });
        }

        Head("the debug evaluator, stopped at a breakpoint, given expressions with each mix");
        Guard(() =>
        {
            string d = NewDir();
            string prog = Path.Combine(d, "prog.shoddy");
            File.WriteAllText(prog, "Def Twice(n As Number) As Number\n    n * 2\n\nDef Main()\n    Let k = 7\n    Print(Twice(k))\n");
            using var s = PerchSession.Start(d, prog);
            s.Launch(prog);
            s.Breakpoints(prog, new { line = 6 });
            s.ConfigurationDone();
            s.WaitForEvent("stopped").Dispose();
            int frame = s.TopFrame().GetProperty("id").GetInt32();
            foreach (string expr in new[]
            {
                "Twice(k)", "Nowhere(k)", "Twice(\"a\")", "Twice(\"a\") + Nowhere(k)",
                "Nowhere(k) + Twice(\"a\")", "Nowhere(1) + Elsewhere(2)", "Twice(1 + )",
            })
            {
                s.Request("evaluate", new { expression = expr, frameId = frame, context = "repl" });
                using JsonDocument r = s.WaitForResponse("evaluate");
                Say($"  {expr}: {r.RootElement}");
            }
            s.Finish();
        });
    }

    // ---- a fifth round: the fourth Verify ----------------------------------

    void Fifth()
    {
        FifthNames();
        FifthIncludeShapes();
        FifthEarlyEnds();
        FifthMore();
        FifthCannotOpen();
        FifthDebug();
        FifthTiming();
    }

    /// <summary>The mill in process, naming as its one library a file that
    /// does not exist, so no compiled library is searched. An Include the
    /// mill cannot open is otherwise looked for in the toolchain's lib/,
    /// which loads Shoddy.Machines into this process, and MachineTests
    /// weaves a library of that name and must be the one to load it.</summary>
    static (int Code, List<string> Err) MillRunNoLib(params string[] args) =>
        MillRun(new[] { "--lib", Path.Combine(Path.GetTempPath(), "f01-verify-no-library", "none.dll") }.Concat(args).ToArray());

    /// <summary>Files laid out in <paramref name="d"/>, folders made; the
    /// first is the main file, whose path is returned.</summary>
    static string Lay(string d, params (string Name, string Src)[] files)
    {
        foreach ((string n, string s) in files)
        {
            string p = Path.Combine(d, n);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, s.EndsWith('\n') ? s : s + "\n");
        }
        return Path.Combine(d, files[0].Name);
    }

    void Checked(string label, params (string Name, string Src)[] files) => CheckedIn(label, null, files);

    /// <summary>mill check in process on a laid-out program, after
    /// <paramref name="make"/> has added to its folder: one line of what it
    /// printed, each path shown from the folder.</summary>
    void CheckedIn(string label, Action<string>? make, (string Name, string Src)[] files)
    {
        Guard(() =>
        {
            string d = NewDir();
            string main = Lay(d, files);
            make?.Invoke(d);
            (int code, List<string> err) = MillRunNoLib("check", main);
            Say($"  {label}: exit {code}: " + (err.Count == 0 ? "nothing printed"
                : string.Join(" | ", err.Select(e => e.Replace(d + Path.DirectorySeparatorChar, "")))));
        });
    }

    /// <summary>The real mill, started as a terminal starts it, in
    /// <paramref name="cwd"/>: its exit code, its stderr lines and how long
    /// it took.</summary>
    static (int Code, List<string> Err, long Ms) Real(string? lib, string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = cwd };
        psi.ArgumentList.Add(TestHost.MillDll);
        foreach (string a in args) psi.ArgumentList.Add(a);
        psi.Environment["SHODDYLIB"] = lib ?? Path.Combine(RepoRoot.Dir, "machines");
        psi.Environment.Remove("SHODDYLIBBIN");
        var sw = Stopwatch.StartNew();
        (int code, _, string err) = ProcessRun.Capture(psi);
        long ms = sw.ElapsedMilliseconds;
        return (code, err.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList(), ms);
    }

    /// <summary>A debug launch through the real mill, as the editor's
    /// adapter starts it: "launched", or "refused: " and what the editor
    /// shows.</summary>
    static string Launch(string prog, IReadOnlyDictionary<string, string>? env = null)
    {
        using var s = PerchSession.Start(Path.GetDirectoryName(prog)!, prog, null, env);
        s.Request("launch", new Dictionary<string, object?> { ["program"] = prog });
        string said;
        using (JsonDocument r = s.WaitForResponse("launch"))
            said = r.RootElement.GetProperty("success").GetBoolean()
                ? "launched"
                : "refused: " + (r.RootElement.TryGetProperty("message", out JsonElement m) ? m.GetString() : "(no message)");
        s.Finish();
        return said;
    }

    /// <summary>One program through every verb: mill check and each build
    /// verb in process, the real mill's check and run, and a debug launch.
    /// With <paramref name="libSub"/>, SHODDYLIB names that folder of the
    /// program's, and only the real mill and the launch are run.</summary>
    void VerbsIn(string what, string? libSub, Action<string>? make, (string Name, string Src)[] files)
    {
        Guard(() =>
        {
            Say("  -- " + what);
            string d = NewDir();
            string f = Lay(d, files);
            make?.Invoke(d);
            string? lib = libSub == null ? null : Path.Combine(d, libSub);
            string o = Path.Combine(d, "out");
            string Short(string s) => s.Replace(d + Path.DirectorySeparatorChar, "");
            if (lib == null)
                foreach ((string label, string[] args) in new[]
                {
                    ("check", new[] { "check", f }),
                    ("weave", new[] { "weave", f, "-o", o }),
                    ("weave --no-lint", new[] { "weave", "--no-lint", f, "-o", o }),
                    ("machine", new[] { "machine", f, "-o", o }),
                    ("machine --debug", new[] { "machine", "--debug", f, "-o", o }),
                    ("gen", new[] { "gen", f }),
                    ("gen --library", new[] { "gen", "--library", d, "-o", Path.Combine(o, "lib.cs") }),
                    ("library", new[] { "library", d, "-o", Path.Combine(o, "lib.dll") }),
                })
                {
                    (int code, List<string> err) = MillRunNoLib(args);
                    Say($"    {label}: exit {code}: " + (err.Count == 0 ? "nothing printed" : string.Join(" | ", err.Select(Short))));
                }
            (int rc, List<string> rerr, _) = Real(lib, d, "check", f);
            Say($"    real check: exit {rc}: " + string.Join(" | ", rerr.Select(Short)));
            (int rr, List<string> rrun, _) = Real(lib, d, "run", f);
            Say($"    real run: exit {rr}: " + string.Join(" | ", rrun.Select(Short)));
            Say("    debug launch: " + Short(Launch(f, lib == null ? null : new Dictionary<string, string> { ["SHODDYLIB"] = lib })));
            string[] written = Directory.Exists(o) ? Directory.GetFiles(o, "*", SearchOption.AllDirectories) : Array.Empty<string>();
            Say("    files written: " + (written.Length == 0 ? "none" : string.Join(", ", written.Select(p => Rel(p, d)))));
        });
    }

    /// <summary>One refusal before the checker, given to mill check in the
    /// main file, a plain include, one included As K, and two deep under
    /// each mix of plain and namespaced. ¦ marks the token at fault, or the
    /// first token of a line refused whole.</summary>
    void PlaceDeep(string what, string marked, Func<string, byte[]>? encode = null)
    {
        int at = marked.IndexOf('¦');
        string src = marked.Remove(at, 1);
        string before = src[..at];
        int line = before.Count(c => c == '\n') + 1;
        int col = at - (before.LastIndexOf('\n') + 1) + 1;
        Say("  -- " + what);
        Listing(marked);
        const string tail = "\nDef Main()\n    Print(1)\n";
        foreach ((string where, string? main, string? mid) in new (string, string?, string?)[]
        {
            ("main", null, null),
            ("include", "Include \"part.shoddy\"\n" + tail, null),
            ("include As K", "Include \"part.shoddy\" As K\n" + tail, null),
            ("As M, then As K", "Include \"mid.shoddy\" As M\n" + tail, "Include \"part.shoddy\" As K\n\nDef Middle()\n    Print(1)\n"),
            ("plain, then As K", "Include \"mid.shoddy\"\n" + tail, "Include \"part.shoddy\" As K\n\nDef Middle()\n    Print(1)\n"),
            ("As M, then plain", "Include \"mid.shoddy\" As M\n" + tail, "Include \"part.shoddy\"\n\nDef Middle()\n    Print(1)\n"),
        })
        {
            Guard(() =>
            {
                string d = NewDir();
                File.WriteAllText(Path.Combine(d, "q.shoddy"), "Def Qq() As Number\n    1\n");
                string holder = main == null ? "prog.shoddy" : "part.shoddy";
                File.WriteAllBytes(Path.Combine(d, holder), encode != null ? encode(src) : Encoding.UTF8.GetBytes(src));
                if (main != null) File.WriteAllText(Path.Combine(d, "prog.shoddy"), main);
                if (mid != null) File.WriteAllText(Path.Combine(d, "mid.shoddy"), mid);
                (int code, List<string> err) = MillRunNoLib("check", Path.Combine(d, "prog.shoddy"));
                string want = $"{holder}:{line}:{col}";
                if (err.Count == 0) Say($"    {where}: exit {code}: nothing printed (the mark is at {want})");
                foreach (string e in err)
                {
                    Match m = Placed.Match(e);
                    if (!m.Success) { Say($"    {where}: exit {code}: {e.Replace(d + Path.DirectorySeparatorChar, "")}"); continue; }
                    string got = $"{Rel(m.Groups[1].Value, d)}:{m.Groups[2].Value}:{m.Groups[3].Value}";
                    Say($"    {where}: exit {code}: {got}: {m.Groups[4].Value.Replace(d + Path.DirectorySeparatorChar, "")} -- " +
                        (got == want ? "at the mark" : $"NOT AT THE MARK, which is at {want}"));
                }
            });
        }
    }

    // S1.38 and S1.39: the language's own names in a namespaced file at
    // every depth, Of everywhere, and words a line is read with as Types.
    void FifthNames()
    {
        string[] own = { "Option", "Result", "Some", "None", "Ok", "Err", "InputText", "ScribblerRaw" };
        (string Where, Func<string, (string, string)[]> Files)[] places =
        {
            ("As K", decl => new[] { ("prog.shoddy", "Include \"part.shoddy\" As K\n\nDef Main()\n    Print(1)\n"), ("part.shoddy", decl) }),
            ("As K under As M", decl => new[] { ("prog.shoddy", "Include \"mid.shoddy\" As M\n\nDef Main()\n    Print(1)\n"), ("mid.shoddy", "Include \"part.shoddy\" As K\n\nDef Middle()\n    Print(1)\n"), ("part.shoddy", decl) }),
            ("As K under plain", decl => new[] { ("prog.shoddy", "Include \"mid.shoddy\"\n\nDef Main()\n    Print(1)\n"), ("mid.shoddy", "Include \"part.shoddy\" As K\n\nDef Middle()\n    Print(1)\n"), ("part.shoddy", decl) }),
            ("plain under As M", decl => new[] { ("prog.shoddy", "Include \"mid.shoddy\" As M\n\nDef Main()\n    Print(1)\n"), ("mid.shoddy", "Include \"part.shoddy\"\n\nDef Middle()\n    Print(1)\n"), ("part.shoddy", decl) }),
        };
        Head("S1.38: each of the language's own names in three cases, as a Type and as a constructor, in a namespaced file at every depth");
        Say("  Type:  Type N / Inner As Number, in part.shoddy (the name at 1:6)");
        Say("  ctor:  Type Holder = N(Inner As Number) | Vacant, in part.shoddy (the name at 1:15)");
        foreach (string n0 in own)
            foreach (string n in new[] { n0, n0.ToLowerInvariant(), n0.ToUpperInvariant() })
                foreach (bool ctor in new[] { false, true })
                    foreach ((string where, Func<string, (string, string)[]> files) in places)
                        Checked($"{n,-12} {(ctor ? "ctor" : "Type")} {where,-17}",
                            files(ctor ? $"Type Holder = {n}(Inner As Number) | Vacant\n" : $"Type {n}\n    Inner As Number\n"));

        Head("S1.38: a Def or a top-level Let of each own name in a file included As K is the namespace's own");
        foreach (string n0 in own)
            foreach (string n in new[] { n0, n0.ToLowerInvariant() })
            {
                Checked($"Def {n,-12} in K, called as K{n}",
                    ("prog.shoddy", $"Include \"part.shoddy\" As K\n\nDef Main()\n    Print(K{n}(1))\n"),
                    ("part.shoddy", $"Def {n}(x As Number) As Number\n    x + 1\n"));
                Checked($"Let {n,-12} in K, read as K{n}",
                    ("prog.shoddy", $"Include \"part.shoddy\" As K\n\nDef Main()\n    Print(K{n} + 1)\n"),
                    ("part.shoddy", $"Let {n} = 1\n"));
            }
        Checked("Let Option in the main file", ("prog.shoddy", "Let Option = 1\n\nDef Main()\n    Print(Option + 1)\n"));

        ProbeFiles("S1.38: a Def Some and a Def None in a file included As K, and the language's Some and None in the main file",
            ("prog.shoddy", """
            Include "k.shoddy" As K

            Def Get(o As Option Of Number) As Number
                Select Case o
                    Case Some(n)
                        n
                    Case None
                        0

            Def Main()
                Print(Get(Some(1)) + Get(None()))
                Print(KSome(2) + KNone())
            """),
            ("k.shoddy", """
            Def Some(x As Number) As Number
                x + 1

            Def None() As Number
                0
            """));

        (string Where, Func<string, (string, string)[]> Files)[] ofPlaces =
        {
            ("main", decl => new[] { ("prog.shoddy", decl + "\nDef Main()\n    Print(1)\n") }),
            ("include", decl => new[] { ("prog.shoddy", "Include \"part.shoddy\"\n\nDef Main()\n    Print(1)\n"), ("part.shoddy", decl) }),
            places[0], places[1], places[2], places[3],
        };
        Head("S1.39: Of in three cases, as a record Type, a constructor with fields and a bare constructor, in the main file, a plain include, a namespaced one and two deep");
        Say("  record: Type N / Inner As Number (the name at 1:6)");
        Say("  ctor:   Type Holder = N(Inner As Number) | Vacant (the name at 1:15)");
        Say("  bare:   Type Holder = Vacant | N (the name at 1:24)");
        foreach (string n in new[] { "Of", "of", "OF" })
            foreach ((string form, string decl) in new[]
            {
                ("record", $"Type {n}\n    Inner As Number\n"),
                ("ctor", $"Type Holder = {n}(Inner As Number) | Vacant\n"),
                ("bare", $"Type Holder = Vacant | {n}\n"),
            })
                foreach ((string where, Func<string, (string, string)[]> files) in ofPlaces)
                    Checked($"{n,-3} {form,-6} {where,-17}", files(decl));

        Head("Of as a name that is not a Type, beside an annotation that reads Of");
        Checked("a Def named Of", ("prog.shoddy", "Def Of(x As Number) As Number\n    x + 1\n\nDef Measure(xs As List Of Number) As Number\n    Length(xs)\n\nDef Main()\n    Print(Of(1) + Measure({ 1 }))\n"));
        Checked("a parameter named of", ("prog.shoddy", "Def Measure(of As List Of Number) As Number\n    Length(of)\n\nDef Main()\n    Print(Measure({ 1 }))\n"));
        Checked("a field named Of", ("prog.shoddy", "Type P\n    Of As List Of Number\n\nDef Main()\n    Print(Length(Of(P({ 1 }))))\n"));
        Checked("a top-level Let named Of", ("prog.shoddy", "Let Of = 2\n\nDef Measure(xs As List Of Number) As Number\n    Length(xs) + Of\n\nDef Main()\n    Print(Measure({ 1 }))\n"));
        Checked("a Let named of inside a Def", ("prog.shoddy", "Def Measure(xs As List Of Number) As Number\n    Let of = Length(xs)\n    of + 1\n\nDef Main()\n    Print(Measure({ 1 }))\n"));
        Checked("a namespace named Of", ("prog.shoddy", "Include \"q.shoddy\" As Of\n\nDef Measure(xs As List Of Number) As Number\n    Length(xs) + OfQq()\n\nDef Main()\n    Print(Measure({ 1 }))\n"), ("q.shoddy", "Def Qq() As Number\n    1\n"));

        Head("a Type named for a word a line is read with: declared alone, named in an annotation, and as a constructor");
        foreach (string n in new[] { "As", "Then", "Def", "Redef", "If", "Else", "Case", "Select", "Let", "Fn", "In", "With", "Take", "Type", "Include", "Not", "And", "Or", "Mod", "True", "False", "Call" })
        {
            Checked($"Type {n,-8} alone    ", ("prog.shoddy", $"Type {n}\n    Inner As Number\n\nDef Main()\n    Print(1)\n"));
            Checked($"Type {n,-8} annotated", ("prog.shoddy", $"Type {n}\n    Inner As Number\n\nDef F(x As {n}) As Number\n    Inner(x)\n\nDef Main()\n    Print(1)\n"));
            Checked($"ctor {n,-8}          ", ("prog.shoddy", $"Type Holder = Vacant | {n}(Inner As Number)\n\nDef Main()\n    Print(1)\n"));
        }
    }

    // S5.11 and S5.12: every shape an Include line can take, at every depth.
    void FifthIncludeShapes()
    {
        Func<string, byte[]> crlf = s => Encoding.UTF8.GetBytes(s.Replace("\n", "\r\n"));
        Func<string, byte[]> bom = s => Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(s)).ToArray();
        Head("S5.11 and S5.12: every shape an Include line can take, by mill check, in the main file, a plain include, a namespaced one and two deep");
        PlaceDeep("a file name not quoted", "Include ¦q.shoddy\n");
        PlaceDeep("a file name in brackets", "Include ¦(\"q.shoddy\")\n");
        PlaceDeep("two file names", "Include \"q.shoddy\"¦, \"q.shoddy\"\n");
        PlaceDeep("a word where As goes", "Include \"q.shoddy\" ¦Under Q\n");
        PlaceDeep("a word where As goes, and nothing after it", "Include \"q.shoddy\" ¦Under\n");
        PlaceDeep("a namespace in quotes", "Include \"q.shoddy\" As ¦\"Q\"\n");
        PlaceDeep("a word after the namespace", "Include \"q.shoddy\" As Q ¦R\n");
        PlaceDeep("two words after the namespace", "Include \"q.shoddy\" As Q ¦R S\n");
        PlaceDeep("a number as the namespace", "Include \"q.shoddy\" As ¦5\n");
        PlaceDeep("an operator as the namespace", "Include \"q.shoddy\" As ¦+\n");
        PlaceDeep("a keyword as the namespace", "Include \"q.shoddy\" As ¦Def\n");
        PlaceDeep("nothing after As (the whole line)", "¦Include \"q.shoddy\" As\n");
        PlaceDeep("nothing after As but a comment (the whole line)", "¦Include \"q.shoddy\" As ' the parts\n");
        PlaceDeep("nothing after Include (the whole line)", "¦Include\n");
        PlaceDeep("nothing after Include but a comment (the whole line)", "¦Include ' the parts\n");
        PlaceDeep("an Include off the margin (the whole line)", "Def Pp()\n    Print(1)\n  ¦Include \"q.shoddy\"\n");
        PlaceDeep("an Include off the margin, nothing after it (the whole line)", "Def Pp()\n    Print(1)\n  ¦Include\n");
        PlaceDeep("an Include after a tab (the whole line)", "\t¦Include \"q.shoddy\"\n");
        PlaceDeep("an Include on a line a bracket continues", "Def Pp()\n    Print(1 +\n¦Include \"q.shoddy\")\n");
        PlaceDeep("an empty file name", "Include ¦\"\"\n");
        PlaceDeep("a namespace in quotes, the line's words split by tabs", "Include\t\"q.shoddy\"\tAs\t¦\"Q\"\n");
        PlaceDeep("a word where As goes, CRLF", "Include \"q.shoddy\" ¦Under Q\n", crlf);
        PlaceDeep("a word after the namespace, byte order mark", "Include \"q.shoddy\" As Q ¦R\n", bom);
        PlaceDeep("accepted: lower case, a namespace and a comment", "¦include \"q.shoddy\" as q ' the parts\n");
    }

    // Any other place a line can end early after a keyword, or put a word
    // where a name goes, in a Def and at the top level.
    void FifthEarlyEnds()
    {
        Head("lines that end early after a keyword, or put another token where a name goes, by mill check, in the main file, an included file and one included As K");
        Place("If alone", "Def M()\n    ¦If\n        Print(1)\n");
        Place("If Then with no condition", "Def M()\n    ¦If Then\n        Print(1)\n");
        Place("Select alone", "Def M()\n    ¦Select\n        Case Else\n            Print(1)\n");
        Place("Select with a value and no Case word", "Def M(o)\n    Select ¦o\n        Case Else\n            Print(1)\n");
        Place("Let alone, in a Def", "Def M()\n    ¦Let\n");
        Place("Let x alone, in a Def", "Def M()\n    ¦Let x\n");
        Place("Let = 1, in a Def", "Def M()\n    ¦Let = 1\n");
        Place("Let x = and nothing, in a Def", "Def M()\n    ¦Let x =\n");
        Place("a string where a Let's name goes, in a Def", "Def M()\n    Let ¦\"x\" = 1\n    Print(1)\n");
        Place("Fn alone", "Def M()\n    Let f = ¦Fn\n");
        Place("Fn with nothing after =>", "Def M()\n    Let f = Fn(x) ¦=>\n");
        Place("With alone", "Def M()\n    Print(¦With)\n");
        Place("Not alone", "Def M()\n    Print(¦Not)\n");
        Place("In with nothing after it", "Def M()\n    Print(1 ¦In)\n");
        Place("Mod with nothing after it", "Def M()\n    Print(1 ¦Mod)\n");
        Place("And with nothing after it", "Def M()\n    Print(True ¦And)\n");
        Place("a minus alone", "Def M()\n    Print(¦-)\n");
        Place("Call alone", "Def M()\n    Print(¦Call)\n");
        Place("Case Else with a word after it", "Def F(o)\n    Select Case o\n        Case Else ¦1\n            0\n");
        Place("Case with a trailing comma", "Def F(o)\n    Select Case o\n        Case 1¦,\n            0\n        Case Else\n            1\n");
        Place("Case with only a comma", "Def F(o)\n    Select Case o\n        Case ¦,\n            0\n        Case Else\n            1\n");
        Place("a pattern with a trailing comma", "Def F(o)\n    Select Case o\n        Case Some(n¦,)\n            0\n        Case Else\n            1\n");
        Place("Case Else with no block", "Def F(o)\n    Select Case o\n        ¦Case Else\n\nDef Main()\n    Print(1)\n");
        Place("Case Some(n) with no block", "Def F(o)\n    Select Case o\n        ¦Case Some(n)\n        Case Else\n            0\n");
        Place("a postfix IF with no block", "Def M\n    1 ¦IF\n");
        Place("a postfix ELSE alone", "Def M\n    ¦ELSE\n");
        Place("Def alone", "¦Def\n");
        Place("Redef alone", "¦Redef\n");
        Place("a number as a Def's name", "Def ¦5()\n    Print(1)\n");
        Place("a string as a Def's name", "Def ¦\"F\"()\n    Print(1)\n");
        Place("a comma as a Def's name", "Def ¦,()\n    Print(1)\n");
        Place("nothing after a parameter's As", "Def F(x As¦)\n    Print(1)\n");
        Place("nothing after a return's As", "Def F(x) ¦As\n    x\n");
        Place("nothing after Of", "Def F(xs As List Of¦)\n    Length(xs)\n");
        Place("nothing after Seq Of", "Def F(xs As Seq Of¦)\n    Length(xs)\n");
        Place("a stray word after a type variable", "Def F(x As Any t ¦u)\n    x\n");
        Place("a stack effect with no --", "Def F(f As [ Number ¦])\n    1\n");
        Place("nothing after a field's As", "Type P\n    X ¦As\n");
        Place("nothing after a variant field's As", "Type T = V(A As¦)\n");
        Place("Type alone", "¦Type\n");
        Place("Type = alone", "¦Type =\n");
        Place("Type = and a variant", "¦Type = A\n");
        Place("Type = and two variants", "¦Type = A | B\n");
        Place("a number as a Type's name", "Type ¦5\n    X As Number\n");
        Place("a string as a Type's name", "Type ¦\"P\"\n    X As Number\n");
        Place("a number as a sum type's name", "Type ¦5 = A | B\n");
        Place("Let alone, at the top level", "¦Let\n");
        Place("Let x alone, at the top level", "¦Let x\n");
        Place("Let = 1, at the top level", "¦Let = 1\n");
        Place("a string where a top-level Let's name goes", "Let ¦\"x\" = 1\n");
    }

    // What the first run of round five showed, looked at closer.
    void FifthMore()
    {
        const string ifThen = "Def M()\n    If Then\n        Print(1)\n    Print(2)\n\nDef Main()\n    M()\n";
        const string ifFive = "Def M()\n    5\n    If Then\n        Print(1)\n\nDef Main()\n    M()\n";
        const string ifCompared = "Def M(n As Number)\n    n > 0\n    If Then\n        Print(1)\n\nDef Main()\n    M(3)\n";
        Probe("If Then with no condition and nothing before it", ifThen);
        Guard(() => Say("  run: " + RunProgram(ifThen, "")));
        Checked("mill check", ("prog.shoddy", ifThen));
        Probe("If Then with a Number left before it", ifFive);
        Guard(() => Say("  run: " + RunProgram(ifFive, "")));
        Probe("If Then with a comparison left before it", ifCompared);
        Guard(() => Say("  run: " + RunProgram(ifCompared, "")));

        Head("a variant field whose annotation cannot be read, by mill check");
        Checked("Type T = V(A As)", ("prog.shoddy", "Type T = V(A As)\n"));
        Checked("Type Q = V(A As)", ("prog.shoddy", "Type Q = V(A As)\n"));
        Checked("Type t = V(A As)", ("prog.shoddy", "Type t = V(A As)\n"));
        Checked("Type T = V(A As +)", ("prog.shoddy", "Type T = V(A As +)\n"));
        Checked("Type T = V(A As List Of)", ("prog.shoddy", "Type T = V(A As List Of)\n"));
        Checked("Type T = V(A, B As) | W", ("prog.shoddy", "Type T = V(A, B As) | W\n"));
        Checked("Type T = V(A As Strng)", ("prog.shoddy", "Type T = V(A As Strng)\n"));
        Checked("Type T = V(A) | W", ("prog.shoddy", "Type T = V(A) | W\n\nDef Main()\n    Print(1)\n"));
        Checked("Type T = V(A As Any) | W", ("prog.shoddy", "Type T = V(A As Any) | W\n\nDef Main()\n    Print(1)\n"));
        Checked("Type T = V(A As Any t) | W", ("prog.shoddy", "Type T = V(A As Any t) | W\n\nDef Main()\n    Print(1)\n"));
        Checked("Type T = V(A As) in a file included As K", ("prog.shoddy", "Include \"part.shoddy\" As K\n\nDef Main()\n    Print(1)\n"), ("part.shoddy", "Type T = V(A As)\n"));
        Checked("Type T, a record, its field A As", ("prog.shoddy", "Type T\n    A As\n"));
        VerbsIn("Type T = V(A As), every verb", null, null, new[] { ("prog.shoddy", "Type T = V(A As)\n\nDef Main()\n    Print(1)\n") });

        Head("a field with no As, beside a Type named T, by mill check");
        Checked("Type T / X As Number, and Type Box = V(A) | W", ("prog.shoddy", "Type T\n    X As Number\n\nType Box = V(A) | W\n\nDef Main()\n    Print(1)\n"));
        Checked("Type T / X As Number, and Type Box / Item", ("prog.shoddy", "Type T\n    X As Number\n\nType Box\n    Item\n\nDef Main()\n    Print(1)\n"));
        Checked("Type T / X, its own field with no As", ("prog.shoddy", "Type T\n    X\n\nDef Main()\n    Print(1)\n"));
        Checked("Type Tree = Leaf | Node(L, V, R) beside Type T", ("prog.shoddy", "Type T\n    X As Number\n\nType Tree = Leaf | Node(L, V, R)\n\nDef Main()\n    Print(1)\n"));
        Checked("Type T alone, its field annotated, and used", ("prog.shoddy", "Type T\n    X As Number\n\nDef Main()\n    Print(X(T(1)))\n"));
        Checked("Type t alone, its field annotated", ("prog.shoddy", "Type t\n    X As Number\n\nDef Main()\n    Print(1)\n"));
        Checked("Type T alone, in a file included As K", ("prog.shoddy", "Include \"part.shoddy\" As K\n\nDef Main()\n    Print(1)\n"), ("part.shoddy", "Type T\n    X As Number\n"));
        Checked("Type T = A | B, no field anywhere", ("prog.shoddy", "Type T = A | B\n\nDef Main()\n    Print(1)\n"));
        Checked("Type U = V(A) | W", ("prog.shoddy", "Type U = V(A) | W\n\nDef Main()\n    Print(1)\n"));
        Checked("Type T1 = V(A) | W", ("prog.shoddy", "Type T1 = V(A) | W\n\nDef Main()\n    Print(1)\n"));
        Checked("Type T = V(A As Number) | W", ("prog.shoddy", "Type T = V(A As Number) | W\n\nDef Main()\n    Print(1)\n"));
        Checked("Type T in a file included As K, Type Box / Item in the main file", ("prog.shoddy", "Include \"part.shoddy\" As K\n\nType Box\n    Item\n\nDef Main()\n    Print(1)\n"), ("part.shoddy", "Type T\n    X As Number\n"));
        Checked("Type T in an included file, Type Box / Item in another", ("prog.shoddy", "Include \"part.shoddy\"\nInclude \"box.shoddy\"\n\nDef Main()\n    Print(1)\n"), ("part.shoddy", "Type T\n    X As Number\n"), ("box.shoddy", "Type Box\n    Item\n"));

        Head("gen --library, library and check on a folder that holds a file that cannot be read, through the real mill");
        Guard(() =>
        {
            string d = NewDir();
            File.WriteAllText(Path.Combine(d, "fine.shoddy"), "Def Fine() As Number\n    1\n");
            string p = Path.Combine(d, "locked.shoddy");
            File.WriteAllText(p, "Def Locked() As Number\n    1\n");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(p, UnixFileMode.None);
            string o = Path.Combine(NewDir(), "out");
            foreach ((string label, string[] args) in new[]
            {
                ("gen --library", new[] { "gen", "--library", d, "-o", Path.Combine(o, "lib.cs") }),
                ("library", new[] { "library", d, "-o", Path.Combine(o, "lib.dll") }),
                ("check on the locked file", new[] { "check", p }),
            })
            {
                (int code, List<string> err, _) = Real(null, d, args);
                Say($"  real {label}: exit {code}: " + string.Join(" | ", err.Take(4).Select(e => e.Replace(d + Path.DirectorySeparatorChar, ""))) +
                    (err.Count > 4 ? $" ... ({err.Count} lines)" : ""));
            }
        });

        Head("Select and Case Else with a word out of place, by mill check");
        Place("a word where Case goes, after Select", "Def M(o)\n    Select ¦Cas o\n        Case Else\n            Print(1)\n");
        Place("Case Else and a call after it", "Def F(o)\n    Select Case o\n        Case Else ¦Print(1)\n            0\n");
        Place("Case Else and a comma after it", "Def F(o)\n    Select Case o\n        Case Else¦,\n            0\n");
    }

    // S5.10: an Include that cannot be opened, of every kind, at every
    // depth, and through every verb; and S5.12 through every verb.
    void FifthCannotOpen()
    {
        void Lock(string p)
        {
            File.WriteAllText(p, "Def Locked()\n    Print(1)\n");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(p, UnixFileMode.None);
        }
        string Holder(string name, string ns) => $"Def Part()\n    Print(1)\n\nInclude \"{name}\"{ns}\n";
        const string tail = "\nDef Main()\n    Print(1)\n";
        const string mainM = "Include \"mid.shoddy\" As M\n" + tail;
        const string mid = "Include \"part.shoddy\"\n\nDef Middle()\n    Print(1)\n";
        (string What, string Name, Action<string> Make)[] kinds =
        {
            ("a missing file", "nope.shoddy", _ => { }),
            ("a folder", "sub.shoddy", d => Directory.CreateDirectory(Path.Combine(d, "sub.shoddy"))),
            ("a file that cannot be read", "locked.shoddy", d => Lock(Path.Combine(d, "locked.shoddy"))),
            ("a missing file in a missing folder, with spaces", "no such/no pe.shoddy", _ => { }),
            ("a missing file one folder up", "../nope-f01.shoddy", _ => { }),
            ("an empty name", "", _ => { }),
        };
        (string Where, Func<string, (string, string)[]> Files)[] layouts =
        {
            ("main", n => new[] { ("prog.shoddy", $"' the parts\nInclude \"{n}\"\n" + tail) }),
            ("include", n => new[] { ("prog.shoddy", "Include \"part.shoddy\"\n" + tail), ("part.shoddy", Holder(n, "")) }),
            ("include As K", n => new[] { ("prog.shoddy", "Include \"part.shoddy\" As K\n" + tail), ("part.shoddy", Holder(n, "")) }),
            ("include, the Include As G", n => new[] { ("prog.shoddy", "Include \"part.shoddy\"\n" + tail), ("part.shoddy", Holder(n, " As G")) }),
            ("As M, then plain", n => new[] { ("prog.shoddy", mainM), ("mid.shoddy", mid), ("part.shoddy", Holder(n, "")) }),
        };
        Head("S5.10: an Include that cannot be opened, by mill check, at every depth; the file name is at prog.shoddy:2:9 in the main file, else at part.shoddy:4:9");
        foreach ((string what, string name, Action<string> make) in kinds)
            foreach ((string where, Func<string, (string, string)[]> files) in layouts)
                CheckedIn($"{what}, {where}", make, files(name));
        Guard(() =>
        {
            string d = NewDir();
            string p = Path.Combine(d, "locked.shoddy");
            Lock(p);
            (int code, List<string> err) = MillRunNoLib("check", p);
            Say($"  an unreadable file named on the command line: exit {code}: {string.Join(" | ", err.Select(e => e.Replace(d + Path.DirectorySeparatorChar, "")))}");
        });

        Head("S5.10 and S5.12: each through mill check and every build verb in process, the real mill's check and run, and a debug launch");
        VerbsIn("a missing file, two deep", null, null, new[] { ("prog.shoddy", mainM), ("mid.shoddy", mid), ("part.shoddy", Holder("nope.shoddy", "")) });
        VerbsIn("a folder, in a file included As K", null, d => Directory.CreateDirectory(Path.Combine(d, "sub.shoddy")), new[] { ("prog.shoddy", "Include \"part.shoddy\" As K\n" + tail), ("part.shoddy", Holder("sub.shoddy", "")) });
        VerbsIn("a file that cannot be read, in an included file", null, d => Lock(Path.Combine(d, "locked.shoddy")), new[] { ("prog.shoddy", "Include \"part.shoddy\"\n" + tail), ("part.shoddy", Holder("locked.shoddy", "")) });
        VerbsIn("a Case with nothing after it, in a file included As K", null, null, new[] { ("prog.shoddy", "Include \"part.shoddy\" As K\n" + tail), ("part.shoddy", "Def F(o)\n    Select Case o\n        Case\n            0\n") });
        VerbsIn("an Include with nothing after it, two deep", null, null, new[] { ("prog.shoddy", mainM), ("mid.shoddy", mid), ("part.shoddy", "Def Part()\n    Print(1)\n\nInclude\n") });
        VerbsIn("a word after the namespace, two deep", null, null, new[] { ("prog.shoddy", mainM), ("mid.shoddy", mid), ("part.shoddy", "Def Part()\n    Print(1)\n\nInclude \"q.shoddy\" As Q R\n"), ("q.shoddy", "Def Qq()\n    Print(1)\n") });

        Head("S5.10: an Include of a machine in no compiled library, SHODDYLIB naming a folder that holds its source, through the real mill and a debug launch");
        const string lonely = "Def Lonely()\n    Print(1)\n";
        string Uses(string ns) => $"Def Part()\n    Lonely()\n\nInclude \"lonely.shoddy\"{ns}\n";
        VerbsIn("in the main file", "lib", null, new[] { ("prog.shoddy", "Def Main()\n    Lonely()\n\nInclude \"lonely.shoddy\"\n"), ("lib/lonely.shoddy", lonely) });
        VerbsIn("in an included file", "lib", null, new[] { ("prog.shoddy", "Include \"part.shoddy\"\n" + tail), ("part.shoddy", Uses("")), ("lib/lonely.shoddy", lonely) });
        VerbsIn("in a file included As K", "lib", null, new[] { ("prog.shoddy", "Include \"part.shoddy\" As K\n" + tail), ("part.shoddy", Uses("")), ("lib/lonely.shoddy", lonely) });
        VerbsIn("in an included file, the Include As G", "lib", null, new[] { ("prog.shoddy", "Include \"part.shoddy\"\n" + tail), ("part.shoddy", Uses(" As G")), ("lib/lonely.shoddy", lonely) });
        VerbsIn("two deep", "lib", null, new[] { ("prog.shoddy", mainM), ("mid.shoddy", mid), ("part.shoddy", Uses("")), ("lib/lonely.shoddy", lonely) });
    }

    // S5.13: a refused debug launch against mill check, line for line.
    void FifthDebug()
    {
        const string inc = "Include \"part.shoddy\"\n\nDef Main()\n    Print(1)\n";
        const string incK = "Include \"part.shoddy\" As K\n\nDef Main()\n    Print(1)\n";
        (string What, string Sub, (string, string)[] Files)[] cases =
        {
            ("a type error in the main file", "", new[] { ("prog.shoddy", "Def Main()\n    Print(1 + \"a\")\n") }),
            ("a type error in an included file", "", new[] { ("prog.shoddy", inc), ("part.shoddy", "Def Other()\n    Print(1 + \"a\")\n") }),
            ("a type error in a file included As K", "", new[] { ("prog.shoddy", incK), ("part.shoddy", "Def Other()\n    Print(1 + \"a\")\n") }),
            ("a parse error in the main file", "", new[] { ("prog.shoddy", "Def Main()\n    Print(1 + )\n") }),
            ("a parse error in a file included As K", "", new[] { ("prog.shoddy", incK), ("part.shoddy", "Def Other()\n    Print(1 + )\n") }),
            ("a lexer refusal in an included file", "", new[] { ("prog.shoddy", inc), ("part.shoddy", "Def Other()\n    Print(\"abc)\n") }),
            ("a whole-line refusal in the main file", "", new[] { ("prog.shoddy", "Def Main()\n    Print(1)\n  Let x = 2\n") }),
            ("a whole-line refusal in an included file", "", new[] { ("prog.shoddy", inc), ("part.shoddy", "Def Other()\n    Print(1)\n  Let x = 2\n") }),
            ("an Include with nothing after it, in an included file", "", new[] { ("prog.shoddy", inc), ("part.shoddy", "Def Other()\n    Print(1)\n\nInclude\n") }),
            ("a Case with nothing after it, in a file included As K", "", new[] { ("prog.shoddy", incK), ("part.shoddy", "Def F(o)\n    Select Case o\n        Case\n            0\n") }),
            ("an Include that cannot be opened, in an included file", "", new[] { ("prog.shoddy", inc), ("part.shoddy", "Def Other()\n    Print(1)\n\nInclude \"nope.shoddy\"\n") }),
            ("a word after the namespace, in an included file", "", new[] { ("prog.shoddy", inc), ("part.shoddy", "Include \"q.shoddy\" As Q R\n"), ("q.shoddy", "Def Qq()\n    Print(1)\n") }),
            ("a Type named Option in a file included As K", "", new[] { ("prog.shoddy", incK), ("part.shoddy", "Type Option\n    Inner As Number\n") }),
            ("a Type named Of", "", new[] { ("prog.shoddy", "Type Of\n    Inner As Number\n\nDef Main()\n    Print(1)\n") }),
            ("an unknown word alone", "", new[] { ("prog.shoddy", "Def Main()\n    Print(Nowhere(1))\n") }),
            ("three problems in three files", "", new[] { ("prog.shoddy", "Include \"part.shoddy\"\nInclude \"other.shoddy\"\n\nDef Main()\n    Print(Nowhere(1))\n"), ("part.shoddy", "Def Other()\n    Print(1 + \"a\")\n"), ("other.shoddy", "Def Third()\n    Print(Length(5))\n") }),
            ("two problems in one included file", "", new[] { ("prog.shoddy", inc), ("part.shoddy", "Def Other()\n    Print(1 + \"a\")\n\nDef Fourth()\n    Print(Elsewhere(1))\n") }),
            ("a type error, the path with spaces", "my dir", new[] { ("pro g.shoddy", "Def Main()\n    Print(1 + \"a\")\n") }),
            ("a type error in an included file, the paths with colons", "a:b", new[] { ("pr:og.shoddy", "Include \"pa:rt.shoddy\"\n\nDef Main()\n    Print(1)\n"), ("pa:rt.shoddy", "Def Other()\n    Print(1 + \"a\")\n") }),
            ("a parse error, the path with spaces and colons", "my dir: v2", new[] { ("pro g:1:2.shoddy", "Def Main()\n    Print(1 + )\n") }),
        };
        Head("S5.13: a debug launch through the real mill, against the first line mill check prints and the count of the rest");
        foreach ((string what, string sub, (string, string)[] files) in cases)
            Guard(() =>
            {
                string d = Path.Combine(NewDir(), sub);
                Directory.CreateDirectory(d);
                string prog = Lay(d, files);
                string Short(string s) => s.Replace(d + Path.DirectorySeparatorChar, "");
                (_, List<string> check) = MillRunNoLib("check", prog);
                (int rc, List<string> real, _) = Real(null, d, "check", prog);
                string want = check.Count == 0 ? "(nothing)"
                    : check.Count == 1 ? check[0]
                    : $"{check[0]} (and {check.Count - 1} more: mill check lists them)";
                string got = Launch(prog);
                Say($"  -- {what}");
                Say("    mill check: " + string.Join(" | ", check.Select(Short)));
                Say($"    real mill check: exit {rc}: " + (real.SequenceEqual(check) ? "the same lines" : "DIFFERENT: " + string.Join(" | ", real.Select(Short))));
                Say($"    launch: {Short(got)} -- " + (got == "refused: " + want ? "the same as mill check" : "NOT THE SAME"));
            });
        Guard(() =>
        {
            Say("  -- a launch whose program does not exist");
            Say("    " + Launch(Path.Combine(NewDir(), "missing.shoddy")));
        });
    }

    void FifthTiming()
    {
        Head("timing: the real mill check, started as a terminal starts it (through dotnet), on the largest mills in place and on a two-line file");
        Guard(() =>
        {
            string small = Lay(NewDir(), ("prog.shoddy", "Def Main()\n    Print(1)\n"));
            foreach (string f in new[]
            {
                small,
                Path.Combine(RepoRoot.Dir, "mills", "mungo-caverns", "mungo-caverns.shoddy"),
                Path.Combine(RepoRoot.Dir, "mills", "sophie", "sophie.shoddy"),
                Path.Combine(RepoRoot.Dir, "mills", "devils-dust", "devils-dust.shoddy"),
                Path.Combine(RepoRoot.Dir, "mills", "halifax", "test.shoddy"),
            })
                for (int pass = 1; pass <= 2; pass++)
                {
                    (int code, List<string> err, long ms) = Real(null, Path.GetDirectoryName(f)!, "check", f);
                    string name = f == small ? "a two-line file" : Path.GetRelativePath(RepoRoot.Dir, f);
                    Say($"  {name} pass {pass}: exit {code}, {err.Count} lines printed, {ms} ms" + (err.Count > 0 ? ": " + err[0] : ""));
                }
        });
        Head("timing: each phase in process, on the other large mills");
        Time("mills/devils-dust/devils-dust.shoddy");
        Time("mills/sophie/test.shoddy");
    }

    // ---- a machine read from its manifest ---------------------------------

    void Machines()
    {
        const string machine = """
            Type VfBox
                Item

            Type VfTwo
                Lft
                Rgt

            Type VfTagged
                Mark As order

            Type VfLight = VfRed | VfGreen(Level As Number)

            Def VfFail(msg As String)
                Error(msg)

            Def VfWrap(x)
                VfBox(x)

            Def VfSwap(p As VfTwo)
                VfTwo(Rgt(p), Lft(p))

            Def VfLen(xs As Seq Of Any t) As Number
                Length(xs)

            Def VfSmaller(a, b)
                If a < b Then
                    a
                Else
                    b

            Def VfDim(v As Option Of Number) As VfLight
                Select Case v
                    Case Some(n)
                        VfGreen(n)
                    Case None
                        VfRed()
            """;
        const string user = """
            Def UseFail(n As Number) As Number
                If n > 0 Then
                    n
                Else
                    VfFail("neg")

            Def UseTagged()
                Print(Mark(VfTagged(True)))

            Def UseSwap() As String
                Lft(VfSwap(VfTwo(1, "a")))

            Def UseLen() As Number
                VfLen({ 1 }) + VfLen(Dim(2, "a"))

            Def UseSmaller()
                Print(VfSmaller(1, 2))
                Print(VfSmaller("a", "b"))

            Def BadSmaller()
                Print(VfSmaller(True, False))

            Def UseLight(l As VfLight) As Number
                Select Case l
                    Case VfRed
                        0

            Def AllLight(l As VfLight) As Number
                Select Case l
                    Case VfRed
                        0
                    Case VfGreen(n)
                        n

            Def BadWrap() As Number
                Item(VfWrap("a"))

            Def BadDim()
                Print(VfDim(Some("a")))
            """;

        Probe("the machine and its user as one source", machine + "\n" + user);

        Head("the same machine woven, and its user checked from the manifest");
        Listing("Include \"vfprobe.shoddy\"\n\n" + user);
        Guard(() =>
        {
            string dir = Path.Combine(NewDir(), "machines");
            Directory.CreateDirectory(dir);
            string sb = Path.Combine(dir, "vfprobe.shoddy");
            File.WriteAllText(sb, machine + "\n");
            var built = new MachineSet();
            ShoddyProgram mprog = Parser.Parse(Lexer.ReadProgram(sb, built.TryResolve));
            string dll = Weaver.WeaveMachine(mprog, sb, MillVerbs.MachineOut(sb, null, false), built.Machines);
            foreach ((string name, string t) in mprog.DefTypes.OrderBy(d => d.Key, StringComparer.Ordinal))
                Say($"  manifest {name} : {t}");
            foreach ((string name, string[] fields) in mprog.FieldTypeTexts.OrderBy(d => d.Key, StringComparer.Ordinal))
                Say($"  manifest Type {name} fields : {string.Join(" ; ", fields.Select(x => x.Length == 0 ? "(none)" : x))}");
            var set = new MachineSet(false, new[] { dll });
            string f = Path.Combine(dir, "user.shoddy");
            File.WriteAllText(f, "Include \"vfprobe.shoddy\"\n\n" + user + "\n");
            Judge(f, dir, set);
        });
    }

    // ---- S6 at run time ---------------------------------------------------

    void Records()
    {
        const string reader = """
            Def Show(r As InputText)
                If InEnded(r) Then
                    Print("end [" & InText(r) & "]")
                Else
                    Print("more [" & InText(r) & "]")

            Def Main()
                Show(InputLine(""))
                Show(InputLine(""))
                Show(InputLine(""))
                Show(InputLine(""))
            """;
        Head("InputLine at run time");
        Listing(reader);
        Guard(() => Say("  input 'abc' with no newline: " + RunProgram(reader + "\n", "abc")));
        Guard(() => Say("  input CR LF alone: " + RunProgram(reader + "\n", "\r\n")));
        Guard(() => Say("  input 'a', blank, 'b': " + RunProgram(reader + "\n", "a\n\nb\n")));
        Guard(() => Say("  input empty: " + RunProgram(reader + "\n", "")));

        const string poller = """
            Def Show(e As ScribblerRaw)
                Print(Str(EvKind(e)) & " " & Str(EvX(e)) & " " & Str(EvY(e)) & " " & Str(EvButton(e)) & " " & Str(EvKey(e)) & " [" & EvChar(e) & "] " & Str(EvMods(e)) & " " & Str(EvAt(e)))

            Def Main()
                Let sc = ScribblerOpen(4, 4)
                Show(ScribblerPoll(sc))
                Show(ScribblerPoll(sc))
                Show(ScribblerPoll(sc))
                Show(ScribblerPoll(sc))
                Show(ScribblerPoll(sc))
                Show(ScribblerPoll(sc))
                Show(ScribblerPoll(sc))
                Show(ScribblerWait(sc))
                Show(ScribblerPoll(sc))
            """;
        Head("ScribblerPoll and ScribblerWait at run time, every kind of event, then an empty queue");
        Listing(poller);
        Guard(() =>
        {
            string program = Path.Combine(NewDir(), "poll.shoddy");
            File.WriteAllText(program, poller + "\n");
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
            foreach (string line in output.Replace("\r\n", "\n").TrimEnd('\n').Split('\n')) Say("  " + line);
        });
    }

    // ---- the gate on every build path, and mill check's own output --------

    void Gate()
    {
        const string bad = "Def Named(s As String) As String\n    s\n\nDef Main()\n    Print(Named(4))\n";
        Head("every build verb, given a program the checker refuses");
        Listing(bad);
        string dir = NewDir();
        string f = Path.Combine(dir, "prog.shoddy");
        File.WriteAllText(f, bad);
        string outDir = Path.Combine(dir, "out");
        Mill("gen", "gen", f);
        Mill("weave --no-lint", "weave", "--no-lint", f, "-o", outDir);
        Mill("machine --debug", "machine", "--debug", f, "-o", outDir);
        Mill("gen --library --debug", "gen", "--library", "--debug", dir, "-o", Path.Combine(outDir, "lib.cs"));
        Mill("library", "library", dir, "-o", Path.Combine(outDir, "lib.dll"));
        Say("  files beside the source afterwards: " +
            string.Join(", ", Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories).Select(p => Rel(p, dir))));

        Head("mill check: a path with spaces and colons");
        Guard(() =>
        {
            string odd = Path.Combine(NewDir(), "my dir: v2");
            Directory.CreateDirectory(odd);
            string p = Path.Combine(odd, "pro g:1:2: error: x.shoddy");
            File.WriteAllText(p, bad);
            Say("  file: " + p);
            Mill("check", "check", p);
        });

        Head("mill check: a message in an included file");
        Guard(() =>
        {
            string d = NewDir();
            File.WriteAllText(Path.Combine(d, "prog.shoddy"), "Include \"part.shoddy\"\n\nDef Main()\n    Print(Shout(\"a\"))\n");
            File.WriteAllText(Path.Combine(d, "part.shoddy"), "Def Shout(s As String) As String\n    s & \"!\"\n\nDef Broken()\n    Print(Shout(1))\n");
            Say("  folder: " + d);
            Mill("check", "check", Path.Combine(d, "prog.shoddy"));
        });

        Head("mill check: an unknown word and a type error in one file");
        const string both = "Def Main()\n    Print(1 + \"a\")\n    Print(1 + Nowhere(1))\n";
        Listing(both);
        string fb = Path.Combine(NewDir(), "prog.shoddy");
        File.WriteAllText(fb, both);
        Mill("check", "check", fb);
        Mill("weave", "weave", fb, "-o", Path.Combine(Path.GetDirectoryName(fb)!, "out"));

        Head("mill check: a file that does not parse");
        const string noParse = "Def Main()\n    Print(1)\n\nDef Other(a As Number\n    a + 1\n";
        Listing(noParse);
        string fp = Path.Combine(NewDir(), "prog.shoddy");
        File.WriteAllText(fp, noParse);
        Mill("check", "check", fp);

        Head("mill check and mill weave: a recursive postfix Def of no known effect, and a type error after a call to it");
        const string spin = "Def Spin\n    Spin CALL\n\nDef Main()\n    Spin()\n    Print(1 + \"a\")\n";
        Listing(spin);
        string fs = Path.Combine(NewDir(), "prog.shoddy");
        File.WriteAllText(fs, spin);
        Mill("check", "check", fs);
        Mill("weave", "weave", fs, "-o", Path.Combine(Path.GetDirectoryName(fs)!, "out"));

        Head("mill check and mill weave: a word that is not defined, after a Call on a parameter");
        const string pront = "Def Apply(f, x)\n    Let y = Call(f, x)\n    Pront(y)\n\nDef Main()\n    Apply(Fn(n) => n + 1, 1)\n    Print(1 + \"a\")\n";
        Listing(pront);
        string fu = Path.Combine(NewDir(), "prog.shoddy");
        File.WriteAllText(fu, pront);
        Mill("check", "check", fu);
        Mill("weave", "weave", fu, "-o", Path.Combine(Path.GetDirectoryName(fu)!, "out"));
        Guard(() => Say("  run: " + RunProgram(pront, "")));

        Head("mill check and mill weave: a word that is not defined, after a Call with no argument");
        const string run2 = "Def Run2(q)\n    Call(q)\n    Nowhere(1)\n\nDef Main()\n    Run2([ \"x\" PRINT ])\n";
        Listing(run2);
        string fr = Path.Combine(NewDir(), "prog.shoddy");
        File.WriteAllText(fr, run2);
        Mill("check", "check", fr);
        Mill("weave", "weave", fr, "-o", Path.Combine(Path.GetDirectoryName(fr)!, "out"));
        Guard(() => Say("  run: " + RunProgram(run2, "")));

        Head("mill check: no such file, an empty file, a folder");
        string fe = Path.Combine(NewDir(), "empty.shoddy");
        File.WriteAllText(fe, "");
        Mill("check missing", "check", Path.Combine(NewDir(), "missing.shoddy"));
        Mill("check empty", "check", fe);
        Mill("check folder", "check", NewDir());

    }

    // ---- timing -----------------------------------------------------------

    void Timing()
    {
        Head("timing: each phase, with every Include spliced as source, so more is checked than a build checks");
        Time("mills/mungo-caverns/mungo-caverns.shoddy");
        Time("mills/sophie/sophie.shoddy");
        Time("machines/alg.shoddy");
    }
}
