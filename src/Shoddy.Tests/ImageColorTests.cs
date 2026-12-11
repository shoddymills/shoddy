// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Runtime;

namespace Shoddy.Tests;

/// <summary>
/// Story I1 of the image epic, whose words were built for an emulated
/// screen and are kept in the runtime: a colour is one Number that packs
/// red, green, blue and alpha. Each test is named for its criterion. A
/// stop is asserted by its exact text, as every Bytes stop is, and the
/// same text is on docs/errors.html.
///
/// (In "golden" because Fails redirects Console.Error.)
/// </summary>
[Collection("golden")]
public class ImageColorTests
{
    static string Runs(params string[] lines) => BytesPrograms.Runs(lines);
    static string Fails(params string[] lines) => BytesPrograms.Fails(BytesPrograms.Body(lines));

    [Fact]
    public void I1_ColorGivesItsFourPartsBackWithAlpha255()
        => Assert.Equal("255\n128\n0\n255\n", Runs(
            "Let c = Color(255, 128, 0)",
            "Print(RedOf(c))",
            "Print(GreenOf(c))",
            "Print(BlueOf(c))",
            "Print(AlphaOf(c))"));

    [Fact]
    public void I1_ColorAGivesItsFourPartsBack()
        => Assert.Equal("1\n2\n3\n4\n", Runs(
            "Let c = ColorA(1, 2, 3, 4)",
            "Print(RedOf(c))",
            "Print(GreenOf(c))",
            "Print(BlueOf(c))",
            "Print(AlphaOf(c))"));

    [Fact]
    public void I1_TheNumberPacksRedHighestAndAlphaLowest()
        => Assert.Equal("4286578943\nTrue\nTrue\n0\nTrue\n", Runs(
            "Print(Color(255, 128, 0))",
            "Print(ColorA(9, 8, 7, 6) = ((9 * 256 + 8) * 256 + 7) * 256 + 6)",
            "Print(Color(9, 8, 7) = ColorA(9, 8, 7, 255))",
            "Print(ColorA(0, 0, 0, 0))",
            "Print(ColorA(255, 255, 255, 255) = 4294967295)"));

    [Fact]
    public void I1_APartIsCutTowardZeroHeldTo0And255AndNaNIs0()
        => Assert.Equal("1\n254\n0\n255\n0\n255\n0\n", Runs(
            "Print(RedOf(Color(1.9, 0, 0)))",
            "Print(GreenOf(Color(0, 254.99, 0)))",
            "Print(BlueOf(Color(0, 0, 0 - 7)))",
            "Print(RedOf(Color(300, 0, 0)))",
            "Print(GreenOf(Color(0, Exp(1000) - Exp(1000), 0)))",
            "Print(BlueOf(Color(0, 0, Exp(1000))))",
            "Print(AlphaOf(ColorA(0, 0, 0, 0 - Exp(1000))))"));

    [Fact]
    public void I1_ColorsFromTheSamePartsAreEqualAndAPaletteIsAnArrayOfNumbers()
        => Assert.Equal("True\nFalse\nTrue\nArray(255, 4294967295)\n", Runs(
            "Print(Color(1, 2, 3) = Color(1, 2, 3))",
            "Print(Color(1, 2, 3) = Color(1, 2, 4))",
            "Print(ColorA(1, 2, 3, 4) <> Color(1, 2, 3))",
            "Print(ToArray({ Color(0, 0, 0), Color(255, 255, 255) }))"));

    [Theory]
    [InlineData("ImageNew(2, 2, 1.5)", "IMAGENEW: colour 1.5 is not a whole number")]
    [InlineData("ImageNew(2, 2, 0 - 1)", "IMAGENEW: colour -1 is outside 0 to 4294967295")]
    [InlineData("ImageNew(2, 2, 4294967296)", "IMAGENEW: colour 4294967296 is outside 0 to 4294967295")]
    [InlineData("ImageNew(2, 2, \"red\")", "IMAGENEW expects a NUMBER, got STRING")]
    [InlineData("RedOf(0.5)", "REDOF: colour 0.5 is not a whole number")]
    [InlineData("GreenOf(0 - 1)", "GREENOF: colour -1 is outside 0 to 4294967295")]
    [InlineData("BlueOf(Exp(1000))", "BLUEOF: colour inf is not a whole number")]
    [InlineData("AlphaOf(\"A\")", "ALPHAOF expects a NUMBER, got STRING")]
    [InlineData("ImageColored(ImageOfBytes(BytesNew(4, 0), 2, 2, \"index\"), { 2.5 })", "IMAGECOLORED: colour 2.5 is not a whole number")]
    [InlineData("ImageColored(ImageOfBytes(BytesNew(4, 0), 2, 2, \"index\"), ToArray({ 0 - 2 }))", "IMAGECOLORED: colour -2 is outside 0 to 4294967295")]
    [InlineData("ImageColored(ImageOfBytes(BytesNew(4, 0), 2, 2, \"index\"), { \"A\" })", "IMAGECOLORED expects a NUMBER, got STRING")]
    [InlineData("ImageFrom(2, 2, Fn(x, y) => 1.5)", "IMAGEFROM: colour 1.5 is not a whole number")]
    [InlineData("ImageFrom(2, 2, Fn(x, y) => \"A\")", "IMAGEFROM expects a NUMBER, got STRING")]
    [InlineData("ScribblerIndexed(ScribblerCanvas(4, 4), ImageOfBytes(BytesNew(4, 0), 2, 2, \"index\"), 0, 0, 4, 4, { 0 - 1 })", "SCRIBBLERINDEXED: colour -1 is outside 0 to 4294967295")]
    [InlineData("ScribblerIndexed(ScribblerCanvas(4, 4), ImageOfBytes(BytesNew(4, 0), 2, 2, \"index\"), 0, 0, 4, 4, { True })", "SCRIBBLERINDEXED expects a NUMBER, got BOOLEAN")]
    public void I1_AColourThatIsNotAWholeNumberFrom0To4294967295StopsUnderTheWordsOwnName(string expr, string message)
        => Assert.Contains(message, Fails($"Print({expr})"));
}
