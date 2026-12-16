// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Globalization;
using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Runtime;
using Xunit;

namespace Shoddy.Tests.Conformance;

/// <summary>
/// F02 story S4, numbers: the engine tests. They cover what one case
/// cannot: every Number, every word of a table, a machine's constants and
/// the accuracy of the special functions. The cases in conformance/s04/
/// prove the rest.
/// </summary>
[Collection("golden")]
public class S04Tests
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static string Temp(string src)
    {
        string dir = Path.Combine(Path.GetTempPath(), "shoddy-conformance-s04", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "prog.shoddy");
        File.WriteAllText(file, src);
        return file;
    }

    /// <summary>A program of one line in Main, run in this process, and
    /// the stop it gives.</summary>
    static string StopOf(string body)
    {
        var err = new StringWriter();
        TextWriter was = Console.Error;
        Console.SetError(err);
        try
        {
            var prog = Parser.Parse(Lexer.ReadProgram(Temp("Def Main()\n    " + body + "\n")));
            int exit = Weaver.Execute(prog, null, new StringWriter(), TextReader.Null, Array.Empty<string>());
            Assert.True(exit == 1, $"{body}: expected a stop, got exit {exit}");
            return err.ToString().Trim();
        }
        finally { Console.SetError(was); }
    }

    static double Num(string text) => double.Parse(text, Inv);

    // ---- S4.7 --------------------------------------------------------

    [Fact]
    public void S4_7_AMachineConstantThatFoldsToAnInfiniteValueIsRefusedAtTheConstant()
    {
        string file = Temp("Let big = 1e308 * 10\n\nDef Huge() As Number\n    big\n");
        var machines = new MachineSet();
        var prog = new ShoddyProgram();
        machines.SeedInto(prog);
        ShoddyProgram parsed = Parser.Parse(Lexer.ReadProgram(file, machines.TryResolve), prog);
        var e = Assert.Throws<ShoddyError>(() =>
            Weaver.WeaveMachine(parsed, file, MillVerbs.MachineOut(file, null, false), machines.Machines));
        Assert.Equal(1, e.Line);
        Assert.Contains("cannot be computed: the answer of * is not a finite number", e.Message);
    }

    // ---- S4.9 --------------------------------------------------------

    [Fact]
    public void S4_9_StrOfEveryNumberIsTheShortestTextThatReadsBack()
    {
        var rng = new Random(4209);
        var samples = new List<double> { 0.1, 0.2, 0.3, 1.0 / 3, 2.0 / 3, 1e21, 1e-7, 5e-324, double.MaxValue,
                                         -double.MaxValue, 9007199254740993, 123456789.125, 1e-6, 1e20 };
        for (int k = 0; k < 20_000; k++)
        {
            double d = BitConverter.Int64BitsToDouble(rng.NextInt64());
            if (double.IsFinite(d)) samples.Add(d);
            samples.Add(rng.NextDouble() * Math.Pow(10, rng.Next(-30, 30)));
        }
        foreach (double d in samples)
        {
            string s = Format.Num(d);
            Assert.True(Format.ReadNumber(s, out double back), $"{s} does not read back");
            Assert.Equal(d, back);
            // Shortest: one significant digit fewer no longer reads back.
            string mant = s.TrimStart('-');
            int e = mant.IndexOf('e');
            if (e >= 0) mant = mant[..e];
            int digits = mant.Replace(".", "").TrimStart('0').TrimEnd('0').Length;
            if (digits > 1)
            {
                string shorter = d.ToString("E" + (digits - 2), Inv);
                Assert.NotEqual(d, Num(shorter));
            }
        }
    }

    // ---- S4.13 -------------------------------------------------------

    [Fact]
    public void S4_13_IsNumericIsTrueExactlyWhenValWouldNotStop()
    {
        string[] strings =
        {
            "12", " -1.5e3 ", "\t7\t", "+.5", "1.", "1e+21", "", " ", "abc", "3kg", "1 2", "1e999", "-1e999",
            "Infinity", "-Infinity", "NaN", "1\n", "\n1", "1e", "e5", ".", "-", "0x10", "1_000", "１２",
        };
        foreach (string s in strings)
        {
            var rt = new Engine(TextWriter.Null);
            rt.PushStr(s);
            rt.Builtin("ISNUMERIC", 1);
            bool numeric = rt.Pop(1).B;
            rt.PushStr(s);
            bool stopped = false;
            try { rt.Builtin("VAL", 1); }
            catch (ShoddyError) { stopped = true; }
            Assert.True(numeric == !stopped, $"'{s}': IsNumeric {numeric}, Val stopped {stopped}");
        }
    }

    // ---- S4.14 -------------------------------------------------------

    public static readonly TheoryData<string, string> Fractions = new()
    {
        { "Print(Nth({ 1, 2, 3 }, 2.5))", "NTH needs a whole number, got 2.5" },
        { "Print(SetNth({ 1, 2, 3 }, 2.5, 9))", "SETNTH needs a whole number, got 2.5" },
        { "Print(DropAt({ 1, 2, 3 }, 2.5))", "DROPAT needs a whole number, got 2.5" },
        { "Print(Left(\"abc\", 2.5))", "LEFT needs a whole number, got 2.5" },
        { "Print(Right(\"abc\", 2.5))", "RIGHT needs a whole number, got 2.5" },
        { "Print(Mid(\"abc\", 1.5, 1))", "MID needs a whole number, got 1.5" },
        { "Print(Mid(\"abc\", 1, 1.5))", "MID needs a whole number, got 1.5" },
        { "Print(Dim(2.5, 0))", "DIM needs a whole number, got 2.5" },
        { "Print(Sample({ 1, 2, 3 }, 2.5))", "SAMPLE needs a whole number, got 2.5" },
        { "Print(Taken({ 1, 2, 3 }, 2.5))", "TAKEN needs a whole number, got 2.5" },
        { "Print(DropN({ 1, 2, 3 }, 2.5))", "DROPN needs a whole number, got 2.5" },
        { "Times(2.5, Fn() => Print(\"x\"))", "TIMES needs a whole number, got 2.5" },
        { "Print(CodeAt(\"abc\", 1.5))", "CODEAT: position must be a whole number, at least 1" },
        { "Print(InstrFrom(\"abc\", \"b\", 1.5))", "INSTRFROM: start must be a whole number, at least 1" },
    };

    [Theory]
    [MemberData(nameof(Fractions))]
    public void S4_14_AFractionWhereAWordNeedsAPositionOrACountStops(string body, string message)
    {
        Assert.Equal($"ERROR (line 2): {message}", StopOf(body));
    }

    // ---- S4.15 -------------------------------------------------------

    /// <summary>File positions, lengths, handles, window sizes and slots,
    /// drawing coordinates, text scale and colour channels.</summary>
    public static readonly TheoryData<string, string> Handles = new()
    {
        { "Seek(1, 2.5)", "SEEK needs a whole number, got 2.5" },
        { "Print(GetStr(1, 2.5))", "GETSTR needs a whole number, got 2.5" },
        { "PutStr(1, \"a\", 2.5)", "PUTSTR needs a whole number, got 2.5" },
        { "Print(BPos(1.5))", "BPOS needs a whole number, got 1.5" },
        { "BClose(1.5)", "BCLOSE needs a whole number, got 1.5" },
        { "Print(ScribblerOpen(2.5, 10))", "SCRIBBLEROPEN needs a whole number, got 2.5" },
        { "Print(ScribblerOf(1.5))", "SCRIBBLEROF needs a whole number, got 1.5" },
        { "Print(ScribblerPixel(ScribblerCanvas(4, 4), 1.5, 0, 1, 2, 3))", "SCRIBBLERPIXEL needs a whole number, got 1.5" },
        { "Print(ScribblerText(ScribblerCanvas(4, 4), 0, 0, 1.5, 1, 2, 3, \"A\"))", "SCRIBBLERTEXT needs a whole number, got 1.5" },
        { "Print(ScribblerFill(ScribblerCanvas(4, 4), 1.5, 0, 0))", "SCRIBBLERFILL needs a whole number, got 1.5" },
        { "Print(ScribblerFill(ScribblerCanvas(4, 4), 300, 0, 0))", "SCRIBBLERFILL: 300 is outside 0 to 255" },
    };

    [Theory]
    [MemberData(nameof(Handles))]
    public void S4_15_AFractionWhereAWordNeedsAHandleASizeOrAChannelStops(string body, string message)
    {
        Assert.Equal($"ERROR (line 2): {message}", StopOf(body));
    }

    // ---- S4.17 -------------------------------------------------------

    public static readonly TheoryData<string, string> BelowOne = new()
    {
        { "Print(Nth({ 1, 2, 3 }, 0))", "NTH: index 0 out of range 1..3" },
        { "Print(SetNth({ 1, 2, 3 }, 0, 9))", "SETNTH: index 0 out of range 1..3" },
        { "Print(DropAt({ 1, 2, 3 }, 0))", "DROPAT: index 0 out of range 1..3" },
        { "Print(Mid(\"abc\", 0, 1))", "MID: position 0 is below 1" },
        { "Print(Mid(\"abc\", 1, -1))", "MID: count -1 is negative" },
        { "Print(Left(\"abc\", -1))", "LEFT: count -1 is negative" },
        { "Print(Right(\"abc\", -1))", "RIGHT: count -1 is negative" },
        { "Print(Dim(-1, 0))", "DIM: negative size" },
        { "Print(Sample({ 1, 2, 3 }, -1))", "SAMPLE: count -1 is negative" },
        { "Print(Taken({ 1, 2, 3 }, -1))", "TAKEN: count -1 is negative" },
        { "Print(DropN({ 1, 2, 3 }, -1))", "DROPN: count -1 is negative" },
        { "Times(-1, Fn() => Print(\"x\"))", "TIMES: count -1 is negative" },
        { "Print(CodeAt(\"abc\", 0))", "CODEAT: position must be a whole number, at least 1" },
    };

    [Theory]
    [MemberData(nameof(BelowOne))]
    public void S4_17_APositionBelowOneOrANegativeCountStops(string body, string message)
    {
        Assert.Equal($"ERROR (line 2): {message}", StopOf(body));
    }

    // ---- S4.23 -------------------------------------------------------

    public static readonly TheoryData<string, string> PastEnd = new()
    {
        { "Print(Nth({ 1, 2, 3 }, 4))", "NTH: index 4 out of range 1..3" },
        { "Print(SetNth({ 1, 2, 3 }, 4, 9))", "SETNTH: index 4 out of range 1..3" },
        { "Print(DropAt({ 1, 2, 3 }, 4))", "DROPAT: index 4 out of range 1..3" },
        { "Print(CodeAt(\"abc\", 4))", "CODEAT: position 4 is past the end of a 3-character string" },
    };

    [Theory]
    [MemberData(nameof(PastEnd))]
    public void S4_23_APositionPastTheEndOfAWordThatNamesOneItemStops(string body, string message)
    {
        Assert.Equal($"ERROR (line 2): {message}", StopOf(body));
    }

    // ---- S4.20 -------------------------------------------------------

    static double Poisson(double a, double x)
    {
        // P(a, x) for a whole a: the chance that a Poisson count of mean x
        // is a or more, summed from a upward so that no digits cancel.
        double term = Math.Exp(-x);
        for (int k = 1; k <= a; k++) term *= x / k;
        double sum = 0;
        for (int k = (int)a; term > sum * 1e-18; k++) { sum += term; term *= x / (k + 1); }
        return sum;
    }

    static double Binomial(int a, int b, double x)
    {
        // I_x(a, b) for whole a and b: the chance of a or more in a + b - 1 trials.
        int n = a + b - 1;
        double sum = 0;
        for (int j = a; j <= n; j++)
        {
            double c = 1;
            for (int i = 1; i <= j; i++) c = c * (n - j + i) / i;
            sum += c * Math.Pow(x, j) * Math.Pow(1 - x, n - j);
        }
        return sum;
    }

    /// <summary>The accuracy table of the stats page: each call, and its
    /// reference value. The page gives the same calls and the same
    /// values, the special functions in closed form.</summary>
    public static readonly TheoryData<string, double> Accuracy = new()
    {
        { "Erf(0.1)", 0.1124629160182849 },
        { "Erf(0.5)", 0.5204998778130465 },
        { "Erf(1)", 0.8427007929497149 },
        { "Erf(2)", 0.9953222650189527 },
        { "Erf(3)", 0.9999779095030014 },
        { "Erf(-1)", -0.8427007929497149 },
        { "GammaP(0.5, 1)", 0.8427007929497149 },
        { "GammaP(0.5, 0.25)", 0.5204998778130465 },
        { "GammaP(1, 1)", Poisson(1, 1) },
        { "GammaP(2, 3)", Poisson(2, 3) },
        { "GammaP(3, 2)", Poisson(3, 2) },
        { "GammaP(5, 5)", Poisson(5, 5) },
        { "GammaP(10, 3)", Poisson(10, 3) },
        { "GammaP(4, 12)", Poisson(4, 12) },
        { "BetaI(1, 1, 0.3)", 0.3 },
        { "BetaI(2, 2, 0.5)", 0.5 },
        { "BetaI(2, 3, 0.25)", Binomial(2, 3, 0.25) },
        { "BetaI(3, 2, 0.75)", Binomial(3, 2, 0.75) },
        { "BetaI(5, 5, 0.2)", Binomial(5, 5, 0.2) },
        { "BetaI(10, 3, 0.9)", Binomial(10, 3, 0.9) },
    };

    [Theory]
    [MemberData(nameof(Accuracy))]
    public void S4_20_TheSpecialFunctionsReachTheReferenceValuesOfTheStatsPage(string call, double reference)
    {
        string page = File.ReadAllText(Path.Combine(RepoRoot.Dir, "docs", "machines", "stats.html"));
        Assert.Contains($"<td><code>{call}</code></td>", page);

        var prog = Parser.Parse(Lexer.ReadProgram(Temp($"Def Main()\n    Print(Str({call}))\n")));
        var output = new StringWriter();
        Assert.Equal(0, Weaver.Execute(prog, null, output, TextReader.Null, Array.Empty<string>()));
        double got = Num(output.ToString().Trim());
        double rel = Math.Abs(got - reference) / Math.Abs(reference);
        Assert.True(rel <= 1e-14, $"{call} = {got}, reference {reference}, relative error {rel}");
    }
}
