// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Diagnostics;
using System.Text;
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
        Machines();
        Records();
        Gate();
        Timing();

        string outDir = Path.Combine(RepoRoot.Dir, "artifacts");
        Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(outDir, "f01-verify.txt"), report.ToString());
        Assert.True(report.Length > 0);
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
