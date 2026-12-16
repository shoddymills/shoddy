// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Globalization;

namespace Shoddy.Runtime;

/// <summary>
/// Number and value formatting — critical for byte-identical output.
/// A Number prints as the shortest text that reads back as the same
/// Number, laid out as ECMAScript lays it out: plain digits from 1e-6 up
/// to 1e21, and an exponent outside that. Negative zero prints as 0.
/// Records print with their declared spellings; quotations as
/// space-separated items in brackets; top-level Print of a string is raw.
/// </summary>
public static class Format
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Num(double d)
    {
        if (double.IsNaN(d)) return "nan";
        if (double.IsInfinity(d)) return d > 0 ? "inf" : "-inf";
        if (d == 0) return "0";                     // negative zero too

        // The runtime's round-trip form holds the shortest digits that
        // read back. Take them and the place of the decimal point out of it.
        string r = Math.Abs(d).ToString("R", Inv);
        int exp10 = 0;
        int ei = r.IndexOf('E');
        if (ei >= 0)
        {
            exp10 = int.Parse(r[(ei + 1)..], Inv);
            r = r[..ei];
        }
        int dot = r.IndexOf('.');
        string whole = dot < 0 ? r : r[..dot];
        string digits = whole + (dot < 0 ? "" : r[(dot + 1)..]);
        int point = whole.Length + exp10;            // the point falls after this many digits
        int lead = 0;
        while (lead < digits.Length - 1 && digits[lead] == '0') lead++;
        digits = digits[lead..].TrimEnd('0');
        point -= lead;

        int k = digits.Length, n = point;
        string body;
        if (k <= n && n <= 21) body = digits + new string('0', n - k);
        else if (0 < n && n <= 21) body = digits[..n] + "." + digits[n..];
        else if (-6 < n && n <= 0) body = "0." + new string('0', -n) + digits;
        else
        {
            int e = n - 1;
            string mant = k == 1 ? digits : digits[..1] + "." + digits[1..];
            body = mant + "e" + (e < 0 ? "-" : "+") + Math.Abs(e).ToString(Inv);
        }
        return d < 0 ? "-" + body : body;
    }

    /// <summary>Is s[from..to) a number in the form of a source literal: a
    /// sign, digits with a point among or before them, and an exponent?
    /// The lexer, VAL, ISNUMERIC and VALOR all read numbers through this
    /// one form.</summary>
    static bool LiteralForm(string s, int from, int to)
    {
        int j = from;
        if (j < to && (s[j] == '+' || s[j] == '-')) j++;
        int digits = 0;
        while (j < to && char.IsAsciiDigit(s[j])) { j++; digits++; }
        if (j < to && s[j] == '.')
        {
            j++;
            while (j < to && char.IsAsciiDigit(s[j])) { j++; digits++; }
        }
        if (digits == 0) return false;
        if (j < to && (s[j] == 'e' || s[j] == 'E'))
        {
            j++;
            if (j < to && (s[j] == '+' || s[j] == '-')) j++;
            int ed = 0;
            while (j < to && char.IsAsciiDigit(s[j])) { j++; ed++; }
            if (ed == 0) return false;
        }
        return j == to;
    }

    /// <summary>Is the whole of s written in the form of a number literal,
    /// whatever its size? The lexer refuses a literal in this form that is
    /// too large for a Number.</summary>
    public static bool HasNumberForm(string s) => LiteralForm(s, 0, s.Length);

    /// <summary>The whole of s as a Number: the form of a source literal,
    /// and finite. Anything else is false.</summary>
    public static bool ReadNumber(string s, out double v) => ReadNumber(s, 0, s.Length, out v);

    static bool ReadNumber(string s, int from, int to, out double v)
    {
        v = 0;
        if (!LiteralForm(s, from, to)) return false;
        if (!double.TryParse(s.AsSpan(from, to - from), NumberStyles.Float, Inv, out v)) return false;
        return double.IsFinite(v);
    }

    /// <summary>A number literal with spaces and tabs around it, as VAL,
    /// ISNUMERIC and VALOR read one. No other character is passed over.</summary>
    public static bool ReadPadded(string s, out double v)
    {
        int from = 0, to = s.Length;
        while (from < to && (s[from] == ' ' || s[from] == '\t')) from++;
        while (to > from && (s[to - 1] == ' ' || s[to - 1] == '\t')) to--;
        return ReadNumber(s, from, to, out v);
    }
}

public static class Printer
{
    /// <summary>Top-level Print: strings are raw (unquoted).</summary>
    public static void PrintValue(TextWriter o, Value v)
    {
        if (v.T == VType.Str) { o.Write(v.Str); return; }
        Repr(o, v);
    }

    /// <summary>Repr form: strings quoted with no escapes added, records as
    /// a constructor call with named fields, arrays as Array(...). The
    /// text reads back as source only when every item's text does.</summary>
    public static void Repr(TextWriter o, Value v)
    {
        switch (v.T)
        {
            case VType.Num: o.Write(Format.Num(v.Num)); break;
            case VType.Str: o.Write('"'); o.Write(v.Str); o.Write('"'); break;
            case VType.Bool: o.Write(v.B ? "True" : "False"); break;
            case VType.Quot: CQuotRepr(o, v.List!); break;
            case VType.Rec:
                o.Write(v.RType!.Disp ?? v.RType.Name);
                o.Write('(');
                for (int k = 0; k < v.Elems!.Length; k++)
                {
                    if (k > 0) o.Write(", ");
                    o.Write(k < v.RType.FDisp.Count ? v.RType.FDisp[k] : v.RType.Fields[k]);
                    o.Write(" = ");
                    Repr(o, v.Elems[k]);
                }
                o.Write(')');
                break;
            case VType.Arr:
                o.Write("Array(");
                for (int k = 0; k < v.Elems!.Length; k++)
                {
                    if (k > 0) o.Write(", ");
                    Repr(o, v.Elems[k]);
                }
                o.Write(')');
                break;
            case VType.Scribbler:
                o.Write($"Scribbler({v.Scribbler!.Width}, {v.Scribbler.Height})");
                break;
            case VType.Bytes:
                // The length and no content: a long value must not flood a
                // log. BytesArray gives the bytes when they are wanted.
                o.Write($"Bytes({v.Bytes!.Length})");
                break;
            case VType.Image:
                // The size and the kind, and no pixels: an indexed image names
                // its format as ImageOfBytes does, so two images that print
                // alike compare alike.
                o.Write(v.Image!.Indexed
                    ? $"Image({v.Image.Width}, {v.Image.Height}, \"index\")"
                    : $"Image({v.Image.Width}, {v.Image.Height})");
                break;
        }
    }

    /// <summary>Compiled-representation quotation: value items print as
    /// their repr, code items as their captured source spelling.</summary>
    public static void CQuotRepr(TextWriter o, Cell items)
    {
        o.Write('[');
        foreach (QItem it in items.Items())
        {
            o.Write(' ');
            if (it.Lit != null) Repr(o, it.Lit);
            else o.Write(it.Disp);
        }
        o.Write(" ]");
    }

    public static void QuotRepr(TextWriter o, Quot q)
    {
        o.Write('[');
        foreach (Node n in q.Items)
        {
            o.Write(' ');
            NodeRepr(o, n);
        }
        o.Write(" ]");
    }

    public static void NodeRepr(TextWriter o, Node n)
    {
        switch (n.T)
        {
            case NType.Num: o.Write(Format.Num(n.Num)); break;
            case NType.Str: o.Write('"'); o.Write(n.Str); o.Write('"'); break;
            case NType.Bool: o.Write(n.BVal ? "True" : "False"); break;
            case NType.Word: o.Write(n.Str); break;
            case NType.Quot: QuotRepr(o, n.Q!); break;
            case NType.List: o.Write("{...}"); break;
            case NType.Val: Repr(o, n.Val!); break;
            case NType.If: o.Write("IF"); break;
            case NType.Take: o.Write("TAKE"); break;
            case NType.With: o.Write("WITH"); break;
            case NType.IsType: o.Write($"ISTYPE:{n.Str}"); break;
            case NType.Bind: o.Write($"BIND:{n.Str}"); break;
            case NType.Pat:
                o.Write($"MATCH:{n.P!.Type ?? (n.P.List ? (n.P.Subs.Count == 0 ? "EMPTY" : "PREPEND") : n.P.Name)}");
                break;
        }
    }
}
