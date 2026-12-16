// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Security.Cryptography;

namespace Shoddy.Runtime;

/// <summary>
/// The generator behind Rnd, Seed, Shuffle and Sample: xoshiro256**, as
/// Blackman and Vigna publish it. Seed fills its four words from SplitMix64,
/// started at the 64 bits of the Number, so every Number is a seed and two
/// different Numbers are two different seeds. Negative zero is the seed 0,
/// because it is the Number 0. Every step is integer arithmetic, so a seed
/// gives the same numbers on every platform.
/// </summary>
public sealed class Xoshiro
{
    ulong s0, s1, s2, s3;

    /// <summary>A generator seeded from the operating system, for a
    /// program that never calls Seed.</summary>
    public Xoshiro()
    {
        Span<byte> b = stackalloc byte[32];
        do
        {
            RandomNumberGenerator.Fill(b);
            s0 = BitConverter.ToUInt64(b[..8]);
            s1 = BitConverter.ToUInt64(b[8..16]);
            s2 = BitConverter.ToUInt64(b[16..24]);
            s3 = BitConverter.ToUInt64(b[24..]);
        } while ((s0 | s1 | s2 | s3) == 0);
    }

    /// <summary>The generator Seed(n) makes.</summary>
    public Xoshiro(double n)
    {
        if (n == 0) n = 0;                    // negative zero is 0
        ulong x = (ulong)BitConverter.DoubleToInt64Bits(n);
        s0 = SplitMix64(ref x);
        s1 = SplitMix64(ref x);
        s2 = SplitMix64(ref x);
        s3 = SplitMix64(ref x);
    }

    /// <summary>A generator with its four words given, so that a test can
    /// check it against the published reference.</summary>
    public Xoshiro(ulong a, ulong b, ulong c, ulong d) { s0 = a; s1 = b; s2 = c; s3 = d; }

    /// <summary>One step of SplitMix64: x moves on, and the answer is the
    /// next 64 bits.</summary>
    public static ulong SplitMix64(ref ulong x)
    {
        x += 0x9E3779B97F4A7C15UL;
        ulong z = x;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    static ulong Rotl(ulong x, int k) => (x << k) | (x >> (64 - k));

    /// <summary>The next 64 bits.</summary>
    public ulong Next()
    {
        ulong result = Rotl(s1 * 5, 7) * 9;
        ulong t = s1 << 17;
        s2 ^= s0;
        s3 ^= s1;
        s1 ^= s2;
        s0 ^= s3;
        s2 ^= t;
        s3 = Rotl(s3, 45);
        return result;
    }

    /// <summary>The next Rnd: the top 53 bits as a fraction, so at least
    /// 0 and below 1.</summary>
    public double NextDouble() => (Next() >> 11) * (1.0 / 9007199254740992.0);
}
