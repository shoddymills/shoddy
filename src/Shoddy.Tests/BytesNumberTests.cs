// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

namespace Shoddy.Tests;

/// <summary>
/// Numbers read from and written to bytes by kind: stories S3.1 and S3.2
/// of the bytes feature file. Each test is named for its story.
///
/// A kind is a short text name such as "u16le": how many bytes, whether
/// the number can be negative, and which end comes first. The answers a
/// suite can assert are in tst/bytestest.shoddy as well. Each stop is
/// here, with its message fixed, as the same text is on docs/errors.html.
///
/// (In "golden" because Fails redirects Console.Error.)
/// </summary>
[Collection("golden")]
public class BytesNumberTests
{
    /// <summary>The fourteen kinds, in the order the stop lists them.</summary>
    const string Kinds = "u8, i8, u16le, u16be, i16le, i16be, u32le, u32be, i32le, i32be, f32le, f32be, f64le, f64be";

    static readonly string[] AllKinds = Kinds.Split(", ");

    static string Fails(params string[] lines) => BytesPrograms.Fails(BytesPrograms.Body(lines));
    static string Runs(params string[] lines) => BytesPrograms.Runs(lines);

    // ---- S3.1 numbers by kind ---------------------------------------------

    [Fact]
    public void S3_1_ThereAreFourteenKindsAndANameIsMatchedInAnyCase()
    {
        // Every kind reads a 0 out of zero bytes, and every kind is
        // written and read back at 1. A name in upper or mixed case is the
        // same kind as in lower case.
        var lines = new List<string> { "Let z = BytesNew(8, 0)" };
        foreach (string kind in AllKinds)
            lines.Add($"Print(BytesNum(z, 1, \"{kind}\") + BytesNum(BytesPutNum(z, 1, \"{kind}\", 1), 1, \"{kind}\"))");
        lines.Add("Let b = BytesOf({ 52, 18 })");
        lines.Add("Print(BytesNum(b, 1, \"U16LE\"))");
        lines.Add("Print(BytesNum(b, 1, \"u16Be\"))");
        lines.Add("Print(BytesPutNum(z, 1, \"I32BE\", 0 - 2) = BytesPutNum(z, 1, \"i32be\", 0 - 2))");
        Assert.Equal(string.Concat(Enumerable.Repeat("1\n", 14)) + "4660\n13330\nTrue\n", Runs(lines.ToArray()));
    }

    [Theory]
    [InlineData("BytesNum(b, 1, \"u16\")", "BYTESNUM: kind 'u16' is not one of " + Kinds)]
    [InlineData("BytesNum(b, 1, \"u8le\")", "BYTESNUM: kind 'u8le' is not one of " + Kinds)]
    [InlineData("BytesNum(b, 1, \"u64le\")", "BYTESNUM: kind 'u64le' is not one of " + Kinds)]
    [InlineData("BytesNum(b, 1, \"\")", "BYTESNUM: kind '' is not one of " + Kinds)]
    [InlineData("BytesNum(b, 1, \" u8\")", "BYTESNUM: kind ' u8' is not one of " + Kinds)]
    [InlineData("BytesPutNum(b, 1, \"f16le\", 1)", "BYTESPUTNUM: kind 'f16le' is not one of " + Kinds)]
    [InlineData("BytesNums(b, \"U16\")", "BYTESNUMS: kind 'U16' is not one of " + Kinds)]
    [InlineData("BytesOfNums({ 1 }, \"byte\")", "BYTESOFNUMS: kind 'byte' is not one of " + Kinds)]
    [InlineData("BytesNum(b, 1, 16)", "BYTESNUM expects a STRING, got NUMBER")]
    [InlineData("BytesNum(\"AB\", 1, \"u8\")", "BYTESNUM expects BYTES, got STRING")]
    public void S3_1_AnyOtherKindNameStopsWithAMessageThatListsTheFourteen(string call, string message)
        => Assert.Contains(message, Fails("Let b = BytesOf({ 52, 18, 0, 0 })", $"Print({call})"));

    [Fact]
    public void S3_1_TheBytes52And18AreU16le4660AndU16be13330()
        => Assert.Equal("4660\n13330\n", Runs(
            "Let b = BytesOf({ 52, 18 })",
            "Print(BytesNum(b, 1, \"u16le\"))",
            "Print(BytesNum(b, 1, \"u16be\"))"));

    [Fact]
    public void S3_1_TheBytes255And255AreI16leMinus1AndU16le65535()
        => Assert.Equal("-1\n65535\n", Runs(
            "Let b = BytesOf({ 255, 255 })",
            "Print(BytesNum(b, 1, \"i16le\"))",
            "Print(BytesNum(b, 1, \"u16le\"))"));

    [Fact]
    public void S3_1_TheBytesOfOneAsF32leAndAsF64leRead1()
        => Assert.Equal("1\n1\n", Runs(
            "Print(BytesNum(BytesOf({ 0, 0, 128, 63 }), 1, \"f32le\"))",
            "Print(BytesNum(BytesOf({ 0, 0, 0, 0, 0, 0, 240, 63 }), 1, \"f64le\"))"));

    [Fact]
    public void S3_1_BytesPutNumWrites250AsU16beInto0And250()
        => Assert.Equal("Array(0, 250, 9)\nArray(9, 9, 9)\n", Runs(
            "Let b = BytesNew(3, 9)",
            "Print(BytesArray(BytesPutNum(b, 1, \"u16be\", 250)))",
            "Print(BytesArray(b))"));

    [Theory]
    [InlineData("\"u16le\", 70000", "BYTESPUTNUM: value 70000 is outside 0 to 65535, the range of u16le")]
    [InlineData("\"u8\", 0 - 1", "BYTESPUTNUM: value -1 is outside 0 to 255, the range of u8")]
    [InlineData("\"i8\", 128", "BYTESPUTNUM: value 128 is outside -128 to 127, the range of i8")]
    [InlineData("\"i8\", 0 - 129", "BYTESPUTNUM: value -129 is outside -128 to 127, the range of i8")]
    [InlineData("\"u32le\", 4294967296", "BYTESPUTNUM: value 4294967296 is outside 0 to 4294967295, the range of u32le")]
    [InlineData("\"i32le\", 2147483648", "BYTESPUTNUM: value 2147483648 is outside -2147483648 to 2147483647, the range of i32le")]
    [InlineData("\"i16be\", 32768", "BYTESPUTNUM: value 32768 is outside -32768 to 32767, the range of i16be")]
    [InlineData("\"u16le\", 1.5", "BYTESPUTNUM: value 1.5 is not a whole number")]
    [InlineData("\"i32be\", 0.25", "BYTESPUTNUM: value 0.25 is not a whole number")]
    [InlineData("\"u8\", Exp(1000)", "BYTESPUTNUM: value inf is not a whole number")]
    [InlineData("\"f32le\", 1e39", "BYTESPUTNUM: value 1e+39 is outside the range of f32le")]
    [InlineData("\"f32be\", 0 - 1e39", "BYTESPUTNUM: value -1e+39 is outside the range of f32be")]
    [InlineData("\"f32le\", Exp(1000)", "BYTESPUTNUM: value inf is not a finite number")]
    [InlineData("\"f64le\", Exp(1000) - Exp(1000)", "BYTESPUTNUM: value nan is not a finite number")]
    [InlineData("\"u8\", \"7\"", "BYTESPUTNUM expects a NUMBER, got STRING")]
    public void S3_1_ANumberTheKindCannotHoldStopsBytesPutNum(string args, string message)
        => Assert.Contains(message, Fails("Let b = BytesNew(8, 0)", $"Print(BytesPutNum(b, 1, {args}))"));

    [Fact]
    public void S3_1_TheEdgesOfEachWholeNumberKindAreHeld()
        => Assert.Equal("Array(127, 128)\n127\n-128\nArray(255, 255, 255, 255)\n4294967295\n" +
                        "Array(0, 0, 0, 128)\n-2147483648\n255\n-32768\n", Runs(
            "Let z = BytesNew(4, 0)",
            "Let i8s = BytesPutNum(BytesPutNum(BytesNew(2, 0), 1, \"i8\", 127), 2, \"i8\", 0 - 128)",
            "Print(BytesArray(i8s))",
            "Print(BytesNum(i8s, 1, \"i8\"))",
            "Print(BytesNum(i8s, 2, \"i8\"))",
            "Print(BytesArray(BytesPutNum(z, 1, \"u32le\", 4294967295)))",
            "Print(BytesNum(BytesPutNum(z, 1, \"u32le\", 4294967295), 1, \"u32le\"))",
            "Print(BytesArray(BytesPutNum(z, 1, \"i32le\", 0 - 2147483648)))",
            "Print(BytesNum(BytesPutNum(z, 1, \"i32le\", 0 - 2147483648), 1, \"i32le\"))",
            "Print(BytesNum(BytesPutNum(z, 1, \"u8\", 255), 1, \"u8\"))",
            "Print(BytesNum(BytesPutNum(z, 1, \"i16be\", 0 - 32768), 1, \"i16be\"))"));

    [Fact]
    public void S3_1_HalfIsHeldExactlyAsF32leAndATenthIsTheNearest32BitValue()
        => Assert.Equal("Array(0, 0, 0, 63)\n0.5\nArray(205, 204, 204, 61)\nTrue\nTrue\n", Runs(
            "Let z = BytesNew(4, 0)",
            "Let half = BytesPutNum(z, 1, \"f32le\", 0.5)",
            "Print(BytesArray(half))",
            "Print(BytesNum(half, 1, \"f32le\"))",
            "Let tenth = BytesPutNum(z, 1, \"f32le\", 0.1)",
            "Print(BytesArray(tenth))",
            "Print(BytesPutNum(z, 1, \"f32le\", BytesNum(tenth, 1, \"f32le\")) = tenth)",
            "Rem the nearest 32-bit value is not 0.1 itself",
            "Print(BytesNum(tenth, 1, \"f32le\") <> 0.1)"));

    [Theory]
    [InlineData("BytesNum(b, 2, \"u16le\")", "BYTESNUM: 2 bytes from position 2 run past the end of a value of 2 bytes")]
    [InlineData("BytesNum(b, 1, \"f32le\")", "BYTESNUM: 4 bytes from position 1 run past the end of a value of 2 bytes")]
    [InlineData("BytesNum(b, 3, \"u8\")", "BYTESNUM: 1 bytes from position 3 run past the end of a value of 2 bytes")]
    [InlineData("BytesNum(b, 0, \"u8\")", "BYTESNUM: start 0 is below 1")]
    [InlineData("BytesNum(b, 1.5, \"u8\")", "BYTESNUM: start 1.5 is not a whole number")]
    [InlineData("BytesNum(BytesNew(0, 0), 1, \"u8\")", "BYTESNUM: 1 bytes from position 1 run past the end of a value of 0 bytes")]
    [InlineData("BytesPutNum(b, 2, \"u16be\", 1)", "BYTESPUTNUM: 2 bytes from position 2 run past the end of a value of 2 bytes")]
    [InlineData("BytesPutNum(b, 1, \"f64le\", 1)", "BYTESPUTNUM: 8 bytes from position 1 run past the end of a value of 2 bytes")]
    [InlineData("BytesPutNum(b, 0, \"u8\", 1)", "BYTESPUTNUM: start 0 is below 1")]
    public void S3_1_APositionWhereTheNumberWouldRunPastTheEndStopsBothWords(string call, string message)
        => Assert.Contains(message, Fails("Let b = BytesOf({ 1, 2 })", $"Print({call})"));

    [Theory]
    [InlineData("BytesNum(BytesOf({ 0, 0, 128, 127 }), 1, \"f32le\")", "BYTESNUM: the f32le at position 1 is infinite or not a number")]
    [InlineData("BytesNum(BytesOf({ 0, 0, 128, 255 }), 1, \"F32LE\")", "BYTESNUM: the f32le at position 1 is infinite or not a number")]
    [InlineData("BytesNum(BytesOf({ 0, 0, 192, 127 }), 1, \"f32le\")", "BYTESNUM: the f32le at position 1 is infinite or not a number")]
    [InlineData("BytesNum(BytesOf({ 9, 127, 128, 0, 0 }), 2, \"f32be\")", "BYTESNUM: the f32be at position 2 is infinite or not a number")]
    [InlineData("BytesNum(BytesOf({ 0, 0, 0, 0, 0, 0, 240, 127 }), 1, \"f64le\")", "BYTESNUM: the f64le at position 1 is infinite or not a number")]
    [InlineData("BytesNum(BytesOf({ 127, 248, 0, 0, 0, 0, 0, 1 }), 1, \"f64be\")", "BYTESNUM: the f64be at position 1 is infinite or not a number")]
    [InlineData("BytesNums(BytesOf({ 0, 0, 128, 63, 0, 0, 128, 127 }), \"f32le\")", "BYTESNUMS: the f32le at position 5 is infinite or not a number")]
    public void S3_1_BytesThatHoldANumberThatIsNotFiniteStopBytesNum(string call, string message)
        => Assert.Contains(message, Fails($"Print({call})"));

    // ---- S3.2 many numbers at once ------------------------------------------

    [Fact]
    public void S3_2_BytesNumsReadsTheNumbersOneAfterAnotherAndAnEmptyValueGivesAnEmptyArray()
        => Assert.Equal("Array(4660, 13330, 1)\nArray()\nArray(1, 1)\nArray(-1, 258)\n", Runs(
            "Print(BytesNums(BytesOf({ 52, 18, 18, 52, 1, 0 }), \"u16le\"))",
            "Print(BytesNums(BytesNew(0, 0), \"f64be\"))",
            "Print(BytesNums(BytesOf({ 0, 0, 128, 63, 0, 0, 128, 63 }), \"f32le\"))",
            "Print(BytesNums(BytesOf({ 255, 255, 1, 2 }), \"i16be\"))"));

    [Theory]
    [InlineData("BytesOf({ 1, 2, 3 })", "u16le", "BYTESNUMS: a value of 3 bytes is not a whole number of u16le, which are 2 bytes each")]
    [InlineData("BytesNew(10, 0)", "F64BE", "BYTESNUMS: a value of 10 bytes is not a whole number of f64be, which are 8 bytes each")]
    [InlineData("BytesNew(5, 0)", "i32le", "BYTESNUMS: a value of 5 bytes is not a whole number of i32le, which are 4 bytes each")]
    public void S3_2_ALengthThatIsNotAWholeNumberOfThemStopsBytesNums(string value, string kind, string message)
        => Assert.Contains(message, Fails($"Print(BytesNums({value}, \"{kind}\"))"));

    [Fact]
    public void S3_2_BytesNumsOfBytesOfNumsGivesTheNumbersBackForEveryKind()
    {
        // 0, 1 and 100 for every kind; -1 and -100 where a kind can be
        // negative; 0.5 and -2.25 for the float kinds. Each of those is a
        // 32-bit float exactly, so the round trip is exact for f32 too.
        var lines = new List<string>();
        foreach (string kind in AllKinds)
        {
            var xs = new List<string> { "0", "1", "100" };
            if (kind[0] != 'u') xs.AddRange(new[] { "0 - 1", "0 - 100" });
            if (kind[0] == 'f') xs.AddRange(new[] { "0.5", "0 - 2.25" });
            string list = "{ " + string.Join(", ", xs) + " }";
            lines.Add($"Print(BytesNums(BytesOfNums({list}, \"{kind}\"), \"{kind}\") = ToArray({list}))");
            lines.Add($"Print(BytesLen(BytesOfNums({list}, \"{kind}\")))");
        }
        lines.Add("Print(BytesOfNums({ }, \"u32be\") = BytesNew(0, 0))");
        lines.Add("Print(BytesOfNums(ToArray({ 1, 2 }), \"u16le\") = BytesOf({ 1, 0, 2, 0 }))");
        string want = string.Concat(AllKinds.Select(k =>
            "True\n" + ((k[0] == 'u' ? 3 : k[0] == 'i' ? 5 : 7) * Size(k)) + "\n")) + "True\nTrue\n";
        Assert.Equal(want, Runs(lines.ToArray()));
    }

    [Theory]
    [InlineData("BytesOfNums({ 1, 256 }, \"u8\")", "BYTESOFNUMS: value 256 is outside 0 to 255, the range of u8")]
    [InlineData("BytesOfNums({ 0.5 }, \"i16le\")", "BYTESOFNUMS: value 0.5 is not a whole number")]
    [InlineData("BytesOfNums({ 1, \"A\" }, \"u8\")", "BYTESOFNUMS expects a NUMBER, got STRING")]
    [InlineData("BytesOfNums(7, \"u8\")", "BYTESOFNUMS expects a LIST or ARRAY, got NUMBER")]
    [InlineData("BytesOfNums({ 1e39 }, \"f32le\")", "BYTESOFNUMS: value 1e+39 is outside the range of f32le")]
    public void S3_2_BytesOfNumsChecksEachNumberAsBytesPutNumDoes(string call, string message)
        => Assert.Contains(message, Fails($"Print({call})"));

    static int Size(string kind) => kind[1] == '8' ? 1 : kind[1] == '1' ? 2 : kind.StartsWith("f64") ? 8 : 4;
}
