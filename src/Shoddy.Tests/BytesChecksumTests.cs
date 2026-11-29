// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using Shoddy.Compiler;
using Shoddy.Runtime;

namespace Shoddy.Tests;

/// <summary>
/// Checksums over bytes, and Bool's names for the common ones: stories
/// S3.6 and S3.7 of the bytes feature file. Then S1.7's checklist for the
/// seventeen builtins of slice 3. Each test is named for its story.
///
/// THE FIGURES. Every CRC answer below is the check value in Greg Cook's
/// catalogue of parametrised CRC algorithms, the CRC of the nine bytes of
/// the text 123456789. Spike S0.6 checked each one against the catalogue
/// and against a Shoddy program that worked them out a bit at a time.
///
/// A RECORDED MESSAGE, AND NO DEVICE. The Modbus reply is the frame Frame's
/// fourth outcome check names: a reply that a device sent, held here as the
/// hex text a log would show, taken apart and its checksum checked.
///
/// (In "golden" because Fails redirects Console.Error.)
/// </summary>
[Collection("golden")]
public class BytesChecksumTests
{
    const string Nine = "Let b = BytesOfText(\"123456789\")";
    const string Crc32 = "32, 79764919, 4294967295, True, True, 4294967295";
    const string Modbus = "16, 32773, 65535, True, True, 0";
    const string Ccitt = "16, 4129, 65535, False, False, 0";
    const string Crc8 = "8, 7, 0, False, False, 0";

    static string Fails(params string[] lines) => BytesPrograms.Fails(BytesPrograms.Body(lines));
    static string Runs(params string[] lines) => BytesPrograms.Runs(lines);

    // ---- S3.6 checksums -------------------------------------------------------

    [Fact]
    public void S3_6_TheNineBytesOf123456789Sum221AndXorTo49()
        => Assert.Equal("221\n49\n", Runs(Nine, "Print(BytesSum(b))", "Print(BytesXorAll(b))"));

    [Fact]
    public void S3_6_The32BitCallGivesCBF43926TheCrcOfZipAndPng()
        => Assert.Equal("3421780262\nCBF43926\n", BytesPrograms.RunsSrc(BytesPrograms.IncludeBool + BytesPrograms.Body(
            Nine,
            $"Print(BytesCrc(b, {Crc32}))",
            $"Print(BoolHex(BytesCrc(b, {Crc32})))")));

    [Fact]
    public void S3_6_TheModbusCallGives4B37TheCcittFalseCall29B1AndThe8BitCallF4()
        => Assert.Equal("19255\n10673\n244\n", Runs(
            Nine,
            $"Print(BytesCrc(b, {Modbus}))",
            $"Print(BytesCrc(b, {Ccitt}))",
            $"Print(BytesCrc(b, {Crc8}))"));

    [Theory]
    [InlineData("BytesCrc(b, 7, 1, 0, False, False, 0)", "BYTESCRC: width 7 is not 8, 16 or 32")]
    [InlineData("BytesCrc(b, 64, 1, 0, False, False, 0)", "BYTESCRC: width 64 is not 8, 16 or 32")]
    [InlineData("BytesCrc(b, 16.5, 1, 0, False, False, 0)", "BYTESCRC: width 16.5 is not 8, 16 or 32")]
    [InlineData("BytesCrc(b, 8, 256, 0, False, False, 0)", "BYTESCRC: poly 256 is outside 0 to 255")]
    [InlineData("BytesCrc(b, 8, 0 - 1, 0, False, False, 0)", "BYTESCRC: poly -1 is outside 0 to 255")]
    [InlineData("BytesCrc(b, 8, 7.5, 0, False, False, 0)", "BYTESCRC: poly 7.5 is not a whole number")]
    [InlineData("BytesCrc(b, 16, 4129, 65536, False, False, 0)", "BYTESCRC: init 65536 is outside 0 to 65535")]
    [InlineData("BytesCrc(b, 16, 4129, 0.5, False, False, 0)", "BYTESCRC: init 0.5 is not a whole number")]
    [InlineData("BytesCrc(b, 32, 1, 0, True, True, 4294967296)", "BYTESCRC: xorOut 4294967296 is outside 0 to 4294967295")]
    [InlineData("BytesCrc(b, 32, 1, 0, True, True, Exp(1000))", "BYTESCRC: xorOut inf is not a whole number")]
    [InlineData("BytesCrc(b, 16, 1, 0, 1, True, 0)", "BYTESCRC expects a BOOLEAN, got NUMBER")]
    [InlineData("BytesCrc(\"123\", 16, 1, 0, True, True, 0)", "BYTESCRC expects BYTES, got STRING")]
    public void S3_6_AWidthThatIsNot8Or16Or32OrASettingThatDoesNotFitStopsBytesCrc(string call, string message)
        => Assert.Contains(message, Fails(Nine, $"Print({call})"));

    [Fact]
    public void S3_6_AnEmptyValueSumsAndXorsTo0AndTheFourCallsGive0And65535And65535And0()
        // The 32-bit call gives 0 because the final XOR undoes the start value.
        => Assert.Equal("0\n0\n0\n65535\n65535\n0\n", Runs(
            "Let b = BytesNew(0, 0)",
            "Print(BytesSum(b))",
            "Print(BytesXorAll(b))",
            $"Print(BytesCrc(b, {Crc32}))",
            $"Print(BytesCrc(b, {Modbus}))",
            $"Print(BytesCrc(b, {Ccitt}))",
            $"Print(BytesCrc(b, {Crc8}))"));

    [Fact]
    public void S3_6_TheCrcOfEachChunkThatTheRuntimesPngWriterMadeEqualsTheCrcStoredAfterIt()
    {
        // A small picture through the writer SCRIBBLERSAVE uses. Each chunk
        // is a length, a type and data, and a CRC-32 over the type and the
        // data. The Shoddy program walks every chunk and checks each one.
        var rgba = new byte[5 * 3 * 4];
        for (int i = 0; i < rgba.Length; i++) rgba[i] = (byte)(i * 37 + 11);
        string path = Path.Combine(BytesPrograms.TempDir(), "picture.png");
        File.WriteAllBytes(path, Png.Encode(rgba, 5, 3));

        Assert.Equal("True\n3\n", BytesPrograms.RunsSrc(BytesPrograms.J(
            "Rem The chunks from position at, counted. A chunk whose CRC is",
            "Rem wrong answers its position, made negative.",
            "Def Chunks(b As Bytes, at As Number, n As Number) As Number",
            "    If at > BytesLen(b) Then",
            "        n",
            "    Else",
            "        Let size = BytesNum(b, at, \"u32be\")",
            $"        Let crc = BytesCrc(BytesPart(b, at + 4, size + 4), {Crc32})",
            "        If crc = BytesNum(b, at + 8 + size, \"u32be\") Then",
            "            Chunks(b, at + 12 + size, n + 1)",
            "        Else",
            "            0 - at",
            "",
            "Def Main()",
            $"    Let png = ReadBytes(\"{BytesPrograms.Esc(path)}\")",
            "    Print(BytesStarts(png, BytesOf({ 137, 80, 78, 71, 13, 10, 26, 10 })))",
            "    Print(Chunks(png, 9, 0))")));
    }

    [Fact]
    public void S3_6_ARecordedModbusReplyIsTakenApartAndItsChecksumChecked()
    {
        // The reply to a read of one holding register: address 1, function
        // 3, a count of 2 bytes, the value hex 1234, and the CRC. Modbus
        // sends the CRC low byte first.
        Assert.Equal("1\n3\n2\n4660\n13237\n13237\nTrue\n", BytesPrograms.RunsSrc(BytesPrograms.J(
            "Def Reply(r As Result) As Bytes",
            "    Select Case r",
            "        Case Ok(b)",
            "            b",
            "        Case Else",
            "            BytesNew(0, 0)",
            "",
            "Def Main()",
            "    Let frame = Reply(BytesFromHex(\"01 03 02 12 34 B5 33\"))",
            "    Print(BytesNum(frame, 1, \"u8\"))",
            "    Print(BytesNum(frame, 2, \"u8\"))",
            "    Print(BytesNum(frame, 3, \"u8\"))",
            "    Print(BytesNum(frame, 4, \"u16be\"))",
            $"    Let crc = BytesCrc(BytesPart(frame, 1, 5), {Modbus})",
            "    Print(crc)",
            "    Print(BytesNum(frame, 6, \"u16le\"))",
            "    Print(crc = BytesNum(frame, 6, \"u16le\"))")));
    }

    // ---- S3.7 Bool's checksum words ---------------------------------------------

    [Fact]
    public void S3_7_EachBoolCrcWordTakesBytesAndGivesTheAnswerOfItsCall()
        => Assert.Equal("244\n19255\n10673\n3421780262\n0\n65535\n65535\n0\nTrue\n", BytesPrograms.RunsSrc(
            BytesPrograms.IncludeBool + BytesPrograms.Body(
                Nine,
                "Print(BoolCrc8(b))",
                "Print(BoolCrc16Modbus(b))",
                "Print(BoolCrc16Ccitt(b))",
                "Print(BoolCrc32(b))",
                "Let e = BytesNew(0, 0)",
                "Print(BoolCrc8(e))",
                "Print(BoolCrc16Modbus(e))",
                "Print(BoolCrc16Ccitt(e))",
                "Print(BoolCrc32(e))",
                $"Print(BoolCrc16Ccitt(b) = BytesCrc(b, {Ccitt}))")));

    [Theory]
    [InlineData("BoolCrc8(\"123\")", "BYTESCRC expects BYTES, got STRING")]
    [InlineData("BoolCrc16Modbus(7)", "BYTESCRC expects BYTES, got NUMBER")]
    [InlineData("BoolCrc16Ccitt(ToArray({ 1 }))", "BYTESCRC expects BYTES, got ARRAY")]
    [InlineData("BoolCrc32({ 1 })", "BYTESCRC expects BYTES, got QUOTATION")]
    public void S3_7_ABoolCrcWordLeavesTheCheckOfTheKindToBytesCrc(string call, string message)
        => Assert.Contains(message, BytesPrograms.Fails(BytesPrograms.IncludeBool + BytesPrograms.Body($"Print({call})")));

    [Fact]
    public void S3_7_TheTwoOtherCcittCrcsAreKermit8585AndXmodem12739()
        => Assert.Equal("8585\n12739\n", Runs(
            Nine,
            "Print(BytesCrc(b, 16, 4129, 0, True, True, 0))",
            "Print(BytesCrc(b, 16, 4129, 0, False, False, 0))"));

    // ---- S1.7 for the slice's seventeen builtins ---------------------------------

    [Theory]
    [InlineData("BYTESNUM", 3, 1)]
    [InlineData("BYTESPUTNUM", 4, 1)]
    [InlineData("BYTESNUMS", 2, 1)]
    [InlineData("BYTESOFNUMS", 2, 1)]
    [InlineData("BYTESFIND", 3, 1)]
    [InlineData("BYTESSTARTS", 2, 1)]
    [InlineData("BYTESSPLIT", 2, 1)]
    [InlineData("BYTESHEX", 1, 1)]
    [InlineData("BYTESFROMHEX", 1, 1)]
    [InlineData("BYTESBASE64", 1, 1)]
    [InlineData("BYTESFROMBASE64", 1, 1)]
    [InlineData("BYTESDUMP", 1, 1)]
    [InlineData("BYTESOFUTF8", 1, 1)]
    [InlineData("BYTESASUTF8", 1, 1)]
    [InlineData("BYTESSUM", 1, 1)]
    [InlineData("BYTESXORALL", 1, 1)]
    [InlineData("BYTESCRC", 7, 1)]
    public void S1_7_EachSliceThreeBuiltinIsNamedAndHasItsEffect(string word, int pops, int pushes)
    {
        Assert.Contains(word, Engine.BuiltinWords);
        Assert.True(Effects.Builtin.TryGetValue(word, out Effects.Effect e), $"{word} has no row in Effects.cs");
        Assert.Equal((pops, pushes), (e.Pops, e.Pushes));
    }

    [Fact]
    public void S1_7_NoSliceThreeWordNeedsACapability()
    {
        string source = BytesPrograms.J(
            "Def Unwrap(r As Result) As Bytes",
            "    Select Case r",
            "        Case Ok(b)",
            "            b",
            "        Case Else",
            "            BytesNew(0, 0)",
            "",
            "Def Okay(r As Result) As Number",
            "    Select Case r",
            "        Case Ok(s)",
            "            1",
            "        Case Else",
            "            0",
            "",
            "Def Work() As Number",
            "    Let b = BytesOfNums({ 1, 2 }, \"u16le\")",
            "    Let n = BytesNum(BytesPutNum(b, 1, \"u8\", 9), 1, \"u8\") + Length(BytesNums(b, \"u8\"))",
            "    Let f = BytesFind(b, BytesOf({ 2 }), 1) + Length(BytesSplit(b, BytesOf({ 0 })))",
            "    Let h = Len(BytesHex(b)) + BytesLen(Unwrap(BytesFromHex(\"00\"))) + Len(BytesBase64(b))",
            "    Let t = BytesLen(Unwrap(BytesFromBase64(\"AA==\"))) + Len(BytesDump(b)) + BytesLen(BytesOfUtf8(\"A\"))",
            "    Let c = BytesSum(b) + BytesXorAll(b) + BytesCrc(b, 8, 7, 0, False, False, 0)",
            "    Let u = Ifte(BytesStarts(b, BytesOf({ 1 })), 1, 0)",
            "    n + f + h + t + c + u + Okay(BytesAsUtf8(BytesOf({ 65 })))",
            "",
            "Def Main()",
            "    Assert(Work() > 0, \"WORKED\")");
        Assert.Empty(BytesPrograms.LintMill(source, ""));
        string table = File.ReadAllText(Path.Combine(RepoRoot.Dir, "src", "Shoddy.Compiler", "CapabilityLint.cs"));
        foreach (string word in new[] { "BYTESNUM", "BYTESPUTNUM", "BYTESNUMS", "BYTESOFNUMS", "BYTESFIND",
                                        "BYTESSTARTS", "BYTESSPLIT", "BYTESHEX", "BYTESFROMHEX", "BYTESBASE64",
                                        "BYTESFROMBASE64", "BYTESDUMP", "BYTESOFUTF8", "BYTESASUTF8",
                                        "BYTESSUM", "BYTESXORALL", "BYTESCRC" })
            Assert.DoesNotContain($"\"{word}\"", table);
    }

    [Theory]
    [InlineData("BytesNum(BytesNew(4, 0), -(z * z), \"u8\")", "BYTESNUM")]
    [InlineData("BytesPutNum(BytesNew(4, 0), 1, \"u8\", -(z * z))", "BYTESPUTNUM")]
    [InlineData("BytesFind(BytesNew(4, 0), BytesNew(1, 0), -(z * z))", "BYTESFIND")]
    [InlineData("BytesCrc(BytesNew(4, 0), 8, -(z * z), 0, False, False, 0)", "BYTESCRC")]
    public void S1_7_TheLintDoesNotListTheSliceThreeWordsAsTakingNumbers(string expr, string word)
    {
        // NumericConsumers lists the words whose every argument is a
        // number: arithmetic, comparison and the four bit words. Each word
        // of slice 3 takes a Bytes value, a string or a list as well, so
        // a quotation that reaches it is not warned about as one that
        // needs a number.
        Lint.Result r = BytesPrograms.LintSrc(BytesPrograms.J(
            "Def G(z As Number)",
            "    Print(" + expr + ")",
            "",
            "Def Main()",
            "    G(1)"));
        Assert.DoesNotContain(r.Warnings, w => w.Contains($"'{word}', which needs a number"));
    }
}
