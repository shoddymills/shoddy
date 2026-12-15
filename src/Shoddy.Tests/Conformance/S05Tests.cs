// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using Shoddy.Runtime;
using Xunit;

namespace Shoddy.Tests.Conformance;

/// <summary>
/// F02 story S5, one specified generator: the engine tests. They cover
/// what a program cannot see: the generator against its published
/// reference, a second run, and the work Shuffle and Sample do. The cases
/// in conformance/s05/ prove the numbers the spec lists.
/// </summary>
[Collection("golden")]
public class S05Tests
{
    /// <summary>The numbers the spec lists come from integer arithmetic
    /// only, so they are the same on every platform. This proves that
    /// arithmetic against the published reference of each half.</summary>
    [Fact]
    public void S5_1_TheGeneratorIsTheReferenceXoshiroSeededThroughSplitMix64()
    {
        ulong x = 0;
        Assert.Equal(0xE220A8397B1DCDAFUL, Xoshiro.SplitMix64(ref x));
        Assert.Equal(0x6E789E6AA1B965F4UL, Xoshiro.SplitMix64(ref x));
        Assert.Equal(0x06C45D188009454FUL, Xoshiro.SplitMix64(ref x));
        Assert.Equal(0xF88BB8A8724C81ECUL, Xoshiro.SplitMix64(ref x));

        var g = new Xoshiro(1, 2, 3, 4);
        Assert.Equal(11520UL, g.Next());
        Assert.Equal(0UL, g.Next());
        Assert.Equal(1509978240UL, g.Next());
        Assert.Equal(1215971899390074240UL, g.Next());

        // Seed(0) is SplitMix64 from the bits of 0, and Rnd is the top 53
        // bits of each word as a fraction.
        x = 0;
        var seeded = new Xoshiro(Xoshiro.SplitMix64(ref x), Xoshiro.SplitMix64(ref x),
                                 Xoshiro.SplitMix64(ref x), Xoshiro.SplitMix64(ref x));
        var zero = new Xoshiro(0.0);
        var negativeZero = new Xoshiro(-0.0);
        for (int k = 0; k < 100; k++)
        {
            double want = (seeded.Next() >> 11) / 9007199254740992.0;
            Assert.Equal(want, zero.NextDouble());
            Assert.Equal(want, negativeZero.NextDouble());
        }
    }

    static double FirstRnd()
    {
        var rt = new Engine(TextWriter.Null);
        rt.Builtin("RND", 1);
        return rt.Pop(1).Num;
    }

    [Fact]
    public void S5_5_TwoRunsWithoutASeedGiveDifferentNumbers()
    {
        var firsts = new HashSet<double>();
        for (int k = 0; k < 10; k++) firsts.Add(FirstRnd());
        Assert.Equal(10, firsts.Count);
    }

    static Value ListOf(int n)
    {
        var vals = new Value[n];
        for (int k = 0; k < n; k++) vals[k] = Value.OfNum(k + 1);
        return Value.OfList(Cell.FromValues(vals));
    }

    static long Moved(string word, int n)
    {
        var rt = new Engine(TextWriter.Null);
        rt.Push(Value.OfNum(42));
        rt.Builtin("SEED", 1);
        rt.Push(ListOf(n));
        if (word == "SAMPLE") rt.Push(Value.OfNum(n / 2));
        rt.Builtin(word, 1);
        Assert.Equal(word == "SAMPLE" ? n / 2 : n, rt.Pop(1).List!.Length);
        return rt.ItemsMoved;
    }

    [Theory]
    [InlineData("SHUFFLE")]
    [InlineData("SAMPLE")]
    public void S5_9_ShuffleAndSampleMoveItemsInProportionToTheLength(string word)
    {
        long small = Moved(word, 10_000);
        long large = Moved(word, 100_000);
        Assert.True(small > 0);
        Assert.Equal(10 * small, large);
    }
}
