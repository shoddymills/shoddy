// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Diagnostics;
using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Runtime;

namespace Shoddy.Tests;

/// <summary>
/// Story I4 of the image epic, whose words were built for an emulated
/// screen and are kept in the runtime: drawing an image at any size and
/// through a palette, and the canvas, a scribbler with no window. Each
/// test is named for its criterion and none needs a window: every draw
/// lands on a ScribblerCanvas and is read back with ScribblerGetPixel.
/// The 2 ms line is a figure from tst/scribbler-bench.shoddy; the test
/// here runs the same draw once under a ceiling of 500 ms.
///
/// (In "golden" because Fails redirects Console.Error and the registry's
/// OpenCount is process-wide.)
/// </summary>
[Collection("golden")]
public class ImageDrawTests
{
    static string Runs(params string[] lines) => BytesPrograms.Runs(lines);
    static string Fails(params string[] lines) => BytesPrograms.Fails(BytesPrograms.Body(lines));

    /// <summary>A 2 by 2 full-colour image: red, green over blue, white.</summary>
    const string Quad =
        "Let quad = ImageFrom(2, 2, Fn(x, y) => Ifte(y = 0, Ifte(x = 0, Color(255, 0, 0), Color(0, 255, 0)), Ifte(x = 0, Color(0, 0, 255), Color(255, 255, 255))))";

    [Fact]
    public void I4_ScribblerImageScalesByFloorOfDxTimesIwOverW()
        => Assert.Equal(
            "Array(255, 0, 0)\nArray(255, 0, 0)\nArray(0, 255, 0)\nArray(0, 255, 0)\n" +
            "Array(0, 0, 255)\nArray(255, 255, 255)\nArray(0, 0, 0)\n" +
            "Array(255, 0, 0)\nArray(0, 255, 0)\nArray(0, 0, 255)\nArray(255, 255, 255)\n", Runs(
            Quad,
            "Let sc = ScribblerImage(ScribblerCanvas(8, 8), quad, 1, 1, 4, 6)",
            "Print(ScribblerGetPixel(sc, 1, 1))",       // dx 0, dy 0: (0, 0) red
            "Print(ScribblerGetPixel(sc, 2, 3))",       // dx 1, dy 2: floor(1*2/4) = 0, floor(2*2/6) = 0: red
            "Print(ScribblerGetPixel(sc, 3, 1))",       // dx 2: 1 green
            "Print(ScribblerGetPixel(sc, 4, 3))",       // dx 3, dy 2: green
            "Print(ScribblerGetPixel(sc, 1, 4))",       // dy 3: floor(3*2/6) = 1: blue
            "Print(ScribblerGetPixel(sc, 4, 6))",       // dx 3, dy 5: white
            "Print(ScribblerGetPixel(sc, 5, 1))",       // outside the box: untouched
            // Drawn at its own size, and shrunk to one pixel.
            "Let own = ScribblerImage(ScribblerCanvas(2, 2), quad, 0, 0, 2, 2)",
            "Print(ScribblerGetPixel(own, 0, 0))",
            "Print(ScribblerGetPixel(own, 1, 0))",
            "Print(ScribblerGetPixel(own, 0, 1))",
            "Print(ScribblerGetPixel(own, 1, 1))"));

    [Fact]
    public void I4_AlphaBlendsEachChannelRoundedAndTheBufferAlphaIs255After()
    {
        // (src * a + dst * (255 - a) + 127) / 255, cut to a whole number:
        // red 200 at alpha 100 over 50: (20000 + 7750 + 127) / 255 = 109.
        // green 0 at alpha 100 over 250: (0 + 38750 + 127) / 255 = 152.
        // blue 255 at alpha 100 over 0: (25500 + 0 + 127) / 255 = 100.
        Assert.Equal("Array(109, 152, 100)\nArray(50, 250, 0)\nArray(200, 0, 255)\nArray(2, 3, 4)\n", Runs(
            "Let ground = ScribblerFill(ScribblerCanvas(4, 1), 50, 250, 0)",
            "Let half = ScribblerImage(ground, ImageNew(1, 1, ColorA(200, 0, 255, 100)), 0, 0, 1, 1)",
            "Print(ScribblerGetPixel(half, 0, 0))",
            "Let clear = ScribblerImage(half, ImageNew(1, 1, ColorA(200, 0, 255, 0)), 1, 0, 1, 1)",
            "Print(ScribblerGetPixel(clear, 1, 0))",
            "Let solid = ScribblerImage(clear, ImageNew(1, 1, ColorA(200, 0, 255, 255)), 2, 0, 1, 1)",
            "Print(ScribblerGetPixel(solid, 2, 0))",
            // Alpha 1 over 1, 2, 3: (255 + 254 n + 127) / 255 is 2, 3, 4.
            "Let faint = ScribblerImage(ScribblerFill(ScribblerCanvas(1, 1), 1, 2, 3), ImageNew(1, 1, ColorA(255, 255, 255, 1)), 0, 0, 1, 1)",
            "Print(ScribblerGetPixel(faint, 0, 0))"));

        // The buffer's alpha byte after a draw, read straight from the handle.
        var h = new ScribblerHandle { Width = 2, Height = 1, Pixels = new byte[8] };
        h.Pixels[7] = 0;
        var engine = new Engine(new StringWriter());
        engine.Push(Value.OfScribbler(h));
        engine.Push(Value.OfImage(Pixmap.Filled(1, 1, 0x0A141E64u)));   // alpha 100
        foreach (double d in new[] { 0, 0, 2, 1 }) engine.PushNum(d);
        engine.Builtin("SCRIBBLERIMAGE", 1);
        Assert.Equal(255, h.Pixels[3]);
        Assert.Equal(255, h.Pixels[7]);
    }

    [Fact]
    public void I4_ABoxIsCutToTheBufferBeforeAnyPixelIsVisitedAndAnEmptyBoxDrawsNothing()
    {
        // A box far larger than the buffer, placed off it on every side, and
        // one wider than 2 ^ 53: each costs at most the buffer's pixels, and
        // the test's own ceiling says so.
        var sw = Stopwatch.StartNew();
        Assert.Equal("Array(255, 255, 255)\nArray(255, 255, 255)\nArray(255, 0, 0)\nArray(0, 0, 255)\n" +
                     "Array(0, 0, 0)\nArray(255, 255, 255)\nArray(0, 0, 0)\nArray(0, 0, 0)\n", Runs(
            Quad,
            // The visible corner of the huge box is its far quarter: white.
            "Let huge = ScribblerImage(ScribblerCanvas(4, 4), quad, 0 - 1000000000, 0 - 1000000000, 2000000000, 2000000000)",
            "Print(ScribblerGetPixel(huge, 0, 0))",
            "Print(ScribblerGetPixel(huge, 3, 3))",
            "Let right = ScribblerImage(ScribblerCanvas(4, 4), quad, 0 - 2, 0 - 2, 8, 8)",
            "Print(ScribblerGetPixel(right, 1, 1))",         // dx 3, dy 3: source (0, 0), red
            "Print(ScribblerGetPixel(right, 0, 2))",         // dx 2, dy 4: source (0, 1), blue
            "Let gone = ScribblerImage(ScribblerCanvas(4, 4), quad, 10 ^ 300, 0, 10 ^ 300, 4)",
            "Print(ScribblerGetPixel(gone, 0, 0))",
            "Let vast = ScribblerImage(ScribblerCanvas(4, 4), quad, 0 - (2 ^ 60), 0, 2 ^ 61, 4)",
            "Print(ScribblerGetPixel(vast, 3, 3))",
            "Let none = ScribblerImage(ScribblerCanvas(4, 4), quad, 0, 0, 0, 4)",
            "Print(ScribblerGetPixel(none, 0, 0))",
            "Let neg = ScribblerIndexed(ScribblerCanvas(4, 4), ImageOfBytes(BytesNew(4, 0), 2, 2, \"index\"), 0, 0, 4, 0 - 3, { Color(9, 9, 9) })",
            "Print(ScribblerGetPixel(neg, 0, 0))"));
        Assert.True(sw.ElapsedMilliseconds < 5000, $"the clipped draws took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void I4_ScribblerIndexedShowsIndexIAsEntryIPlus1AndDrawsNothingForAlpha0OrPastTheEnd()
        => Assert.Equal(
            "Array(10, 0, 0)\nArray(0, 20, 0)\nArray(7, 7, 7)\nArray(7, 7, 7)\n" +
            "Array(10, 0, 0)\nArray(0, 20, 0)\nArray(10, 0, 0)\nArray(0, 20, 0)\n" +
            "Array(109, 152, 100)\n", Runs(
            "Let ix = ImageOfBytes(BytesOf({ 0, 1, 2, 3 }), 2, 2, \"index\")",
            "Let pal = { Color(10, 0, 0), Color(0, 20, 0), ColorA(0, 0, 30, 0) }",
            "Let sc = ScribblerIndexed(ScribblerFill(ScribblerCanvas(2, 2), 7, 7, 7), ix, 0, 0, 2, 2, pal)",
            "Print(ScribblerGetPixel(sc, 0, 0))",
            "Print(ScribblerGetPixel(sc, 1, 0))",
            "Print(ScribblerGetPixel(sc, 0, 1))",       // alpha 0: nothing drawn
            "Print(ScribblerGetPixel(sc, 1, 1))",       // index 3 past the end: nothing drawn
            // The palette as an array, and the draw at double size.
            "Let big = ScribblerIndexed(ScribblerCanvas(4, 4), ix, 0, 0, 4, 4, ToArray(pal))",
            "Print(ScribblerGetPixel(big, 0, 0))",
            "Print(ScribblerGetPixel(big, 2, 0))",
            "Print(ScribblerGetPixel(big, 1, 1))",
            "Print(ScribblerGetPixel(big, 3, 1))",
            // An entry with alpha 1 to 254 blends by the same formula.
            "Let mid = ScribblerIndexed(ScribblerFill(ScribblerCanvas(1, 1), 50, 250, 0), ImageOfBytes(BytesOf({ 0 }), 1, 1, \"index\"), 0, 0, 1, 1, { ColorA(200, 0, 255, 100) })",
            "Print(ScribblerGetPixel(mid, 0, 0))"));

    [Theory]
    [InlineData("ScribblerIndexed(sc, ImageNew(2, 2, 0), 0, 0, 2, 2, { 0 })", "SCRIBBLERINDEXED: the image is full colour, and this word draws an indexed one")]
    [InlineData("ScribblerImage(sc, ImageOfBytes(BytesNew(4, 0), 2, 2, \"index\"), 0, 0, 2, 2)", "SCRIBBLERIMAGE: the image is indexed, and this word draws a full-colour one")]
    [InlineData("ScribblerIndexed(sc, ImageOfBytes(BytesNew(4, 0), 2, 2, \"index\"), 0, 0, 2, 2, 7)", "SCRIBBLERINDEXED expects a LIST or ARRAY, got NUMBER")]
    [InlineData("ScribblerImage(sc, \"A\", 0, 0, 2, 2)", "SCRIBBLERIMAGE expects IMAGE, got STRING")]
    [InlineData("ScribblerImage(7, ImageNew(2, 2, 0), 0, 0, 2, 2)", "SCRIBBLERIMAGE expects a SCRIBBLER, got NUMBER")]
    public void I4_TheWrongKindOfImageStopsEachDrawWord(string expr, string message)
        => Assert.Contains(message, Fails("Let sc = ScribblerCanvas(2, 2)", $"Print({expr})"));

    [Fact]
    public void I4_A640By256IndexedImageDrawnAt640By512RunsUnderTheCeiling()
    {
        // The 2 ms line is a build-machine figure from tst/scribbler-bench.shoddy.
        // Here the same draw runs once under 500 ms, so a large slowdown fails
        // the build. The check value is the same one the bench prints.
        string src = BytesPrograms.Body(
            "Let screen = ImageOfBytes(BytesOf(Map(Range(1, 163840), Fn(n) => n Mod 16)), 640, 256, \"index\")",
            "Let pal = Map(Range(0, 15), Fn(i) => Color(i * 17, 255 - i * 17, i))",
            "Let sc = ScribblerCanvas(640, 512)",
            "Let t0 = Ticks()",
            "Let drawn = ScribblerIndexed(sc, screen, 0, 0, 640, 512, pal)",
            "Let t1 = Ticks()",
            "Print(t1 - t0 < 500)",
            "Print(Fold(Map(Range(0, 255), Fn(i) => Fold(ScribblerGetPixel(drawn, i, 2 * i + 1), 0, +)), 0, +))");
        Assert.Equal("True\n67200\n", BytesPrograms.RunsSrc(src));
    }

    [Fact]
    public void I4_ScribblerCanvasIsAScribblerWithNoWindowOnEveryHost()
    {
        // No backend is set in this test: a host where ScribblerOpen stops.
        ScribblerRegistry.CreateScribbler = null;
        ScribblerRegistry.OpenCount = 0;
        string png = Path.Combine(Path.GetTempPath(), "shoddy-image", Guid.NewGuid().ToString("N") + ".png");
        Directory.CreateDirectory(Path.GetDirectoryName(png)!);
        Assert.Equal(
            "Scribbler(6, 3)\n6\n3\nArray(1, 2, 3)\nArray(4, 5, 6)\nTrue\nTrue\nTrue\nTrue\nTrue\n" +
            "ScribblerRaw(EvKind = 0, EvX = 0, EvY = 0, EvButton = 0, EvKey = 0, EvChar = \"\", EvMods = 0, EvAt = 0)\nTrue\nhello\nTrue\n", RunsWith("hello\n",
            "Let sc = ScribblerCanvas(6, 3)",
            "Print(sc)",
            "Print(ScribblerWidth(sc))",
            "Print(ScribblerHeight(sc))",
            "Let drawn = ScribblerText(ScribblerPixel(ScribblerFill(sc, 1, 2, 3), 5, 2, 4, 5, 6), 0, 0, 1, 9, 9, 9, \"\")",
            "Print(ScribblerGetPixel(drawn, 0, 0))",
            "Print(ScribblerGetPixel(drawn, 5, 2))",
            "Print(ScribblerBlit(sc) = sc)",
            "Print(ScribblerTitle(sc, \"t\") = sc)",
            "Print(ScribblerPlace(sc, 10, 10) = sc)",
            "Print(ScribblerSetInterval(sc, 16) = sc)",
            $"Print(ScribblerSave(sc, \"{png.Replace("\\", "\\\\")}\") = sc)",
            "Print(ScribblerPoll(sc))",
            "Print(ImageOf(sc) = ImageOf(drawn))",
            "Print(Input(\"\"))",
            "Print(ScribblerClose(sc) = sc)"));
        Assert.True(File.Exists(png));
        Assert.Equal(0, ScribblerRegistry.OpenCount);

        Assert.Contains("ScribblerWait: this scribbler has no window, so nothing could end the wait",
                        Fails("Print(ScribblerWait(ScribblerCanvas(4, 4)))"));
        Assert.Contains("ScribblerOpen: this host has no window",
                        Fails("Print(ScribblerOpen(4, 4))"));
        Assert.Equal(0, ScribblerRegistry.OpenCount);
    }

    /// <summary>Runs with piped input, for the Input line of the canvas test.</summary>
    static string RunsWith(string input, params string[] lines)
    {
        var prog = Parser.Parse(Lexer.ReadProgram(BytesPrograms.WriteTemp(BytesPrograms.Body(lines))));
        var output = new StringWriter();
        var err = new StringWriter();
        TextWriter oldErr = Console.Error;
        Console.SetError(err);
        try
        {
            int exit = Weaver.Execute(prog, null, output, new StringReader(input), Array.Empty<string>());
            Assert.True(exit == 0, $"expected exit 0, got {exit}: {err}");
        }
        finally { Console.SetError(oldErr); }
        return output.ToString();
    }
}
