// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Text;

namespace Shoddy.Runtime;

/// <summary>
/// A Shoddy character is a Unicode code point. A .NET string counts 16-bit
/// units, and a code point above U+FFFF takes two of them, a surrogate
/// pair. No string in a run ever holds a lone surrogate: the lexer, Chr,
/// FromCodes and the UTF-8 decoder all refuse one. So the number of code
/// points is the number of units less the number of high surrogates, and a
/// string with no surrogate at all is indexed exactly as its units are.
/// Every word that counts, cuts, orders or cases text goes through here.
/// </summary>
public static class Text
{
    /// <summary>The one UTF-8 codec of the engine: no byte order mark
    /// written, and bytes it cannot read throw rather than become U+FFFD.</summary>
    public static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>How many code points the text holds.</summary>
    public static int Count(string s)
    {
        int i = s.AsSpan().IndexOfAnyInRange('\uD800', '\uDBFF');
        if (i < 0) return s.Length;
        int n = i;
        while (i < s.Length)
        {
            i += char.IsHighSurrogate(s[i]) ? 2 : 1;
            n++;
        }
        return n;
    }

    /// <summary>The unit offset of code point <paramref name="k"/>, counted
    /// from 0. <paramref name="count"/> is the text's code point count; when
    /// it equals the unit length there is no surrogate and the offset is k.</summary>
    public static int Offset(string s, int k, int count)
    {
        if (count == s.Length || k <= 0) return Math.Max(k, 0);
        if (k >= count) return s.Length;
        int i = 0;
        for (int c = 0; c < k; c++) i += char.IsHighSurrogate(s[i]) ? 2 : 1;
        return i;
    }

    /// <summary>The code point index of unit offset <paramref name="at"/>.</summary>
    public static int Index(string s, int at, int count)
    {
        if (count == s.Length || at <= 0) return Math.Max(at, 0);
        int c = 0;
        for (int i = 0; i < at; c++) i += char.IsHighSurrogate(s[i]) ? 2 : 1;
        return c;
    }

    /// <summary>Code points <paramref name="start"/> (from 0) to
    /// start + n, both already inside the text.</summary>
    public static string Sub(string s, int start, int n, int count)
    {
        if (count == s.Length) return s.Substring(start, n);
        int a = Offset(s, start, count);
        int b = a;
        for (int c = 0; c < n; c++) b += char.IsHighSurrogate(s[b]) ? 2 : 1;
        return s[a..b];
    }

    /// <summary>The code point that starts at unit offset <paramref name="at"/>.</summary>
    public static int At(string s, int at) =>
        char.IsHighSurrogate(s[at]) ? char.ConvertToUtf32(s[at], s[at + 1]) : s[at];

    /// <summary>Is n a Unicode code point that a string may hold: 0 to
    /// 1114111, the surrogates left out.</summary>
    public static bool IsCodePoint(double n) =>
        n >= 0 && n <= 0x10FFFF && n == Math.Floor(n) && !(n >= 0xD800 && n <= 0xDFFF);

    /// <summary>The one-character string of a code point.</summary>
    public static string Of(int cp) => cp < 0x10000 ? ((char)cp).ToString() : char.ConvertFromUtf32(cp);

    /// <summary>Order by code point. Ordinal order is by unit, which puts a
    /// character above U+FFFF (a surrogate, D800 to DFFF) before the units
    /// E000 to FFFF. At the first unit that differs, both are moved so that
    /// surrogates come after every other unit.</summary>
    public static int Compare(string a, string b)
    {
        int n = Math.Min(a.Length, b.Length);
        int i = a.AsSpan(0, n).CommonPrefixLength(b.AsSpan(0, n));
        if (i == n) return a.Length.CompareTo(b.Length);
        return Rank(a[i]).CompareTo(Rank(b[i]));
    }

    static int Rank(char c) => c >= 0xD800 ? (c >= 0xE000 ? c - 0x800 : c + 0x2000) : c;

    /// <summary>Upper or lower case by Unicode's simple mapping, one code
    /// point at a time, the same under every locale.</summary>
    public static string Case(string s, bool upper)
    {
        var sb = new StringBuilder(s.Length);
        foreach (Rune r in s.EnumerateRunes())
            sb.Append((upper ? Rune.ToUpperInvariant(r) : Rune.ToLowerInvariant(r)).ToString());
        return sb.ToString();
    }

    /// <summary>Bytes as UTF-8 text, or null when they are not valid UTF-8.</summary>
    public static string? Decode(ReadOnlySpan<byte> bytes)
    {
        try { return Utf8.GetString(bytes); }
        catch (DecoderFallbackException) { return null; }
    }

    /// <summary>How many bytes from the start hold whole characters: all
    /// of them, unless the last few begin a character whose other bytes
    /// have not arrived yet. A socket keeps those few until the rest come.
    /// Bytes that are not UTF-8 at all count as whole, so that decoding
    /// them fails at once.</summary>
    public static int WholeChars(ReadOnlySpan<byte> bytes)
    {
        int n = bytes.Length;
        for (int back = 1; back <= 3 && back <= n; back++)
        {
            byte b = bytes[n - back];
            if ((b & 0xC0) == 0x80) continue;           // a continuation byte
            int need = (b & 0xE0) == 0xC0 ? 2 : (b & 0xF0) == 0xE0 ? 3 : (b & 0xF8) == 0xF0 ? 4 : 1;
            return need > back ? n - back : n;
        }
        return n;
    }

    /// <summary>A text file's bytes as UTF-8 text, a byte order mark at the
    /// start passed over, or null when they are not valid UTF-8.</summary>
    public static string? DecodeFile(ReadOnlySpan<byte> bytes) =>
        Decode(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF
            ? bytes[3..] : bytes);

    /// <summary>The lines of a text. A line ends at \n, \r\n or a lone \r,
    /// and a line end at the very end closes the last line rather than
    /// opening an empty one, so the empty text has no lines.</summary>
    public static List<string> Lines(string s)
    {
        var lines = new List<string>();
        int start = 0, i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (c == '\n' || c == '\r')
            {
                lines.Add(s[start..i]);
                i += c == '\r' && i + 1 < s.Length && s[i + 1] == '\n' ? 2 : 1;
                start = i;
            }
            else i++;
        }
        if (start < s.Length) lines.Add(s[start..]);
        return lines;
    }
}
