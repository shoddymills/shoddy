// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using Shoddy.Runtime;

namespace Shoddy.Tests;

/// <summary>
/// Finding and splitting, and bytes as text: stories S3.3, S3.4 and S3.5
/// of the bytes feature file. Each test is named for its story.
///
/// TEXT FROM OUTSIDE GIVES AN ERR. BytesFromHex, BytesFromBase64 and
/// BytesAsUtf8 read text or bytes a program did not make, so a fault is a
/// fact about the input and comes back as Err(why, at), where at is the
/// position of the fault counted from 1. Nothing here may reach the
/// program as an exception: the runtime scans hex and Base64 itself, and
/// UTF-8 goes through .NET's transcoder with replacement turned off, which
/// says how many good bytes came before the fault.
///
/// (In "golden" because Fails redirects Console.Error.)
/// </summary>
[Collection("golden")]
public class BytesTextFormTests
{
    static string Fails(params string[] lines) => BytesPrograms.Fails(BytesPrograms.Body(lines));
    static string Runs(params string[] lines) => BytesPrograms.Runs(lines);

    /// <summary>Select Case over a Result, which is the only way in.</summary>
    const string Helpers =
        "Def Show(r As Result) As String\n" +
        "    Select Case r\n" +
        "        Case Ok(v)\n" +
        "            \"OK\"\n" +
        "        Case Err(why, at)\n" +
        "            \"ERR \" & Str(at) & \" \" & why\n" +
        "        Case Else\n" +
        "            \"UNREACHABLE\"\n" +
        "\n" +
        "Def Got(r As Result) As Bytes\n" +
        "    Select Case r\n" +
        "        Case Ok(b)\n" +
        "            b\n" +
        "        Case Else\n" +
        "            BytesNew(0, 0)\n" +
        "\n" +
        "Def GotText(r As Result) As String\n" +
        "    Select Case r\n" +
        "        Case Ok(s)\n" +
        "            s\n" +
        "        Case Else\n" +
        "            \"NO TEXT\"\n" +
        "\n";

    static string RunsWith(params string[] lines) => BytesPrograms.RunsSrc(Helpers + BytesPrograms.Body(lines));

    // ---- S3.3 find and split ------------------------------------------------

    [Fact]
    public void S3_3_BytesFindGivesTheFirstPlaceAtOrAfterFromOr0()
        => Assert.Equal("2\n5\n5\n0\n0\n0\n0\n1\n0\n4095\n4095\n0\n", Runs(
            "Let b = BytesOfText(\"ABCABC\")",
            "Let bc = BytesOfText(\"BC\")",
            "Print(BytesFind(b, bc, 1))",
            "Print(BytesFind(b, bc, 3))",
            "Print(BytesFind(b, bc, 5))",
            "Print(BytesFind(b, bc, 6))",
            "Rem from may be the length plus 1, where nothing is left",
            "Print(BytesFind(b, bc, 7))",
            "Rem a part longer than what is left",
            "Print(BytesFind(b, BytesOfText(\"ABCABCA\"), 1))",
            "Print(BytesFind(b, BytesOfText(\"CB\"), 1))",
            "Print(BytesFind(b, b, 1))",
            "Print(BytesFind(BytesNew(0, 0), bc, 1))",
            "Rem a part that crosses a block edge, at positions 4,095 to 4,098",
            "Let wide = BytesPut(BytesNew(10000, 0), 4095, BytesOf({ 1, 2, 3, 4 }))",
            "Print(BytesFind(wide, BytesOf({ 1, 2, 3, 4 }), 1))",
            "Print(BytesFind(wide, BytesOf({ 1, 2, 3, 4 }), 4095))",
            "Print(BytesFind(wide, BytesOf({ 1, 2, 3, 4 }), 4096))"));

    [Theory]
    [InlineData("BytesFind(b, p, 0)", "BYTESFIND: start 0 is outside 1 to 4")]
    [InlineData("BytesFind(b, p, 5)", "BYTESFIND: start 5 is outside 1 to 4")]
    [InlineData("BytesFind(b, p, 0 - 1)", "BYTESFIND: start -1 is outside 1 to 4")]
    [InlineData("BytesFind(b, p, 1.5)", "BYTESFIND: start 1.5 is not a whole number")]
    [InlineData("BytesFind(b, \"A\", 1)", "BYTESFIND expects BYTES, got STRING")]
    public void S3_3_AFromOutside1ToTheLengthPlus1StopsBytesFind(string call, string message)
        => Assert.Contains(message, Fails("Let b = BytesOf({ 1, 2, 3 })", "Let p = BytesOf({ 2 })", $"Print({call})"));

    [Theory]
    [InlineData("BytesFind(b, BytesNew(0, 0), 1)", "BYTESFIND: the bytes to look for are empty")]
    [InlineData("BytesStarts(b, BytesNew(0, 0))", "BYTESSTARTS: the bytes to look for are empty")]
    [InlineData("BytesSplit(b, BytesNew(0, 0))", "BYTESSPLIT: the bytes to look for are empty")]
    [InlineData("BytesSplit(BytesNew(0, 0), BytesNew(0, 0))", "BYTESSPLIT: the bytes to look for are empty")]
    public void S3_3_AnEmptyPartOrAnEmptySepStopsAllThreeWords(string call, string message)
        => Assert.Contains(message, Fails("Let b = BytesOf({ 1, 2, 3 })", $"Print({call})"));

    [Fact]
    public void S3_3_BytesStartsIsTrueWhenTheValueBeginsWithThePart()
        => Assert.Equal("True\nTrue\nFalse\nFalse\nFalse\n", Runs(
            "Let b = BytesOf({ 1, 2, 3 })",
            "Print(BytesStarts(b, BytesOf({ 1, 2 })))",
            "Print(BytesStarts(b, b))",
            "Print(BytesStarts(b, BytesOf({ 2 })))",
            "Print(BytesStarts(b, BytesOf({ 1, 2, 3, 4 })))",
            "Print(BytesStarts(BytesNew(0, 0), BytesOf({ 1 })))"));

    [Fact]
    public void S3_3_BytesSplitGivesThePiecesBetweenEachSep()
        => Assert.Equal(
            "[ \"A\" \"BC\" \"D\" ]\n[ \"ABC\" ]\n[ \"\" \"A\" \"\" ]\n[ \"\" ]\n[ \"\" \"\" ]\n[ \"A\" \"\" \"B\" ]\n", Runs(
            "Let s = BytesOfText(\",\")",
            "Print(Map(BytesSplit(BytesOfText(\"A,BC,D\"), s), BytesText))",
            "Print(Map(BytesSplit(BytesOfText(\"ABC\"), s), BytesText))",
            "Print(Map(BytesSplit(BytesOfText(\",A,\"), s), BytesText))",
            "Print(Map(BytesSplit(BytesNew(0, 0), s), BytesText))",
            "Print(Map(BytesSplit(s, s), BytesText))",
            "Print(Map(BytesSplit(BytesOfText(\"A--B\"), BytesOfText(\"-\")), BytesText))"));

    [Fact]
    public void S3_3_TwoWholeLinesAndHalfOfAThirdSplitIntoThreePiecesWithTheHalfLineLast()
        => Assert.Equal("3\n[ \"GET\" \"HOST\" \"PAR\" ]\nTrue\n", Runs(
            "Let crlf = BytesOf({ 13, 10 })",
            "Let stream = BytesJoin(BytesOfText(\"GET\"), BytesJoin(crlf, BytesJoin(BytesOfText(\"HOST\"), BytesJoin(crlf, BytesOfText(\"PAR\")))))",
            "Let pieces = BytesSplit(stream, crlf)",
            "Print(Length(pieces))",
            "Print(Map(pieces, BytesText))",
            "Print(Nth(pieces, 3) = BytesOfText(\"PAR\"))"));

    // ---- S3.4 hex, Base64 and a dump ----------------------------------------

    [Fact]
    public void S3_4_BytesHexOf0And255And16Is00FF10()
        => Assert.Equal("00FF10\n\n", Runs(
            "Print(BytesHex(BytesOf({ 0, 255, 16 })))",
            "Print(BytesHex(BytesNew(0, 0)))"));

    [Fact]
    public void S3_4_BytesFromHexTakesEitherCaseAndSkipsSpacesTabsAndLineEnds()
        => Assert.Equal("OK\nArray(0, 255, 16, 171)\nOK\nArray(1, 35, 69)\nOK\nArray()\nOK\nArray()\n", RunsWith(
            "Print(Show(BytesFromHex(\"00ff10AB\")))",
            "Print(BytesArray(Got(BytesFromHex(\"00ff10AB\"))))",
            "Let spaced = \" 01\" & FromCodes({ 9 }) & \"2\" & FromCodes({ 13, 10 }) & \"3 45 \"",
            "Print(Show(BytesFromHex(spaced)))",
            "Print(BytesArray(Got(BytesFromHex(spaced))))",
            "Print(Show(BytesFromHex(\"\")))",
            "Print(BytesArray(Got(BytesFromHex(\"\"))))",
            "Print(Show(BytesFromHex(\"   \")))",
            "Print(BytesArray(Got(BytesFromHex(\"   \"))))"));

    [Fact]
    public void S3_4_ACharacterThatIsNotAHexDigitOrAnOddCountGivesAnErrWithItsPosition()
        => Assert.Equal(
            "ERR 2 BYTESFROMHEX: CHARACTER 2 IS NOT A HEX DIGIT\n" +
            "ERR 4 BYTESFROMHEX: CHARACTER 4 IS NOT A HEX DIGIT\n" +
            "ERR 3 BYTESFROMHEX: CHARACTER 3 IS NOT A HEX DIGIT\n" +
            "ERR 3 BYTESFROMHEX: AN ODD NUMBER OF HEX DIGITS, THE LAST AT 3\n" +
            "ERR 5 BYTESFROMHEX: AN ODD NUMBER OF HEX DIGITS, THE LAST AT 5\n" +
            "ERR 1 BYTESFROMHEX: AN ODD NUMBER OF HEX DIGITS, THE LAST AT 1\n", RunsWith(
            "Print(Show(BytesFromHex(\"0x41\")))",
            "Print(Show(BytesFromHex(\" 0 x41\")))",
            "Print(Show(BytesFromHex(\"AB-CD\")))",
            "Print(Show(BytesFromHex(\"ABC\")))",
            "Print(Show(BytesFromHex(\"A B C  \")))",
            "Print(Show(BytesFromHex(\"F\")))"));

    [Fact]
    public void S3_4_EveryByteValueRoundTripsThroughHexAndThroughBase64()
        => Assert.Equal("True\nTrue\n512\n344\n", RunsWith(
            "Let all = BytesOf(Range(0, 255))",
            "Print(Got(BytesFromHex(BytesHex(all))) = all)",
            "Print(Got(BytesFromBase64(BytesBase64(all))) = all)",
            "Print(Len(BytesHex(all)))",
            "Print(Len(BytesBase64(all)))"));

    [Fact]
    public void S3_4_TheBytesOfManAndMaAndMAreTWFuAndTWEAndTQ()
        => Assert.Equal("TWFu\nTWE=\nTQ==\n\n", Runs(
            "Print(BytesBase64(BytesOfText(\"Man\")))",
            "Print(BytesBase64(BytesOfText(\"Ma\")))",
            "Print(BytesBase64(BytesOfText(\"M\")))",
            "Print(BytesBase64(BytesNew(0, 0)))"));

    [Fact]
    public void S3_4_BytesFromBase64TakesTheStandardAlphabetAndSkipsNothing()
        => Assert.Equal(
            "Man\nMa\nM\nOK\nArray(251, 255, 191)\n" +
            "ERR 1 BYTESFROMBASE64: CHARACTER 1 IS NOT IN THE BASE64 ALPHABET\n" +
            "ERR 5 BYTESFROMBASE64: CHARACTER 5 IS NOT IN THE BASE64 ALPHABET\n" +
            "ERR 3 BYTESFROMBASE64: CHARACTER 3 IS NOT IN THE BASE64 ALPHABET\n" +
            "ERR 4 BYTESFROMBASE64: CHARACTER 4 IS NOT IN THE BASE64 ALPHABET\n", RunsWith(
            "Print(BytesText(Got(BytesFromBase64(\"TWFu\"))))",
            "Print(BytesText(Got(BytesFromBase64(\"TWE=\"))))",
            "Print(BytesText(Got(BytesFromBase64(\"TQ==\"))))",
            "Print(Show(BytesFromBase64(\"\")))",
            "Print(BytesArray(Got(BytesFromBase64(\"+/+/\"))))",
            "Print(Show(BytesFromBase64(\" TWFu\")))",
            "Print(Show(BytesFromBase64(\"TWFu\" & FromCodes({ 10 }))))",
            "Print(Show(BytesFromBase64(\"TW-_\")))",
            "Print(Show(BytesFromBase64(\"TWF\" & FromCodes({ 233 }))))"));

    [Fact]
    public void S3_4_ALengthNotAMultipleOfFourOrPaddingInTheWrongPlaceGivesTheStartOfTheLastGroup()
        => Assert.Equal(
            "ERR 1 BYTESFROMBASE64: THE TEXT IS NOT A WHOLE NUMBER OF GROUPS OF FOUR\n" +
            "ERR 5 BYTESFROMBASE64: THE TEXT IS NOT A WHOLE NUMBER OF GROUPS OF FOUR\n" +
            "ERR 1 BYTESFROMBASE64: THE PADDING IN THE GROUP AT 1 IS IN THE WRONG PLACE\n" +
            "ERR 1 BYTESFROMBASE64: THE PADDING IN THE GROUP AT 1 IS IN THE WRONG PLACE\n" +
            "ERR 1 BYTESFROMBASE64: THE PADDING IN THE GROUP AT 1 IS IN THE WRONG PLACE\n" +
            "ERR 5 BYTESFROMBASE64: THE PADDING IN THE GROUP AT 5 IS IN THE WRONG PLACE\n" +
            "ERR 1 BYTESFROMBASE64: THE PADDING IN THE GROUP AT 1 IS IN THE WRONG PLACE\n", RunsWith(
            "Print(Show(BytesFromBase64(\"TWF\")))",
            "Print(Show(BytesFromBase64(\"TWFuTW\")))",
            "Print(Show(BytesFromBase64(\"T===\")))",
            "Print(Show(BytesFromBase64(\"TQ=A\")))",
            "Print(Show(BytesFromBase64(\"====\")))",
            "Print(Show(BytesFromBase64(\"TWFu=AAA\")))",
            "Rem padding in a group before the last one ends the data early",
            "Print(Show(BytesFromBase64(\"TQ==TWFu\")))"));

    [Fact]
    public void S3_4_SpareBitsThatAreNotZeroGiveThePositionOfTheCharacterThatHoldsThem()
        => Assert.Equal(
            "ERR 2 BYTESFROMBASE64: CHARACTER 2 HOLDS SPARE BITS THAT ARE NOT ZERO\n" +
            "ERR 3 BYTESFROMBASE64: CHARACTER 3 HOLDS SPARE BITS THAT ARE NOT ZERO\n" +
            "ERR 6 BYTESFROMBASE64: CHARACTER 6 HOLDS SPARE BITS THAT ARE NOT ZERO\n", RunsWith(
            "Print(Show(BytesFromBase64(\"TR==\")))",
            "Print(Show(BytesFromBase64(\"TWF=\")))",
            "Print(Show(BytesFromBase64(\"TWFuTR==\")))"));

    [Fact]
    public void S3_4_PastTheLimitHexAndBase64GiveAnErrAndNoException()
    {
        // A string long enough to pass 268,435,456 bytes would cost a
        // gigabyte, so the scanners are asked with a small limit. The
        // builtins call the same methods with the real one.
        Assert.Equal(("BYTESFROMHEX: THE RESULT WOULD BE 3 BYTES, AND THE LIMIT IS 2", 0.0),
                     ErrOf(Engine.BytesFromHexText("00 11 22", 2)));
        Assert.Equal(("BYTESFROMBASE64: THE RESULT WOULD BE 3 BYTES, AND THE LIMIT IS 2", 0.0),
                     ErrOf(Engine.BytesFromBase64Text("TWFu", 2)));
        Assert.True(OkOf(Engine.BytesFromHexText("00 11", 2)).SameBytes(Blob.FromArray(new byte[] { 0, 17 })));
        Assert.True(OkOf(Engine.BytesFromBase64Text("TWE=", 2)).SameBytes(Blob.FromArray(new byte[] { 77, 97 })));
    }

    [Theory]
    [InlineData("BytesFromHex(7)", "BYTESFROMHEX expects a STRING, got NUMBER")]
    [InlineData("BytesFromBase64(BytesNew(1, 0))", "BYTESFROMBASE64 expects a STRING, got BYTES")]
    [InlineData("BytesHex(\"00\")", "BYTESHEX expects BYTES, got STRING")]
    [InlineData("BytesBase64(\"TQ==\")", "BYTESBASE64 expects BYTES, got STRING")]
    [InlineData("BytesDump(\"Hi\")", "BYTESDUMP expects BYTES, got STRING")]
    public void S3_4_TheTextWordsRefuseAValueOfTheWrongKind(string call, string message)
        => Assert.Contains(message, Fails($"Print({call})"));

    [Fact]
    public void S3_4_BytesDumpHasOneRowForEachSixteenBytesInAnExactLayout()
    {
        // The position set to the right of 9 columns, two spaces, the hex
        // filled with spaces to 47 columns, two spaces, the characters.
        static string Row(int at, string hex, string chars) =>
            at.ToString().PadLeft(9) + "  " + hex.PadRight(47) + "  " + chars;
        string row1 = Row(1, "48 69 00 01 7E 7F 20 41 42 43 44 45 46 47 48 49", "Hi..~. ABCDEFGHI");
        string row2 = Row(17, "0A", ".");
        Assert.Equal(76, row1.Length);
        Assert.Equal("       17  0A" + new string(' ', 47) + ".", row2);
        Assert.Equal(row1 + "\n" + row2 + "\n", Runs(
            "Print(BytesDump(BytesJoin(BytesOf({ 72, 105, 0, 1, 126, 127, 32 }), BytesOfText(\"ABCDEFGHI\" & FromCodes({ 10 })))))"));
    }

    [Fact]
    public void S3_4_TheBytes72And105And0DumpAsOneRowAndAnEmptyValueAsNothing()
    {
        string want = new string(' ', 8) + "1" + new string(' ', 2) + "48 69 00" + new string(' ', 41) + "Hi.";
        Assert.Equal(want + "\n" + "\n" + "2\n" + "       17", Runs(
            "Print(BytesDump(BytesOf({ 72, 105, 0 })))",
            "Print(BytesDump(BytesNew(0, 0)))",
            "Print(Length(Split(BytesDump(BytesNew(17, 65)), FromCodes({ 10 }))))",
            "Print(Left(Nth(Split(BytesDump(BytesNew(17, 65)), FromCodes({ 10 })), 2), 9))").TrimEnd('\n'));
    }

    [Fact]
    public void S3_4_AValueLongerThan1048576StopsBytesDump()
    {
        Assert.Contains("BYTESDUMP: a value of 1048577 bytes is longer than the limit of 1048576",
            Fails("Print(Len(BytesDump(BytesNew(1048577, 0))))"));
        // The limit itself is allowed: 65,536 rows of 76 characters, and
        // a line feed between each two of them.
        Assert.Equal("5046271\n", Runs("Print(Len(BytesDump(BytesNew(1048576, 0))))"));
    }

    // ---- S3.5 UTF-8 -----------------------------------------------------------

    [Fact]
    public void S3_5_BytesOfUtf8GivesTwoBytesForAnAccentThreeForTheEuroAndOneForEachAsciiCharacter()
        => Assert.Equal("Array(195, 169)\nArray(226, 130, 172)\nArray(72, 105, 33)\nArray(195, 169)\nArray(226, 130, 172)\nArray()\n", Runs(
            "Print(BytesArray(BytesOfUtf8(\"é\")))",
            "Print(BytesArray(BytesOfUtf8(\"€\")))",
            "Print(BytesArray(BytesOfUtf8(\"Hi!\")))",
            "Print(BytesArray(BytesOfUtf8(FromCodes({ 233 }))))",
            "Print(BytesArray(BytesOfUtf8(FromCodes({ 8364 }))))",
            "Print(BytesArray(BytesOfUtf8(\"\")))"));

    [Fact]
    public void S3_5_U1F600GivesFourBytesAndHalfOfItsPairAloneStops()
    {
        Assert.Equal("Array(240, 159, 152, 128)\nArray(240, 159, 152, 128)\n", Runs(
            "Print(BytesArray(BytesOfUtf8(FromCodes({ 55357, 56832 }))))",
            "Print(BytesArray(BytesOfUtf8(\"\U0001F600\")))"));
        Assert.Contains("BYTESOFUTF8: character 1 has code 55357, which is half of a pair",
            Fails("Print(BytesOfUtf8(FromCodes({ 55357 })))"));
        Assert.Contains("BYTESOFUTF8: character 2 has code 56832, which is half of a pair",
            Fails("Print(BytesOfUtf8(FromCodes({ 65, 56832, 55357 })))"));
        Assert.Contains("BYTESOFUTF8: character 2 has code 55357, which is half of a pair",
            Fails("Print(BytesOfUtf8(FromCodes({ 65, 55357, 65 })))"));
        Assert.Contains("BYTESOFUTF8 expects a STRING, got BYTES",
            Fails("Print(BytesOfUtf8(BytesNew(1, 65)))"));
    }

    [Fact]
    public void S3_5_BytesAsUtf8GivesBackTheTextThatBytesOfUtf8Made()
        => Assert.Equal("OK\nTrue\nTrue\n" + "OK\nTrue\n", RunsWith(
            "Let text = \"Hi é € \U0001F600 中\"",
            "Print(Show(BytesAsUtf8(BytesOfUtf8(text))))",
            "Print(GotText(BytesAsUtf8(BytesOfUtf8(text))) = text)",
            "Print(Len(GotText(BytesAsUtf8(BytesOfUtf8(text)))) = Len(text))",
            "Print(Show(BytesAsUtf8(BytesNew(0, 0))))",
            "Print(GotText(BytesAsUtf8(BytesNew(0, 0))) = \"\")"));

    [Theory]
    [InlineData("{ 128 }", 1)]
    [InlineData("{ 226, 130 }", 1)]
    [InlineData("{ 192, 128 }", 1)]
    [InlineData("{ 237, 160, 128 }", 1)]
    [InlineData("{ 244, 144, 128, 128 }", 1)]
    [InlineData("{ 65, 128 }", 2)]
    [InlineData("{ 65, 66, 226, 130 }", 3)]
    [InlineData("{ 195, 169, 255 }", 3)]
    public void S3_5_BytesThatAreNotGoodUtf8GiveAnErrWithThePositionOfTheFirstBadByte(string bytes, int at)
        => Assert.Equal($"ERR {at} BYTESASUTF8: THE BYTES FROM POSITION {at} ARE NOT GOOD UTF-8\n",
            RunsWith($"Print(Show(BytesAsUtf8(BytesOf({bytes}))))"));

    [Fact]
    public void S3_5_AByteOrderMarkIsKeptAsTheCharacter65279()
        => Assert.Equal("Array(65279, 65)\n", RunsWith(
            "Print(Codes(GotText(BytesAsUtf8(BytesOf({ 239, 187, 191, 65 })))))"));

    [Fact]
    public void S3_5_AFileOfUtf8TextReadWithReadFileComesBackAsTheText()
    {
        string text = "café €10 \U0001F600";
        string path = Path.Combine(BytesPrograms.TempDir(), "utf8.txt");
        File.WriteAllText(path, text, new System.Text.UTF8Encoding(false));
        Assert.Equal(text + "\n", RunsWith(
            $"Let s = ReadFile(\"{BytesPrograms.Esc(path)}\")",
            "Print(GotText(BytesAsUtf8(BytesOfText(s))))"));
    }

    // ---- helpers ------------------------------------------------------------

    static (string, double) ErrOf(Value r)
    {
        Assert.Equal(VType.Rec, r.T);
        Assert.Same(Prelude.Err, r.RType);
        return (r.Elems![0].Str!, r.Elems[1].Num);
    }

    static Blob OkOf(Value r)
    {
        Assert.Equal(VType.Rec, r.T);
        Assert.Same(Prelude.Ok, r.RType);
        return r.Elems![0].Bytes!;
    }
}
