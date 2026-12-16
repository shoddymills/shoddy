// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Buffers;
using System.Globalization;
using System.Text;
using Shoddy.Runtime;

namespace Shoddy.Devil;

/// <summary>
/// One token. Words are folded to uppercase in <see cref="Text"/> (the
/// language is case-insensitive; all matching happens on the fold) with
/// the as-typed spelling kept in <see cref="Orig"/> for display. String
/// literals keep their case: <see cref="Text"/> is the unescaped value.
/// Numbers are NOT a token kind — like the C, a number is any word that
/// satisfies <see cref="Lexer.IsNumber"/>, decided at parse time.
///
/// <see cref="Line"/> and <see cref="Col"/> are where the token was
/// written: its own physical line, which differs from the logical line's
/// first when a bracket carried the line on, and its column counted from
/// 1. The type checker's messages and the editor's Problems panel place a
/// problem by both. Zero means a token the lexer did not read from a file.
/// </summary>
public sealed record Token(bool IsStr, string Text, string Orig, int Line = 0, int Col = 0)
{
    public override string ToString() => IsStr ? $"\"{Text}\"" : Text;
}

/// <summary>A tokenized logical line that survived lexing (blank and
/// comment-only lines are dropped). A logical line is one physical line,
/// plus any following physical lines pulled in by an unclosed bracket.
/// LineNo is the first physical line, within its own file, exactly as
/// the C reports errors. Indent is the first physical line's — the
/// indentation of continuation lines is ignored.
///
/// Qual is the namespace prefix this line's file was included under
/// (INCLUDE "F" AS Q), or null at the top level. Include splices every
/// file into one flat line list, so this tag is the only surviving trace
/// of where a line came from once parsing begins.</summary>
public sealed record Line(string File, int LineNo, int Indent, List<Token> Toks,
                          string? Qual = null, bool Included = false);

/// <summary>
/// The devil: grinds source files to token lines. A straight port of the
/// C's tokenizeLine/readProgram. Tokens are runs of characters delimited
/// only by whitespace and the self-delimiting set "[](){},"; operators
/// like &lt;= are ordinary words and must be space-separated in source.
/// A line whose brackets are still open continues onto the next physical
/// line — any long expression can be wrapped by parenthesizing it.
/// </summary>
public static class Lexer
{
    const string SelfDelim = "[](){},";
    const string Openers = "([{";
    const string Closers = ")]}";

    /// <summary>Characters that are operators on their own and therefore
    /// never part of a word. <c>'</c> and <c>-</c> are deliberately absent:
    /// <c>y'</c> is a name a beginner reaches for the moment they want a
    /// second version of <c>y</c>, and a leading <c>-</c> is unary minus,
    /// split off below.</summary>
    static readonly char[] OperatorChars = ['*', '+', '/', '<', '>', '=', '^', '&'];

    /// <summary>Reads a program with Include splicing (include-once,
    /// resolved relative to the including file, then $SHODDYLIB).
    /// When <paramref name="externalInclude"/> is given, it is offered
    /// each resolved include path together with the namespace that
    /// include carried (null for a bare one); returning true means the
    /// include is satisfied externally (a precompiled machine) and is not
    /// spliced. The interpreter never passes it — it always splices.
    ///
    /// The qualifier travels with the path deliberately. A machine
    /// satisfied by a DLL is never read as source, so this call is the
    /// only trace that an AS was written at all — when resolving and
    /// recording were two separate callbacks, wiring one without the
    /// other silently discarded the namespace.</summary>
    public static List<Line> ReadProgram(string path,
                                         Func<string, string?, bool>? externalInclude = null)
    {
        var lines = new List<Line>();
        var included = new Dictionary<string, string?>();
        ReadFile(path, lines, included, externalInclude, null);
        return lines;
    }

    /// <summary>The lines of a source file. One that cannot be opened is
    /// refused at the Include that named it: its file name's token, in the
    /// file that holds it. With no Include, the refusal has no place.</summary>
    public static string[] ReadSource(string path, (Token Name, string In)? from = null)
    {
        ShoddyError CannotOpen() => from is (Token name, string holder)
            ? new ShoddyError(name.Line, holder, $"cannot open '{path}'") { Col = name.Col }
            : new ShoddyError(0, $"cannot open '{path}'");
        byte[] bytes;
        try { bytes = File.ReadAllBytes(path); }
        catch (IOException) { throw CannotOpen(); }
        catch (UnauthorizedAccessException) { throw CannotOpen(); }
        catch (SystemException) when (!File.Exists(path)) { throw CannotOpen(); }
        return DecodeSource(bytes, path);
    }

    static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>The lines of a source's bytes. A source is UTF-8, and a
    /// byte order mark at its start is passed over. Bytes that are not
    /// UTF-8 are refused at their line, and never replaced: a character
    /// the writer cannot see would otherwise change what the program
    /// says.</summary>
    public static string[] DecodeSource(byte[] bytes, string path)
    {
        int start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        string text;
        try { text = StrictUtf8.GetString(bytes, start, bytes.Length - start); }
        catch (DecoderFallbackException)
        {
            // Each line is decoded alone to find the first that fails.
            int line = 1, from = start;
            for (int k = start; k <= bytes.Length; k++)
            {
                if (k < bytes.Length && bytes[k] != (byte)'\n') continue;
                try { StrictUtf8.GetString(bytes, from, k - from); }
                catch (DecoderFallbackException) { break; }
                line++;
                from = k + 1;
            }
            throw new ShoddyError(line, path, "this line is not valid UTF-8 text");
        }
        var lines = new List<string>();
        using var reader = new StringReader(text);
        for (string? s; (s = reader.ReadLine()) != null;) lines.Add(s);
        return lines.ToArray();
    }

    /// <summary>A character no source may hold, inside a string and a
    /// comment included: a control character other than a tab, or one that
    /// changes the direction of text. Either can make the text on the
    /// screen differ from the text the mill reads. The message for it, or
    /// null.</summary>
    static string? Forbidden(char c)
    {
        if (c == '\t') return null;
        if (c < ' ' || c is >= '\u007F' and <= '\u009F')
            return $"character {CodePoint(c)} is a control character, which a source may not hold";
        if (c is '؜' or '‎' or '‏' or (>= '‪' and <= '‮') or (>= '⁦' and <= '⁩'))
            return $"character {CodePoint(c)} changes the direction of text, which a source may not hold";
        return null;
    }

    static string CodePoint(int c) => $"U+{c:X4}";

    /// <summary>Can the character at <paramref name="i"/> be part of a
    /// word? A printable ASCII character can, as can a letter, a digit or a
    /// combining mark of any script. <paramref name="width"/> is how many
    /// UTF-16 units it takes.</summary>
    static bool WordChar(string s, int i, out int width)
    {
        char c = s[i];
        width = 1;
        if (c < 0x80) return c > ' ' && c != 0x7F;
        if (Rune.DecodeFromUtf16(s.AsSpan(i), out Rune r, out width) != OperationStatus.Done)
        {
            width = 1;
            return false;
        }
        return Rune.IsLetterOrDigit(r) || Rune.GetUnicodeCategory(r) is
            UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
    }

    /// <summary><paramref name="qual"/> is the namespace this file was
    /// included under. Qualifiers do not compose through a chain of
    /// includes: an AS covers the surface of the file it names and nothing
    /// further, so a name never depends on who included the includer, and
    /// a file's spelling never depends on its dependencies' include
    /// lists.
    ///
    /// <paramref name="from"/> is the Include that named this file: its
    /// file name's token, in the file that holds it. A file that cannot be
    /// opened is refused there. The main file has none, and its refusal
    /// has no place.</summary>
    static void ReadFile(string path, List<Line> lines, Dictionary<string, string?> included,
                         Func<string, string?, bool>? externalInclude = null, string? qual = null,
                         (Token Name, string In)? from = null)
    {
        if (included.ContainsKey(path)) return;      // include-once semantics
        included[path] = qual;

        string[] raw = ReadSource(path, from);

        for (int lineno = 1; lineno <= raw.Length; lineno++)
        {
            var toks = new List<Token>();
            var open = new Stack<(char C, int Line, int Col)>();
            int start = lineno;
            int indent = TokenizeLine(raw[lineno - 1], lineno, path, toks, open);
            if (toks.Count == 0) continue;

            // An unclosed bracket pulls the following physical lines into
            // this logical line; their indentation is not significant. One
            // never closed is reported at the innermost bracket still open.
            while (open.Count > 0)
            {
                (char c, int at, int atCol) = open.Peek();
                if (lineno >= raw.Length)
                    throw new ShoddyError(at, path, $"unclosed '{c}'") { Col = atCol };
                int before = toks.Count;
                int contIndent = TokenizeLine(raw[lineno], lineno + 1, path, toks, open);
                lineno++;
                // A margin-level Def mid-continuation is a missing close
                // bracket eating the next function, not a continuation.
                if (toks.Count > before && contIndent == 0 && !toks[before].IsStr &&
                    (toks[before].Text == "DEF" || toks[before].Text == "REDEF"))
                    throw new ShoddyError(at, path, $"unclosed '{c}'") { Col = atCol };
            }

            // INCLUDE "FILE" [AS Q] — splice another source file in, right
            // here, optionally under a namespace prefix.
            if (!toks[0].IsStr && toks[0].Text == "INCLUDE")
            {
                // A word out of place is the fault, and the refusal is
                // placed at it: a file name not quoted, a word where AS
                // goes, a namespace quoted, a word after the namespace. An
                // Include off the margin, or with nothing where a word must
                // follow, is the whole line's.
                Token? fault = null;
                bool whole = indent != 0 || toks.Count < 2 || toks.Count == 3 && IsAs(toks[2]);
                if (whole) { }
                else if (!toks[1].IsStr) fault = toks[1];
                else if (toks.Count > 2 && !IsAs(toks[2])) fault = toks[2];
                else if (toks.Count > 3 && toks[3].IsStr) fault = toks[3];
                else if (toks.Count > 4) fault = toks[4];
                if (whole || fault != null)
                {
                    const string shape = "expected INCLUDE \"FILE\" or INCLUDE \"FILE\" AS NAMESPACE at left margin";
                    throw fault == null
                        ? new ShoddyError(start, path, shape)
                        : new ShoddyError(fault.Line, path, shape) { Col = fault.Col };
                }
                bool qualified = toks.Count == 4;
                string name = toks[1].Text;
                // A namespace covers the surface of the file it names, and
                // nothing further: an AS does not reach into what that file
                // itself includes. Otherwise a namespace would rename words
                // the including program never named, and a machine's
                // spelling would depend on its dependencies' include lists
                // — adding an include to str would change what `As Sock`
                // spells in every consumer of net.
                //
                // This also makes the spliced path agree with the compiled
                // one, which namespaces one machine's manifest and never
                // its dependencies'. They used to disagree, so the same
                // program meant different things to the runner and to the
                // debugger (which then spliced every machine).
                string? sub = qualified ? toks[3].Text : null;
                if (qualified && !IsPlainWord(toks[3].Text))
                    throw new ShoddyError(toks[3].Line, path,
                        $"'{toks[3].Orig}' is not usable as a namespace. "
                        + "A namespace is a plain word") { Col = toks[3].Col };
                string cand = ResolveInclude(path, name);
                if (!File.Exists(cand))
                    foreach (string dir in LibDirs())
                    {
                        string alt = Path.Combine(dir, name);
                        if (!File.Exists(alt)) continue;
                        // Normalized, so the ../machines route and a direct
                        // one spell the same file identically — include-once
                        // is keyed on the path.
                        cand = Path.GetFullPath(alt);
                        break;
                    }
                // Include-once is silent when the namespace agrees. When it
                // does not, one of the two spellings the program uses would
                // resolve to nothing, and which one depends on include order.
                if (included.TryGetValue(cand, out string? had) && had != sub)
                    throw new ShoddyError(start, path,
                        $"'{name}' is included twice under different namespaces "
                        + $"({Show(had)} and {Show(sub)})");
                bool external;
                try
                {
                    external = externalInclude != null && !included.ContainsKey(cand) &&
                               externalInclude(cand, sub);
                }
                catch (ShoddyError e) when (e.Line == 0 && e.File == null)
                {
                    // The resolver knows the machine, not where the program
                    // names it: a machine it cannot supply is refused at
                    // the file name of the Include.
                    throw new ShoddyError(toks[1].Line, path, e.Message) { Col = toks[1].Col };
                }
                if (external)
                {
                    included[cand] = sub;        // satisfied by a machine DLL
                    continue;
                }
                ReadFile(cand, lines, included, externalInclude, sub, (toks[1], path));
                continue;                        // the directive itself is consumed
            }

            FuseQualified(toks, start, path);
            lines.Add(new Line(path, start, indent, toks, qual, from != null));
        }
    }

    /// <summary>Does this file live in a machine library — the directory
    /// an unqualified <c>Include "seq.shoddy"</c> would find it in?
    ///
    /// This is how a machine is told from one of a program's own source
    /// files, and it is a question about *where the file is*, not how it
    /// was spelled: a mill reaching a machine by relative path
    /// (<c>../../machines/stats.shoddy</c>) lands in the same directory
    /// the library lives in and is recognised, while its own siblings
    /// never do.</summary>
    public static bool IsMachineLibrary(string path)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
        foreach (string lib in LibDirs())
        {
            string full;
            try { full = Path.GetFullPath(lib); } catch { continue; }
            if (string.Equals(dir.TrimEnd(Path.DirectorySeparatorChar),
                              full.TrimEnd(Path.DirectorySeparatorChar),
                              StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>Where an INCLUDE that isn't beside its includer is looked
    /// for, in order: $SHODDYLIB, then the machine library the running
    /// toolchain carries in machines/ beside itself. Each gets a "seeds"
    /// companion one segment further down, because the reckoner seeds
    /// live beside the machines they bridge rather than among them.
    ///
    /// The toolchain-relative folder is what lets a program keep a bare
    /// Include "seq.shoddy" wherever it is copied: the mill's own build
    /// output and the mill bundled in the VS Code extension both carry
    /// the sources beside them — neither needs anything set. SHODDYLIB
    /// comes first so a checkout can still be pinned to its own machines.
    ///
    /// Public because the compiled-machine resolver answers the same
    /// question in reverse: a machine's source is wherever one of these
    /// folders holds its name.</summary>
    public static IEnumerable<string> LibDirs()
    {
        foreach (string named in NamedLibDirs)
        {
            yield return named;
            yield return Path.Combine(named, "seeds");
        }
        string? env = Environment.GetEnvironmentVariable("SHODDYLIB");
        if (!string.IsNullOrEmpty(env))
        {
            yield return env;
            yield return Path.Combine(env, "seeds");
        }
        string mill = AppContext.BaseDirectory;
        yield return Path.Combine(mill, "machines");
        yield return Path.Combine(mill, "machines", "seeds");
    }

    /// <summary>Machine library folders named for this process ahead of
    /// the environment: the toolchain's --libsrc, which a build passes
    /// for every library project it references, so a mill that reaches
    /// a machine by relative path (../../machines/seq.shoddy) is
    /// compiling against the library whose sources those are.</summary>
    public static readonly List<string> NamedLibDirs = new();

    /// <summary>Resolve an INCLUDE name relative to the including file's
    /// directory; absolute names and dirless includers pass through.</summary>
    static string ResolveInclude(string from, string name)
    {
        int slash = Math.Max(from.LastIndexOf('/'), from.LastIndexOf('\\'));
        if (slash < 0 || name.StartsWith('/') || name.StartsWith('\\'))
            return name;
        return from[..(slash + 1)] + name;
    }

    /// <summary>Tokenize one physical line, appending to <paramref name="toks"/>
    /// and maintaining the open-bracket stack that drives line continuation.
    /// Returns the line's indent (spaces; a tab counts 4). A refusal is
    /// placed in <paramref name="path"/> at the token at fault.</summary>
    static int TokenizeLine(string src, int lineno, string path, List<Token> toks,
                            Stack<(char C, int Line, int Col)> open)
    {
        for (int k = 0; k < src.Length; k++)
            if (Forbidden(src[k]) is string why)
                throw new ShoddyError(lineno, path, why) { Col = k + 1 };

        int i = 0, indent = 0;
        while (i < src.Length && (src[i] == ' ' || src[i] == '\t'))
            indent += src[i++] == '\t' ? 4 : 1;

        while (i < src.Length)
        {
            char c = src[i];
            if (c == ' ' || c == '\t') { i++; continue; }
            if (c == '\'') break;                    // comment to end of line
            // A character that is not part of a word, a number or a mark,
            // and is not a space or a tab, is refused where it stands. A
            // no-break space or a zero-width space reads as a gap to the
            // writer and as nothing at all to a word.
            if (c != '"' && !SelfDelim.Contains(c) && !WordChar(src, i, out _))
                throw new ShoddyError(lineno, path,
                    $"character {CodePoint(char.IsSurrogate(c) && i + 1 < src.Length && char.IsSurrogatePair(c, src[i + 1]) ? char.ConvertToUtf32(c, src[i + 1]) : c)} cannot be written outside a string or a comment") { Col = i + 1 };

            if (c == '"')
            {
                int col = i + 1;
                i++;
                var sb = new System.Text.StringBuilder();
                while (i < src.Length && src[i] != '"')
                {
                    if (src[i] == '\\' && i + 1 < src.Length)
                    {
                        char e = src[i + 1];
                        if (e is not ('n' or 't' or 'r' or '"' or '\\'))
                            throw new ShoddyError(lineno, path,
                                $"'\\{e}' is not an escape. A string may hold \\\" \\\\ \\n \\t and \\r") { Col = i + 1 };
                        sb.Append(e switch { 'n' => '\n', 't' => '\t', 'r' => '\r', _ => e });
                        i += 2;
                    }
                    else sb.Append(src[i++]);
                }
                if (i >= src.Length)
                    throw new ShoddyError(lineno, path, "unterminated string literal") { Col = col };
                i++;
                string s = sb.ToString();
                toks.Add(new Token(true, s, s, lineno, col));
            }
            else if (SelfDelim.Contains(c))
            {
                i++;
                if (Openers.Contains(c)) open.Push((c, lineno, i));
                else if (Closers.Contains(c) && open.Count > 0)
                    open.Pop();                  // mismatches are the parser's
                toks.Add(new Token(false, c.ToString(), c.ToString(), lineno, i));
            }
            else
            {
                int start = i;
                while (i < src.Length && !SelfDelim.Contains(src[i]) && WordChar(src, i, out int w))
                    i += w;
                string orig = src[start..i];
                string tok = Fold(orig);
                if (tok == "REM") break;             // comment to end of line
                // All BASIC type sigils are reserved: types live in
                // declarations, not names. Predicates use the IS prefix.
                if (tok.IndexOfAny(['!', '%', '#', '$', '?']) >= 0)
                    throw new ShoddyError(lineno, path,
                        $"'{tok}': the characters ! % # $ ? are reserved and may not appear in words") { Col = start + 1 };
                // Nothing in the language spells ; or \, so they are out of
                // words outright, exactly as the sigils are. A string
                // literal's \ escape never reaches here — it was consumed
                // by the quoted branch above.
                if (tok.IndexOfAny([';', '\\']) >= 0)
                    throw new ShoddyError(lineno, path,
                        $"'{tok}': the characters ; \\ are reserved and may not appear in words") { Col = start + 1 };
                // A literal in the form of a number that no Number can hold
                // is refused here, at the literal, and never reaches the
                // generated code.
                if (Format.HasNumberForm(tok) && !IsNumber(tok, out _))
                    throw new ShoddyError(lineno, path,
                        $"the number {orig} is too large for a Number") { Col = start + 1 };
                // An operator written hard against a name — count+1, x>y —
                // is a single word to a lexer that splits only on
                // whitespace, and dies much later as an undefined word,
                // which says nothing about the missing space. Standalone
                // operators cannot trip this: not one of + - * / = <> < >
                // <= >= ^ & carries an alphanumeric. Number literals are
                // exempt because 1E+10 is a number, not a name with a + in
                // it — the one legitimate word that mixes the two.
                int op = tok.IndexOfAny(OperatorChars);
                if (op >= 0 && HasAlnum(tok) && !IsNumber(tok, out _))
                    throw new ShoddyError(lineno, path,
                        $"'{tok}': '{tok[op]}' is an operator and must be spaced away from the name, as in 'count + 1'") { Col = start + 1 };
                // -N is unary minus on N (but -3 is a number literal and
                // -- belongs to stack-effect signatures)
                int col = start + 1;
                if (tok.Length > 1 && tok[0] == '-' && tok[1] != '-' &&
                    !IsNumber(tok, out _))
                {
                    toks.Add(new Token(false, "-", "-", lineno, col));
                    tok = tok[1..];
                    orig = orig[1..];
                    col++;
                }
                toks.Add(new Token(false, tok, orig, lineno, col));
            }
        }

        return indent;
    }

    /// <summary>NAME IN NAMESPACE collapses to the single word NAMESPACENAME
    /// — the same name the include already built, so nothing downstream
    /// learns a new shape and both spellings mean one thing.
    ///
    /// This runs here, on the assembled logical line, because the expression
    /// parser decides a word is a call by peeking at the very next token: if
    /// IN were still sitting between the name and its '(', `Split In Str(s)`
    /// would not read as a call at all.</summary>
    static void FuseQualified(List<Token> toks, int lineno, string path)
    {
        // An IN where a Type line names a Type or a variant is a name, not
        // a qualifier: the parser refuses it there as a keyword. So is an
        // IN an annotation reads as a type: straight after AS; after OF or
        // ANY with no plain word after it; or inside the annotation's
        // stack effect without a plain word on each side to qualify. The
        // parser reads it as a type's name, and the Type line that
        // declares In refuses that name.
        bool typeLine = toks.Count > 0 && !toks[0].IsStr && toks[0].Text == "TYPE";
        bool Word(int k, string w) => k >= 0 && k < toks.Count && !toks[k].IsStr && toks[k].Text == w;
        bool Plain(int k) => k >= 0 && k < toks.Count && !toks[k].IsStr && IsPlainWord(toks[k].Text);
        var annotation = new bool[toks.Count];
        var effect = new bool[toks.Count];
        for (int k = 0, depth = 0; k < toks.Count; k++)
        {
            annotation[k] = k > 0 && (annotation[k - 1] || Word(k - 1, "AS"));
            if (Word(k, "[") && (depth > 0 || Word(k - 1, "AS") || Word(k - 1, "OF"))) depth++;
            else if (Word(k, "]") && depth > 0) depth--;
            else effect[k] = depth > 0;
        }
        bool NameSlot(int k) =>
            typeLine && (Word(k - 1, "TYPE") || Word(k - 1, "=") || Word(k - 1, "|"))
            || annotation[k] && (Word(k - 1, "AS")
                                 || (Word(k - 1, "OF") || Word(k - 1, "ANY")) && !Plain(k + 1)
                                 || effect[k] && !(Plain(k - 1) && Plain(k + 1)));
        for (int k = 1; k + 1 < toks.Count; k++)
        {
            if (toks[k].IsStr || toks[k].Text != "IN" || NameSlot(k)) continue;
            Token nm = toks[k - 1], q = toks[k + 1];
            if (nm.IsStr || q.IsStr || !IsPlainWord(nm.Text) || !IsPlainWord(q.Text))
                throw new ShoddyError(toks[k].Line, path,
                    "IN wants a plain name on each side, as in 'CaveNearby In Msg'") { Col = toks[k].Col };
            toks[k - 1] = new Token(false, q.Text + nm.Text, q.Orig + nm.Orig, nm.Line, nm.Col);
            toks.RemoveRange(k, 2);
            k--;                         // fuse again from the same slot
        }
        // A survivor is an IN with nothing usable beside it.
        for (int k = 0; k < toks.Count; k++)
            if (!toks[k].IsStr && toks[k].Text == "IN" && !NameSlot(k))
                throw new ShoddyError(toks[k].Line, path,
                    "IN wants a plain name on each side, as in 'CaveNearby In Msg'") { Col = toks[k].Col };
    }

    static string Show(string? qual) => qual == null ? "unqualified" : $"AS {qual}";

    static bool IsAs(Token t) => !t.IsStr && t.Text == "AS";

    /// <summary>A namespace must be a plain word: it is pasted onto every
    /// name the file declares, so anything the lexer treats specially — a
    /// number, an operator, a bracket — would build names nothing can
    /// spell.</summary>
    static bool IsPlainWord(string s)
    {
        if (s.Length == 0 || IsNumber(s, out _)) return false;
        foreach (char c in s)
            if (!(c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_')) return false;
        return true;
    }

    /// <summary>Does this word carry a letter or digit? What separates a
    /// name with an operator jammed into it from the operator itself: the
    /// word <c>&lt;=</c> is all operator, <c>x&lt;=y</c> is not.</summary>
    static bool HasAlnum(string s)
    {
        foreach (char c in s)
            if (char.IsLetterOrDigit(c)) return true;
        return false;
    }

    /// <summary>The fold every name is matched on: one accented letter has
    /// one spelling, composed, and every letter of every script is upper
    /// case. So Caf&#233; and CAF&#201; are one name, whichever way the
    /// accent was typed.</summary>
    public static string Fold(string s)
    {
        foreach (char c in s)
            if (c >= 0x80) return s.Normalize(NormalizationForm.FormC).ToUpperInvariant();
        Span<char> buf = stackalloc char[s.Length];
        for (int i = 0; i < s.Length; i++)
            buf[i] = s[i] is >= 'a' and <= 'z' ? (char)(s[i] - 32) : s[i];
        return new string(buf);
    }

    /// <summary>Is this word a number literal? A sign, digits with a
    /// point, and an exponent, and a value a Number can hold. VAL reads
    /// the same form. Infinity and NaN are words, not numbers.</summary>
    public static bool IsNumber(string tok, out double v) => Format.ReadNumber(tok, out v);
}
