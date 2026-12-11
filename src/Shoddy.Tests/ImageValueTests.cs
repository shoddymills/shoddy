// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Runtime;

namespace Shoddy.Tests;

/// <summary>
/// Stories I2 and I3 of the image epic, whose words were built for an
/// emulated screen and are kept in the runtime: the image as a value,
/// and an image made from bytes in the index format and turned back.
/// Each test is named for its criterion. A stop is asserted by its exact
/// text, and the same text is on docs/errors.html. No test needs a
/// window: ScribblerCanvas gives a scribbler with none.
///
/// (In "golden" because Fails redirects Console.Error.)
/// </summary>
[Collection("golden")]
public class ImageValueTests
{
    static string Runs(params string[] lines) => BytesPrograms.Runs(lines);
    static string RunsSrc(string src) => BytesPrograms.RunsSrc(src);
    static string Fails(params string[] lines) => BytesPrograms.Fails(BytesPrograms.Body(lines));

    /// <summary>A 4 by 2 indexed image whose indexes are 0 to 7, row by row.</summary>
    const string Eight = "Let ix = ImageOfBytes(BytesOf(Range(0, 7)), 4, 2, \"index\")";

    // ---- I2 the image as a value --------------------------------------------

    [Fact]
    public void I2_EachWordMakesTheKindTheStorySaysAndPartAndFlipKeepIt()
        => Assert.Equal(
            "Image(2, 2)\nImage(3, 1)\nImage(2, 2)\nImage(4, 2)\nImage(4, 2, \"index\")\n" +
            "Image(2, 1)\nImage(2, 1, \"index\")\nImage(2, 2)\nImage(4, 2, \"index\")\n", Runs(
            Eight,
            "Print(ImageNew(2, 2, 0))",
            "Print(ImageOf(ScribblerCanvas(3, 1)))",
            "Print(ImageFrom(2, 2, Fn(x, y) => Color(x, y, 0)))",
            "Print(ImageColored(ix, { 0, 1, 2, 3, 4, 5, 6, 7 }))",
            "Print(ix)",
            "Print(ImagePart(ImageNew(2, 2, 0), 0, 0, 2, 1))",
            "Print(ImagePart(ix, 1, 1, 2, 1))",
            "Print(ImageFlip(ImageNew(2, 2, 0), True, False))",
            "Print(ImageFlip(ix, False, True))"));

    [Fact]
    public void I2_ImageNewHasTheSizeAskedForAndTheColourInEveryPixel()
        => Assert.Equal("8\n4\nTrue\n", Runs(
            "Let c = Color(10, 20, 30)",
            "Let img = ImageNew(8, 4, c)",
            "Print(ImageWidth(img))",
            "Print(ImageHeight(img))",
            "Print(Fold(Range(0, 31), True, Fn(ok, k) => ok And ImageColor(img, k Mod 8, Floor(k / 8)) = c))"));

    [Fact]
    public void I2_ImageColorOnAnIndexedImageGivesTheIndex()
        => Assert.Equal("0\n3\n4\n7\n", Runs(
            Eight,
            "Print(ImageColor(ix, 0, 0))",
            "Print(ImageColor(ix, 3, 0))",
            "Print(ImageColor(ix, 0, 1))",
            "Print(ImageColor(ix, 3, 1))"));

    [Theory]
    [InlineData("9, 0", "IMAGECOLOR: position (9, 0) is outside an image of 8 by 4")]
    [InlineData("0, 4", "IMAGECOLOR: position (0, 4) is outside an image of 8 by 4")]
    [InlineData("0 - 1, 0", "IMAGECOLOR: position (-1, 0) is outside an image of 8 by 4")]
    [InlineData("8, 0", "IMAGECOLOR: position (8, 0) is outside an image of 8 by 4")]
    [InlineData("1.5, 0", "IMAGECOLOR: position (1.5, 0) is not a whole number")]
    public void I2_APositionOutsideTheImageStopsImageColor(string at, string message)
        => Assert.Contains(message, Fails($"Print(ImageColor(ImageNew(8, 4, 0), {at}))"));

    [Theory]
    [InlineData("ImageNew(0, 4, 0)", "IMAGENEW: width 0 is outside 1 to 16384")]
    [InlineData("ImageNew(8, 16385, 0)", "IMAGENEW: height 16385 is outside 1 to 16384")]
    [InlineData("ImageNew(8.5, 4, 0)", "IMAGENEW: width 8.5 is not a whole number")]
    [InlineData("ImageNew(8, 0 - 1, 0)", "IMAGENEW: height -1 is outside 1 to 16384")]
    [InlineData("ImageNew(16384, 16384, 0)", "IMAGENEW: 16384 by 16384 is 268435456 pixels, above the limit of 67108864")]
    [InlineData("ImageNew(8193, 8192, 0)", "IMAGENEW: 8193 by 8192 is 67117056 pixels, above the limit of 67108864")]
    [InlineData("ImageFrom(0, 4, Fn(x, y) => 0)", "IMAGEFROM: width 0 is outside 1 to 16384")]
    [InlineData("ImageFrom(4, 4.5, Fn(x, y) => 0)", "IMAGEFROM: height 4.5 is not a whole number")]
    [InlineData("ImageFrom(16384, 16384, Fn(x, y) => 0)", "IMAGEFROM: 16384 by 16384 is 268435456 pixels, above the limit of 67108864")]
    [InlineData("ImageOfBytes(BytesNew(4, 0), 0, 4, \"index\")", "IMAGEOFBYTES: width 0 is outside 1 to 16384")]
    [InlineData("ImageOfBytes(BytesNew(4, 0), 2, 2.5, \"index\")", "IMAGEOFBYTES: height 2.5 is not a whole number")]
    [InlineData("ImageOfBytes(BytesNew(4, 0), 16384, 16384, \"index\")", "IMAGEOFBYTES: 16384 by 16384 is 268435456 pixels, above the limit of 67108864")]
    [InlineData("ImagePart(ImageNew(8, 4, 0), 0, 0, 0, 4)", "IMAGEPART: width 0 is outside 1 to 16384")]
    [InlineData("ImagePart(ImageNew(8, 4, 0), 0, 0, 4, 1.5)", "IMAGEPART: height 1.5 is not a whole number")]
    [InlineData("ScribblerCanvas(0, 4)", "SCRIBBLERCANVAS: width 0 is outside 1 to 16384")]
    [InlineData("ScribblerCanvas(4, 16385)", "SCRIBBLERCANVAS: height 16385 is outside 1 to 16384")]
    [InlineData("ScribblerCanvas(16384, 16384)", "SCRIBBLERCANVAS: 16384 by 16384 is 268435456 pixels, above the limit of 67108864")]
    public void I2_ASideOutside1To16384OrTooManyPixelsStopsEachWordThatMakesAnImage(string expr, string message)
        => Assert.Contains(message, Fails($"Print({expr})"));

    [Fact]
    public void I2_ImagePartHoldsThePixelsItCovers()
        => Assert.Equal("2\n2\n5\n6\nTrue\nTrue\n", Runs(
            Eight,
            "Let part = ImagePart(ix, 1, 1, 2, 1)",
            "Print(ImageWidth(part))",
            "Print(ImageHeight(ImagePart(ix, 0, 0, 1, 2)))",
            "Print(ImageColor(part, 0, 0))",
            "Print(ImageColor(part, 1, 0))",
            "Print(ImagePart(ix, 0, 0, 4, 2) = ix)",
            "Print(ImageColor(ImagePart(ImageColored(ix, Map(Range(0, 7), Fn(i) => Color(i, 0, 0))), 2, 1, 1, 1), 0, 0) = Color(6, 0, 0))"));

    [Theory]
    [InlineData("6, 0, 4, 4", "IMAGEPART: a part of 4 by 4 at (6, 0) runs past the edge of an image of 8 by 4")]
    [InlineData("0, 3, 1, 2", "IMAGEPART: a part of 1 by 2 at (0, 3) runs past the edge of an image of 8 by 4")]
    [InlineData("0 - 1, 0, 1, 1", "IMAGEPART: a part of 1 by 1 at (-1, 0) runs past the edge of an image of 8 by 4")]
    [InlineData("8, 0, 1, 1", "IMAGEPART: a part of 1 by 1 at (8, 0) runs past the edge of an image of 8 by 4")]
    [InlineData("0.5, 0, 1, 1", "IMAGEPART: position (0.5, 0) is not a whole number")]
    public void I2_APartThatReachesOutsideTheImageStopsImagePart(string args, string message)
        => Assert.Contains(message, Fails($"Print(ImagePart(ImageNew(8, 4, 0), {args}))"));

    [Fact]
    public void I2_ImageFlipMirrorsAcrossDownOrBoth()
        => Assert.Equal(
            "Array(3, 2, 1, 0, 7, 6, 5, 4)\nArray(4, 5, 6, 7, 0, 1, 2, 3)\n" +
            "Array(7, 6, 5, 4, 3, 2, 1, 0)\nTrue\nTrue\n", Runs(
            Eight,
            "Print(BytesArray(ImageBytes(ImageFlip(ix, True, False), \"index\")))",
            "Print(BytesArray(ImageBytes(ImageFlip(ix, False, True), \"index\")))",
            "Print(BytesArray(ImageBytes(ImageFlip(ix, True, True), \"index\")))",
            "Print(ImageFlip(ix, False, False) = ix)",
            "Let fc = ImageFrom(3, 2, Fn(x, y) => Color(x, y, 0))",
            "Print(ImageColor(ImageFlip(fc, True, True), 0, 0) = Color(2, 1, 0))"));

    [Fact]
    public void I2_ImageOfCopiesTheBufferWithAlpha255AndLaterDrawingDoesNotChangeIt()
        => Assert.Equal("True\nTrue\nTrue\nTrue\nTrue\n", Runs(
            "Let sc = ScribblerPixel(ScribblerCanvas(3, 2), 1, 1, 10, 20, 30)",
            "Let img = ImageOf(sc)",
            "Print(ImageColor(img, 1, 1) = Color(10, 20, 30))",
            "Print(ImageColor(img, 0, 0) = ColorA(0, 0, 0, 255))",
            "Print(AlphaOf(ImageColor(img, 2, 1)) = 255)",
            "Let later = ScribblerFill(sc, 9, 9, 9)",
            "Print(ImageColor(img, 1, 1) = Color(10, 20, 30))",
            "Print(ImageColor(img, 0, 0) = Color(0, 0, 0))"));

    [Fact]
    public void I2_ImageFromCallsTheFunctionOncePerPixelRowByRowWithXThenY()
    {
        Assert.Equal(
            "0 0\n1 0\n2 0\n0 1\n1 1\n2 1\nTrue\nTrue\n", RunsSrc(string.Join('\n',
            "Def Visit(x As Number, y As Number) As Number",
            "    Print(Str(x) & \" \" & Str(y))",
            "    Color(x, y, x + y)",
            "",
            "Def Main()",
            "    Let img = ImageFrom(3, 2, Visit)",
            "    Print(ImageColor(img, 2, 1) = Color(2, 1, 3))",
            "    Print(ImageColor(img, 0, 0) = Color(0, 0, 0))",
            "")));
        Assert.Contains("IMAGEFROM: the function must yield exactly one value",
                        Fails("Print(ImageFrom(2, 2, Fn(x, y) => Drop(0)))"));
        Assert.Contains("IMAGEFROM: the function must yield exactly one value",
                        Fails("Print(ImageFrom(2, 2, Fn(x, y) => Dup(0)))"));
        Assert.Contains("BYTEAT: position 9 is outside a value of 1 bytes",
                        Fails("Print(ImageFrom(2, 2, Fn(x, y) => ByteAt(BytesNew(1, 0), 9)))"));
        Assert.Contains("IMAGEFROM expects a QUOTATION, got NUMBER",
                        Fails("Print(ImageFrom(2, 2, 7))"));
    }

    [Fact]
    public void I2_ImageColoredTakesEntryIPlus1OfThePaletteAndPastTheEndIsSeeThrough()
    {
        Assert.Equal("Image(4, 2)\nTrue\nTrue\nTrue\n0\nTrue\n", Runs(
            Eight,
            "Let pal = { Color(0, 0, 0), Color(1, 1, 1), Color(2, 2, 2) }",
            "Let full = ImageColored(ix, pal)",
            "Print(full)",
            "Print(ImageColor(full, 0, 0) = Color(0, 0, 0))",
            "Print(ImageColor(full, 1, 0) = Color(1, 1, 1))",
            "Print(ImageColor(full, 2, 0) = Color(2, 2, 2))",
            "Print(ImageColor(full, 3, 0))",
            "Print(ImageColored(ix, ToArray(pal)) = full)"));
        Assert.Contains("IMAGECOLORED: the image is full colour, and this word colours an indexed one",
                        Fails("Print(ImageColored(ImageNew(2, 2, 0), { 0 }))"));
        Assert.Contains("IMAGECOLORED expects a LIST or ARRAY, got NUMBER",
                        Fails("Print(ImageColored(ImageOfBytes(BytesNew(4, 0), 2, 2, \"index\"), 7))"));
    }

    [Fact]
    public void I2_EqualImagesAreEqualTheTwoKindsNeverAreAndPrintNamesTheIndexFormat()
        => Assert.Equal("True\nFalse\nFalse\nFalse\nTrue\nFalse\nImage(8, 4)\nImage(8, 4, \"index\")\nFalse\n", Runs(
            "Let a = ImageNew(8, 4, Color(1, 2, 3))",
            "Print(a = ImageFrom(8, 4, Fn(x, y) => Color(1, 2, 3)))",
            "Print(a = ImageNew(8, 4, Color(1, 2, 4)))",
            "Print(a = ImageNew(4, 8, Color(1, 2, 3)))",
            "Print(a = ImageNew(8, 3, Color(1, 2, 3)))",
            "Let ix = ImageOfBytes(BytesNew(32, 5), 8, 4, \"index\")",
            "Print(ix = ImageOfBytes(BytesNew(32, 5), 8, 4, \"index\"))",
            "Print(ix = ImageOfBytes(BytesNew(32, 6), 8, 4, \"index\"))",
            "Print(a)",
            "Print(ix)",
            "Print(ImageColored(ix, { 0 }) = ix)"));

    // ---- I3 bytes to an image and back --------------------------------------

    [Fact]
    public void I3_ImageOfBytesTakesOneByteAsOneIndexRowByRowFromTheTop()
    {
        Assert.Equal("Image(4, 2, \"index\")\n0\n3\n4\n7\n", Runs(
            Eight,
            "Print(ix)",
            "Print(ImageColor(ix, 0, 0))",
            "Print(ImageColor(ix, 3, 0))",
            "Print(ImageColor(ix, 0, 1))",
            "Print(ImageColor(ix, 3, 1))"));
        Assert.Contains("IMAGEOFBYTES: format \"rgb\" is not known; the one format is \"index\"",
                        Fails("Print(ImageOfBytes(BytesNew(8, 0), 4, 2, \"rgb\"))"));
        Assert.Contains("IMAGEOFBYTES: format \"INDEX\" is not known; the one format is \"index\"",
                        Fails("Print(ImageOfBytes(BytesNew(8, 0), 4, 2, \"INDEX\"))"));
        Assert.Contains("IMAGEOFBYTES expects a STRING, got NUMBER",
                        Fails("Print(ImageOfBytes(BytesNew(8, 0), 4, 2, 1))"));
        Assert.Contains("IMAGEOFBYTES expects BYTES, got STRING",
                        Fails("Print(ImageOfBytes(\"ABCDEFGH\", 4, 2, \"index\"))"));
    }

    [Fact]
    public void I3_ALengthThatIsNotWidthTimesHeightStopsImageOfBytes()
    {
        Assert.Contains("IMAGEOFBYTES: 100 bytes cannot make an image of 8 by 4, which needs 32",
                        Fails("Print(ImageOfBytes(BytesNew(100, 0), 8, 4, \"index\"))"));
        Assert.Contains("IMAGEOFBYTES: 0 bytes cannot make an image of 1 by 1, which needs 1",
                        Fails("Print(ImageOfBytes(BytesNew(0, 0), 1, 1, \"index\"))"));
    }

    [Fact]
    public void I3_TheSidesAreCheckedBeforeTheLength()
        => Assert.Contains("IMAGEOFBYTES: width 0 is outside 1 to 16384",
                           Fails("Print(ImageOfBytes(BytesNew(100, 0), 0, 4, \"index\"))"));

    [Fact]
    public void I3_BytesToAnImageAndBackGiveTheSameBytes()
        => Assert.Equal("True\nTrue\nTrue\n", Runs(
            "Let b = BytesOf(Map(Range(1, 20480), Fn(n) => n Mod 256))",
            "Print(ImageBytes(ImageOfBytes(b, 640, 32, \"index\"), \"index\") = b)",
            "Let one = BytesOf({ 200 })",
            "Print(ImageBytes(ImageOfBytes(one, 1, 1, \"index\"), \"index\") = one)",
            "Print(BytesLen(ImageBytes(ImageOfBytes(BytesNew(65536, 7), 256, 256, \"index\"), \"index\")) = 65536)"));

    [Fact]
    public void I3_AnImageToBytesAndBackGivesAnEqualImage()
        => Assert.Equal("True\nTrue\n", Runs(
            Eight,
            "Print(ImageOfBytes(ImageBytes(ix, \"index\"), 4, 2, \"index\") = ix)",
            "Let flipped = ImageFlip(ix, True, True)",
            "Print(ImageOfBytes(ImageBytes(flipped, \"index\"), 4, 2, \"index\") = flipped)"));

    [Fact]
    public void I3_AFullColourImageHasNoBytes()
    {
        Assert.Contains("IMAGEBYTES: the image is full colour, and only an indexed image has bytes",
                        Fails("Print(ImageBytes(ImageNew(2, 2, 0), \"index\"))"));
        Assert.Contains("IMAGEBYTES: the image is full colour, and only an indexed image has bytes",
                        Fails(Eight, "Print(ImageBytes(ImageColored(ix, { 0 }), \"index\"))"));
    }

    [Fact]
    public void I3_ANameOtherThanIndexStopsImageBytesAsItStopsImageOfBytes()
    {
        Assert.Contains("IMAGEBYTES: format \"rgb\" is not known; the one format is \"index\"",
                        Fails(Eight, "Print(ImageBytes(ix, \"rgb\"))"));
        Assert.Contains("IMAGEBYTES expects a STRING, got NUMBER",
                        Fails(Eight, "Print(ImageBytes(ix, 0))"));
    }
}
