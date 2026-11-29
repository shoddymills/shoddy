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
        "BytesOfText", "BytesText",
        "ReadBytes", "TryReadBytes", "WriteBytes", "TryWriteBytes", "AppendBytes",
        "BytesLookup", "BytesSpread", "BytesPick", "BytesTurn",
        "BytesAnd", "BytesOr", "BytesXor",
        "BytesNum", "BytesPutNum", "BytesNums", "BytesOfNums",
        "BytesFind", "BytesStarts", "BytesSplit",
        "BytesHex", "BytesFromHex", "BytesBase64", "BytesFromBase64", "BytesDump",
        "BytesOfUtf8", "BytesAsUtf8",
        "BytesSum", "BytesXorAll", "BytesCrc",
    };

    /// <summary>Bool's four checksum words of slice 3. They are Defs, so
    /// they are listed where Bool's words are, and not with the builtins.</summary>
    static readonly string[] CrcWords = { "BoolCrc8", "BoolCrc16Modbus", "BoolCrc16Ccitt", "BoolCrc32" };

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

    [Theory]
    [InlineData("docs/spec.html")]
    [InlineData("docs/quickref.html")]
    [InlineData("docs/machines/bool.html")]
    [InlineData("machines/bool.shoddy")]
    public void S3_7_EachBoolCrcWordIsListedWhereBoolsWordsAreListed(string file)
    {
        string text = Doc(file.Split('/'));
        foreach (string word in CrcWords)
            Assert.True(Regex.IsMatch(text, $@"\b{word}\b"), $"{file} does not list {word}");
    }

    [Fact]
    public void S3_7_TheBoolPageListsTheFourWordsWithAWorkedExampleAndNamesTheThreeCcittCrcs()
    {
        string page = Doc("docs", "machines", "bool.html");
        string section = Between(page, "<h3 id=\"checksums\">", "<h3>");
        foreach (string word in CrcWords)
            Assert.Contains("<td>" + word + "(b)</td>", section);
        Assert.Contains("CRC-16/IBM-3740", section);
        Assert.Contains("CCITT-FALSE", section);
        Assert.Matches(@"KERMIT</td><td><code>BytesCrc\(b, 16, 4129, 0, True, True, 0\)</code></td><td>8585", section);
        Assert.Matches(@"XMODEM</td><td><code>BytesCrc\(b, 16, 4129, 0, False, False, 0\)</code></td><td>12739", section);

        // The worked example includes bool.shoddy, so the Include is
        // pointed at the repo's own copy before it runs.
        string program = Code(Between(section, "<pre id=\"bool-crc-example\"><code>", "</code></pre>"))
            .Replace("Include \"bool.shoddy\"", $"Include \"{BytesPrograms.Esc(Path.Combine(Root, "machines", "bool.shoddy"))}\"");
        string expected = Code(Between(section, "<pre id=\"bool-crc-example-out\"><code>", "</code></pre>"));
        var (exit, output, err) = Run(program);
        Assert.True(exit == 0, err);
        Assert.Equal(expected + "\n", output);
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
    public void S1_7_TheMessageExampleOnTheBytesPagePrintsWhatThePageSays()
    {
        string page = Doc("docs", "machines", "bytes.html");
        string program = Code(Between(page, "<pre id=\"bytes-message-example\"><code>", "</code></pre>"));
        string expected = Code(Between(page, "<pre id=\"bytes-message-example-out\"><code>", "</code></pre>"));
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
        Assert.Equal(17, broken.Count);
        Assert.Equal(broken.Count, mended.Count);

        string[] stops =
        {
            "BYTESLEN expects BYTES, got STRING",
            "BYTESOF: value 300 is outside 0 to 255",
            "BYTEAT: position 0 is outside a value of 4 bytes",
            "BYTESNEW: length -1 is outside 0 to 268435456",
            "READBYTES: cannot open 'no-such-file.bin'",
            "BYTESLOOKUP: the table is 255 bytes, and it must be 256",
            "BYTESTURN: distance 1.5 is not a whole number",
            "BYTESAND: a value of 2 bytes and a value of 1 bytes are not the same length",
            "BYTESNUM: kind 'u16' is not one of u8, i8, u16le",
            "BYTESPUTNUM: value 70000 is outside 0 to 65535, the range of u16le",
            "BYTESNUM: the f32le at position 1 is infinite or not a number",
            "BYTESNUMS: a value of 3 bytes is not a whole number of u16le, which are 2 bytes each",
            "BYTESFIND: start 0 is outside 1 to 4",
            "BYTESDUMP: a value of 2000000 bytes is longer than the limit of 1048576",
            "BYTESOFUTF8: character 1 has code 55357, which is half of a pair",
            "BYTESCRC: poly 79764919 is outside 0 to 65535",
            "BYTESLEN expects BYTES, got ",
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
            "7\nBytes(2)\n",
            "Bytes(0)\n",
            "CANNOT READ 'no-such-file.bin' (NO SUCH FILE)\n",
            "Bytes(2)\n",
            "Array(3, 1, 2)\n",
            "Array(15, 15)\n",
            "4660\n",
            "Array(112, 17, 1, 0)\n",
            "2139095040\n",
            "Array(1)\n",
            "3\n",
            "153\n",
            "Array(240, 159, 152, 128)\n",
            "19255\n",
            "BYTESFROMHEX: CHARACTER 2 IS NOT A HEX DIGIT\n2 BYTES\n",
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
            ("{WORD}: kind '{name}' is not one of u8, i8, u16le, u16be, i16le, i16be, u32le, u32be, i32le, i32be, f32le, f32be, f64le, f64be", "Print(BytesNums(BytesNew(2, 0), \"x\"))", "BYTESNUMS: kind 'x' is not one of u8, i8, u16le, u16be, i16le, i16be, u32le, u32be, i32le, i32be, f32le, f32be, f64le, f64be"),
            ("{WORD}: value {v} is outside {lo} to {hi}, the range of {kind}", "Print(BytesOfNums({ 0 - 129 }, \"i8\"))", "BYTESOFNUMS: value -129 is outside -128 to 127, the range of i8"),
            ("{WORD}: value {v} is outside the range of {kind}", "Print(BytesPutNum(BytesNew(4, 0), 1, \"f32be\", 1e39))", "BYTESPUTNUM: value 1e+39 is outside the range of f32be"),
            ("{WORD}: value {v} is not a finite number", "Print(BytesOfNums({ Exp(1000) }, \"f64le\"))", "BYTESOFNUMS: value inf is not a finite number"),
            ("{WORD}: the {kind} at position {k} is infinite or not a number", "Print(BytesNums(BytesOf({ 0, 0, 192, 127 }), \"f32le\"))", "BYTESNUMS: the f32le at position 1 is infinite or not a number"),
            ("BYTESNUMS: a value of {n} bytes is not a whole number of {kind}, which are {size} bytes each", "Print(BytesNums(BytesNew(7, 0), \"f64le\"))", "BYTESNUMS: a value of 7 bytes is not a whole number of f64le, which are 8 bytes each"),
            ("{WORD}: the bytes to look for are empty", "Print(BytesSplit(BytesNew(2, 0), BytesNew(0, 0)))", "BYTESSPLIT: the bytes to look for are empty"),
            ("BYTESFIND: start {s} is outside 1 to {n}", "Print(BytesFind(BytesNew(2, 0), BytesNew(1, 0), 4))", "BYTESFIND: start 4 is outside 1 to 3"),
            ("BYTESDUMP: a value of {n} bytes is longer than the limit of 1048576", "Print(BytesDump(BytesNew(1048577, 0)))", "BYTESDUMP: a value of 1048577 bytes is longer than the limit of 1048576"),
            ("BYTESOFUTF8: character {k} has code {c}, which is half of a pair", "Print(BytesOfUtf8(FromCodes({ 65, 56320 })))", "BYTESOFUTF8: character 2 has code 56320, which is half of a pair"),
            ("BYTESCRC: width {w} is not 8, 16 or 32", "Print(BytesCrc(BytesNew(1, 0), 24, 1, 0, False, False, 0))", "BYTESCRC: width 24 is not 8, 16 or 32"),
            ("BYTESCRC: {setting} {v} is not a whole number", "Print(BytesCrc(BytesNew(1, 0), 8, 7, 0.5, False, False, 0))", "BYTESCRC: init 0.5 is not a whole number"),
            ("BYTESCRC: {setting} {v} is outside 0 to {max}", "Print(BytesCrc(BytesNew(1, 0), 8, 7, 0, False, False, 256))", "BYTESCRC: xorOut 256 is outside 0 to 255"),
        };
        foreach ((string shown, string program, string given) in cases)
        {
            Assert.Contains("<code>" + shown + "</code>", section);
            var (exit, _, err) = Run("Def Main()\n    " + program + "\n");
            Assert.Equal(1, exit);
            Assert.Contains(given, err);
        }
    }

    [Fact]
    public void S1_7_EveryErrTheTextWordsGiveIsInTheBytesSection()
    {
        // These do not stop a program, so the errors gate does not look
        // for them. Each is the why of an Err, and each is shown on the
        // page as the program sees it.
        string section = Between(Doc("docs", "errors.html"), "<h3 id=\"rt-bytes\">", "<h3 id=\"rt-io\">");
        (string Shown, Value Given)[] cases =
        {
            ("BYTESFROMHEX: CHARACTER {k} IS NOT A HEX DIGIT", Engine.BytesFromHexText("0x", Blob.MaxLength)),
            ("BYTESFROMHEX: AN ODD NUMBER OF HEX DIGITS, THE LAST AT {k}", Engine.BytesFromHexText("0", Blob.MaxLength)),
            ("BYTESFROMBASE64: CHARACTER {k} IS NOT IN THE BASE64 ALPHABET", Engine.BytesFromBase64Text("!", Blob.MaxLength)),
            ("BYTESFROMBASE64: THE TEXT IS NOT A WHOLE NUMBER OF GROUPS OF FOUR", Engine.BytesFromBase64Text("A", Blob.MaxLength)),
            ("BYTESFROMBASE64: THE PADDING IN THE GROUP AT {k} IS IN THE WRONG PLACE", Engine.BytesFromBase64Text("A===", Blob.MaxLength)),
            ("BYTESFROMBASE64: CHARACTER {k} HOLDS SPARE BITS THAT ARE NOT ZERO", Engine.BytesFromBase64Text("AB==", Blob.MaxLength)),
            ("{WORD}: THE RESULT WOULD BE {n} BYTES, AND THE LIMIT IS 268435456", Engine.BytesFromHexText("00", 0)),
        };
        foreach ((string shown, Value given) in cases)
        {
            Assert.Contains("<code>" + shown + "</code>", section);
            string why = given.Elems![0].Str!;
            string pattern = "^" + Regex.Escape(shown).Replace(@"\{k}", @"\d+").Replace(@"\{n}", @"\d+")
                .Replace(@"\{WORD}", "BYTESFROMHEX").Replace("268435456", @"\d+") + "$";
            Assert.Matches(pattern, why);
        }
        Assert.Contains("<code>BYTESASUTF8: THE BYTES FROM POSITION {k} ARE NOT GOOD UTF-8</code>", section);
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
