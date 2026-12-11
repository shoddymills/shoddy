// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Text.RegularExpressions;
using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Runtime;

namespace Shoddy.Tests;

/// <summary>
/// The four bit builtins and Bool on top of them: stories S2.1 and S2.2
/// of the bytes feature file, and S1.7's checklist for the slice's new
/// words. Each test is named for its story.
///
/// THE BOOL MESSAGES WERE FIXED FIRST. Before bool.shoddy was changed to
/// call the builtins, the tests of S2.2 that hold the seven Bool words to
/// their messages were written and run against the old Bool, and they
/// passed. They pass unchanged on the new one. A Bool word checks its own
/// arguments before it calls a builtin, so a bad argument never reaches
/// the builtin's message.
///
/// The answers a suite can assert are in tst/bytestest.shoddy. A stop
/// ends a suite, so each stop is here, as its own program, with the
/// message fixed. The same text is on docs/errors.html.
///
/// (In "golden" because Fails redirects Console.Error.)
/// </summary>
[Collection("golden")]
public class BytesBitTests
{
    // ---- S2.1 the bit builtins --------------------------------------------

    [Theory]
    [InlineData("BitAnd(0 - 1, 1)", "BITAND: value -1 is outside 0 to 2 ^ 53 - 1")]
    [InlineData("BitAnd(1, 0 - 1)", "BITAND: value -1 is outside 0 to 2 ^ 53 - 1")]
    [InlineData("BitAnd(1.5, 1)", "BITAND: value 1.5 is not a whole number")]
    [InlineData("BitAnd(1, 0.25)", "BITAND: value 0.25 is not a whole number")]
    [InlineData("BitAnd(2 ^ 53, 1)", "BITAND: value 9.007199255e+15 is outside 0 to 2 ^ 53 - 1")]
    [InlineData("BitAnd(1, 2 ^ 53 + 2)", "BITAND: value 9.007199255e+15 is outside 0 to 2 ^ 53 - 1")]
    [InlineData("BitAnd(Exp(1000), 1)", "BITAND: value inf is not a whole number")]
    [InlineData("BitAnd(1, Negate(Exp(1000)))", "BITAND: value -inf is not a whole number")]
    [InlineData("BitAnd(Exp(1000) - Exp(1000), 1)", "BITAND: value nan is not a whole number")]
    [InlineData("BitAnd(\"12\", 1)", "BITAND expects a NUMBER, got STRING")]
    [InlineData("BitOr(0 - 1, 1)", "BITOR: value -1 is outside 0 to 2 ^ 53 - 1")]
    [InlineData("BitOr(1, 2.5)", "BITOR: value 2.5 is not a whole number")]
    [InlineData("BitOr(2 ^ 53, 1)", "BITOR: value 9.007199255e+15 is outside 0 to 2 ^ 53 - 1")]
    [InlineData("BitOr(Exp(1000), 1)", "BITOR: value inf is not a whole number")]
    [InlineData("BitOr(1, Exp(1000) - Exp(1000))", "BITOR: value nan is not a whole number")]
    [InlineData("BitXor(1, 0 - 3)", "BITXOR: value -3 is outside 0 to 2 ^ 53 - 1")]
    [InlineData("BitXor(0.5, 1)", "BITXOR: value 0.5 is not a whole number")]
    [InlineData("BitXor(1, 2 ^ 60)", "BITXOR: value 1.152921505e+18 is outside 0 to 2 ^ 53 - 1")]
    [InlineData("BitXor(Negate(Exp(1000)), 1)", "BITXOR: value -inf is not a whole number")]
    [InlineData("BitXor(Exp(1000) - Exp(1000), 1)", "BITXOR: value nan is not a whole number")]
    [InlineData("BitCount(0 - 1)", "BITCOUNT: value -1 is outside 0 to 2 ^ 53 - 1")]
    [InlineData("BitCount(7.5)", "BITCOUNT: value 7.5 is not a whole number")]
    [InlineData("BitCount(2 ^ 53)", "BITCOUNT: value 9.007199255e+15 is outside 0 to 2 ^ 53 - 1")]
    [InlineData("BitCount(Exp(1000))", "BITCOUNT: value inf is not a whole number")]
    [InlineData("BitCount(Exp(1000) - Exp(1000))", "BITCOUNT: value nan is not a whole number")]
    [InlineData("BitCount(True)", "BITCOUNT expects a NUMBER, got BOOLEAN")]
    public void S2_1_ANumberThatIsNotAWholeNumberFrom0Below2To53StopsEachBitWord(string call, string message)
        => Assert.Contains(message, BytesPrograms.Fails(BytesPrograms.Body($"Print({call})")));

    [Fact]
    public void S2_1_TheEdgesOfTheRangeAreHeldExactlyAndNegativeZeroIsZero()
        // The suite asserts these too. Here the printed text is fixed as
        // well, so an answer that is right but prints in another form
        // shows. 2 ^ 53 - 1 is the largest whole number a Number holds
        // exactly, so it is held and not refused.
        => Assert.Equal("8\n14\n6\n8\n0\n53\nTrue\nTrue\nTrue\n5\n0\n", BytesPrograms.Runs(
            "Print(BitAnd(12, 10))",
            "Print(BitOr(12, 10))",
            "Print(BitXor(12, 10))",
            "Print(BitCount(255))",
            "Print(BitCount(0))",
            "Print(BitCount(2 ^ 53 - 1))",
            "Print(BitAnd(2 ^ 53 - 1, 2 ^ 52) = 2 ^ 52)",
            "Print(BitOr(2 ^ 53 - 1, 1) = 2 ^ 53 - 1)",
            "Print(BitXor(2 ^ 53 - 1, 2 ^ 53 - 1) = 0)",
            "Print(BitOr(Negate(0), 5))",
            "Print(BitCount(Negate(0)))"));

    [Fact]
    public void S2_1_NoneOfTheFourWordsNeedsACapability()
    {
        string source = BytesPrograms.J(
            "Def Work() As Number",
            "    BitAnd(12, 10) + BitOr(12, 10) + BitXor(12, 10) + BitCount(255)",
            "",
            "Def Main()",
            "    Assert(Work() = 36, \"WORKED\")");
        Assert.Empty(BytesPrograms.LintMill(source, ""));
        foreach (string word in new[] { "BITAND", "BITOR", "BITXOR", "BITCOUNT" })
            Assert.DoesNotContain(word, File.ReadAllText(
                Path.Combine(RepoRoot.Dir, "src", "Shoddy.Compiler", "CapabilityLint.cs")));
    }

    // ---- S2.2 Bool on the builtins ----------------------------------------

    /// <summary>The seven words' messages, as Bool gave them before it
    /// called a builtin. Written and run first, against the old Bool. Each
    /// case is a check a Bool word makes for itself: a negative, a
    /// fraction, a number past 53 bits, an infinity and a not-a-number for
    /// the width-free words and BoolPopCount, and a bad width and a value
    /// too wide for it for the three that take one.</summary>
    [Theory]
    [InlineData("BoolBitAnd(0 - 1, 1)", "BOOLBITAND: '-1' IS NEGATIVE. THE WORD TAKES WHOLE NUMBERS FROM 0")]
    [InlineData("BoolBitAnd(1, 1.5)", "BOOLBITAND: '1.5' IS NOT A WHOLE NUMBER")]
    [InlineData("BoolBitAnd(2 ^ 53, 1)", "BOOLBITAND: '9.007199255e+15' IS ABOVE THE 53-BIT LIMIT. WHOLE NUMBERS ARE EXACT ONLY UP TO 2 ^ 53")]
    [InlineData("BoolBitAnd(Exp(1000), 1)", "BOOLBITAND: 'inf' IS ABOVE THE 53-BIT LIMIT. WHOLE NUMBERS ARE EXACT ONLY UP TO 2 ^ 53")]
    [InlineData("BoolBitAnd(1, Exp(1000) - Exp(1000))", "BOOLBITAND: 'nan' IS NOT A WHOLE NUMBER")]
    [InlineData("BoolBitOr(1, 0 - 2)", "BOOLBITOR: '-2' IS NEGATIVE. THE WORD TAKES WHOLE NUMBERS FROM 0")]
    [InlineData("BoolBitOr(0.5, 1)", "BOOLBITOR: '0.5' IS NOT A WHOLE NUMBER")]
    [InlineData("BoolBitOr(1, 2 ^ 53)", "BOOLBITOR: '9.007199255e+15' IS ABOVE THE 53-BIT LIMIT. WHOLE NUMBERS ARE EXACT ONLY UP TO 2 ^ 53")]
    [InlineData("BoolBitXor(0 - 1, 1)", "BOOLBITXOR: '-1' IS NEGATIVE. THE WORD TAKES WHOLE NUMBERS FROM 0")]
    [InlineData("BoolBitXor(1, 3.25)", "BOOLBITXOR: '3.25' IS NOT A WHOLE NUMBER")]
    [InlineData("BoolBitXor(2 ^ 54, 1)", "BOOLBITXOR: '1.801439851e+16' IS ABOVE THE 53-BIT LIMIT. WHOLE NUMBERS ARE EXACT ONLY UP TO 2 ^ 53")]
    [InlineData("BoolBitNand(1, 1, 0)", "BOOLBITNAND: WIDTH '0' IS OUTSIDE 1..53")]
    [InlineData("BoolBitNand(0 - 1, 1, 8)", "BOOLBITNAND: '-1' IS NEGATIVE. THE WORD TAKES WHOLE NUMBERS FROM 0")]
    [InlineData("BoolBitNand(256, 1, 8)", "BOOLBITNAND: '256' DOES NOT FIT 8 BITS. THE LIMIT IS 255")]
    [InlineData("BoolBitNand(1, 2.5, 8)", "BOOLBITNAND: '2.5' IS NOT A WHOLE NUMBER")]
    [InlineData("BoolBitNor(1, 1, 54)", "BOOLBITNOR: WIDTH '54' IS OUTSIDE 1..53")]
    [InlineData("BoolBitNor(1, 16, 4)", "BOOLBITNOR: '16' DOES NOT FIT 4 BITS. THE LIMIT IS 15")]
    [InlineData("BoolBitNor(0.5, 1, 8)", "BOOLBITNOR: '0.5' IS NOT A WHOLE NUMBER")]
    [InlineData("BoolBitXnor(1, 1, 1.5)", "BOOLBITXNOR: WIDTH '1.5' IS OUTSIDE 1..53")]
    [InlineData("BoolBitXnor(1, 0 - 1, 8)", "BOOLBITXNOR: '-1' IS NEGATIVE. THE WORD TAKES WHOLE NUMBERS FROM 0")]
    [InlineData("BoolBitXnor(2, 1, 1)", "BOOLBITXNOR: '2' DOES NOT FIT 1 BITS. THE LIMIT IS 1")]
    [InlineData("BoolPopCount(0 - 1)", "BOOLPOPCOUNT: '-1' IS NEGATIVE. THE WORD TAKES WHOLE NUMBERS FROM 0")]
    [InlineData("BoolPopCount(0.5)", "BOOLPOPCOUNT: '0.5' IS NOT A WHOLE NUMBER")]
    [InlineData("BoolPopCount(2 ^ 53)", "BOOLPOPCOUNT: '9.007199255e+15' IS ABOVE THE 53-BIT LIMIT. WHOLE NUMBERS ARE EXACT ONLY UP TO 2 ^ 53")]
    [InlineData("BoolPopCount(Exp(1000))", "BOOLPOPCOUNT: 'inf' IS ABOVE THE 53-BIT LIMIT. WHOLE NUMBERS ARE EXACT ONLY UP TO 2 ^ 53")]
    [InlineData("BoolPopCount(Exp(1000) - Exp(1000))", "BOOLPOPCOUNT: 'nan' IS NOT A WHOLE NUMBER")]
    public void S2_2_ABadArgumentToABoolBitWordGivesTheMessageItGaveBefore(string call, string message)
    {
        string err = BytesPrograms.Fails(BytesPrograms.IncludeBool + BytesPrograms.Body($"Print({call})"));
        Assert.Contains(message, err);
        // The Bool word refused it, so no builtin's message is there.
        Assert.DoesNotMatch(@"\bBIT(AND|OR|XOR|COUNT):", err);
    }

    [Fact]
    public void S2_2_EachBoolBitWordChecksAndThenCallsABuiltinAndBoolBitOpIsGone()
    {
        string bool_ = File.ReadAllText(Path.Combine(RepoRoot.Dir, "machines", "bool.shoddy"));
        Assert.DoesNotContain("BoolBitOp", bool_);
        foreach ((string def, string check, string builtin) in new[]
        {
            ("BoolBitAnd", "BoolChk(\"BOOLBITAND\"", "BitAnd(aa, bb)"),
            ("BoolBitOr", "BoolChk(\"BOOLBITOR\"", "BitOr(aa, bb)"),
            ("BoolBitXor", "BoolChk(\"BOOLBITXOR\"", "BitXor(aa, bb)"),
            ("BoolBitNand", "BoolChkFit(\"BOOLBITNAND\"", "BitAnd(aa, bb)"),
            ("BoolBitNor", "BoolChkFit(\"BOOLBITNOR\"", "BitOr(aa, bb)"),
            ("BoolBitXnor", "BoolChkFit(\"BOOLBITXNOR\"", "BitXor(aa, bb)"),
            ("BoolPopCount", "BoolChk(\"BOOLPOPCOUNT\"", "BitCount(aa)"),
        })
        {
            Match m = Regex.Match(bool_, $@"(?ms)^Def {def}\(.*?(?=^\S)");
            Assert.True(m.Success, $"bool.shoddy has no Def {def}");
            string body = m.Value;
            int checkAt = body.IndexOf(check, StringComparison.Ordinal);
            int callAt = body.IndexOf(builtin, StringComparison.Ordinal);
            Assert.True(checkAt > 0, $"{def} makes no check of its own");
            Assert.True(callAt > checkAt, $"{def} does not call {builtin} after its check");
        }
    }

    [Fact]
    public void S2_2_TheAnswersOfTheSevenWordsAreTheAnswersBoolGaveBefore()
    {
        // tst/bool.shoddy and tst/seedbooltest.shoddy are the proof, run
        // as they stand. These are the edges a fold over the bits handled
        // one bit at a time, held here once more against the builtins:
        // the top bit of 53, a width of 1 and a width of 53.
        Assert.Equal("8\n14\n6\n247\n241\n249\n8\n" +
                     "True\n0\nTrue\n1\n0\n53\n0\n", BytesPrograms.RunsSrc(
            BytesPrograms.IncludeBool + BytesPrograms.Body(
                "Print(BoolBitAnd(12, 10))",
                "Print(BoolBitOr(12, 10))",
                "Print(BoolBitXor(12, 10))",
                "Print(BoolBitNand(12, 10, 8))",
                "Print(BoolBitNor(12, 10, 8))",
                "Print(BoolBitXnor(12, 10, 8))",
                "Print(BoolPopCount(255))",
                "Print(BoolBitOr(2 ^ 53 - 1, 1) = 2 ^ 53 - 1)",
                "Print(BoolBitXor(2 ^ 53 - 1, 2 ^ 53 - 1))",
                "Print(BoolBitAnd(2 ^ 53 - 1, 2 ^ 52) = 2 ^ 52)",
                "Print(BoolBitNand(0, 0, 1))",
                "Print(BoolBitXnor(2 ^ 53 - 1, 0, 53))",
                "Print(BoolPopCount(2 ^ 53 - 1))",
                "Print(BoolPopCount(0))")));
    }

    [Fact]
    public void S2_2_NothingInTheDocsOrTheMachinesSaysThereAreNoBitwiseBuiltins()
    {
        // The language has no bitwise operators, and the pages still say
        // so. It has four bit builtins, and no page may say it has none.
        var said = new List<string>();
        var roots = new[] { "docs", "machines" }.Select(d => Path.Combine(RepoRoot.Dir, d));
        var files = roots.SelectMany(r => Directory.EnumerateFiles(r, "*", SearchOption.AllDirectories))
            .Where(f => f.EndsWith(".html") || f.EndsWith(".shoddy") || f.EndsWith(".md"))
            .Append(Path.Combine(RepoRoot.Dir, "scripts", "verify-docs.js"));
        var none = new Regex(@"no\s+bitwise\s+builtins", RegexOptions.IgnoreCase);
        foreach (string f in files)
        {
            string text = Regex.Replace(File.ReadAllText(f), @"\s+(?:Rem\b\s*)?", " ");
            if (none.IsMatch(text)) said.Add(Path.GetRelativePath(RepoRoot.Dir, f));
        }
        Assert.True(said.Count == 0, "still says there are no bit builtins: " + string.Join(", ", said));

        // The three blocks of facts for an assistant keep the phrase the
        // grounding check holds them to, and name the builtins beside it.
        foreach (string page in new[] { "docs/assistants.html", "docs/tutorials/with-ai.html", "docs/tutorials/backgammon.html" })
        {
            string text = File.ReadAllText(Path.Combine(RepoRoot.Dir, page));
            Assert.Matches(new Regex(@"no\s+bitwise\s+operators", RegexOptions.IgnoreCase), text);
            foreach (string word in new[] { "BitAnd", "BitOr", "BitXor", "BitCount" })
                Assert.True(text.Contains(word), $"{page} does not name {word}");
        }
    }

    // ---- S1.7 for the slice's eleven words ---------------------------------

    [Theory]
    [InlineData("BITAND", 2, 1)]
    [InlineData("BITOR", 2, 1)]
    [InlineData("BITXOR", 2, 1)]
    [InlineData("BITCOUNT", 1, 1)]
    [InlineData("BYTESLOOKUP", 2, 1)]
    [InlineData("BYTESSPREAD", 3, 1)]
    [InlineData("BYTESPICK", 2, 1)]
    [InlineData("BYTESTURN", 2, 1)]
    [InlineData("BYTESAND", 2, 1)]
    [InlineData("BYTESOR", 2, 1)]
    [InlineData("BYTESXOR", 2, 1)]
    public void S1_7_EachSliceTwoBuiltinIsNamedAndHasItsEffect(string word, int pops, int pushes)
    {
        Assert.Contains(word, Engine.BuiltinWords);
        Assert.True(Effects.Builtin.TryGetValue(word, out Effects.Effect e), $"{word} has no row in Effects.cs");
        Assert.Equal((pops, pushes), (e.Pops, e.Pushes));
    }

    [Theory]
    [InlineData("BitAnd(-(z * z), 1)", "BITAND")]
    [InlineData("BitOr(1, -(z * z))", "BITOR")]
    [InlineData("BitXor(-(z * z), 1)", "BITXOR")]
    [InlineData("BitCount(-(z * z))", "BITCOUNT")]
    public void S1_7_TheLintKnowsTheBitWordsTakeNumbers(string expr, string word)
    {
        // The NumericConsumers table lists the arithmetic and comparison
        // words. The bit words take numbers as those do, so a quotation
        // that reaches one is warned about, as it is for +.
        Lint.Result r = BytesPrograms.LintSrc(BytesPrograms.J(
            "Def F(z As Number) As Number",
            "    " + expr,
            "",
            "Def Main()",
            "    Print(F(1))"));
        Assert.Contains(r.Warnings, w => w.Contains($"a quotation reaches '{word}', which needs a number"));
    }

    [Fact]
    public void S1_7_TheLintDoesNotListTheBytesWordsAsTakingNumbers()
    {
        // A Bytes word takes a Bytes value first, so it is not like +.
        Lint.Result r = BytesPrograms.LintSrc(BytesPrograms.J(
            "Def F(z As Number) As Bytes",
            "    BytesTurn(BytesNew(4, 0), -(z * z))",
            "",
            "Def Main()",
            "    Print(F(1))"));
        Assert.DoesNotContain(r.Warnings, w => w.Contains("'BYTESTURN', which needs a number"));
    }
}

/// <summary>The programs the slice 2 tests weave and run.</summary>
static class BytesPrograms
{
    /// <summary>An Include of the repo's own bool.shoddy, by full path, so
    /// the machine's source is spliced into the program.</summary>
    public static string IncludeBool =>
        $"Include \"{Esc(Path.Combine(RepoRoot.Dir, "machines", "bool.shoddy"))}\"\n\n";

    public static string J(params string[] lines) => string.Join('\n', lines) + "\n";

    /// <summary>A Windows path inside a Shoddy string literal.</summary>
    public static string Esc(string path) => path.Replace("\\", "\\\\");

    public static string Body(params string[] lines) =>
        "Def Main()\n" + string.Concat(lines.Select(l => "    " + l + "\n"));

    public static string Runs(params string[] lines) => RunsSrc(Body(lines));

    public static string RunsSrc(string src)
    {
        var prog = Parser.Parse(Lexer.ReadProgram(WriteTemp(src)));
        var output = new StringWriter();
        var err = new StringWriter();
        TextWriter oldErr = Console.Error;
        Console.SetError(err);
        try
        {
            int exit = Weaver.Execute(prog, null, output, TextReader.Null, Array.Empty<string>());
            Assert.True(exit == 0, $"expected exit 0, got {exit}: {err}");
        }
        finally { Console.SetError(oldErr); }
        return output.ToString();
    }

    /// <summary>Run a whole source that must stop, and give what it said.</summary>
    public static string Fails(string src)
    {
        var err = new StringWriter();
        TextWriter oldErr = Console.Error;
        Console.SetError(err);
        try
        {
            var prog = Parser.Parse(Lexer.ReadProgram(WriteTemp(src)));
            int exit = Weaver.Execute(prog, null, new StringWriter(), TextReader.Null,
                                      Array.Empty<string>());
            Assert.True(exit == 1, $"expected exit 1, got {exit}");
            return err.ToString();
        }
        finally { Console.SetError(oldErr); }
    }

    public static Lint.Result LintSrc(string src)
    {
        List<Line> lines = Lexer.ReadProgram(WriteTemp(src));
        return Lint.Run(Parser.Parse(lines, new ShoddyProgram()), lines);
    }

    /// <summary>The capability lint over a mill whose manifest declares
    /// the capabilities given, as BytesToolingTests runs it.</summary>
    public static List<string> LintMill(string source, string capabilities)
    {
        string mill = TempDir();
        string shell = Path.Combine(mill, "widget.shoddy");
        File.WriteAllText(shell, source);
        File.WriteAllText(Path.Combine(mill, Manifest.FileName),
            "{ \"name\": \"widget\", \"shell\": \"widget.shoddy\", \"modes\": [\"T\"], " +
            "\"machines\": [], \"capabilities\": { " + capabilities + " } }");
        var machines = new MachineSet();
        List<Line> lines = Lexer.ReadProgram(shell, (p, q) => MachineResolve.Resolve(machines, p, q));
        var prog = new ShoddyProgram();
        machines.SeedInto(prog);
        return CapabilityLint.Run(Parser.Parse(lines, prog), machines, shell);
    }

    public static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "shoddy-bytes-two", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string WriteTemp(string src)
    {
        string path = Path.Combine(TempDir(), "prog.shoddy");
        File.WriteAllText(path, src);
        return path;
    }
}
