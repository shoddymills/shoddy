// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Hosting;
using Shoddy.Runtime;

namespace Shoddy.Tests;

/// <summary>
/// Story I5 of the image epic, whose words were built for an emulated
/// screen and are kept in the runtime: an image behaves like every
/// other value. A record, a list and an array that hold one; the plain
/// weave against the debug weave; a machine that takes and gives one,
/// spliced and woven; the debugger's view; the kind message; the
/// registration of every new word; and the capability lint. The I1 line
/// on a palette held as a machine constant is here too, because it needs
/// a machine woven.
///
/// (In "golden" because machines are woven and loaded in this process,
/// and Fails redirects Console.Error.)
/// </summary>
[Collection("golden")]
public class ImageToolingTests
{
    static readonly string Root = RepoRoot.Dir;

    static string J(params string[] lines) => string.Join('\n', lines) + "\n";
    static string Runs(params string[] lines) => BytesPrograms.Runs(lines);
    static string Fails(params string[] lines) => BytesPrograms.Fails(BytesPrograms.Body(lines));

    /// <summary>The twenty builtins of the image epic, with their stack effects.</summary>
    static readonly (string Word, int Pops, int Pushes)[] Words =
    {
        ("COLOR", 3, 1), ("COLORA", 4, 1),
        ("REDOF", 1, 1), ("GREENOF", 1, 1), ("BLUEOF", 1, 1), ("ALPHAOF", 1, 1),
        ("IMAGENEW", 3, 1), ("IMAGEOF", 1, 1), ("IMAGEFROM", 3, 1), ("IMAGEPART", 5, 1),
        ("IMAGEFLIP", 3, 1), ("IMAGECOLORED", 2, 1), ("IMAGEWIDTH", 1, 1), ("IMAGEHEIGHT", 1, 1),
        ("IMAGECOLOR", 3, 1), ("IMAGEOFBYTES", 4, 1), ("IMAGEBYTES", 2, 1),
        ("SCRIBBLERIMAGE", 6, 1), ("SCRIBBLERINDEXED", 7, 1), ("SCRIBBLERCANVAS", 2, 1),
    };

    static readonly string[] Spelled =
    {
        "Color", "ColorA", "RedOf", "GreenOf", "BlueOf", "AlphaOf",
        "ImageNew", "ImageOf", "ImageFrom", "ImagePart", "ImageFlip", "ImageColored",
        "ImageWidth", "ImageHeight", "ImageColor", "ImageOfBytes", "ImageBytes",
        "ScribblerImage", "ScribblerIndexed", "ScribblerCanvas",
    };

    // ---- I5 a value like any other ------------------------------------------

    [Fact]
    public void I5_ARecordAListAndAnArrayThatHoldAnImagePrintCompareIndexAndMatch()
        => Assert.Equal(
            "Frame(Pic = Image(2, 1))\n[ Image(2, 1) Image(1, 1, \"index\") ]\nArray(Image(2, 1), Image(1, 1, \"index\"))\n" +
            "True\nTrue\nTrue\nImage(1, 1, \"index\")\nImage(2, 1)\n2\n1\n",
            BytesPrograms.RunsSrc(J(
                "Type Frame",
                "    Pic As Image",
                "",
                "Def Unpack(f As Frame) As Number",
                "    Select Case f",
                "        Case Frame(img)",
                "            ImageWidth(img)",
                "        Case Else",
                "            0",
                "",
                "Def SecondWidth(xs As List Of Image) As Number",
                "    Select Case xs",
                "        Case Prepend(x, rest)",
                "            ImageWidth(First(rest))",
                "        Case Else",
                "            0",
                "",
                "Def Main()",
                "    Let a = ImageNew(2, 1, Color(1, 2, 3))",
                "    Let b = ImageOfBytes(BytesOf({ 7 }), 1, 1, \"index\")",
                "    Print(Frame(a))",
                "    Print({ a, b })",
                "    Print(ToArray({ a, b }))",
                "    Print(Frame(a) = Frame(ImageNew(2, 1, Color(1, 2, 3))))",
                "    Print({ a, b } = { ImageNew(2, 1, Color(1, 2, 3)), ImageOfBytes(BytesOf({ 7 }), 1, 1, \"index\") })",
                "    Print(ToArray({ a, b }) = ToArray({ ImageNew(2, 1, Color(1, 2, 3)), ImageOfBytes(BytesOf({ 7 }), 1, 1, \"index\") }))",
                "    Print(Nth({ a, b }, 2))",
                "    Print(Nth(ToArray({ a, b }), 1))",
                "    Print(Unpack(Frame(a)))",
                "    Print(SecondWidth({ a, b }))")));

    [Fact]
    public void I5_ThePlainWeaveAndTheDebugWeaveGiveTheSameOutput()
    {
        string src = BytesPrograms.Body(
            "Let ix = ImageOfBytes(BytesOf(Range(0, 7)), 4, 2, \"index\")",
            "Let pal = Map(Range(0, 7), Fn(i) => Color(i * 30, 0, 255 - i * 30))",
            "Let full = ImageColored(ix, pal)",
            "Let sc = ScribblerIndexed(ScribblerCanvas(8, 4), ix, 0, 0, 8, 4, pal)",
            "Print(ix)",
            "Print(full)",
            "Print(ImageColor(full, 3, 1) = Nth(pal, 8))",
            "Print(ScribblerGetPixel(sc, 7, 3))",
            "Print(ImageBytes(ImageFlip(ImagePart(ix, 1, 0, 2, 2), True, False), \"index\") = BytesOf({ 2, 1, 6, 5 }))",
            "Print(ImageOf(sc) = ImageOf(ScribblerImage(ScribblerCanvas(8, 4), full, 0, 0, 8, 4)))",
            "Print({ ix, RedOf(Nth(pal, 2)) })");
        string plain = BytesPrograms.RunsSrc(src);

        var entry = Weaver.LoadDebug(Parser.Parse(Lexer.ReadProgram(BytesPrograms.WriteTemp(src))));
        var debug = new StringWriter();
        Assert.Equal(0, entry(debug, TextReader.Null, Array.Empty<string>()));

        Assert.Equal("Image(4, 2, \"index\")\nImage(4, 2)\nTrue\nArray(210, 0, 45)\nTrue\nTrue\n[ Image(4, 2, \"index\") 30 ]\n", plain);
        Assert.Equal(plain, debug.ToString());
    }

    const string TileMachine = """
        Let palette = ToArray({ Color(0, 0, 0), Color(255, 0, 0), Color(0, 255, 0), ColorA(0, 0, 255, 128) })
        Let blank = BytesNew(16, 0)

        Def TmPalette() As Array Of Number
            palette

        Def TmBlank() As Image
            ImageOfBytes(blank, 4, 4, "index")

        Def TmWidth(img As Image) As Number
            ImageWidth(img)

        Def TmColored(img As Image) As Image
            ImageColored(img, palette)

        Def TmCorner(img As Image) As Number
            ImageColor(img, 0, 0)
        """;

    static string TileProgram(string machine) => J(
        $"Include \"{machine}.shoddy\"",
        "",
        "Def Main()",
        "    Print(TmBlank())",
        "    Print(TmWidth(TmBlank()))",
        "    Print(TmColored(TmBlank()))",
        "    Print(TmCorner(TmColored(TmBlank())) = Color(0, 0, 0))",
        "    Print(Nth(TmPalette(), 2) = Color(255, 0, 0))",
        "    Print(AlphaOf(Nth(TmPalette(), 4)))",
        "    Print(TmColored(ImageOfBytes(BytesNew(16, 1), 4, 4, \"index\")) = ImageNew(4, 4, Color(255, 0, 0)))");

    const string TileExpected = "Image(4, 4, \"index\")\n4\nImage(4, 4)\nTrue\nTrue\n128\nTrue\n";

    [Fact]
    public void I5_AMillGetsTheSameAnswersFromAMachineThatTakesAndGivesAnImageSplicedOrWoven()
    {
        string ws = Workspace("machine");
        var libraries = new List<string>();
        string name = "imagemach" + Guid.NewGuid().ToString("N")[..8];
        string machine = Path.Combine(ws, name + ".shoddy");
        File.WriteAllText(machine, J(TileMachine));
        string prog = Path.Combine(ws, "usemach.shoddy");
        File.WriteAllText(prog, TileProgram(name));

        string spliced = RunProgram(ws, prog, libraries);
        BuildMachine(machine, libraries);
        string woven = RunProgram(ws, prog, libraries);

        Assert.Equal(TileExpected, spliced);
        Assert.Equal(spliced, woven);
    }

    [Fact]
    public void I1_AMachineMayHoldAPaletteAsAConstantMadeWithColorAndNoImageWordFolds()
    {
        // The palette above is a top-level Let made with Color and ColorA,
        // and the machine wove. An image maker in a top-level Let is refused.
        string ws = Workspace("const");
        string bad = Path.Combine(ws, "imagebad.shoddy");
        File.WriteAllText(bad, J(
            "Let tile = ImageNew(2, 2, 0)",
            "",
            "Def IbTile() As Image",
            "    tile"));
        ShoddyError e = Assert.Throws<ShoddyError>(() => BuildMachine(bad, new List<string>()));
        Assert.Contains("a machine's top-level Let must bind a constant; this one calls IMAGENEW", e.Message);
    }

    const string HostSource = """
        Def IhWidth(img As Image) As Number
            ImageWidth(img)

        Def IhMake(w As Number, h As Number) As Image
            ImageNew(w, h, Color(1, 2, 3))

        Def IhSame(a As Image, b As Image) As Boolean
            a = b
        """;

    [Fact]
    public void I5_AHostReadsTheKindAndThePrintedFormAndHandsAnImageBackToAWord()
    {
        string ws = Workspace("host");
        string sb = Path.Combine(ws, "imagehost" + Guid.NewGuid().ToString("N")[..8] + ".shoddy");
        File.WriteAllText(sb, J(HostSource));
        ShoddyHost host = ShoddyHost.Load(Assembly.LoadFrom(BuildMachine(sb, new List<string>())));

        ShoddyValue made = host.Word("IhMake").Call(ShoddyValue.Num(4), ShoddyValue.Num(2));
        Assert.Equal("IMAGE", made.TypeName());
        Assert.Equal("Image(4, 2)", made.ToString());
        Assert.Equal(4, host.Word("IhWidth").Call(made).AsNum());
        Assert.True(host.Word("IhSame").Call(made, host.Word("IhMake").Call(ShoddyValue.Num(4), ShoddyValue.Num(2))).AsBool());
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => made.AsBytes());
        Assert.Contains("expected BYTES, got IMAGE", e.Message);
    }

    [Fact]
    public void I5_TheDebuggerShowsAnImageAsPrintDoesAndNamesTheKind()
    {
        string dir = Workspace("perch");
        string prog = Path.Combine(dir, "held.shoddy");
        File.WriteAllText(prog, J(
            "Def Main()",
            "    Let img = ImageNew(8, 4, Color(1, 2, 3))",
            "    Let ix = ImageOfBytes(BytesNew(32, 0), 8, 4, \"index\")",
            "    Let held = { img, ix }",
            "    Print(ImageWidth(img))"));

        using var s = PerchSession.Start(dir, prog);
        s.Launch(prog);
        s.Breakpoints(prog, new { line = 5 });
        s.ConfigurationDone();
        using (JsonDocument stopped = s.WaitForEvent("stopped"))
            Assert.Equal("breakpoint", stopped.RootElement.GetProperty("body").GetProperty("reason").GetString());

        int frame = s.TopFrame().GetProperty("id").GetInt32();
        int locals = s.Scopes(frame)[0];
        s.Request("variables", new { variablesReference = locals });
        int heldRef;
        using (JsonDocument vs = s.WaitForResponse("variables"))
        {
            Dictionary<string, JsonElement> byName = vs.RootElement.GetProperty("body").GetProperty("variables")
                .EnumerateArray().ToDictionary(v => v.GetProperty("name").GetString()!, v => v.Clone());
            Assert.Equal("Image(8, 4)", byName["IMG"].GetProperty("value").GetString());
            Assert.Equal("IMAGE", byName["IMG"].GetProperty("type").GetString());
            Assert.Equal(0, byName["IMG"].GetProperty("variablesReference").GetInt32());
            Assert.Equal("Image(8, 4, \"index\")", byName["IX"].GetProperty("value").GetString());
            Assert.Equal("IMAGE", byName["IX"].GetProperty("type").GetString());
            Assert.Equal("[ Image(8, 4) Image(8, 4, \"index\") ]", byName["HELD"].GetProperty("value").GetString());
            heldRef = byName["HELD"].GetProperty("variablesReference").GetInt32();
        }
        Assert.Equal("Image(8, 4)", s.Variables(heldRef)["[1]"].Value);
        Assert.Equal("8", s.Evaluate(frame, "ImageWidth(img)"));

        s.Request("continue", new { threadId = 1 });
        Assert.Equal(0, s.ExitCode());
        Assert.Contains("8", s.Finish());
    }

    [Theory]
    [InlineData("ImageWidth(\"AB\")", "IMAGEWIDTH expects IMAGE, got STRING")]
    [InlineData("ImageHeight(7)", "IMAGEHEIGHT expects IMAGE, got NUMBER")]
    [InlineData("ImageColor({ 1 }, 0, 0)", "IMAGECOLOR expects IMAGE, got QUOTATION")]
    [InlineData("ImagePart(ToArray({ 1 }), 0, 0, 1, 1)", "IMAGEPART expects IMAGE, got ARRAY")]
    [InlineData("ImageFlip(True, True, True)", "IMAGEFLIP expects IMAGE, got BOOLEAN")]
    [InlineData("ImageColored(BytesNew(1, 0), { 0 })", "IMAGECOLORED expects IMAGE, got BYTES")]
    [InlineData("ImageBytes(\"AB\", \"index\")", "IMAGEBYTES expects IMAGE, got STRING")]
    [InlineData("ScribblerImage(ScribblerCanvas(1, 1), 7, 0, 0, 1, 1)", "SCRIBBLERIMAGE expects IMAGE, got NUMBER")]
    [InlineData("ScribblerIndexed(ScribblerCanvas(1, 1), \"A\", 0, 0, 1, 1, { 0 })", "SCRIBBLERINDEXED expects IMAGE, got STRING")]
    [InlineData("ImageOf(ImageNew(1, 1, 0))", "IMAGEOF expects a SCRIBBLER, got IMAGE")]
    [InlineData("ImageFlip(ImageNew(1, 1, 0), 1, True)", "IMAGEFLIP expects a BOOLEAN, got NUMBER")]
    public void I5_AWordThatExpectsAnImageNamesItselfAndBothKinds(string expr, string message)
        => Assert.Contains(message, Fails($"Print({expr})"));

    [Theory]
    [InlineData("Len(img)", "LEN expects a STRING, got IMAGE")]
    [InlineData("Length(img)", "LENGTH expects a LIST or ARRAY, got IMAGE")]
    [InlineData("BytesLen(img)", "BYTESLEN expects BYTES, got IMAGE")]
    [InlineData("ScribblerWidth(img)", "SCRIBBLERWIDTH expects a SCRIBBLER, got IMAGE")]
    [InlineData("img + 1", "+ expects a NUMBER, got IMAGE")]
    public void I5_AnExistingWordHandedAnImageKeepsItsStop(string expr, string message)
        => Assert.Contains(message, Fails("Let img = ImageNew(1, 1, 0)", $"Print({expr})"));

    // ---- I5 registered in every place the paragraph names -------------------

    [Fact]
    public void I5_EachNewBuiltinIsNamedAndHasItsEffect()
    {
        foreach ((string word, int pops, int pushes) in Words)
        {
            Assert.Contains(word, Engine.BuiltinWords);
            Assert.True(Effects.Builtin.TryGetValue(word, out Effects.Effect e), $"{word} has no row in Effects.cs");
            Assert.Equal((pops, pushes), (e.Pops, e.Pushes));
        }
    }

    [Theory]
    [InlineData("docs/spec.html")]
    [InlineData("docs/quickref.html")]
    [InlineData("docs/machines/scribbler.html")]
    [InlineData("machines/scribbler.shoddy")]
    [InlineData("vscode-shoddy/syntaxes/shoddy.tmLanguage.json")]
    public void I5_EachNewWordIsListedWhereWordsAreListed(string file)
    {
        string text = Doc(file.Split('/'));
        foreach (string word in Spelled)
            Assert.True(Regex.IsMatch(text, $@"\b{word}\b"), $"{file} does not list {word}");
    }

    [Fact]
    public void I5_TheSurfaceTestPlacesEachNewWordOnce()
    {
        string text = Doc("tst", "builtinsurfacetest.shoddy");
        string surface = Between(text, "Def BuiltinsA()", "Rem ---- what is deliberately absent");
        string device = Between(text, "Def RuleDevice() As Rule", "Def RuleEffect() As Rule");
        string image = Between(text, "Def RuleImage() As Rule", "Rem ---- what was left");
        foreach (string word in Spelled)
        {
            string quoted = "\"" + word.ToUpperInvariant() + "\"";
            Assert.Contains(quoted, surface);
            Assert.Equal(2, Regex.Matches(text, Regex.Escape(quoted)).Count);
            Assert.Contains(quoted, word.StartsWith("Scribbler") ? device : image);
        }
    }

    [Fact]
    public void I5_TheBenchHasItsRowInTheSuiteRoster()
    {
        string roster = Doc("scripts", "suites.mjs");
        string exclusions = Between(roster, "export const TST_EXCLUSIONS", "};");
        Assert.Contains("'scribbler-bench'", exclusions);
        Assert.True(File.Exists(Path.Combine(Root, "tst", "scribbler-bench.shoddy")));
    }

    [Fact]
    public void I5_TheColourWordsJoinTheNumericConsumersAndNoImageWordDoes()
    {
        Lint.Result r = BytesPrograms.LintSrc(J(
            "Def F(z As Number) As Number",
            "    RedOf(Mod(z, 2))",
            "",
            "Def Main()",
            "    Print(F(1))"));
        Assert.Contains(r.Warnings, w => w.Contains("a quotation reaches 'REDOF', which needs a number"));

        Lint.Result ok = BytesPrograms.LintSrc(J(
            "Def G(z As Number) As Image",
            "    ImageNew(4, 4, Mod(z, 2))",
            "",
            "Def Main()",
            "    Print(G(1))"));
        Assert.DoesNotContain(ok.Warnings, w => w.Contains("'IMAGENEW', which needs a number"));
    }

    [Fact]
    public void I5_EveryMessageInTheImageSectionOfTheErrorsPageIsOneTheRuntimeGives()
    {
        string section = Between(Doc("docs", "errors.html"), "<h3 id=\"rt-image\">", "<h2 id=\"manifest\">");
        (string Shown, string Program, string Given)[] cases =
        {
            ("{WORD} expects IMAGE, got {KIND}", "Print(ImageWidth(7))", "IMAGEWIDTH expects IMAGE, got NUMBER"),
            ("{WORD}: colour {c} is not a whole number", "Print(RedOf(0.5))", "REDOF: colour 0.5 is not a whole number"),
            ("{WORD}: colour {c} is outside 0 to 4294967295", "Print(ImageNew(1, 1, 0 - 1))", "IMAGENEW: colour -1 is outside 0 to 4294967295"),
            ("{WORD}: width {w} is outside 1 to 16384", "Print(ImageNew(0, 1, 0))", "IMAGENEW: width 0 is outside 1 to 16384"),
            ("{WORD}: height {h} is outside 1 to 16384", "Print(ScribblerCanvas(1, 0))", "SCRIBBLERCANVAS: height 0 is outside 1 to 16384"),
            ("{WORD}: width {w} is not a whole number", "Print(ImageNew(1.5, 1, 0))", "IMAGENEW: width 1.5 is not a whole number"),
            ("{WORD}: height {h} is not a whole number", "Print(ImageNew(1, 1.5, 0))", "IMAGENEW: height 1.5 is not a whole number"),
            ("{WORD}: {w} by {h} is {n} pixels, above the limit of 67108864", "Print(ImageNew(16384, 16384, 0))", "IMAGENEW: 16384 by 16384 is 268435456 pixels, above the limit of 67108864"),
            ("{WORD}: position ({x}, {y}) is outside an image of {w} by {h}", "Print(ImageColor(ImageNew(8, 4, 0), 9, 0))", "IMAGECOLOR: position (9, 0) is outside an image of 8 by 4"),
            ("{WORD}: position ({x}, {y}) is not a whole number", "Print(ImageColor(ImageNew(8, 4, 0), 0.5, 0))", "IMAGECOLOR: position (0.5, 0) is not a whole number"),
            ("IMAGEPART: a part of {w} by {h} at ({x}, {y}) runs past the edge of an image of {iw} by {ih}", "Print(ImagePart(ImageNew(8, 4, 0), 6, 0, 4, 4))", "IMAGEPART: a part of 4 by 4 at (6, 0) runs past the edge of an image of 8 by 4"),
            ("IMAGEFROM: the function must yield exactly one value", "Print(ImageFrom(1, 1, Fn(x, y) => Drop(0)))", "IMAGEFROM: the function must yield exactly one value"),
            ("IMAGECOLORED: the image is full colour, and this word colours an indexed one", "Print(ImageColored(ImageNew(1, 1, 0), { 0 }))", "IMAGECOLORED: the image is full colour, and this word colours an indexed one"),
            ("{WORD}: format \"{name}\" is not known; the one format is \"index\"", "Print(ImageOfBytes(BytesNew(1, 0), 1, 1, \"rgb\"))", "IMAGEOFBYTES: format \"rgb\" is not known; the one format is \"index\""),
            ("IMAGEOFBYTES: {n} bytes cannot make an image of {w} by {h}, which needs {m}", "Print(ImageOfBytes(BytesNew(3, 0), 1, 1, \"index\"))", "IMAGEOFBYTES: 3 bytes cannot make an image of 1 by 1, which needs 1"),
            ("IMAGEBYTES: the image is full colour, and only an indexed image has bytes", "Print(ImageBytes(ImageNew(1, 1, 0), \"index\"))", "IMAGEBYTES: the image is full colour, and only an indexed image has bytes"),
            ("SCRIBBLERINDEXED: the image is full colour, and this word draws an indexed one", "Print(ScribblerIndexed(ScribblerCanvas(1, 1), ImageNew(1, 1, 0), 0, 0, 1, 1, { 0 }))", "SCRIBBLERINDEXED: the image is full colour, and this word draws an indexed one"),
            ("SCRIBBLERIMAGE: the image is indexed, and this word draws a full-colour one", "Print(ScribblerImage(ScribblerCanvas(1, 1), ImageOfBytes(BytesNew(1, 0), 1, 1, \"index\"), 0, 0, 1, 1))", "SCRIBBLERIMAGE: the image is indexed, and this word draws a full-colour one"),
        };
        foreach ((string shown, string program, string given) in cases)
        {
            Assert.Contains("<code>" + WebUtility.HtmlEncode(shown).Replace("&#39;", "'") + "</code>", section);
            Assert.Contains(given, Fails(program));
        }

        // Every Broken example in the section stops, and every Fixed one runs.
        var broken = Regex.Matches(section,
            "<div class=\"bad\"><b>Broken</b><pre><code>(.*?)</code></pre></div>", RegexOptions.Singleline);
        var mended = Regex.Matches(section,
            "<div class=\"good\"><b>Fixed</b><pre><code>(.*?)</code></pre></div>", RegexOptions.Singleline);
        Assert.True(broken.Count >= 6, "the image section has fewer than six Broken examples");
        Assert.Equal(broken.Count, mended.Count);
        for (int k = 0; k < broken.Count; k++)
        {
            Assert.Equal(1, Run(Code(broken[k].Groups[1].Value)).Exit);
            var (exit, _, err) = Run(Code(mended[k].Groups[1].Value));
            Assert.True(exit == 0, $"Fixed example {k + 1} stopped: {err}");
        }
    }

    // ---- I5 the capability lint ----------------------------------------------

    [Theory]
    [InlineData("SCRIBBLERIMAGE", "Def Main()\n    Let sc = ScribblerImage(ScribblerCanvas(2, 2), ImageNew(1, 1, 0), 0, 0, 1, 1)\n    Print(ScribblerWidth(sc))\n")]
    [InlineData("SCRIBBLERINDEXED", "Def Main()\n    Let sc = ScribblerIndexed(ScribblerCanvas(2, 2), ImageOfBytes(BytesNew(1, 0), 1, 1, \"index\"), 0, 0, 1, 1, { 0 })\n    Print(ScribblerWidth(sc))\n")]
    [InlineData("SCRIBBLERCANVAS", "Def Main()\n    Print(ScribblerWidth(ScribblerCanvas(2, 2)))\n")]
    public void I5_AMillWithoutScribblerThatCallsADrawWordOrTheCanvasIsWarned(string word, string source)
    {
        List<string> without = BytesPrograms.LintMill(source, "\"terminal\": true");
        Assert.Contains(without, w => w.Contains($"capability: scribbler is used ({word}) but not declared")
                                      || Regex.IsMatch(w, "capability: scribbler is used \\(SCRIBBLER[A-Z]+\\) but not declared"));
        Assert.DoesNotContain(BytesPrograms.LintMill(source, "\"terminal\": true, \"scribbler\": true"),
                              w => w.Contains("scribbler is used"));
    }

    [Fact]
    public void I5_NoImageOrColourWordNeedsACapability()
    {
        string source = J(
            "Def Work() As Number",
            "    Let c = ColorA(RedOf(Color(1, 2, 3)), GreenOf(0), BlueOf(0), AlphaOf(0))",
            "    Let img = ImageFlip(ImagePart(ImageNew(4, 4, c), 0, 0, 2, 2), True, False)",
            "    Let ix = ImageOfBytes(ImageBytes(ImageOfBytes(BytesNew(4, 0), 2, 2, \"index\"), \"index\"), 2, 2, \"index\")",
            "    Let full = ImageColored(ix, { c })",
            "    ImageWidth(img) + ImageHeight(full) + ImageColor(ix, 0, 0) + ImageWidth(ImageFrom(1, 1, Fn(x, y) => c))",
            "",
            "Def Main()",
            "    Assert(Work() > 0, \"WORKED\")");
        Assert.Empty(BytesPrograms.LintMill(source, ""));
    }

    // ---- helpers ---------------------------------------------------------------

    static string Doc(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { Root }.Concat(parts).ToArray()));

    static string Between(string page, string from, string to)
    {
        int a = page.IndexOf(from, StringComparison.Ordinal);
        Assert.True(a >= 0, $"the page has no {from}");
        int b = page.IndexOf(to, a + from.Length, StringComparison.Ordinal);
        Assert.True(b >= 0, $"the page has no {to} after {from}");
        return page[(a + from.Length)..b];
    }

    static string Code(string html) => WebUtility.HtmlDecode(html).Replace("\r", "");

    static (int Exit, string Out, string Err) Run(string src)
    {
        string file = BytesPrograms.WriteTemp(src.EndsWith('\n') ? src : src + "\n");
        var err = new StringWriter();
        TextWriter oldErr = Console.Error;
        Console.SetError(err);
        try
        {
            var prog = Parser.Parse(Lexer.ReadProgram(file));
            var output = new StringWriter();
            int exit = Weaver.Execute(prog, null, output, TextReader.Null, Array.Empty<string>());
            return (exit, output.ToString(), err.ToString());
        }
        finally { Console.SetError(oldErr); }
    }

    static string Workspace(string kind)
    {
        string ws = Path.Combine(Path.GetTempPath(), "shoddy-image-" + kind, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(ws);
        return ws;
    }

    static (ShoddyProgram, MachineSet) Parse(string file, List<string> libraries)
    {
        var machines = new MachineSet(false, libraries);
        List<Line> lines = Lexer.ReadProgram(file, machines.TryResolve);
        var prog = new ShoddyProgram();
        machines.SeedInto(prog);
        return (Parser.Parse(lines, prog), machines);
    }

    static string BuildMachine(string path, List<string> libraries)
    {
        var (prog, set) = Parse(path, libraries);
        string dll = Weaver.WeaveMachine(prog, path, MillVerbs.MachineOut(path, null, false), set.Machines);
        libraries.Add(dll);
        return dll;
    }

    static string RunProgram(string ws, string path, List<string> libraries)
    {
        var (prog, set) = Parse(path, libraries);
        string outDir = Path.Combine(ws, "out");
        Directory.CreateDirectory(outDir);
        string dll = Path.Combine(outDir, Path.GetFileNameWithoutExtension(path) + ".dll");
        Weaver.Weave(prog, dll, set.Machines);
        Assembly asm = Assembly.Load(File.ReadAllBytes(dll));
        MethodInfo run = asm.GetType("Woven")!.GetMethod("Run", new[] { typeof(TextWriter), typeof(TextReader), typeof(string[]) })!;
        var output = new StringWriter();
        int rc = (int)run.Invoke(null, new object?[] { output, TextReader.Null, Array.Empty<string>() })!;
        Assert.Equal(0, rc);
        return output.ToString();
    }
}
