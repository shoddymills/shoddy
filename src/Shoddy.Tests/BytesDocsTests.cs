// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Net;
using System.Text.RegularExpressions;
using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Runtime;

namespace Shoddy.Tests;

/// <summary>
/// Story S1.7 of the bytes feature file: each new word is listed where
/// words are listed, and the code the docs show is code that runs.
///
/// A page that shows a program promises that the program works. The
/// gates check that a message is on the errors page and that a machine
/// has its page. They do not run an example. So the examples on the
/// bytes page and in the Bytes section of the errors page are run here:
/// the worked example must print what the page says it prints, every
/// "Broken" example must stop, and every "Fixed" one must not.
///
/// (In "golden" because Fails redirects Console.Error and the examples
/// run with the working directory moved to a scratch folder.)
/// </summary>
[Collection("golden")]
public class BytesDocsTests
{
    static readonly string Root = RepoRoot.Dir;

    static readonly string[] Words =
    {
        "BytesNew", "BytesOf", "BytesArray", "BytesLen", "ByteAt",
        "BytesSet", "BytesFill", "BytesPut", "BytesPart", "BytesJoin",
        "BytesOfText", "BytesText", "BytesOfNum", "NumOfBytes",
        "ReadBytes", "TryReadBytes", "WriteBytes", "TryWriteBytes", "AppendBytes",
        "BytesLookup", "BytesSpread", "BytesPick", "BytesTurn",
        "BytesAnd", "BytesOr", "BytesXor",
    };

    /// <summary>The four bit builtins of slice 2. They work on numbers, so
    /// bool.shoddy and its page document them, not the bytes page.</summary>
    static readonly string[] BitWords = { "BitAnd", "BitOr", "BitXor", "BitCount" };

    static string Doc(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { Root }.Concat(parts).ToArray()));

    /// <summary>The text of a page between two markers.</summary>
    static string Between(string page, string from, string to)
    {
        int a = page.IndexOf(from, StringComparison.Ordinal);
        Assert.True(a >= 0, $"the page has no {from}");
        int b = page.IndexOf(to, a + from.Length, StringComparison.Ordinal);
        Assert.True(b >= 0, $"the page has no {to} after {from}");
        return page[(a + from.Length)..b];
    }

    [Theory]
    [InlineData("docs/spec.html")]
    [InlineData("docs/quickref.html")]
    [InlineData("docs/machines/bytes.html")]
    [InlineData("machines/bytes.shoddy")]
    [InlineData("vscode-shoddy/syntaxes/shoddy.tmLanguage.json")]
    public void S1_7_EachNewWordIsListedWhereWordsAreListed(string file)
    {
        string text = Doc(file.Split('/'));
        foreach (string word in Words)
            Assert.True(Regex.IsMatch(text, $@"\b{word}\b"), $"{file} does not list {word}");
    }

    [Theory]
    [InlineData("docs/spec.html")]
    [InlineData("docs/quickref.html")]
    [InlineData("docs/machines/bool.html")]
    [InlineData("machines/bool.shoddy")]
    [InlineData("vscode-shoddy/syntaxes/shoddy.tmLanguage.json")]
    public void S1_7_EachBitWordIsListedWhereWordsAreListed(string file)
    {
        string text = Doc(file.Split('/'));
        foreach (string word in BitWords)
            Assert.True(Regex.IsMatch(text, $@"\b{word}\b"), $"{file} does not list {word}");
    }

    [Fact]
    public void S1_7_TheSurfaceTestPlacesTheFourBitWords()
    {
        // BITCOUNT is seedbool's POPCOUNT under another name, so it joins
        // that rule. The other three are claimed: seedbool has calculator
        // words of the same names, so no rule excludes them.
        string text = Doc("tst", "builtinsurfacetest.shoddy");
        string surface = Between(text, "Def BuiltinsA()", "Rem ---- what is deliberately absent");
        string rules = Between(text, "Def Excluded()", "Rem ---- what was left");
        string spelled = Between(text, "Def RuleSpelled() As Rule", "Def RuleBytes() As Rule");
        foreach (string word in BitWords)
            Assert.Contains("\"" + word.ToUpperInvariant() + "\"", surface);
        Assert.Contains("\"BITCOUNT\"", spelled);
        Assert.Single(Regex.Matches(rules, "\"BITCOUNT\""));
        foreach (string word in new[] { "BITAND", "BITOR", "BITXOR" })
            Assert.DoesNotContain("\"" + word + "\"", rules);
    }

    [Fact]
    public void S1_7_TheSurfaceTestPlacesEachNewWordOnce()
    {
        // The suite itself asserts the partition when it runs. This holds
        // the two places a name must appear: the list of builtins, and
        // the one rule that says why the calculator has no word for it.
        string text = Doc("tst", "builtinsurfacetest.shoddy");
        string rule = Between(text, "Def RuleBytes() As Rule", "Rem ---- what was left");
        foreach (string word in Words)
        {
            string quoted = "\"" + word.ToUpperInvariant() + "\"";
            Assert.Equal(2, Regex.Matches(text, Regex.Escape(quoted)).Count);
            Assert.Contains(quoted, rule);
        }
    }

    [Fact]
    public void S1_7_TheBytesPageSaysThatPositionsCountFromOneAndToAddOne()
    {
        string page = Doc("docs", "machines", "bytes.html");
        Assert.Contains("Positions count from 1", page);
        Assert.Matches(@"Add 1 to a memory address,\s+or to an offset in a data\s+sheet", page);
        Assert.Contains("href=\"bytes.html\"", Doc("docs", "machines", "index.html"));
        Assert.DoesNotMatch(@"(?m)^Def ", Doc("machines", "bytes.shoddy"));
    }

    [Fact]
    public void S1_7_TheWorkedExampleOnTheBytesPagePrintsWhatThePageSays()
    {
        string page = Doc("docs", "machines", "bytes.html");
        string program = Code(Between(page, "<pre id=\"bytes-example\"><code>", "</code></pre>"));
        string expected = Code(Between(page, "<pre id=\"bytes-example-out\"><code>", "</code></pre>"));
        var (exit, output, err) = Run(program);
        Assert.True(exit == 0, err);
        Assert.Equal(expected + "\n", output);
    }

    [Fact]
    public void S1_7_TheWholeValueExampleOnTheBytesPagePrintsWhatThePageSays()
    {
        string page = Doc("docs", "machines", "bytes.html");
        string program = Code(Between(page, "<pre id=\"bytes-whole-example\"><code>", "</code></pre>"));
        string expected = Code(Between(page, "<pre id=\"bytes-whole-example-out\"><code>", "</code></pre>"));
        var (exit, output, err) = Run(program);
        Assert.True(exit == 0, err);
        Assert.Equal(expected + "\n", output);
    }

    [Fact]
    public void S1_7_TheBitWordsExampleOnTheErrorsPageDoesWhatItsLabelSays()
    {
        string block = Between(Doc("docs", "errors.html"), "<div class=\"err\" id=\"rt-bits\">", "<h3 id=\"rt-seq\">");
        string broken = Code(Regex.Match(block,
            "<div class=\"bad\"><b>Broken</b><pre><code>(.*?)</code></pre></div>", RegexOptions.Singleline).Groups[1].Value);
        string mended = Code(Regex.Match(block,
            "<div class=\"good\"><b>Fixed</b><pre><code>(.*?)</code></pre></div>", RegexOptions.Singleline).Groups[1].Value);
        var (badExit, _, badErr) = Run(broken);
        Assert.Equal(1, badExit);
        Assert.Contains("BITAND: value -1 is outside 0 to 2 ^ 53 - 1", badErr);
        var (goodExit, goodOut, goodErr) = Run(mended);
        Assert.True(goodExit == 0, goodErr);
        Assert.Equal("255\n", goodOut);

        foreach ((string shown, string program, string given) in new[]
        {
            ("{WORD}: value {v} is outside 0 to 2 ^ 53 - 1", "Print(BitCount(2 ^ 53))", "BITCOUNT: value 9.007199255e+15 is outside 0 to 2 ^ 53 - 1"),
            ("{WORD}: value {v} is not a whole number", "Print(BitXor(0.5, 1))", "BITXOR: value 0.5 is not a whole number"),
        })
        {
            Assert.Contains("<code>" + shown + "</code>", block);
            var (exit, _, err) = Run("Def Main()\n    " + program + "\n");
            Assert.Equal(1, exit);
            Assert.Contains(given, err);
        }
    }

    [Fact]
    public void S1_7_EveryExampleInTheBytesSectionOfTheErrorsPageDoesWhatItsLabelSays()
    {
        string section = Between(Doc("docs", "errors.html"), "<h3 id=\"rt-bytes\">", "<h3 id=\"rt-io\">");
        var broken = Regex.Matches(section,
            "<div class=\"bad\"><b>Broken</b><pre><code>(.*?)</code></pre></div>", RegexOptions.Singleline);
        var mended = Regex.Matches(section,
            "<div class=\"good\"><b>Fixed</b><pre><code>(.*?)</code></pre></div>", RegexOptions.Singleline);
        Assert.Equal(9, broken.Count);
        Assert.Equal(broken.Count, mended.Count);

        string[] stops =
        {
            "BYTESLEN expects BYTES, got STRING",
            "BYTESOF: value 300 is outside 0 to 255",
            "NUMOFBYTES: a Number is 8 bytes, got 9",
            "BYTEAT: position 0 is outside a value of 4 bytes",
            "BYTESNEW: length -1 is outside 0 to 268435456",
            "READBYTES: cannot open 'no-such-file.bin'",
            "BYTESLOOKUP: the table is 255 bytes, and it must be 256",
            "BYTESTURN: distance 1.5 is not a whole number",
            "BYTESAND: a value of 2 bytes and a value of 1 bytes are not the same length",
        };
        for (int k = 0; k < broken.Count; k++)
        {
            var (exit, _, err) = Run(Code(broken[k].Groups[1].Value));
            Assert.True(exit == 1, $"Broken example {k + 1} did not stop");
            Assert.Contains(stops[k], err);
        }

        string[] prints =
        {
            "5\n3\n",
            "Bytes(2)\n",
            "96\n",
            "7\nBytes(2)\n",
            "Bytes(0)\n",
            "CANNOT READ 'no-such-file.bin' (NO SUCH FILE)\n",
            "Bytes(2)\n",
            "Array(3, 1, 2)\n",
            "Array(15, 15)\n",
        };
        for (int k = 0; k < mended.Count; k++)
        {
            var (exit, output, err) = Run(Code(mended[k].Groups[1].Value));
            Assert.True(exit == 0, $"Fixed example {k + 1} stopped: {err}");
            Assert.Equal(prints[k], output);
        }
    }

    [Fact]
    public void S1_7_EveryMessageInTheBytesSectionIsOneTheRuntimeGives()
    {
        // The errors gate proves each runtime message is on the page. This
        // is the other direction for this one section: a message shown
        // there is the text a program sees, hole for hole.
        string section = Between(Doc("docs", "errors.html"), "<h3 id=\"rt-bytes\">", "<h3 id=\"rt-io\">");
        (string Shown, string Program, string Given)[] cases =
        {
            ("{WORD}: value {v} is not a whole number", "Print(BytesNew(1, 0.5))", "BYTESNEW: value 0.5 is not a whole number"),
            ("BYTESOFTEXT: character {k} has code {c}, which is above 255", "Print(BytesOfText(FromCodes({ 300 })))", "BYTESOFTEXT: character 1 has code 300, which is above 255"),
            ("{WORD}: position {k} is not a whole number", "Print(ByteAt(BytesNew(2, 0), 1.5))", "BYTEAT: position 1.5 is not a whole number"),
            ("{WORD}: {n} bytes from position {s} run past the end of a value of {len} bytes", "Print(BytesPart(BytesNew(2, 0), 2, 2))", "BYTESPART: 2 bytes from position 2 run past the end of a value of 2 bytes"),
            ("{WORD}: start {s} is below 1", "Print(BytesPart(BytesNew(2, 0), 0, 1))", "BYTESPART: start 0 is below 1"),
            ("{WORD}: start {s} is not a whole number", "Print(BytesPart(BytesNew(2, 0), 0.5, 1))", "BYTESPART: start 0.5 is not a whole number"),
            ("{WORD}: length {n} is below 0", "Print(BytesPart(BytesNew(2, 0), 1, 0 - 2))", "BYTESPART: length -2 is below 0"),
            ("{WORD}: length {n} is not a whole number", "Print(BytesPart(BytesNew(2, 0), 1, 0.5))", "BYTESPART: length 0.5 is not a whole number"),
            ("{WORD}: the result would be {n} bytes, and the limit is 268435456", "Print(BytesJoin(BytesNew(268435456, 0), BytesNew(2, 0)))", "BYTESJOIN: the result would be 268435458 bytes, and the limit is 268435456"),
            ("WRITEBYTES: cannot open '{path}'", "WriteBytes(\".\", BytesNew(1, 0))", "WRITEBYTES: cannot open '.'"),
            ("APPENDBYTES: cannot open '{path}'", "AppendBytes(\".\", BytesNew(1, 0))", "APPENDBYTES: cannot open '.'"),
            ("{WORD}: the table is {n} bytes, and it must be {m}", "Print(BytesSpread(BytesNew(2, 0), BytesNew(256, 0), 3))", "BYTESSPREAD: the table is 256 bytes, and it must be 768"),
            ("BYTESSPREAD: count {n} is outside 1 to 256", "Print(BytesSpread(BytesNew(2, 0), BytesNew(256, 0), 0))", "BYTESSPREAD: count 0 is outside 1 to 256"),
            ("BYTESSPREAD: count {n} is not a whole number", "Print(BytesSpread(BytesNew(2, 0), BytesNew(256, 0), 0.5))", "BYTESSPREAD: count 0.5 is not a whole number"),
            ("BYTESTURN: distance {k} is not a whole number", "Print(BytesTurn(BytesNew(2, 0), 0.5))", "BYTESTURN: distance 0.5 is not a whole number"),
            ("{WORD}: a value of {a} bytes and a value of {b} bytes are not the same length", "Print(BytesXor(BytesNew(2, 0), BytesNew(3, 0)))", "BYTESXOR: a value of 2 bytes and a value of 3 bytes are not the same length"),
            ("{WORD}: position {k} is outside a value of {n} bytes", "Print(BytesPick(BytesNew(2, 0), ToArray({ 3 })))", "BYTESPICK: position 3 is outside a value of 2 bytes"),
        };
        foreach ((string shown, string program, string given) in cases)
        {
            Assert.Contains("<code>" + shown + "</code>", section);
            var (exit, _, err) = Run("Def Main()\n    " + program + "\n");
            Assert.Equal(1, exit);
            Assert.Contains(given, err);
        }
    }

    // ---- helpers ------------------------------------------------------------

    /// <summary>A code block as the reader sees it: entities decoded.</summary>
    static string Code(string html) => WebUtility.HtmlDecode(html).Replace("\r", "");

    /// <summary>Weave and run a program in a scratch folder of its own, so
    /// a relative path in an example lands there.</summary>
    static (int Exit, string Out, string Err) Run(string src)
    {
        string dir = Path.Combine(Path.GetTempPath(), "shoddy-bytes-docs", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "prog.shoddy");
        File.WriteAllText(file, src.EndsWith('\n') ? src : src + "\n");

        string wasCwd = Directory.GetCurrentDirectory();
        var err = new StringWriter();
        TextWriter oldErr = Console.Error;
        Console.SetError(err);
        try
        {
            Directory.SetCurrentDirectory(dir);
            var prog = Parser.Parse(Lexer.ReadProgram(file));
            var output = new StringWriter();
            int exit = Weaver.Execute(prog, null, output, TextReader.Null, Array.Empty<string>());
            return (exit, output.ToString(), err.ToString());
        }
        finally
        {
            Directory.SetCurrentDirectory(wasCwd);
            Console.SetError(oldErr);
        }
    }
}
