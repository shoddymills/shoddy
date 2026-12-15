// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using Shoddy.Runtime;
using Xunit;

namespace Shoddy.Tests.Conformance;

/// <summary>
/// F02 story S3, lists that copy nothing: the engine tests. They count the
/// bytes the engine allocates, which a program cannot see. S3.3 is a case
/// in conformance/s03/.
/// </summary>
[Collection("golden")]
public class S03Tests
{
    static Cell ListOf(int n)
    {
        var vals = new Value[n];
        for (int k = 0; k < n; k++) vals[k] = Value.OfNum(k + 1);
        return Cell.FromValues(vals);
    }

    /// <summary>The bytes this thread allocates while the action runs.</summary>
    static long Allocated(Action act)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        act();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    /// <summary>Rest from the head of a fresh list to its end, and the
    /// bytes that took.</summary>
    static long Walk(int n)
    {
        var rt = new Engine(TextWriter.Null);
        rt.Push(Value.OfList(ListOf(n)));
        long bytes = Allocated(() =>
        {
            for (int k = 0; k < n; k++) rt.Builtin("REST", 1);
        });
        Assert.Equal(0, rt.Pop(1).List!.Length);
        return bytes;
    }

    [Fact]
    public void S3_1_RestAllocatesNothing()
    {
        // The runtime compiles a method again as it gets hot, and that can
        // allocate on this thread. Walks first until the word is settled,
        // then the least of three fresh walks: an allocation made by Rest
        // itself would show in every one of them.
        for (int k = 0; k < 5; k++) Walk(100_000);
        foreach (int n in new[] { 10, 100_000 })
        {
            long least = long.MaxValue;
            for (int k = 0; k < 3; k++) least = Math.Min(least, Walk(n));
            Assert.Equal(0, least);
        }
    }

    [Fact]
    public void S3_2_PrependAllocatesOneCellAndSharesTheOldList()
    {
        var sizes = new List<long>();
        foreach (int n in new[] { 10, 100_000 })
        {
            var rt = new Engine(TextWriter.Null);
            Cell old = ListOf(n);
            Value item = Value.OfNum(0);
            rt.Push(item);
            rt.Push(Value.OfList(old));
            rt.Builtin("PREPEND", 1);         // the first call compiles the word
            Value warm = rt.Pop(1);
            Assert.Same(old, warm.List!.Tail);

            rt.Push(item);
            rt.Push(Value.OfList(old));
            long bytes = Allocated(() => rt.Builtin("PREPEND", 1));
            Value made = rt.Pop(1);
            Assert.Same(old, made.List!.Tail);
            Assert.Equal(n + 1, made.List.Length);
            sizes.Add(bytes);
        }
        // One cell: the same few bytes whatever the length of the list.
        Assert.Equal(sizes[0], sizes[1]);
        Assert.True(sizes[0] <= 256, $"Prepend allocated {sizes[0]} bytes");
    }
}
