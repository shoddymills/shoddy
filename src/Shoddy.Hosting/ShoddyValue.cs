// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using Shoddy.Runtime;

namespace Shoddy.Hosting;

/// <summary>
/// A Shoddy value as a host sees it: construction for what a caller
/// hands in (numbers, strings, booleans, lists, bytes), destructuring for
/// what a word hands back (including record fields by name). Wraps the
/// runtime's own <c>Value</c> so nothing is copied and record identity
/// — which is reference identity on the shared TypeDef — survives the
/// crossing intact.
///
/// Records are minted by the mill's own constructor words, never by the
/// host: a host that needs a fresh RckState calls HxFresh. That is what
/// keeps one set of rules for what a record is.
/// </summary>
public readonly struct ShoddyValue
{
    internal readonly Value? V;

    internal ShoddyValue(Value v) => V = v;

    Value Val => V ?? throw new InvalidOperationException(
        "this ShoddyValue is empty. It was default-constructed, not returned by a word");

    // ---- construction ----

    public static ShoddyValue Num(double d) => new(Value.OfNum(d));

    public static ShoddyValue Str(string s) =>
        new(Value.OfStr(s ?? throw new ArgumentNullException(nameof(s))));

    public static ShoddyValue Bool(bool b) => new(Value.OfBool(b));

    /// <summary>A list, built the way the runtime builds one: a chain of
    /// cells whose head is its identity, so the result is
    /// indistinguishable from a list a program made.</summary>
    public static ShoddyValue ListOf(IEnumerable<ShoddyValue> xs)
    {
        if (xs is null) throw new ArgumentNullException(nameof(xs));
        return new ShoddyValue(Value.OfList(Cell.FromValues(xs.Select(x => x.Val).ToArray())));
    }

    /// <summary>A Bytes value that holds a copy of the array. A Bytes
    /// value never changes once made, so the host's array is not kept.
    /// An array longer than 268,435,456 bytes is refused, as every word
    /// that makes a Bytes value refuses one.</summary>
    public static ShoddyValue Bytes(byte[] data) =>
        new(Value.OfBytes(Blob.FromArray(data ?? throw new ArgumentNullException(nameof(data)))));

    // ---- destructuring ----

    public double AsNum() => Val.T == VType.Num ? Val.Num
        : throw Mismatch("a NUMBER");

    public string AsStr() => Val.T == VType.Str ? Val.Str!
        : throw Mismatch("a STRING");

    public bool AsBool() => Val.T == VType.Bool ? Val.B
        : throw Mismatch("a BOOLEAN");

    /// <summary>The bytes of a Bytes value, as a new array the host owns.</summary>
    public byte[] AsBytes() => Val.T == VType.Bytes ? Val.Bytes!.ToArray()
        : throw Mismatch("BYTES");

    /// <summary>The record's type name (SOME, ERR, RCKSTATE, …), for
    /// dispatching on what a word answered — the host-side echo of
    /// Select Case.</summary>
    public string TypeName() => Val.T == VType.Rec
        ? Val.RType!.Name
        : Value.TypeName(Val.T);

    /// <summary>A record field, by its declared name, folded the way the
    /// language folds every name.</summary>
    public ShoddyValue Field(string name)
    {
        if (name is null) throw new ArgumentNullException(nameof(name));
        Value v = Val;
        if (v.T != VType.Rec) throw Mismatch("a RECORD");
        int i = v.RType!.FieldIndex(name.ToUpperInvariant());
        if (i < 0)
            throw new InvalidOperationException(
                $"{v.RType.Disp ?? v.RType.Name} has no field {name}");
        return new ShoddyValue(v.Elems![i]);
    }

    /// <summary>The items of a list (or the elements of an array). A
    /// quotation holding code rather than data refuses — a host reads
    /// values, it does not execute fragments.</summary>
    public IReadOnlyList<ShoddyValue> AsList()
    {
        Value v = Val;
        switch (v.T)
        {
            case VType.Arr:
                return v.Elems!.Select(e => new ShoddyValue(e)).ToArray();
            case VType.Quot when v.List != null:
                var result = new ShoddyValue[v.List.Length];
                int i = 0;
                foreach (QItem it in v.List.Items())
                {
                    Value? lit = it.Lit;
                    if (lit is null)
                        throw new InvalidOperationException(
                            "this quotation holds code, not data. AsList reads only lists of values");
                    result[i++] = new ShoddyValue(lit);
                }
                return result;
            default:
                throw Mismatch("a LIST or ARRAY");
        }
    }

    /// <summary>The value's printed form — the same repr the language
    /// prints, for diagnostics and logs.</summary>
    public override string ToString()
    {
        if (V is null) return "(empty)";
        var sw = new StringWriter();
        Printer.Repr(sw, V);
        return sw.ToString();
    }

    InvalidOperationException Mismatch(string wanted) => new(
        $"expected {wanted}, got {Value.TypeName(Val.T)}: {this}");
}
