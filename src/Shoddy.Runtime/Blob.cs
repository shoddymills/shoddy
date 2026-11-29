// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Text;

namespace Shoddy.Runtime;

/// <summary>
/// The bytes behind a Bytes value: a row of bytes that never changes once
/// made. It is named Blob because Engine already has a member named Bytes.
///
/// HELD AS BLOCKS. The bytes sit in blocks of 4,096 behind one array of
/// block references. Every block is full except the last, which is
/// exactly as long as the bytes left over. A change copies one block and
/// the array of references, so a poke into a 65,536-byte memory image
/// copies about four thousand bytes and not all of them. One flat array
/// would copy the whole value on every change.
///
/// BLOCKS ARE SHARED, NEVER WRITTEN TWICE. A block is filled when it is
/// made and not touched again. That is what lets two values point at the
/// same block: a change shares every block it did not touch, a join
/// shares the whole blocks of its left side, a part that starts on a
/// block edge shares the whole blocks it covers, and a value made of one
/// repeated byte points every reference at one block. Any other part
/// copies its bytes, so a short part never keeps a long value alive.
///
/// THE CALLER CHECKS, THIS CLASS TRUSTS. Positions here count from 0 and
/// are taken as valid. The builtins in Engine.cs check every position,
/// length and limit first, and they hold the messages, because the errors
/// gate reads that file and no other.
/// </summary>
public sealed class Blob
{
    public const int BlockSize = 4096;
    const int Shift = 12;
    const int Mask = BlockSize - 1;

    /// <summary>The longest Bytes value any word may make.</summary>
    public const int MaxLength = 268_435_456;

    public static readonly Blob Empty = new(Array.Empty<byte[]>(), 0);

    readonly byte[][] blocks;
    public readonly int Length;

    Blob(byte[][] blocks, int length)
    {
        this.blocks = blocks;
        Length = length;
    }

    static int BlockCount(int length) => (length + Mask) >> Shift;

    /// <summary>How long block k is, in a value of that length.</summary>
    static int SizeOf(int k, int length) => Math.Min(BlockSize, length - (k << Shift));

    static byte[][] NewBlocks(int length)
    {
        var made = new byte[BlockCount(length)][];
        for (int k = 0; k < made.Length; k++) made[k] = new byte[SizeOf(k, length)];
        return made;
    }

    static byte[] FilledBlock(int size, byte value)
    {
        var block = new byte[size];
        if (value != 0) Array.Fill(block, value);
        return block;
    }

    static void CheckLength(int length)
    {
        if (length < 0 || length > MaxLength)
            throw new ArgumentOutOfRangeException(nameof(length),
                $"a Bytes value holds from 0 to {MaxLength} bytes, not {length}");
    }

    // ---- making -----------------------------------------------------------

    /// <summary>A value holding a copy of the array's bytes.</summary>
    public static Blob FromArray(byte[] data) =>
        From(data ?? throw new ArgumentNullException(nameof(data)));

    public static Blob From(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0) return Empty;
        CheckLength(data.Length);
        byte[][] made = NewBlocks(data.Length);
        for (int k = 0; k < made.Length; k++)
            data.Slice(k << Shift, made[k].Length).CopyTo(made[k]);
        return new Blob(made, data.Length);
    }

    /// <summary>A value of one repeated byte. Every whole block is the
    /// same block, so the cost is one block and the references.</summary>
    public static Blob Filled(int length, byte value)
    {
        if (length == 0) return Empty;
        CheckLength(length);
        var made = new byte[BlockCount(length)][];
        int last = made.Length - 1;
        if (last > 0)
        {
            byte[] full = FilledBlock(BlockSize, value);
            for (int k = 0; k < last; k++) made[k] = full;
        }
        int tail = SizeOf(last, length);
        made[last] = tail == BlockSize && last > 0 ? made[0] : FilledBlock(tail, value);
        return new Blob(made, length);
    }

    /// <summary>The next length bytes of a stream. A stream that ends
    /// early throws, as any short read does.</summary>
    public static Blob ReadFrom(Stream source, int length)
    {
        if (length == 0) return Empty;
        CheckLength(length);
        byte[][] made = NewBlocks(length);
        foreach (byte[] block in made) source.ReadExactly(block);
        return new Blob(made, length);
    }

    /// <summary>A value built one byte at a time, in order, straight into
    /// its blocks. The length is fixed when the builder is made.</summary>
    public sealed class Builder
    {
        readonly byte[][] made;
        readonly int length;
        int at;

        public Builder(int length)
        {
            CheckLength(length);
            this.length = length;
            made = NewBlocks(length);
        }

        public void Add(byte value)
        {
            made[at >> Shift][at & Mask] = value;
            at++;
        }

        public Blob Done()
        {
            if (at != length)
                throw new InvalidOperationException($"a Bytes value of {length} was given {at} bytes");
            return length == 0 ? Empty : new Blob(made, length);
        }
    }

    // ---- reading ----------------------------------------------------------

    public byte At(int index) => blocks[index >> Shift][index & Mask];

    /// <summary>Copy the bytes from start into dest, filling it.</summary>
    public void CopyTo(int start, Span<byte> dest)
    {
        int done = 0;
        while (done < dest.Length)
        {
            int from = start + done;
            byte[] block = blocks[from >> Shift];
            int offset = from & Mask;
            int n = Math.Min(block.Length - offset, dest.Length - done);
            block.AsSpan(offset, n).CopyTo(dest.Slice(done));
            done += n;
        }
    }

    public byte[] ToArray()
    {
        var flat = new byte[Length];
        CopyTo(0, flat);
        return flat;
    }

    /// <summary>The bytes as text, one character for each byte.</summary>
    public string ToLatin1() => string.Create(Length, this, static (text, blob) =>
    {
        int at = 0;
        foreach (byte[] block in blob.blocks)
        {
            Encoding.Latin1.GetChars(block, text.Slice(at));
            at += block.Length;
        }
    });

    public void WriteTo(Stream target)
    {
        foreach (byte[] block in blocks) target.Write(block, 0, block.Length);
    }

    /// <summary>The same bytes in the same order. Two values of one
    /// length have the same block layout, so a block they share is equal
    /// without being read.</summary>
    public bool SameBytes(Blob other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (Length != other.Length) return false;
        for (int k = 0; k < blocks.Length; k++)
        {
            byte[] mine = blocks[k], theirs = other.blocks[k];
            if (!ReferenceEquals(mine, theirs) && !mine.AsSpan().SequenceEqual(theirs)) return false;
        }
        return true;
    }

    // ---- changing: each gives a new value ---------------------------------

    public Blob Set(int index, byte value)
    {
        var made = (byte[][])blocks.Clone();
        var block = (byte[])made[index >> Shift].Clone();
        block[index & Mask] = value;
        made[index >> Shift] = block;
        return new Blob(made, Length);
    }

    public Blob Fill(int start, int count, byte value)
    {
        if (count == 0) return this;
        var made = (byte[][])blocks.Clone();
        int end = start + count;
        byte[]? full = null;
        for (int k = start >> Shift; (k << Shift) < end; k++)
        {
            int at = k << Shift;
            int lo = Math.Max(start, at) - at;
            int hi = Math.Min(end, at + made[k].Length) - at;
            if (lo == 0 && hi == BlockSize)
                made[k] = full ??= FilledBlock(BlockSize, value);
            else
            {
                var block = (byte[])made[k].Clone();
                block.AsSpan(lo, hi - lo).Fill(value);
                made[k] = block;
            }
        }
        return new Blob(made, Length);
    }

    /// <summary>The bytes of src laid over this value from start. A block
    /// that src covers whole, from a block edge, is src's own block.</summary>
    public Blob Put(int start, Blob src)
    {
        if (src.Length == 0) return this;
        var made = (byte[][])blocks.Clone();
        int end = start + src.Length;
        bool onEdge = (start & Mask) == 0;
        int first = start >> Shift;
        for (int k = first; (k << Shift) < end; k++)
        {
            int at = k << Shift;
            int lo = Math.Max(start, at) - at;
            int hi = Math.Min(end, at + made[k].Length) - at;
            if (onEdge && hi == made[k].Length && src.blocks[k - first].Length == hi)
                made[k] = src.blocks[k - first];
            else
            {
                var block = (byte[])made[k].Clone();
                src.CopyTo(at + lo - start, block.AsSpan(lo, hi - lo));
                made[k] = block;
            }
        }
        return new Blob(made, Length);
    }

    /// <summary>count bytes from start. From a block edge the whole
    /// blocks are shared. Anywhere else the bytes are copied.</summary>
    public Blob Part(int start, int count)
    {
        if (count == 0) return Empty;
        if (start == 0 && count == Length) return this;
        var made = new byte[BlockCount(count)][];
        if ((start & Mask) == 0)
        {
            int first = start >> Shift;
            for (int k = 0; k < made.Length; k++)
            {
                byte[] block = blocks[first + k];
                int want = SizeOf(k, count);
                made[k] = block.Length == want ? block : block.AsSpan(0, want).ToArray();
            }
        }
        else
        {
            for (int k = 0; k < made.Length; k++)
            {
                made[k] = new byte[SizeOf(k, count)];
                CopyTo(start + (k << Shift), made[k]);
            }
        }
        return new Blob(made, count);
    }

    /// <summary>The bytes of a and then the bytes of b. The whole blocks
    /// of a are shared. When a ends on a block edge the blocks of b are
    /// shared too. The caller has checked the length of the result.</summary>
    public static Blob Join(Blob a, Blob b)
    {
        if (a.Length == 0) return b;
        if (b.Length == 0) return a;
        int length = a.Length + b.Length;
        var made = new byte[BlockCount(length)][];
        int whole = a.Length >> Shift;
        Array.Copy(a.blocks, made, whole);
        if ((a.Length & Mask) == 0)
        {
            Array.Copy(b.blocks, 0, made, whole, b.blocks.Length);
            return new Blob(made, length);
        }
        for (int k = whole; k < made.Length; k++)
        {
            var block = new byte[SizeOf(k, length)];
            int at = k << Shift;
            int fromA = at < a.Length ? a.Length - at : 0;
            if (fromA > 0) a.CopyTo(at, block.AsSpan(0, fromA));
            b.CopyTo(at + fromA - a.Length, block.AsSpan(fromA));
            made[k] = block;
        }
        return new Blob(made, length);
    }
}
