// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Runtime;

namespace Shoddy.Tests;

/// <summary>
/// Stories E3 and E4 of the Bytes edges in the bytes-and-images feature
/// file: the two Bytes handle words, BRead and BWrite, and the two number
/// words, BytesOfNum and NumOfBytes. A stop ends a suite, so each stop is
/// here as its own program, run to its own end, with the message fixed;
/// the same text is on docs/errors.html. The answers a suite can assert
/// are in tst/bytestest.shoddy.
///
/// (In "golden" because Fails redirects Console.Error.)
/// </summary>
[Collection("golden")]
public class BytesEdgesTests
{
    // ---- E3 the handle table ----------------------------------------------

    [Fact]
    public void E3_BWriteWritesEveryByteAndBReadGivesExactlyTheBytesAskedFor()
    {
        string path = Path.Combine(TempDir(), "rec.bin");
        Assert.Equal("6\nTrue\n6\n3\n5\n", Runs(
            $"Let f = BOpen(\"{Esc(path)}\")",
            "BWrite(f, BytesOf({ 1, 2, 3, 0, 255 }))",
            "Print(BPos(f))",
            "Seek(f, 1)",
            "Print(BRead(f, 5) = BytesOf({ 1, 2, 3, 0, 255 }))",
            "Print(BPos(f))",
            "Seek(f, 2)",
            "Print(ByteAt(BRead(f, 2), 2))",
            "Print(BSize(f))",
            "BClose(f)"));
        Assert.Equal(new byte[] { 1, 2, 3, 0, 255 }, File.ReadAllBytes(path));
    }

    [Fact]
    public void E3_TheEmptyValueWritesNothingAndMovesNothing()
    {
        string path = Path.Combine(TempDir(), "empty.bin");
        Assert.Equal("1\n0\n", Runs(
            $"Let f = BOpen(\"{Esc(path)}\")",
            "BWrite(f, BytesNew(0, 0))",
            "Print(BPos(f))",
            "Print(BSize(f))",
            "BClose(f)"));
    }

    [Theory]
    [InlineData("0", "BREAD: byte count must be at least 1")]
    [InlineData("0 - 3", "BREAD: byte count must be at least 1")]
    [InlineData("2.5", "BREAD: byte count 2.5 is not a whole number")]
    [InlineData("268435457", "BREAD: byte count 268435457 is outside 1 to 268435456")]
    [InlineData("6", "BREAD: read past end of file")]
    public void E3_ACountThatIsNotARunOfTheFileStopsBRead(string count, string message)
    {
        string path = Path.Combine(TempDir(), "five.bin");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4, 5 });
        Assert.Contains(message, Fails(
            $"Let f = BOpen(\"{Esc(path)}\")",
            $"Print(BytesLen(BRead(f, {count})))"));
    }

    [Fact]
    public void E3_ARunThatStartsInsideTheFileAndEndsPastItStopsToo()
    {
        string path = Path.Combine(TempDir(), "five.bin");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4, 5 });
        Assert.Contains("BREAD: read past end of file", Fails(
            $"Let f = BOpen(\"{Esc(path)}\")",
            "Seek(f, 4)",
            "Print(BytesLen(BRead(f, 3)))"));
    }

    [Fact]
    public void E3_BWriteHandedAValueThatIsNotBytesStops()
    {
        string path = Path.Combine(TempDir(), "never.bin");
        Assert.Contains("BWRITE expects BYTES, got STRING", Fails(
            $"Let f = BOpen(\"{Esc(path)}\")",
            "BWrite(f, \"ABC\")"));
    }

    [Fact]
    public void E3_AHandleThatIsNotOpenStopsBothWords()
    {
        Assert.Contains("BREAD: 7 is not an open file handle", Fails("Print(BytesLen(BRead(7, 1)))"));
        Assert.Contains("BWRITE: 7 is not an open file handle", Fails("BWrite(7, BytesNew(1, 0))"));
    }

    [Fact]
    public void E3_AFileWrittenByTheOldNumberWordsReadsBackThroughNumOfBytes()
    {
        // PutNum wrote BitConverter.GetBytes(double) and PutBool one byte,
        // so this is the file an earlier program left behind.
        string path = Path.Combine(TempDir(), "old.bin");
        byte[] old = BitConverter.GetBytes(96.5)
            .Concat(new byte[] { 1 })
            .Concat(BitConverter.GetBytes(-91.25)).ToArray();
        File.WriteAllBytes(path, old);
        Assert.Equal("96.5\nTrue\n-91.25\n", Runs(
            $"Let f = BOpen(\"{Esc(path)}\")",
            "Print(NumOfBytes(BRead(f, 8)))",
            "Print(ByteAt(BRead(f, 1), 1) <> 0)",
            "Print(NumOfBytes(BRead(f, 8)))",
            "BClose(f)"));
    }

    // ---- E4 a Number as eight bytes ----------------------------------------

    [Fact]
    public void E4_BytesOfNumIsTheIeeeDoubleLowestByteFirst()
        => Assert.Equal("8\nTrue\nTrue\n", Runs(
            "Print(BytesLen(BytesOfNum(1)))",
            "Print(BytesOfNum(1) = BytesOf({ 0, 0, 0, 0, 0, 0, 240, 63 }))",
            "Print(BytesOfNum(0 - 2) = BytesOf({ 0, 0, 0, 0, 0, 0, 0, 192 }))"));

    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("0 - 1")]
    [InlineData("0.1")]
    [InlineData("1 / 3")]
    [InlineData("2 ^ 53")]
    [InlineData("10 ^ 308")]
    [InlineData("10 ^ (0 - 300)")]
    public void E4_EveryNumberRoundTripsThroughItsEightBytes(string expr)
        => Assert.Equal("True\n", Runs($"Print(NumOfBytes(BytesOfNum({expr})) = {expr})"));

    [Fact]
    public void E4_InfinityAndNegativeZeroKeepTheirBits()
        => Assert.Equal("True\nTrue\n128\n", Runs(
            "Let inf = BytesOf({ 0, 0, 0, 0, 0, 0, 240, 127 })",
            "Let ninf = BytesOf({ 0, 0, 0, 0, 0, 0, 240, 255 })",
            "Print(BytesOfNum(NumOfBytes(inf)) = inf)",
            "Print(BytesOfNum(NumOfBytes(ninf)) = ninf)",
            "Print(ByteAt(BytesOfNum(Negate(0)), 8))"));

    [Theory]
    [InlineData("NumOfBytes(BytesNew(5, 0))", "NUMOFBYTES: a Number is 8 bytes, got 5")]
    [InlineData("NumOfBytes(BytesNew(0, 0))", "NUMOFBYTES: a Number is 8 bytes, got 0")]
    [InlineData("NumOfBytes(BytesNew(9, 0))", "NUMOFBYTES: a Number is 8 bytes, got 9")]
    [InlineData("NumOfBytes(\"ABCDEFGH\")", "NUMOFBYTES expects BYTES, got STRING")]
    [InlineData("BytesLen(BytesOfNum(\"A\"))", "BYTESOFNUM expects a NUMBER, got STRING")]
    public void E4_AValueThatIsNotEightBytesOrNotANumberStops(string expr, string message)
        => Assert.Contains(message, Fails($"Print({expr})"));

    // ---- helpers -----------------------------------------------------------

    /// <summary>A Windows path inside a Shoddy string literal.</summary>
    static string Esc(string path) => path.Replace("\\", "\\\\");

    static string Body(params string[] lines) =>
        "Def Main()\n" + string.Concat(lines.Select(l => "    " + l + "\n"));

    static string Runs(params string[] lines)
    {
        var prog = Parser.Parse(Lexer.ReadProgram(WriteTemp(Body(lines))));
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
