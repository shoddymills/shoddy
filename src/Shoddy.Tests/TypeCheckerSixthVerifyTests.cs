// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Collections.Concurrent;
using System.Diagnostics;

namespace Shoddy.Tests;

/// <summary>
/// F01, the sixth Verify: S1.42, S1.43, S5.17 and S5.18 through the real
/// mill, started as the terminal starts it, in the main file, a plain
/// include and a file included As a namespace. The criteria's own tests
/// run the mill's verbs in process. Every case runs, and a failure lists
/// every case that printed something else.
/// </summary>
public class TypeCheckerSixthVerifyTests
{
    static string J(params string[] lines) => string.Join('\n', lines) + "\n";

    static string NewDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "shoddy-tc-verify6", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>The real mill: its exit code and the lines it printed on
    /// standard error.</summary>
    static (int Code, string[] Err) RealMill(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = cwd };
        psi.ArgumentList.Add(TestHost.MillDll);
        foreach (string a in args) psi.ArgumentList.Add(a);
        psi.Environment["SHODDYLIB"] = Path.Combine(RepoRoot.Dir, "machines");
        psi.Environment.Remove("SHODDYLIBBIN");
        (int code, _, string err) = ProcessRun.Capture(psi);
        return (code, err.Replace("\r\n", "\n")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>One fault written in the main file, in a plain include and
    /// in a file included As K, given to the real mill check: each case
    /// that did not print exactly the one line wanted, with exit code 1.</summary>
    static List<string> EveryKindOfFile(string label, string src, int line, int col, string text)
    {
        string tail = J("", "Def Main()", "    Print(1)");
        var cases = new List<(string Kind, string Main, string File, int Line)>();
        string f = Path.Combine(NewDir(), "prog.shoddy");
        File.WriteAllText(f, src + tail);
        cases.Add(("main", f, f, line));
        foreach (string ns in new[] { "", " As K" })
        {
            string d = NewDir();
            string main = Path.Combine(d, "prog.shoddy");
            File.WriteAllText(main, J($"Include \"part.shoddy\"{ns}") + tail);
            string part = Path.Combine(d, "part.shoddy");
            File.WriteAllText(part, J("Def Part()", "    Print(1)", "") + src);
            cases.Add((ns == "" ? "plain include" : "include As K", main, part, line + 3));
        }
        var wrong = new List<string>();
        foreach (var c in cases)
        {
            string want = $"{c.File}:{c.Line}:{col}: error: {text}";
            (int code, string[] err) = RealMill(Path.GetDirectoryName(c.Main)!, "check", c.Main);
            if (code != 1 || err.Length != 1 || err[0] != want)
                wrong.Add($"{label}, {c.Kind}: exit {code}, printed [{string.Join(" | ", err)}], wanted [{want}]");
        }
        return wrong;
    }

    static void Expect(IEnumerable<(string Label, string Src, int Line, int Col, string Text)> cases)
    {
        var wrong = new ConcurrentBag<string>();
        Parallel.ForEach(cases, new ParallelOptions { MaxDegreeOfParallelism = 8 }, c =>
        {
            foreach (string w in EveryKindOfFile(c.Label, c.Src, c.Line, c.Col, c.Text)) wrong.Add(w);
        });
        Assert.True(wrong.IsEmpty, string.Join("\n", wrong.OrderBy(w => w, StringComparer.Ordinal)));
    }

    [Fact]
    public void S1_42_ABareNameTwoNamespacesDeclareThroughTheRealMill()
    {
        const string text = "unknown word: THING. It is declared in namespaces A and B. Write THING In A or THING In B";
        string Program(string use)
        {
            string d = NewDir();
            string main = Path.Combine(d, "prog.shoddy");
            File.WriteAllText(main, J("Include \"a.shoddy\" As A", "Include \"b.shoddy\" As B", "",
                "Def Main()", "    Print(" + use + ")"));
            File.WriteAllText(Path.Combine(d, "a.shoddy"), J("Def Thing() As Number", "    1"));
            File.WriteAllText(Path.Combine(d, "b.shoddy"), J("Def Thing() As Number", "    2"));
            return main;
        }
        var wrong = new List<string>();

        // mill check: one line, at the name, called, in lower case, passed
        // as a value, and used in an expression.
        foreach ((string use, int col) in new[] { ("Thing()", 11), ("thing()", 11), ("Map({ 1 }, Thing)", 22), ("Thing() + 1", 11) })
        {
            string f = Program(use);
            string want = $"{f}:5:{col}: error: {text}";
            (int code, string[] err) = RealMill(Path.GetDirectoryName(f)!, "check", f);
            if (code != 1 || err.Length != 1 || err[0] != want)
                wrong.Add($"check {use}: exit {code}, printed [{string.Join(" | ", err)}], wanted [{want}]");
        }

        // A build and a run print the same line, count it as an unknown
        // word, and write nothing.
        foreach (string verb in new[] { "weave", "run" })
        {
            string f = Program("Thing()");
            string dir = Path.GetDirectoryName(f)!;
            string outDir = Path.Combine(dir, "out");
            string[] args = verb == "weave" ? new[] { "weave", f, "-o", outDir } : new[] { "run", f };
            (int code, string[] err) = RealMill(dir, args);
            string want = $"{f}:5:11: error: {text}";
            string[] errors = err.Where(l => l.Contains(": error: ")).ToArray();
            if (code != 1 || errors.Length != 1 || errors[0] != want
                || err.Length == 0 || err[^1] != "ERROR: 1 unknown word: nothing was built"
                || Directory.Exists(outDir))
                wrong.Add($"{verb}: exit {code}, printed [{string.Join(" | ", err)}], wrote out: {Directory.Exists(outDir)}");
        }

        // Written In one of them, it is that one's, in any case.
        foreach (string use in new[] { "Thing In A()", "thing in b()" })
        {
            string f = Program(use);
            (int code, string[] err) = RealMill(Path.GetDirectoryName(f)!, "check", f);
            if (code != 0 || err.Length != 0)
                wrong.Add($"check {use}: exit {code}, printed [{string.Join(" | ", err)}], wanted nothing");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public void S1_43_AVariantNamedEmptyThroughTheRealMill()
    {
        var cases = new List<(string, string, int, int, string)>();
        foreach (string name in new[] { "Empty", "empty", "EMPTY" })
        {
            string text = $"a Type cannot be named {name}: Case Empty is the empty-list pattern";
            cases.Add(($"a bare variant {name}", J($"Type Box = Full(Item) | {name}"), 1, 25, text));
            cases.Add(($"a variant {name} with fields", J($"Type Box = {name}(Item) | Full"), 1, 12, text));
            cases.Add(($"a record {name}", J($"Type {name}", "    Inner As Number"), 1, 6, text));
        }
        Expect(cases);
    }

    [Fact]
    public void S5_17_ANameThatIsNotAWordThroughTheRealMill()
    {
        Expect(new (string, string, int, int, string)[]
        {
            ("Let 5 in a Def", J("Def F()", "    Let 5 = 1", "    Print(1)"), 2, 9, "LET expects a name, got '5'"),
            ("Let \"x\" in a Def", J("Def F()", "    Let \"x\" = 1", "    Print(1)"), 2, 9, "LET expects a name, got 'x'"),
            ("Let , in a Def", J("Def F()", "    Let , = 1", "    Print(1)"), 2, 9, "LET expects a name, got ','"),
            ("Def 5()", J("Def 5()", "    Print(1)"), 1, 5, "DEF expects a name, got '5'"),
            ("Def \"F\"()", J("Def \"F\"()", "    Print(1)"), 1, 5, "DEF expects a name, got 'F'"),
            ("Def ,()", J("Def ,()", "    Print(1)"), 1, 5, "DEF expects a name, got ','"),
            ("Type 5", J("Type 5", "    X As Number"), 1, 6, "TYPE expects a name, got '5'"),
            ("Type \"P\"", J("Type \"P\"", "    X As Number"), 1, 6, "TYPE expects a name, got 'P'"),
            ("Type ,", J("Type ,", "    X As Number"), 1, 6, "TYPE expects a name, got ','"),
            ("Type 5 = A | B", J("Type 5 = A | B"), 1, 6, "TYPE expects a name, got '5'"),
            ("Case Some(n,)", J("Def F(o As Option Of Number) As Number", "    Select Case o", "        Case Some(n,)",
                "            n", "        Case Else", "            0"), 3, 21, "pattern expects names or TYPE(...), got ')'"),
        });
    }

    [Fact]
    public void S5_18_ATypeNamedAsAKeywordThroughTheRealMill()
    {
        var cases = new List<(string, string, int, int, string)>();
        foreach (string kw in new[] { "As", "Then", "Def", "Redef", "If", "Else", "Case", "Select", "Where",
                                      "Let", "Fn", "In", "With", "Take", "Type", "Include" })
        {
            string lower = kw.ToLowerInvariant(), upper = kw.ToUpperInvariant();
            cases.Add(($"a record {kw}", J($"Type {kw}", "    Inner As Number"), 1, 6,
                $"a Type cannot be named {kw}, which is a keyword"));
            cases.Add(($"a bare variant {lower}", J($"Type Kind = Other | {lower}"), 1, 21,
                $"a Type cannot be named {lower}, which is a keyword"));
            cases.Add(($"a variant {upper} with fields", J($"Type Kind = {upper}(Inner) | Other"), 1, 13,
                $"a Type cannot be named {upper}, which is a keyword"));
        }
        Expect(cases);
    }
}
