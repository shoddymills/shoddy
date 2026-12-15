// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Runtime;

namespace Shoddy.Tests;

/// <summary>
/// The Bytes value as a program meets it: every stop of stories S1.1 to
/// S1.6, what Print shows, and the five file words.
///
/// Each test is named for its story in the bytes feature file. The
/// answers a suite can assert are in tst/bytestest.shoddy. A stop ends a
/// suite, so each stop is here as its own program, run to its own end,
/// with the message fixed. The same text is on docs/errors.html.
///
/// (In "golden" because Fails redirects Console.Error, and the file root
/// is a process-wide switch.)
/// </summary>
[Collection("golden")]
public class BytesTests
{
    const string Limit = "268435456";

    // ---- S1.1 make and read ---------------------------------------------

    [Fact]
    public void S1_1_BytesNewMakesTheLengthAndTheByteAskedFor()
        => Assert.Equal("4\n7\n7\n0\n", Runs(
            "Let b = BytesNew(4, 7)",
            "Print(BytesLen(b))",
            "Print(ByteAt(b, 1))",
            "Print(ByteAt(b, 4))",
            "Print(BytesLen(BytesNew(0, 0)))"));

    [Theory]
    [InlineData("BytesNew(4, 256)", "BYTESNEW: value 256 is outside 0 to 255")]
    [InlineData("BytesNew(4, 0 - 1)", "BYTESNEW: value -1 is outside 0 to 255")]
    [InlineData("BytesNew(4, 1.5)", "BYTESNEW: value 1.5 is not a whole number")]
    [InlineData("BytesNew(4, \"A\")", "BYTESNEW expects a NUMBER, got STRING")]
    [InlineData("BytesOf({ 1, 256 })", "BYTESOF: value 256 is outside 0 to 255")]
    [InlineData("BytesOf({ 0 - 1 })", "BYTESOF: value -1 is outside 0 to 255")]
    [InlineData("BytesOf(ToArray({ 1.5 }))", "BYTESOF: value 1.5 is not a whole number")]
    [InlineData("BytesOf({ 65, \"A\" })", "BYTESOF expects a NUMBER, got STRING")]
    public void S1_1_AValueThatIsNotAByteStopsBytesNewAndBytesOf(string expr, string message)
        => Assert.Contains(message, Fails($"Print(BytesLen({expr}))"));

    [Theory]
    [InlineData("0", "BYTEAT: position 0 is outside a value of 4 bytes")]
    [InlineData("5", "BYTEAT: position 5 is outside a value of 4 bytes")]
    [InlineData("0 - 1", "BYTEAT: position -1 is outside a value of 4 bytes")]
    [InlineData("1.5", "BYTEAT: position 1.5 is not a whole number")]
    public void S1_1_APositionOutsideTheValueStopsByteAtAndNamesTheLength(string at, string message)
        => Assert.Contains(message, Fails($"Print(ByteAt(BytesNew(4, 7), {at}))"));

    [Fact]
    public void S1_1_ByteAtOnAnEmptyValueHasNoPositionToRead()
        => Assert.Contains("BYTEAT: position 1 is outside a value of 0 bytes",
                           Fails("Print(ByteAt(BytesNew(0, 0), 1))"));

    [Fact]
    public void S1_1_TheLastByteOf65536ReadsAndTheNextPositionStops()
    {
        Assert.Equal("9\n", Runs(
            "Let b = BytesSet(BytesNew(65536, 0), 65536, 9)",
            "Print(ByteAt(b, 65536))"));
        Assert.Contains("BYTEAT: position 65537 is outside a value of 65536 bytes",
                        Fails("Print(ByteAt(BytesNew(65536, 0), 65537))"));
    }

    [Theory]
    [InlineData("268435457", "BYTESNEW: length 268435457 is outside 0 to " + Limit)]
    [InlineData("0 - 1", "BYTESNEW: length -1 is outside 0 to " + Limit)]
    [InlineData("2.5", "BYTESNEW: length 2.5 is not a whole number")]
    public void S1_1_ALengthPastTheLimitStopsBytesNew(string length, string message)
        => Assert.Contains(message, Fails($"Print(BytesLen(BytesNew({length}, 0)))"));

    // ---- S1.2 change -----------------------------------------------------

    [Theory]
    [InlineData("BytesSet(b, 2, 256)", "BYTESSET: value 256 is outside 0 to 255")]
    [InlineData("BytesSet(b, 2, 0 - 1)", "BYTESSET: value -1 is outside 0 to 255")]
    [InlineData("BytesSet(b, 2, 1.5)", "BYTESSET: value 1.5 is not a whole number")]
    [InlineData("BytesFill(b, 1, 2, 256)", "BYTESFILL: value 256 is outside 0 to 255")]
    [InlineData("BytesFill(b, 1, 2, 0 - 1)", "BYTESFILL: value -1 is outside 0 to 255")]
    [InlineData("BytesFill(b, 1, 2, 0.5)", "BYTESFILL: value 0.5 is not a whole number")]
    public void S1_2_AValueThatIsNotAByteStopsBytesSetAndBytesFill(string expr, string message)
        => Assert.Contains(message, Fails("Let b = BytesNew(4, 0)", $"Print(BytesLen({expr}))"));

    [Theory]
    [InlineData("0", "BYTESSET: position 0 is outside a value of 4 bytes")]
    [InlineData("5", "BYTESSET: position 5 is outside a value of 4 bytes")]
    [InlineData("2.5", "BYTESSET: position 2.5 is not a whole number")]
    public void S1_2_APositionOutsideTheValueStopsBytesSet(string at, string message)
        => Assert.Contains(message, Fails($"Print(BytesLen(BytesSet(BytesNew(4, 0), {at}, 9)))"));

    [Theory]
    [InlineData("BytesFill(b, 3, 3, 1)", "BYTESFILL: 3 bytes from position 3 run past the end of a value of 4 bytes")]
    [InlineData("BytesFill(b, 6, 0, 1)", "BYTESFILL: 0 bytes from position 6 run past the end of a value of 4 bytes")]
    [InlineData("BytesFill(b, 0, 1, 1)", "BYTESFILL: start 0 is below 1")]
    [InlineData("BytesFill(b, 1.5, 1, 1)", "BYTESFILL: start 1.5 is not a whole number")]
    [InlineData("BytesFill(b, 1, 0 - 1, 1)", "BYTESFILL: length -1 is below 0")]
    [InlineData("BytesFill(b, 1, 1.5, 1)", "BYTESFILL: length 1.5 is not a whole number")]
    [InlineData("BytesPut(b, 4, BytesNew(2, 1))", "BYTESPUT: 2 bytes from position 4 run past the end of a value of 4 bytes")]
    [InlineData("BytesPut(b, 6, BytesNew(0, 0))", "BYTESPUT: 0 bytes from position 6 run past the end of a value of 4 bytes")]
    [InlineData("BytesPut(b, 0, BytesNew(1, 1))", "BYTESPUT: start 0 is below 1")]
    [InlineData("BytesPut(b, 1.5, BytesNew(1, 1))", "BYTESPUT: start 1.5 is not a whole number")]
    public void S1_2_ARangePastTheEndStopsBytesFillAndBytesPut(string expr, string message)
        => Assert.Contains(message, Fails("Let b = BytesNew(4, 0)", $"Print(BytesLen({expr}))"));

    // ---- S1.3 cut and join -----------------------------------------------

    [Theory]
    [InlineData("BytesPart(b, 3, 3)", "BYTESPART: 3 bytes from position 3 run past the end of a value of 4 bytes")]
    [InlineData("BytesPart(b, 6, 0)", "BYTESPART: 0 bytes from position 6 run past the end of a value of 4 bytes")]
    [InlineData("BytesPart(b, 0, 1)", "BYTESPART: start 0 is below 1")]
    [InlineData("BytesPart(b, 1, 0 - 1)", "BYTESPART: length -1 is below 0")]
    [InlineData("BytesPart(b, 1, 0.5)", "BYTESPART: length 0.5 is not a whole number")]
    public void S1_3_ARangePastTheEndStopsBytesPart(string expr, string message)
        => Assert.Contains(message, Fails("Let b = BytesNew(4, 0)", $"Print(BytesLen({expr}))"));

    [Fact]
    public void S1_3_AJoinPastTheLimitStops()
        => Assert.Contains("BYTESJOIN: the result would be 268435457 bytes, and the limit is " + Limit,
                           Fails($"Print(BytesLen(BytesJoin(BytesNew({Limit}, 0), BytesNew(1, 0))))"));

    // ---- S1.4 text as UTF-8 -----------------------------------------------

    [Fact]
    public void S1_4_BytesOfTextGivesTheUtf8Bytes()
        => Assert.Equal("Array(65, 195, 169, 240, 159, 152, 128)\n",
                        Runs("Print(BytesArray(BytesOfText(FromCodes({ 65, 233, 128512 }))))"));

    [Fact]
    public void S1_4_BytesThatAreNotUtf8StopBytesText()
        => Assert.Contains("BYTESTEXT: not valid UTF-8", Fails("Print(BytesText(BytesOf({ 72, 233 })))"));

    [Fact]
    public void S1_4_AFileReadAsTextAndAsBytesHoldsTheSameBytes()
    {
        string path = Path.Combine(TempDir(), "hello.txt");
        File.WriteAllBytes(path, "HELLO\r\n"u8.ToArray());
        Assert.Equal("True\n7\n", Runs(
            $"Let p = \"{Esc(path)}\"",
            "Print(BytesOfText(ReadFile(p)) = ReadBytes(p))",
            "Print(BytesLen(ReadBytes(p)))"));
    }

    // ---- S1.5 files --------------------------------------------------------

    [Fact]
    public void S1_5_EveryByteValueWritesAndReadsBackExactly()
    {
        string dir = TempDir();
        string path = Path.Combine(dir, "every.bin"), empty = Path.Combine(dir, "empty.bin");
        Assert.Equal("True\n258\nTrue\n0\n", Runs(
            "Let all = BytesJoin(BytesOf(Range(0, 255)), BytesOf({ 13, 10 }))",
            $"WriteBytes(\"{Esc(path)}\", all)",
            $"Print(ReadBytes(\"{Esc(path)}\") = all)",
            $"Print(BytesLen(ReadBytes(\"{Esc(path)}\")))",
            $"WriteBytes(\"{Esc(empty)}\", BytesNew(0, 0))",
            $"Print(ReadBytes(\"{Esc(empty)}\") = BytesNew(0, 0))",
            $"Print(BytesLen(ReadBytes(\"{Esc(empty)}\")))"));
        Assert.Equal(EveryByte(), File.ReadAllBytes(path));
        Assert.Empty(File.ReadAllBytes(empty));
    }

    [Fact]
    public void S1_5_AMissingFileIsAnErrFromTryReadBytesAndAStopFromReadBytes()
    {
        string dir = TempDir();
        string path = Path.Combine(dir, "nope.bin");
        Assert.Equal($"ERR CANNOT READ '{path}' (NO SUCH FILE) @0\n", RunWhy(path));
        Assert.Contains($"READBYTES: cannot open '{path}'",
                        Fails($"Print(BytesLen(ReadBytes(\"{Esc(path)}\")))"));
        Assert.Equal($"ERR CANNOT READ '{dir}' (IS A DIRECTORY) @0\n", RunWhy(dir));
    }

    [Fact]
    public void S1_5_AFileLongerThanTheLimitIsRefusedBeforeItIsRead()
    {
        // The length is set and nothing is written, so the file costs no
        // disk on a file system that keeps holes, and the refusal has to
        // come from the length alone.
        string path = Path.Combine(TempDir(), "long.bin");
        using (FileStream f = File.Create(path)) f.SetLength(268_435_457);
        try
        {
            Assert.Equal($"ERR CANNOT READ '{path}' (TOO LONG) @0\n", RunWhy(path));
            Assert.Contains($"READBYTES: '{path}' is 268435457 bytes, and the limit is " + Limit,
                            Fails($"Print(BytesLen(ReadBytes(\"{Esc(path)}\")))"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void S1_5_TryWriteBytesAnswersAndTheOtherTwoStopWhenThePathCannotBeWritten()
    {
        string dir = TempDir();
        string path = Path.Combine(dir, "out.bin");
        Assert.Equal("True\nFalse\n", Runs(
            $"Print(TryWriteBytes(\"{Esc(path)}\", BytesOf({{ 1, 2, 3 }})))",
            $"Print(TryWriteBytes(\"{Esc(dir)}\", BytesOf({{ 1, 2, 3 }})))"));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));
        Assert.Contains($"WRITEBYTES: cannot open '{dir}'",
                        Fails($"WriteBytes(\"{Esc(dir)}\", BytesNew(1, 0))"));
        Assert.Contains($"APPENDBYTES: cannot open '{dir}'",
                        Fails($"AppendBytes(\"{Esc(dir)}\", BytesNew(1, 0))"));
    }

    [Fact]
    public void S1_5_AppendBytesAddsToTheEndAndMakesAMissingFile()
    {
        string path = Path.Combine(TempDir(), "log.bin");
        Assert.Equal("True\n", Runs(
            $"Let p = \"{Esc(path)}\"",
            "AppendBytes(p, BytesOf({ 1, 2 }))",
            "AppendBytes(p, BytesOf({ 0, 255 }))",
            "AppendBytes(p, BytesNew(0, 0))",
            "Print(ReadBytes(p) = BytesOf({ 1, 2, 0, 255 }))"));
        Assert.Equal(new byte[] { 1, 2, 0, 255 }, File.ReadAllBytes(path));
    }

    [Fact]
    public void S1_5_APathOutsideTheFileRootIsRefusedAsTheStringTwinRefusesIt()
    {
        string box = TempDir();
        string root = Path.Combine(box, "root");
        Directory.CreateDirectory(root);
        string outside = Path.Combine(box, "outside.bin");
        File.WriteAllBytes(outside, new byte[] { 1, 2, 3 });
        string q = $"\"{Esc(outside)}\"";

        foreach ((string word, string call) in new[]
        {
            ("READBYTES", $"Print(BytesLen(ReadBytes({q})))"),
            ("WRITEBYTES", $"WriteBytes({q}, BytesNew(1, 9))"),
            ("APPENDBYTES", $"AppendBytes({q}, BytesNew(1, 9))"),
        })
        {
            var (exit, _, err) = Execute(root, Body(call));
            Assert.Equal(1, exit);
            Assert.Contains($"{word}: '{outside}' is outside the file root", err);
        }

        var (tryExit, tryOut, tryErr) = Execute(root,
            WhyDef + Body($"Print(Why(TryReadBytes({q})))", $"Print(TryWriteBytes({q}, BytesNew(1, 9)))"));
        Assert.True(tryExit == 0, tryErr);
        Assert.Equal($"ERR CANNOT READ '{outside}' (OUTSIDE THE FILE ROOT) @0\nFalse\n", tryOut);

        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(outside));

        // Inside the root every word works, and a relative path lands there.
        var (inExit, inOut, inErr) = Execute(root, Body(
            "WriteBytes(\"kept.bin\", BytesOf({ 7, 8 }))",
            "AppendBytes(\"kept.bin\", BytesOf({ 9 }))",
            "Print(ReadBytes(\"kept.bin\") = BytesOf({ 7, 8, 9 }))"));
        Assert.True(inExit == 0, inErr);
        Assert.Equal("True\n", inOut);
        Assert.Equal(new byte[] { 7, 8, 9 }, File.ReadAllBytes(Path.Combine(root, "kept.bin")));
    }

    // ---- S1.6 a value like any other ---------------------------------------

    [Fact]
    public void S1_6_PrintShowsTheLengthAndEqualBytesAreEqualHoweverMade()
        => Assert.Equal("Bytes(4)\nBytes(0)\nTrue\nFalse\nTrue\n", Runs(
            "Print(BytesNew(4, 7))",
            "Print(BytesNew(0, 0))",
            "Print(BytesNew(2, 65) = BytesOfText(\"AA\"))",
            "Print(BytesNew(2, 65) = BytesOf({ 65, 66 }))",
            "Print(BytesNew(2, 65) <> BytesOf({ 65, 66 }))"));

    [Fact]
    public void S1_6_ARecordAListAndAnArrayThatHoldBytesPrintCompareAndMatch()
        => Assert.Equal(
            "Crate(Cargo = Bytes(2))\n[ Bytes(2) Bytes(3) ]\nArray(Bytes(2), Bytes(3))\n" +
            "True\nTrue\nTrue\nBytes(3)\nBytes(2)\n2\n3\n",
            RunsSrc(string.Join('\n',
                "Type Crate",
                "    Cargo As Bytes",
                "",
                "Def Unpack(c As Crate) As Number",
                "    Select Case c",
                "        Case Crate(b)",
                "            BytesLen(b)",
                "        Case Else",
                "            0",
                "",
                "Def SecondLen(xs As List Of Bytes) As Number",
                "    Select Case xs",
                "        Case Prepend(x, rest)",
                "            BytesLen(First(rest))",
                "        Case Else",
                "            0",
                "",
                "Def Main()",
                "    Let a = BytesOf({ 1, 2 })",
                "    Let b = BytesOf({ 3, 4, 5 })",
                "    Print(Crate(a))",
                "    Print({ a, b })",
                "    Print(ToArray({ a, b }))",
                "    Print(Crate(a) = Crate(BytesOf({ 1, 2 })))",
                "    Print({ a, b } = { BytesOf({ 1, 2 }), BytesOf({ 3, 4, 5 }) })",
                "    Print(ToArray({ a, b }) = ToArray({ BytesOf({ 1, 2 }), BytesOf({ 3, 4, 5 }) }))",
                "    Print(Nth({ a, b }, 2))",
                "    Print(Nth(ToArray({ a, b }), 1))",
                "    Print(Unpack(Crate(a)))",
                "    Print(SecondLen({ a, b }))",
                "")));

    [Fact]
    public void S1_6_ThePlainWeaveAndTheDebugWeaveGiveTheSameOutput()
    {
        string src = Body(
            "Let b = BytesPut(BytesFill(BytesNew(5000, 1), 4090, 20, 2), 1, BytesOfText(\"HI\"))",
            "Print(b)",
            "Print(BytesLen(BytesJoin(b, BytesPart(b, 4097, 100))))",
            "Print(ByteAt(b, 1) + ByteAt(b, 4096) + ByteAt(b, 5000))",
            "Print(BytesText(BytesPart(b, 1, 2)))",
            "Print(BytesArray(BytesPart(b, 4089, 3)))",
            "Print(b = BytesSet(b, 5000, 1))",
            "Print({ b })");
        string plain = RunsSrc(src);

        var entry = Weaver.LoadDebug(Parser.Parse(Lexer.ReadProgram(WriteTemp(src))));
        var debug = new StringWriter();
        Assert.Equal(0, entry(debug, TextReader.Null, Array.Empty<string>()));

        Assert.Equal("Bytes(5000)\n5100\n75\nHI\nArray(1, 2, 2)\nTrue\n[ Bytes(5000) ]\n", plain);
        Assert.Equal(plain, debug.ToString());
    }

    [Theory]
    [InlineData("BytesLen(\"AB\")", "BYTESLEN expects BYTES, got STRING")]
    [InlineData("BytesArray(7)", "BYTESARRAY expects BYTES, got NUMBER")]
    [InlineData("ByteAt({ 1, 2 }, 1)", "BYTEAT expects BYTES, got QUOTATION")]
    [InlineData("BytesSet(ToArray({ 1, 2 }), 1, 0)", "BYTESSET expects BYTES, got ARRAY")]
    [InlineData("BytesFill(\"AB\", 1, 1, 0)", "BYTESFILL expects BYTES, got STRING")]
    [InlineData("BytesPut(\"AB\", 1, BytesNew(1, 0))", "BYTESPUT expects BYTES, got STRING")]
    [InlineData("BytesPut(BytesNew(2, 0), 1, \"A\")", "BYTESPUT expects BYTES, got STRING")]
    [InlineData("BytesPart(\"AB\", 1, 1)", "BYTESPART expects BYTES, got STRING")]
    [InlineData("BytesJoin(\"A\", BytesNew(1, 0))", "BYTESJOIN expects BYTES, got STRING")]
    [InlineData("BytesJoin(BytesNew(1, 0), True)", "BYTESJOIN expects BYTES, got BOOLEAN")]
    [InlineData("BytesText(\"AB\")", "BYTESTEXT expects BYTES, got STRING")]
    [InlineData("TryWriteBytes(\"x.bin\", \"AB\")", "TRYWRITEBYTES expects BYTES, got STRING")]
    public void S1_6_AWordThatExpectsBytesNamesItselfAndBothKinds(string expr, string message)
        => Assert.Contains(message, Fails($"Print({expr})"));

    [Theory]
    [InlineData("WriteBytes(\"x.bin\", \"AB\")", "WRITEBYTES expects BYTES, got STRING")]
    [InlineData("AppendBytes(\"x.bin\", 7)", "APPENDBYTES expects BYTES, got NUMBER")]
    [InlineData("Print(BytesLen(BytesOfText(7)))", "BYTESOFTEXT expects a STRING, got NUMBER")]
    [InlineData("Print(BytesLen(BytesOf(\"AB\")))", "BYTESOF expects a LIST or ARRAY, got STRING")]
    public void S1_6_TheWordsWithNoAnswerToPrintRefuseTheSameWay(string statement, string message)
        => Assert.Contains(message, Fails(statement));

    [Theory]
    [InlineData("Len(b)", "LEN expects a STRING, got BYTES")]
    [InlineData("b & \"A\"", "& expects a STRING, got BYTES")]
    [InlineData("Left(b, 1)", "LEFT expects a STRING, got BYTES")]
    [InlineData("Codes(b)", "CODES expects a STRING, got BYTES")]
    [InlineData("Length(b)", "LENGTH expects a LIST or ARRAY, got BYTES")]
    [InlineData("Nth(b, 1)", "NTH expects a LIST or ARRAY, got BYTES")]
    [InlineData("ToArray(b)", "TOARRAY expects a LIST or ARRAY, got BYTES")]
    [InlineData("Rest(b)", "REST expects a QUOTATION or LIST, got BYTES")]
    [InlineData("b < b", "< expects two NUMBERs or two STRINGs")]
    [InlineData("b + 1", "+ expects a NUMBER, got BYTES")]
    public void S1_6_AnExistingWordHandedBytesKeepsItsStop(string expr, string message)
        => Assert.Contains(message, Fails("Let b = BytesNew(2, 65)", $"Print({expr})"));

    [Fact]
    public void S1_6_WriteFileHandedBytesKeepsItsStopAndWritesNothing()
    {
        string path = Path.Combine(TempDir(), "never.txt");
        Assert.Contains("WRITEFILE expects a STRING, got BYTES",
                        Fails($"WriteFile(\"{Esc(path)}\", BytesNew(2, 65))"));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void S1_6_BytesNeverEqualAStringAnArrayOrAListOfTheSameNumbers()
        => Assert.Equal("False\nFalse\nFalse\nTrue\n", Runs(
            "Let b = BytesOf({ 65, 66 })",
            "Print(b = \"AB\")",
            "Print(b = ToArray({ 65, 66 }))",
            "Print(b = { 65, 66 })",
            "Print(b <> \"AB\")"));

    // ---- S1.7 registered ----------------------------------------------------

    [Theory]
    [InlineData("BYTESNEW", 2, 1)]
    [InlineData("BYTESOF", 1, 1)]
    [InlineData("BYTESARRAY", 1, 1)]
    [InlineData("BYTESLEN", 1, 1)]
    [InlineData("BYTEAT", 2, 1)]
    [InlineData("BYTESSET", 3, 1)]
    [InlineData("BYTESFILL", 4, 1)]
    [InlineData("BYTESPUT", 3, 1)]
    [InlineData("BYTESPART", 3, 1)]
    [InlineData("BYTESJOIN", 2, 1)]
    [InlineData("BYTESOFTEXT", 1, 1)]
    [InlineData("BYTESTEXT", 1, 1)]
    [InlineData("READBYTES", 1, 1)]
    [InlineData("TRYREADBYTES", 1, 1)]
    [InlineData("WRITEBYTES", 2, 0)]
    [InlineData("TRYWRITEBYTES", 2, 1)]
    [InlineData("APPENDBYTES", 2, 0)]
    public void S1_7_EachNewBuiltinIsNamedAndHasItsEffect(string word, int pops, int pushes)
    {
        Assert.Contains(word, Engine.BuiltinWords);
        Assert.True(Effects.Builtin.TryGetValue(word, out Effects.Effect e), $"{word} has no row in Effects.cs");
        Assert.Equal((pops, pushes), (e.Pops, e.Pushes));
    }

    // ---- helpers ------------------------------------------------------------

    /// <summary>Every byte value once, in order, and then the pair 13, 10.</summary>
    static byte[] EveryByte() =>
        Enumerable.Range(0, 256).Select(n => (byte)n).Concat(new byte[] { 13, 10 }).ToArray();

    /// <summary>A Select Case over the Result, which is the only way in.</summary>
    const string WhyDef =
        "Def Why(r As Result) As String\n" +
        "    Select Case r\n" +
        "        Case Ok(b)\n" +
        "            \"OK \" & Str(BytesLen(b))\n" +
        "        Case Err(why, at)\n" +
        "            \"ERR \" & why & \" @\" & Str(at)\n" +
        "        Case Else\n" +
        "            \"UNREACHABLE\"\n\n";

    static string RunWhy(string path) =>
        RunsSrc(WhyDef + Body($"Print(Why(TryReadBytes(\"{Esc(path)}\")))"));

    /// <summary>A Windows path inside a Shoddy string literal.</summary>
    static string Esc(string path) => path.Replace("\\", "\\\\");

    static string Body(params string[] lines) =>
        "Def Main()\n" + string.Concat(lines.Select(l => "    " + l + "\n"));

    static string Runs(params string[] lines) => RunsSrc(Body(lines));

    static string RunsSrc(string src)
    {
        var prog = Parser.Parse(Lexer.ReadProgram(WriteTemp(src)));
        var output = new StringWriter();
        int exit = Weaver.Execute(prog, null, output, TextReader.Null, Array.Empty<string>());
        Assert.True(exit == 0, $"expected exit 0, got {exit}");
        return output.ToString();
    }

    static string Fails(params string[] lines)
    {
        var err = new StringWriter();
        TextWriter oldErr = Console.Error;
        Console.SetError(err);
        try
        {
            var prog = Parser.Parse(Lexer.ReadProgram(WriteTemp(Body(lines))));
            int exit = Weaver.Execute(prog, null, new StringWriter(), TextReader.Null,
                                      Array.Empty<string>());
            Assert.Equal(1, exit);
            return err.ToString();
        }
        finally { Console.SetError(oldErr); }
    }

    /// <summary>Weave and run with the file root in the grants the way a
    /// host gives it, and the working directory at the root.</summary>
    static (int Exit, string Out, string Err) Execute(string root, string src)
    {
        string file = WriteTemp(src);
        string wasCwd = Directory.GetCurrentDirectory();
        var err = new StringWriter();
        TextWriter oldErr = Console.Error;
        Console.SetError(err);
        try
        {
            Directory.SetCurrentDirectory(root);
            var prog = Parser.Parse(Lexer.ReadProgram(file));
            var output = new StringWriter();
            int exit = Weaver.Execute(prog, null, output, TextReader.Null, Array.Empty<string>(),
                                      new Grants(Grants.Names, root));
            return (exit, output.ToString(), err.ToString());
        }
        finally
        {
            Directory.SetCurrentDirectory(wasCwd);
            Console.SetError(oldErr);
        }
    }

    static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "shoddy-bytes", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static string WriteTemp(string src)
    {
        string path = Path.Combine(TempDir(), "prog.shoddy");
        File.WriteAllText(path, src);
        return path;
    }
}
