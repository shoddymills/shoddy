// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using Shoddy.Runtime;

namespace Shoddy.Tests;

/// <summary>
/// The words that change a whole Bytes value in one pass: stories S2.3
/// and S2.4 of the bytes feature file. Each test is named for its story.
///
/// The answers a suite can assert are in tst/bytestest.shoddy. Each stop
/// is here, with its message fixed, as the same text is on
/// docs/errors.html. The last test holds the new operations on the blocks
/// to a flat array, at the sizes where a block edge falls.
///
/// (In "golden" because Fails redirects Console.Error.)
/// </summary>
[Collection("golden")]
public class BytesWholeValueTests
{
    const string Reversed = "Let rev = BytesOf(Map(Range(0, 255), Fn(n) => 255 - n))";

    static string Fails(params string[] lines) => BytesPrograms.Fails(BytesPrograms.Body(lines));

    // ---- S2.3 whole-value words -------------------------------------------

    [Theory]
    [InlineData("BytesLookup(BytesOf({ 1 }), BytesNew(255, 0))", "BYTESLOOKUP: the table is 255 bytes, and it must be 256")]
    [InlineData("BytesLookup(BytesOf({ 1 }), BytesNew(257, 0))", "BYTESLOOKUP: the table is 257 bytes, and it must be 256")]
    [InlineData("BytesLookup(BytesOf({ 1 }), BytesNew(0, 0))", "BYTESLOOKUP: the table is 0 bytes, and it must be 256")]
    [InlineData("BytesLookup(BytesOf({ 1 }), ToArray(Range(0, 255)))", "BYTESLOOKUP expects BYTES, got ARRAY")]
    [InlineData("BytesLookup(\"AB\", BytesNew(256, 0))", "BYTESLOOKUP expects BYTES, got STRING")]
    public void S2_3_ATableThatIsNot256LongStopsBytesLookup(string call, string message)
        => Assert.Contains(message, Fails($"Print({call})"));

    [Theory]
    [InlineData("BytesSpread(b, BytesNew(256, 0), 0)", "BYTESSPREAD: count 0 is outside 1 to 256")]
    [InlineData("BytesSpread(b, BytesNew(256, 0), 257)", "BYTESSPREAD: count 257 is outside 1 to 256")]
    [InlineData("BytesSpread(b, BytesNew(256, 0), 0 - 1)", "BYTESSPREAD: count -1 is outside 1 to 256")]
    [InlineData("BytesSpread(b, BytesNew(256, 0), 1.5)", "BYTESSPREAD: count 1.5 is not a whole number")]
    [InlineData("BytesSpread(b, BytesNew(256, 0), Exp(1000))", "BYTESSPREAD: count inf is not a whole number")]
    [InlineData("BytesSpread(b, BytesNew(256, 0), 2)", "BYTESSPREAD: the table is 256 bytes, and it must be 512")]
    [InlineData("BytesSpread(b, BytesNew(2048, 0), 1)", "BYTESSPREAD: the table is 2048 bytes, and it must be 256")]
    [InlineData("BytesSpread(b, BytesNew(65535, 0), 256)", "BYTESSPREAD: the table is 65535 bytes, and it must be 65536")]
    [InlineData("BytesSpread(b, 7, 1)", "BYTESSPREAD expects BYTES, got NUMBER")]
    public void S2_3_ACountOutside1To256OrATableOfTheWrongLengthStopsBytesSpread(string call, string message)
        => Assert.Contains(message, Fails("Let b = BytesOf({ 1, 2 })", $"Print({call})"));

    [Fact]
    public void S2_3_ASpreadPastTheLimitStopsBeforeItAsksForTheMemory()
        // 1,048,577 bytes, each to 256, is 268,435,712: 256 past the limit.
        => Assert.Contains("BYTESSPREAD: the result would be 268435712 bytes, and the limit is 268435456",
            Fails("Print(BytesSpread(BytesNew(1048577, 0), BytesNew(65536, 0), 256))"));

    [Theory]
    [InlineData("BytesPick(b, ToArray({ 1, 0 }))", "BYTESPICK: position 0 is outside a value of 4 bytes")]
    [InlineData("BytesPick(b, ToArray({ 5 }))", "BYTESPICK: position 5 is outside a value of 4 bytes")]
    [InlineData("BytesPick(b, ToArray({ 0 - 1 }))", "BYTESPICK: position -1 is outside a value of 4 bytes")]
    [InlineData("BytesPick(b, ToArray({ 1.5 }))", "BYTESPICK: position 1.5 is not a whole number")]
    [InlineData("BytesPick(b, { 2, 9 })", "BYTESPICK: position 9 is outside a value of 4 bytes")]
    [InlineData("BytesPick(b, ToArray({ 1, \"A\" }))", "BYTESPICK expects a NUMBER, got STRING")]
    [InlineData("BytesPick(b, 2)", "BYTESPICK expects a LIST or ARRAY, got NUMBER")]
    [InlineData("BytesPick(BytesNew(0, 0), ToArray({ 1 }))", "BYTESPICK: position 1 is outside a value of 0 bytes")]
    public void S2_3_APositionOutsideTheValueStopsBytesPick(string call, string message)
        => Assert.Contains(message, Fails("Let b = BytesOf({ 10, 20, 30, 40 })", $"Print({call})"));

    [Theory]
    [InlineData("BytesTurn(b, 1.5)", "BYTESTURN: distance 1.5 is not a whole number")]
    [InlineData("BytesTurn(b, Exp(1000))", "BYTESTURN: distance inf is not a whole number")]
    [InlineData("BytesTurn(b, Exp(1000) - Exp(1000))", "BYTESTURN: distance nan is not a whole number")]
    [InlineData("BytesTurn(BytesNew(0, 0), 0.5)", "BYTESTURN: distance 0.5 is not a whole number")]
    [InlineData("BytesTurn(\"ABC\", 1)", "BYTESTURN expects BYTES, got STRING")]
    public void S2_3_ADistanceThatIsNotAWholeNumberStopsBytesTurn(string call, string message)
        => Assert.Contains(message, Fails("Let b = BytesOf({ 1, 2, 3 })", $"Print({call})"));

    [Fact]
    public void S2_3_TheWordsGiveTheBytesTheStoryNames()
        // The suite asserts these with =. Here the bytes are printed, so a
        // value that is equal for the wrong reason would show.
        => Assert.Equal(
            "Array(255, 254, 253)\nArray(0, 255, 7, 248)\nArray(30, 10, 10, 20)\n" +
            "Array(3, 4, 5, 1, 2)\nArray(5, 1, 2, 3, 4)\nBytes(0)\n", BytesPrograms.Runs(
            Reversed,
            "Let pairs = BytesOf(Map(Range(0, 511), Fn(i) => Ifte(i Mod 2 = 0, Floor(i / 2), 255 - Floor(i / 2))))",
            "Let five = BytesOf({ 1, 2, 3, 4, 5 })",
            "Print(BytesArray(BytesLookup(BytesOf({ 0, 1, 2 }), rev)))",
            "Print(BytesArray(BytesSpread(BytesOf({ 0, 7 }), pairs, 2)))",
            "Print(BytesArray(BytesPick(BytesOf({ 10, 20, 30 }), ToArray({ 3, 1, 1, 2 }))))",
            "Print(BytesArray(BytesTurn(five, 2)))",
            "Print(BytesArray(BytesTurn(five, 0 - 1)))",
            "Print(BytesTurn(BytesNew(0, 0), 7))"));

    // ---- S2.4 AND, OR and XOR across two values -----------------------------

    [Theory]
    [InlineData("BytesAnd(BytesOf({ 1, 2 }), BytesOf({ 1, 2, 3 }))", "BYTESAND: a value of 2 bytes and a value of 3 bytes are not the same length")]
    [InlineData("BytesOr(BytesNew(5000, 1), BytesNew(4999, 1))", "BYTESOR: a value of 5000 bytes and a value of 4999 bytes are not the same length")]
    [InlineData("BytesXor(BytesNew(0, 0), BytesOf({ 9 }))", "BYTESXOR: a value of 0 bytes and a value of 1 bytes are not the same length")]
    [InlineData("BytesAnd(BytesOf({ 1 }), \"A\")", "BYTESAND expects BYTES, got STRING")]
    [InlineData("BytesXor(ToArray({ 1 }), BytesOf({ 1 }))", "BYTESXOR expects BYTES, got ARRAY")]
    public void S2_4_TwoValuesOfDifferentLengthsStopEachOfTheThreeWords(string call, string message)
        => Assert.Contains(message, Fails($"Print({call})"));

    [Fact]
    public void S2_4_TheThreeWordsGiveTheBytesTheStoryNames()
        => Assert.Equal("Array(8, 15)\nArray(14, 255)\nArray(6, 240)\nBytes(0)\n", BytesPrograms.Runs(
            "Let a = BytesOf({ 12, 255 })",
            "Let b = BytesOf({ 10, 15 })",
            "Print(BytesArray(BytesAnd(a, b)))",
            "Print(BytesArray(BytesOr(a, b)))",
            "Print(BytesArray(BytesXor(a, b)))",
            "Print(BytesXor(BytesNew(0, 0), BytesNew(0, 0)))"));

    // ---- the blocks, held to a flat array -------------------------------------

    [Fact]
    public void S2_3_EveryWholeValueChangeAgreesWithAFlatArrayAcrossBlockEdges()
    {
        var rnd = new Random(20261129);
        int[] sizes = { 0, 1, 2, 7, 4095, 4096, 4097, 8191, 8192, 8193, 12288, 20480 };
        int[] widths = { 1, 2, 3, 7, 8, 13, 256 };

        byte[] Bytes(int n) { var a = new byte[n]; rnd.NextBytes(a); return a; }
        void Same(byte[] want, Blob got, string what)
        {
            Assert.True(want.Length == got.Length, $"{what}: length {got.Length}, wanted {want.Length}");
            Assert.True(want.AsSpan().SequenceEqual(got.ToArray()), $"{what}: the bytes differ");
            Assert.True(got.SameBytes(Blob.FromArray(want)), $"{what}: not equal to the same bytes made flat");
        }

        foreach (int size in sizes)
        {
            byte[] flat = Bytes(size), other = Bytes(size);
            Blob blob = Blob.FromArray(flat), blob2 = Blob.FromArray(other);

            byte[] table = Bytes(256);
            Same(flat.Select(v => table[v]).ToArray(), blob.Lookup(table), $"lookup at {size}");

            foreach (int n in widths)
            {
                byte[] wide = Bytes(256 * n);
                byte[] want = flat.SelectMany(v => wide.AsSpan(v * n, n).ToArray()).ToArray();
                Same(want, blob.Spread(wide, n), $"spread by {n} at {size}");
            }

            foreach (int k in new[] { 0, 1, size / 2, size - 1, size, Math.Min(size, 4096), Math.Min(size, 4097) }.Distinct())
            {
                if (k < 0 || k > size) continue;
                Same(flat.Skip(k).Concat(flat.Take(k)).ToArray(), blob.Turn(k), $"turn by {k} at {size}");
            }

            Same(flat.Zip(other, (x, y) => (byte)(x & y)).ToArray(), Blob.Combine(blob, blob2, Blob.BitOp.And), $"and at {size}");
            Same(flat.Zip(other, (x, y) => (byte)(x | y)).ToArray(), Blob.Combine(blob, blob2, Blob.BitOp.Or), $"or at {size}");
            Same(flat.Zip(other, (x, y) => (byte)(x ^ y)).ToArray(), Blob.Combine(blob, blob2, Blob.BitOp.Xor), $"xor at {size}");
            Same(new byte[size], Blob.Combine(blob, blob, Blob.BitOp.Xor), $"xor with itself at {size}");
            Same(flat, blob, $"the original at {size} after every change");
        }
    }
}
