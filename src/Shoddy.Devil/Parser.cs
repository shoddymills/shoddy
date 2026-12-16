// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using Shoddy.Runtime;

namespace Shoddy.Devil;

/// <summary>
/// The parser, a 1:1 port of the C reference. Two body dialects chosen by
/// the Def header: expression bodies (infix, calls, Let, Fn, Select Case)
/// and concatenative postfix bodies. Both compile to the same Quot/Node
/// set. The expression compiler tracks a scope set of known bindings so
/// that bare unknown names in argument position auto-quote to function
/// values; quotations close over their creation environment at runtime.
/// </summary>
public sealed class Parser
{
    readonly List<Line> lines;
    readonly ShoddyProgram prog;
    readonly HashSet<string> globalScope = new();

    /// <summary>Every top-level Let of the program, by its declared name,
    /// known before any body is read: a Def may name a Let written below
    /// it.</summary>
    readonly HashSet<string> allLets = new();

    /// <summary>The top-level Let being read, while its value is: a name of
    /// a Let not yet bound is refused there.</summary>
    Token? letBeingRead;

    /// <summary>The names the pattern being read has bound so far.</summary>
    HashSet<string>? patBinders;

    int i;
    int selCounter;

    Parser(List<Line> lines, ShoddyProgram prog)
    {
        this.lines = lines;
        this.prog = prog;
    }

    /// <summary>Parse a program. Pass a pre-seeded ShoddyProgram (with
    /// ExternalDefs/ExternalTypes filled from machine manifests) when
    /// weaving against precompiled machines.</summary>
    public static ShoddyProgram Parse(List<Line> lines, ShoddyProgram? seeded = null)
    {
        var p = new Parser(lines, seeded ?? new ShoddyProgram());
        // The language's own types come before the first line of source, so
        // Some/None/Ok/Err resolve with no Include and a program that
        // redeclares them collides in ClaimName rather than shadowing.
        p.prog.Predeclare();
        p.ParseProgram();
        return p.prog;
    }

    // ---- token helpers ------------------------------------------------

    const string SelfDelim = "[](){},";

    static bool Is(Token t, string s) => !t.IsStr && t.Text == s;

    /// <summary>A number, a string or a mark, where a name goes.</summary>
    static bool NotAName(Token t) => t.IsStr || IsNum(t, out _) || IsPunct(t);

    /// <summary>The words a line is read with. None names a Type: a
    /// builtin among them (NOT, AND, MOD) is refused as a builtin.</summary>
    static readonly HashSet<string> TypeKeywords = new()
    {
        "AS", "THEN", "DEF", "REDEF", "IF", "ELSE", "CASE", "SELECT", "WHERE",
        "LET", "FN", "IN", "WITH", "TAKE", "TYPE", "INCLUDE",
    };
    static bool IsPunct(Token t) => !t.IsStr && t.Text.Length == 1 && SelfDelim.Contains(t.Text[0]);
    static bool IsNum(Token t, out double d)
    {
        d = 0;
        return !t.IsStr && Lexer.IsNumber(t.Text, out d);
    }

    static int OpPrec(Token t) => t.IsStr ? 0 : OpPrec(t.Text);

    static int OpPrec(string s) => s switch
    {
        "OR" => 1,
        "AND" => 2,
        "=" or "<>" or "<" or ">" or "<=" or ">=" => 3,
        "+" or "-" or "&" => 4,
        "*" or "/" or "MOD" => 5,
        "^" => 6,               // right-associative
        _ => 0,
    };

    /// <summary>"malformed CASE" — and, when the pattern names a
    /// constructor that a machine keeps to itself, which Include reaches
    /// it. A Case on seq's Pair fails here rather than as an unknown word,
    /// because a name the parser cannot resolve to a type is simply not a
    /// pattern; without this the reader gets a syntax complaint about a
    /// line whose syntax is fine.</summary>
    string MalformedCase(Line c)
    {
        for (int k = 0; k < c.Toks.Count; k++)
        {
            if (c.Toks[k].IsStr) continue;
            if (!prog.Unseeded.TryGetValue(c.Toks[k].Text,
                                           out (string Declares, string? Via) a)) continue;
            string via = a.Via == null ? "" : $", which {a.Via} includes but does not export";
            return $"malformed CASE: {c.Toks[k].Orig} is declared in {a.Declares}{via}. " +
                   $"Add: Include \"{a.Declares}\"";
        }
        return "malformed CASE";
    }

    /// <summary>A refusal of a whole line, placed in its file at its first
    /// token.</summary>
    static ShoddyError Die(Line l, string msg) => new(l.LineNo, l.File, msg);

    /// <summary>A refusal of one token, placed in its file at that token:
    /// its own line, which a bracket may have continued past the first, and
    /// its column.</summary>
    static ShoddyError Die(Line l, Token at, string msg) =>
        new(at.Line, l.File, msg) { Col = at.Col };

    /// <summary>After one item of a bracketed list: a comma and another
    /// item, or the closing bracket. A missing comma is refused at the item
    /// that follows, a second comma at itself, and a comma before the
    /// closing bracket at the comma.</summary>
    static void AfterItem(Line l, ref int pos, string closer)
    {
        if (pos >= l.Toks.Count) return;         // the closer's own check reports it
        Token t = l.Toks[pos];
        if (Is(t, closer)) return;
        if (!Is(t, ","))
            throw Die(l, t, $"expected ',' or '{closer}' here");
        pos++;
        if (pos < l.Toks.Count && Is(l.Toks[pos], ","))
            throw Die(l, l.Toks[pos], "two commas with nothing between them");
        if (pos < l.Toks.Count && Is(l.Toks[pos], closer))
            throw Die(l, t, $"nothing follows this comma before '{closer}'");
    }

    /// <summary>Where each argument of a call begins, from just inside its
    /// ( to the ) that closes it.</summary>
    static List<int> ArgStarts(Line l, int pos)
    {
        var starts = new List<int>();
        int depth = 0;
        bool fresh = true;
        for (int k = pos; k < l.Toks.Count; k++)
        {
            Token t = l.Toks[k];
            if (depth == 0 && Is(t, ")")) break;
            if (fresh && !Is(t, ",")) { starts.Add(k); fresh = false; }
            if (Is(t, "(") || Is(t, "[") || Is(t, "{")) depth++;
            else if (Is(t, ")") || Is(t, "]") || Is(t, "}")) depth--;
            else if (depth == 0 && Is(t, ",")) fresh = true;
        }
        return starts;
    }

    /// <summary>A name no program can spell, for a value the parser holds
    /// while the rest of an expression is worked out.</summary>
    string Hidden(string what) => "\u0001" + what + selCounter++;

    /// <summary>A Take of one hidden name, placed at <paramref name="at"/>.</summary>
    static Node Hold(Line l, Token at, string hidden)
    {
        var take = At(new Node(NType.Take, l.LineNo) { File = l.File }, at);
        take.Names.Add(hidden);
        return take;
    }

    /// <summary>count-1 is one word to the lexer, which splits only at
    /// spaces. Where the part before the - is a name in scope or a Def, or
    /// the part after it is a number or a name in scope, the word is
    /// refused with the message that says to space the operator.</summary>
    void RefuseJammedMinus(Line l, Token tok, HashSet<string> sc)
    {
        if (tok.IsStr || IsNum(tok, out _)) return;
        string s = tok.Text;
        int k = s.IndexOf('-', 1);
        if (k <= 0 || k == s.Length - 1) return;
        string left = s[..k], right = s[(k + 1)..];
        if (InScope(sc, l, left) || prog.HasDef(prog.ResolveName(left, l.File)) ||
            Lexer.IsNumber(right, out _) || InScope(sc, l, right))
            throw Die(l, tok, $"'{tok.Orig}': '-' is an operator and must be spaced away from the name, as in 'count - 1'");
    }

    /// <summary>A top-level Let's value is worked out before any Let below
    /// it, so it cannot name one.</summary>
    void RefuseLaterLet(Line l, Token tok, HashSet<string> sc)
    {
        if (letBeingRead == null || tok.IsStr || InScope(sc, l, tok.Text)) return;
        string q = ShoddyProgram.Qualify(l.Qual, tok.Text);
        if (!allLets.Contains(tok.Text) && !allLets.Contains(q)) return;
        if (tok.Text == letBeingRead.Text)
            throw Die(l, tok, $"{tok.Orig} is the Let being defined, so it has no value yet");
        throw Die(l, tok, $"{tok.Orig} is a top-level Let written below this one, so it has no value yet. " +
                          "Move this Let below it");
    }

    /// <summary>A type named from within <paramref name="l"/>, resolved
    /// through that file's namespace. Constructors and patterns need the
    /// TypeDef at parse time, so they cannot wait for CodeGen's resolver.
    /// </summary>
    TypeDef? FindTypeIn(Line l, string name) =>
        prog.FindType(prog.ResolveName(name, l.File));

    /// <summary>A value Case for the checker's coverage test. One that
    /// names only constructors with no fields (Case None, Case Quit, Won)
    /// covers them as a pattern would; any other is a single entry with no
    /// pattern.</summary>
    List<(Pat?, bool)> ValueCases(Line c)
    {
        var none = new List<(Pat?, bool)> { (null, false) };
        var pats = new List<(Pat?, bool)>();
        for (int k = 1; k < c.Toks.Count; k += 2)
        {
            Token t = c.Toks[k];
            if (t.IsStr || FindTypeIn(c, t.Text) is not TypeDef td || td.Fields.Count != 0) return none;
            if (k + 1 < c.Toks.Count && !Is(c.Toks[k + 1], ",")) return none;
            pats.Add((new Pat { Type = td.Name }, false));
        }
        return pats.Count > 0 ? pats : none;
    }

    /// <summary>Reject a top-level name that is already spoken for, and
    /// record where this one was declared so the *next* collision can point
    /// back here. Defs, Types, and top-level Lets share one namespace, and
    /// so do the builtins: a Def outranks a builtin in the resolution chain
    /// (CodeGen.EmitWord), so `Def Length` silently retires the builtin for
    /// the whole program. That is the same silent-overwrite failure the
    /// duplicate check already prevents between two Defs, so it is refused
    /// on the same terms. REDEF says you meant it.
    ///
    /// Returns the name as actually declared: a file included AS Q declares
    /// QNAME, so everything downstream — Defs, Types, globalScope — keys on
    /// the qualified spelling and nothing below here needs to know about
    /// namespaces at all.</summary>
    string ClaimName(Line l, Token at, string kind, bool redef = false)
    {
        // A name is a word: a number, a string or a mark names nothing.
        if (NotAName(at))
            throw kind switch
            {
                "Def" => Die(l, at, $"DEF expects a name, got '{at.Text}'"),
                "Type" => Die(l, at, $"TYPE expects a name, got '{at.Text}'"),
                _ => Die(l, at, $"LET expects a name, got '{at.Text}'"),
            };
        string name = at.Text;
        if (kind == "Type")
        {
            // A Type or constructor is named in patterns and annotations,
            // where a keyword or the empty-list pattern already means
            // something, so no Case and no annotation could reach it.
            if (TypeKeywords.Contains(name))
                throw Die(l, at, $"a Type cannot be named {at.Orig}, which is a keyword");
            if (name == "EMPTY")
                throw Die(l, at, $"a Type cannot be named {at.Orig}: Case Empty is the empty-list pattern");
        }
        string full = ShoddyProgram.Qualify(l.Qual, name);
        // Redef replaces a builtin, and nothing else: a Def, a Type or a
        // Let of the program keeps the one declaration it has.
        if (redef && !Engine.BuiltinWords.Contains(full))
            throw Die(l, at, $"{full} is not a builtin, so Redef has nothing to replace. Write Def");
        // The language's own Types and constructors are spoken for in
        // every namespace: the name as written decides, so a file
        // included AS Q cannot declare a Type Option of its own any
        // more than the main file can.
        if (kind == "Type" && l.Qual != null && Prelude.IsOwnName(name))
            throw Die(l, at, $"duplicate definition of {name}. It is " +
                         $"already declared as {prog.DescribeSite(name)}");
        // A sum type's name is spoken for as its constructors are:
        // Option and Result, and every sum type declared before.
        if (prog.HasDef(full) || prog.FindType(full) != null ||
            prog.Unions.ContainsKey(full) || prog.ExternalUnions.ContainsKey(full) ||
            globalScope.Contains(full))
            throw Die(l, at, $"duplicate definition of {full}. It is " +
                         $"already declared as {prog.DescribeSite(full)}");
        // A namespace does not license shadowing a builtin: the fused
        // name is what the program says, and QLENGTH is not LENGTH.
        if (!redef && Engine.BuiltinWords.Contains(full))
            throw Die(l, at, $"{full} is a builtin. A Def of that name would " +
                         "hide it everywhere. Rename the Def, or write " +
                         $"'Redef {full}' if that is deliberate");
        prog.RecordSite(full, kind, l.File, l.LineNo);
        prog.NoteBare(name, full);
        return full;
    }

    /// <summary>"expected LET NAME = expression", placed at the word that
    /// stands where the = goes. With no word there, or no name before it,
    /// no one token is at fault and the refusal is the whole line's.</summary>
    static ShoddyError BadLet(Line l)
    {
        const string shape = "expected LET NAME = expression";
        return l.Toks.Count > 2 && !Is(l.Toks[1], "=") && !Is(l.Toks[2], "=")
            ? Die(l, l.Toks[2], shape)
            : Die(l, shape);
    }

    /// <summary>Stamp a node with where its token was written, so the
    /// type checker can place a message at its line and column.</summary>
    static Node At(Node n, Token t)
    {
        n.PLine = t.Line;
        n.Col = t.Col;
        return n;
    }

    static Node LiteralOrWord(Token t, int lineno, string? file)
    {
        if (t.IsStr) return At(new Node(NType.Str, lineno) { File = file,  Str = t.Text }, t);
        if (Lexer.IsNumber(t.Text, out double v)) return At(new Node(NType.Num, lineno) { File = file,  Num = v }, t);
        return At(Node.Word(t.Text, lineno, file), t);
    }

    static void ExpectTok(Line l, ref int pos, string what)
    {
        if (pos >= l.Toks.Count || !Is(l.Toks[pos], what))
            throw pos < l.Toks.Count
                ? Die(l, l.Toks[pos], $"expected '{what}', got {l.Toks[pos].Text}")
                : Die(l, l.Toks[^1], $"expected '{what}' at end of line");
        pos++;
    }

    // ---- [ ... ] quotation literals ----------------------------------

    Quot ParseBracket(Line l, ref int pos)
    {
        Token open = l.Toks[pos - 1];
        var q = new Quot();
        while (pos < l.Toks.Count)
        {
            Token tok = l.Toks[pos];
            if (Is(tok, "]")) { pos++; return q; }
            if (Is(tok, "["))
            {
                pos++;
                var n = At(new Node(NType.Quot, l.LineNo) { File = l.File,  Q = ParseBracket(l, ref pos) }, tok);
                q.Add(n);
                continue;
            }
            if (Is(tok, "IF") || Is(tok, "THEN") || Is(tok, "ELSE") || Is(tok, "TAKE"))
                throw Die(l, tok, $"{tok.Text} is not allowed inside [ ]. Use IFTE for a condition inside a quotation");
            q.Add(LiteralOrWord(tok, l.LineNo, l.File));
            pos++;
        }
        throw Die(l, open, "missing ] (quotations may not span lines)");
    }

    // ---- concatenative (postfix) body parser — the core --------------

    void ParseStatementLine(int indent, Quot outq)
    {
        Line l = lines[i];

        if (Is(l.Toks[0], "ELSE"))
            throw Die(l, l.Toks[0], "ELSE without matching IF");

        if (Is(l.Toks[0], "TAKE"))
        {
            var n = At(new Node(NType.Take, l.LineNo) { File = l.File }, l.Toks[0]);
            for (int k = 1; k < l.Toks.Count; k++)
            {
                Token t = l.Toks[k];
                string s = t.Text;
                while (s.Length > 0 && s[^1] == ',') s = s[..^1];
                if (s.Length == 0) continue;
                if (t.IsStr || Lexer.IsNumber(s, out _) || IsPunct(t))
                    throw Die(l, t, $"TAKE expects names, got '{t.Text}'");
                n.Names.Add(s);
            }
            if (n.Names.Count == 0) throw Die(l, l.Toks[0], "TAKE needs at least one name");
            outq.Add(n);
            i++;
            return;
        }

        int pos = 0;
        while (pos < l.Toks.Count)
        {
            Token tok = l.Toks[pos];

            if (Is(tok, "["))
            {
                pos++;
                outq.Add(At(new Node(NType.Quot, l.LineNo) { File = l.File,  Q = ParseBracket(l, ref pos) }, tok));
                continue;
            }
            if (Is(tok, "]"))
                throw Die(l, tok, "] without matching [");

            if (Is(tok, "IF"))
            {
                pos++;
                if (pos < l.Toks.Count && Is(l.Toks[pos], "THEN")) pos++;
                if (pos != l.Toks.Count)
                    throw Die(l, l.Toks[pos], "IF must end its line");

                var n = At(new Node(NType.If, l.LineNo) { File = l.File }, tok);
                i++;
                if (i >= lines.Count || lines[i].Indent <= indent)
                    throw Die(l, "expected indented block after IF");
                n.Q = ParseBlock(lines[i].Indent);

                n.ElseQ = new Quot();
                // An ELSE at *our* indent is ours; at a shallower indent it
                // belongs to an enclosing IF, so leave it for the caller.
                if (i < lines.Count && lines[i].Indent == indent && Is(lines[i].Toks[0], "ELSE"))
                {
                    if (lines[i].Toks.Count != 1)
                        throw Die(lines[i], lines[i].Toks[1], "ELSE must be alone on its line");
                    i++;
                    if (i >= lines.Count || lines[i].Indent <= indent)
                        throw Die(l, "expected indented block after ELSE");
                    n.ElseQ = ParseBlock(lines[i].Indent);
                }
                outq.Add(n);
                return;                          // line fully consumed
            }

            outq.Add(LiteralOrWord(tok, l.LineNo, l.File));
            pos++;
        }
        i++;
    }

    Quot ParseBlock(int indent)
    {
        var q = new Quot();
        while (i < lines.Count)
        {
            Line l = lines[i];
            if (l.Indent < indent) break;
            if (l.Indent > indent)
                throw Die(l, "unexpected indent");
            if (Is(l.Toks[0], "ELSE")) break;    // caller handles
            ParseStatementLine(indent, q);
        }
        return q;
    }

    // ---- applicative (expression) body parser — the surface ----------

    /* FN(X, ...) => expression — an inline lambda, compiled to a quotation */
    void CompileFn(Line l, ref int pos, Quot outq, HashSet<string> sc)
    {
        int line = l.LineNo;
        Token fnTok = l.Toks[pos];
        pos++;                                   // FN
        ExpectTok(l, ref pos, "(");
        var take = At(new Node(NType.Take, line) { File = l.File }, fnTok);
        while (pos < l.Toks.Count && !Is(l.Toks[pos], ")"))
        {
            Token nm = l.Toks[pos];
            if (nm.IsStr || IsNum(nm, out _) || IsPunct(nm))
                throw Die(l, nm, $"FN expects parameter names, got '{nm.Text}'");
            take.Names.Add(nm.Text);
            pos++;
            AfterItem(l, ref pos, ")");
        }
        ExpectTok(l, ref pos, ")");
        ExpectTok(l, ref pos, "=>");

        var q = At(new Node(NType.Quot, line) { File = l.File,  Q = new Quot() }, fnTok);
        if (take.Names.Count > 0) q.Q!.Add(take);

        var inner = new HashSet<string>(sc);
        foreach (string nm in take.Names) inner.Add(nm);
        CompileExpr(l, ref pos, 1, q.Q!, inner);
        outq.Add(q);
    }

    /* WITH(record, FIELD = expr, ...) — functional record update */
    void CompileWith(Line l, ref int pos, Quot outq, HashSet<string> sc)
    {
        int line = l.LineNo;
        Token withTok = l.Toks[pos];
        pos += 2;                                // WITH (
        CompileExpr(l, ref pos, 1, outq, sc);    // the record
        var n = At(new Node(NType.With, line) { File = l.File }, withTok);
        AfterItem(l, ref pos, ")");
        while (pos < l.Toks.Count && !Is(l.Toks[pos], ")"))
        {
            Token fn = l.Toks[pos];
            if (fn.IsStr || IsNum(fn, out _) || IsPunct(fn))
                throw Die(l, fn, $"WITH expects FIELD = value, got '{fn.Text}'");
            pos++;
            ExpectTok(l, ref pos, "=");
            CompileExpr(l, ref pos, 1, outq, sc);
            n.Names.Add(fn.Text);
            AfterItem(l, ref pos, ")");
        }
        ExpectTok(l, ref pos, ")");
        if (n.Names.Count == 0) throw Die(l, withTok, "WITH needs at least one FIELD = value");
        outq.Add(n);
    }

    /* TYPENAME(...) — record construction, positional or named fields */
    void CompileCtor(Line l, ref int pos, Quot outq, HashSet<string> sc, TypeDef t)
    {
        int line = l.LineNo;
        Token ctorTok = l.Toks[pos];
        pos += 2;                                // NAME (
        // A call whose every argument is a field's name, = and a value is
        // a named call. A call with none is positional, so a comparison
        // meant as a positional argument is written in brackets. A call
        // with both is refused at the first argument of the other kind.
        bool? named = null;
        foreach (int s in ArgStarts(l, pos))
        {
            Token a = l.Toks[s];
            bool form = !a.IsStr && s + 1 < l.Toks.Count && Is(l.Toks[s + 1], "=");
            bool isNamed = form && t.FieldIndex(a.Text) >= 0;
            if (named == null) named = isNamed;
            else if (named == true && form && !isNamed)
                throw Die(l, a, $"{t.Name} has no field {a.Text}");
            else if (named != isNamed)
                throw Die(l, a, $"{t.Disp ?? t.Name} mixes named and positional arguments. " +
                                "Write every argument as FIELD = value, or none of them");
        }
        if (named == true)
        {
            var fq = new Quot?[Math.Max(t.Fields.Count, 1)];
            var order = new List<int>();
            while (pos < l.Toks.Count && !Is(l.Toks[pos], ")"))
            {
                Token fn = l.Toks[pos];
                int fi = t.FieldIndex(fn.Text);
                if (fq[fi] != null) throw Die(l, fn, $"duplicate field {fn.Text}");
                pos++;
                ExpectTok(l, ref pos, "=");
                fq[fi] = new Quot();
                CompileExpr(l, ref pos, 1, fq[fi]!, sc);
                order.Add(fi);
                AfterItem(l, ref pos, ")");
            }
            ExpectTok(l, ref pos, ")");
            for (int k = 0; k < t.Fields.Count; k++)
                if (fq[k] == null) throw Die(l, ctorTok, $"{t.Name}: missing field {t.Fields[k]}");
            if (order.Select((fi, k) => fi == k).All(x => x))
            {
                foreach (int fi in order)
                    foreach (Node item in fq[fi]!.Items) outq.Add(item);
            }
            else
            {
                // The values are worked out in the order they are written,
                // each held, and the record takes them in the order of its
                // fields.
                var held = new string[t.Fields.Count];
                foreach (int fi in order)
                {
                    foreach (Node item in fq[fi]!.Items) outq.Add(item);
                    held[fi] = Hidden("FIELD");
                    outq.Add(Hold(l, ctorTok, held[fi]));
                }
                foreach (string h in held)
                    outq.Add(At(Node.Word(h, line, l.File), ctorTok));
            }
        }
        else
        {
            int argc = 0;
            while (pos < l.Toks.Count && !Is(l.Toks[pos], ")"))
            {
                CompileExpr(l, ref pos, 1, outq, sc);
                argc++;
                AfterItem(l, ref pos, ")");
            }
            ExpectTok(l, ref pos, ")");
            if (argc != t.Fields.Count)
                throw Die(l, ctorTok, $"{t.Name} expects {t.Fields.Count} fields, got {argc}");
        }
        outq.Add(At(Node.Word(t.Name, line, l.File), ctorTok));
    }

    /* OP(args) — a section: pre-loads trailing arguments of an operator,
     * yielding a quotation, e.g. >=(100) becomes [ 100 >= ]. */
    void CompileSection(Line l, ref int pos, Quot outq, HashSet<string> sc)
    {
        Token opTok = l.Toks[pos];
        string op = opTok.Text;
        pos += 2;                                // OP (
        var n = At(new Node(NType.Quot, l.LineNo) { File = l.File,  Q = new Quot() }, opTok);
        while (pos < l.Toks.Count && !Is(l.Toks[pos], ")"))
        {
            CompileExpr(l, ref pos, 1, n.Q!, sc);
            AfterItem(l, ref pos, ")");
        }
        ExpectTok(l, ref pos, ")");
        n.Q!.Add(At(Node.Word(op, l.LineNo, l.File), opTok));
        outq.Add(n);
    }

    /* Compile one argument of a call. Bare non-local names and bare
     * operators are passed as quotations (function values); everything
     * else is an ordinary expression. Parenthesize a name to force
     * evaluation. Only a binary operator with one side missing is a
     * section: Not(x) and -(x) are values. */
    void CompileArg(Line l, ref int pos, Quot outq, HashSet<string> sc)
    {
        Token tok = l.Toks[pos];
        Token? next = pos + 1 < l.Toks.Count ? l.Toks[pos + 1] : null;
        bool atEnd = next != null && (Is(next, ",") || Is(next, ")"));

        if (Is(tok, "FN")) { CompileFn(l, ref pos, outq, sc); return; }

        bool isop = !tok.IsStr && (OpPrec(tok.Text) != 0 || tok.Text == "NOT");
        if (isop && next != null && Is(next, "(") && tok.Text != "NOT" && tok.Text != "-")
        {
            CompileSection(l, ref pos, outq, sc);
            return;
        }
        if ((isop && atEnd) ||
            (atEnd && !IsPunct(tok) && !tok.IsStr && !IsNum(tok, out _) &&
             !InScope(sc, l, tok.Text) && tok.Text != "TRUE" && tok.Text != "FALSE"))
        {
            if (!isop)
            {
                RefuseJammedMinus(l, tok, sc);
                RefuseLaterLet(l, tok, sc);
            }
            pos++;
            var n = At(new Node(NType.Quot, l.LineNo) { File = l.File,  Q = new Quot() }, tok);
            n.Q!.Add(At(Node.Word(tok.Text, l.LineNo, l.File), tok));
            outq.Add(n);
            return;
        }
        CompileExpr(l, ref pos, 1, outq, sc);
    }

    /// <summary>Is this bare word already something in scope, rather than a
    /// function name to be lifted into a quotation?
    ///
    /// Locals are looked up as written and are never namespaced. Top-level
    /// Lets are not: ClaimName declares them qualified, so a file included
    /// AS Q contributes QNAME to the scope while the use site still writes
    /// NAME. Testing only the written spelling misses, the word is taken
    /// for a function, and `Length(Names)` quietly becomes the length of a
    /// one-item quotation instead of the length of the list.</summary>
    bool InScope(HashSet<string> sc, Line l, string name) =>
        sc.Contains(name) || sc.Contains(ShoddyProgram.Qualify(l.Qual, name));

    void CompilePrimary(Line l, ref int pos, Quot outq, HashSet<string> sc)
    {
        if (pos >= l.Toks.Count)
            throw Die(l, l.Toks[^1], "unexpected end of line in expression");
        Token tok = l.Toks[pos];

        if (tok.IsStr)
        {
            outq.Add(At(new Node(NType.Str, l.LineNo) { File = l.File,  Str = tok.Text }, tok));
            pos++;
            return;
        }
        if (IsNum(tok, out double d))
        {
            outq.Add(At(new Node(NType.Num, l.LineNo) { File = l.File,  Num = d }, tok));
            pos++;
            return;
        }
        if (Is(tok, "("))                        // grouping
        {
            pos++;
            CompileExpr(l, ref pos, 1, outq, sc);
            ExpectTok(l, ref pos, ")");
            return;
        }
        if (Is(tok, "{"))                        // list literal
        {
            pos++;
            var n = At(new Node(NType.List, l.LineNo) { File = l.File,  Q = new Quot() }, tok);
            while (pos < l.Toks.Count && !Is(l.Toks[pos], "}"))
            {
                var el = At(new Node(NType.Quot, l.LineNo) { File = l.File,  Q = new Quot() }, l.Toks[pos]);
                CompileExpr(l, ref pos, 1, el.Q!, sc);
                n.Q!.Add(el);
                AfterItem(l, ref pos, "}");
            }
            ExpectTok(l, ref pos, "}");
            outq.Add(n);
            return;
        }
        if (Is(tok, "["))                        // raw core quotation
        {
            pos++;
            outq.Add(At(new Node(NType.Quot, l.LineNo) { File = l.File,  Q = ParseBracket(l, ref pos) }, tok));
            return;
        }
        if (Is(tok, "FN")) { CompileFn(l, ref pos, outq, sc); return; }

        if (IsPunct(tok) || Is(tok, "IF") || Is(tok, "THEN") || Is(tok, "ELSE") ||
            Is(tok, "LET") || Is(tok, "DEF") || Is(tok, "REDEF") ||
            Is(tok, "AS") || Is(tok, "=>"))
            throw Die(l, tok, $"unexpected '{tok.Text}' in expression");

        Token? next = pos + 1 < l.Toks.Count ? l.Toks[pos + 1] : null;
        if (next != null && Is(next, "("))       // call: F(a, b)
        {
            if (Is(tok, "WITH")) { CompileWith(l, ref pos, outq, sc); return; }
            TypeDef? ct = FindTypeIn(l, tok.Text);
            if (ct != null) { CompileCtor(l, ref pos, outq, sc, ct); return; }
            RefuseJammedMinus(l, tok, sc);
            RefuseLaterLet(l, tok, sc);
            string name = tok.Text;
            pos += 2;
            /* A local, or a top-level Let, that holds a function is called
             * with the arguments: f(x) is Call(f, x). */
            bool held = InScope(sc, l, name);
            /* CALL(F, args...) is args... F CALL. A function that is a name
             * or a literal is pushed after the arguments. One worked out by
             * a call is worked out first, as it is written, and held until
             * the arguments are. */
            bool isCall = !held && name == "CALL";
            /* IFTE(cond, t, f): the arms are expressions, and lazy. Each is
             * wrapped as a quotation so IFTE runs only the chosen one —
             * exactly the c [ t ] [ f ] Ifte the block-If form desugars
             * to. A bare name in an arm is its value, as in the block If. */
            bool isIfte = !held && name == "IFTE";
            Quot? first = null;
            string? heldFn = null;
            int argIdx = 0;
            while (pos < l.Toks.Count && !Is(l.Toks[pos], ")"))
            {
                if (isCall && argIdx == 0)
                {
                    var f = new Quot();
                    Token at = l.Toks[pos];
                    CompileArg(l, ref pos, f, sc);
                    if (f.Items.Count == 1 && (f.Items[0].T is NType.Quot or NType.Num or NType.Str or NType.Bool ||
                        f.Items[0].T == NType.Word && f.Items[0].CallArgs == null && InScope(sc, l, f.Items[0].Str!)))
                        first = f;
                    else
                    {
                        foreach (Node item in f.Items) outq.Add(item);
                        heldFn = Hidden("FN");
                        outq.Add(Hold(l, at, heldFn));
                    }
                }
                else if (isIfte && argIdx == 0)
                {
                    CompileExpr(l, ref pos, 1, outq, sc);
                }
                else if (isIfte)
                {
                    var arm = At(new Node(NType.Quot, l.LineNo) { File = l.File, Q = new Quot() }, l.Toks[pos]);
                    CompileExpr(l, ref pos, 1, arm.Q!, sc);
                    outq.Add(arm);
                }
                else
                {
                    CompileArg(l, ref pos, outq, sc);
                }
                argIdx++;
                AfterItem(l, ref pos, ")");
            }
            ExpectTok(l, ref pos, ")");
            if (held)
            {
                outq.Add(At(Node.Word(name, l.LineNo, l.File), tok));
                Node apply = At(Node.Word("CALL", l.LineNo, l.File), tok);
                apply.CallArgs = argIdx + 1;
                outq.Add(apply);
                return;
            }
            if (first != null)
                foreach (Node item in first.Items) outq.Add(item);
            else if (heldFn != null)
                outq.Add(At(Node.Word(heldFn, l.LineNo, l.File), tok));
            Node call = At(Node.Word(name, l.LineNo, l.File), tok);
            call.CallArgs = argIdx;
            outq.Add(call);
            return;
        }

        /* bare word: a local pushes its value; a def or builtin executes */
        RefuseJammedMinus(l, tok, sc);
        RefuseLaterLet(l, tok, sc);
        outq.Add(At(Node.Word(tok.Text, l.LineNo, l.File), tok));
        pos++;
    }

    /// <summary>A number literal written with a sign in front, and the
    /// number without it.</summary>
    static bool SignedPowerBase(Token t, out double unsigned)
    {
        unsigned = 0;
        if (t.IsStr || t.Text.Length < 2 || (t.Text[0] != '-' && t.Text[0] != '+')) return false;
        return Lexer.IsNumber(t.Text[1..], out unsigned);
    }

    void CompileExpr(Line l, ref int pos, int minPrec, Quot outq, HashSet<string> sc)
    {
        if (pos < l.Toks.Count && Is(l.Toks[pos], "-"))          // unary -
        {
            Token minus = l.Toks[pos];
            pos++;
            CompileExpr(l, ref pos, 6, outq, sc);
            outq.Add(At(Node.Word("NEGATE", l.LineNo, l.File), minus));
        }
        else if (pos + 1 < l.Toks.Count && SignedPowerBase(l.Toks[pos], out double unsigned)
                 && Is(l.Toks[pos + 1], "^"))
        {
            // -2 ^ 2 is -(2 ^ 2), as -n ^ 2 is: the lexer reads -2 as one
            // literal, so the sign is taken off it here and applied after
            // the power, which binds tighter.
            Token lit = l.Toks[pos];
            pos++;
            outq.Add(At(new Node(NType.Num, l.LineNo) { File = l.File, Num = unsigned }, lit));
            Token caret = l.Toks[pos];
            pos++;
            CompileExpr(l, ref pos, 6, outq, sc);
            outq.Add(At(Node.Word("^", l.LineNo, l.File), caret));
            if (lit.Text[0] == '-') outq.Add(At(Node.Word("NEGATE", l.LineNo, l.File), lit));
        }
        else if (pos < l.Toks.Count && Is(l.Toks[pos], "NOT"))
        {
            Token not = l.Toks[pos];
            pos++;
            CompileExpr(l, ref pos, 3, outq, sc);
            outq.Add(At(Node.Word("NOT", l.LineNo, l.File), not));
        }
        else
        {
            CompilePrimary(l, ref pos, outq, sc);
        }
        while (pos < l.Toks.Count)
        {
            Token tok = l.Toks[pos];
            int p = OpPrec(tok);
            if (p == 0 || p < minPrec) break;
            pos++;
            /* AND/OR short-circuit: compile as a conditional so the right
             * side only evaluates when it has to */
            if (Is(tok, "AND") || Is(tok, "OR"))
            {
                var n = At(new Node(NType.If, l.LineNo) { File = l.File }, tok);
                var rhs = new Quot();
                CompileExpr(l, ref pos, p + 1, rhs, sc);
                var konst = new Quot();
                konst.Add(At(new Node(NType.Bool, l.LineNo) { File = l.File,  BVal = Is(tok, "OR") }, tok));
                if (Is(tok, "AND")) { n.Q = rhs; n.ElseQ = konst; }
                else { n.Q = konst; n.ElseQ = rhs; }
                outq.Add(n);
                continue;
            }
            /* ^ is right-associative: recurse at the same precedence */
            CompileExpr(l, ref pos, Is(tok, "^") ? p : p + 1, outq, sc);
            outq.Add(At(Node.Word(tok.Text, l.LineNo, l.File), tok));
        }
    }

    /* Parse a pattern: a binder name, TYPE(sub, sub, ...) which may
     * nest, or one of the two list patterns: EMPTY, and PREPEND(head,
     * tail) whose head is any pattern and whose tail is a binder, EMPTY
     * or another PREPEND. They read as the words that build a list, as a
     * record pattern reads as its constructor, and inside a pattern they
     * mean the list pattern even when a binding of that name is in scope.
     * '_' is an ordinary binder, used by convention for ignored fields. */
    Pat ParsePat(Line c, ref int cp)
    {
        if (cp >= c.Toks.Count) throw Die(c, c.Toks[^1], "incomplete pattern");
        Token tok = c.Toks[cp];
        if (tok.IsStr || IsNum(tok, out _) || IsPunct(tok))
            throw Die(c, tok, $"pattern expects names or TYPE(...), got '{tok.Text}'");
        Token? next = cp + 1 < c.Toks.Count ? c.Toks[cp + 1] : null;
        var p = new Pat();
        if (Is(tok, "EMPTY") && (next == null || !Is(next, "(")))
        {
            p.List = true;
            cp++;
            return p;
        }
        if (Is(tok, "PREPEND") && next != null && Is(next, "("))
        {
            p.List = true;
            cp += 2;
            ParseSubPats(c, ref cp, p);
            if (cp >= c.Toks.Count) throw Die(c, tok, "missing ) in pattern");
            cp++;
            if (p.Subs.Count != 2)
                throw Die(c, tok, $"Prepend takes a head and a tail, but the pattern names {p.Subs.Count}");
            return p;
        }
        if (next != null && Is(next, "("))
        {
            // Key on the resolved *name*, not the shape's own: a machine's
            // TypeDef carries the name the machine was built under, while
            // the program reaches it by the name its INCLUDE gave it.
            string tn = prog.ResolveName(tok.Text, c.File);
            TypeDef? t = prog.FindType(tn);
            if (t == null) throw Die(c, tok, $"unknown type '{tok.Text}' in pattern");
            p.Type = tn;
            cp += 2;
            ParseSubPats(c, ref cp, p);
            if (cp >= c.Toks.Count) throw Die(c, tok, "missing ) in pattern");
            cp++;
            if (p.Subs.Count != t.Fields.Count)
                throw Die(c, tok, $"{t.Name} has {t.Fields.Count} fields but the pattern names {p.Subs.Count}");
        }
        else
        {
            // A pattern binds each name once. _ is the name for a field
            // that is not wanted, and may stand anywhere.
            if (patBinders != null && tok.Text != "_" && !patBinders.Add(tok.Text))
                throw Die(c, tok, $"the pattern binds {tok.Orig} twice");
            p.Name = tok.Text;
            cp++;
        }
        return p;
    }

    /// <summary>The patterns between a constructor's brackets, one after
    /// each comma: a comma with no pattern after it, before the ), is
    /// refused at the ), where the pattern should stand.</summary>
    void ParseSubPats(Line c, ref int cp, Pat p)
    {
        while (cp < c.Toks.Count && !Is(c.Toks[cp], ")"))
        {
            p.Subs.Add(ParsePat(c, ref cp));
            if (cp < c.Toks.Count && Is(c.Toks[cp], ","))
            {
                cp++;
                if (cp < c.Toks.Count && Is(c.Toks[cp], ")"))
                    throw Die(c, c.Toks[cp], $"pattern expects names or TYPE(...), got '{c.Toks[cp].Text}'");
            }
            else if (cp < c.Toks.Count && !Is(c.Toks[cp], ")"))
                throw Die(c, c.Toks[cp], "expected ',' or ')' here");
        }
    }

    static void CollectPatNames(Pat p, HashSet<string> sc)
    {
        if (p.Type != null || p.List)
            foreach (Pat sub in p.Subs) CollectPatNames(sub, sc);
        else
            sc.Add(p.Name!);
    }

    /* Does this CASE line open with a list pattern? EMPTY on its own (a
     * guard may follow), or PREPEND( — judged by spelling, before any
     * binding of that name, so the patterns cannot be shadowed. */
    static bool IsListPatStart(Line c) =>
        (c.Toks.Count > 1 && Is(c.Toks[1], "EMPTY") && (c.Toks.Count == 2 || Is(c.Toks[2], "WHERE"))) ||
        (c.Toks.Count > 2 && Is(c.Toks[1], "PREPEND") && Is(c.Toks[2], "("));

    /* SELECT CASE — classic BASIC value matching, as an expression.
     * Compiled to nested IFs over a hidden binding of the scrutinee, so
     * the tested expression evaluates exactly once. */
    void ParseSelectStatement(int indent, Quot outq, HashSet<string> sc)
    {
        Line l = lines[i];
        int line = l.LineNo;
        // A word where Case goes is the fault. A Select with nothing after
        // it, or nothing after its Case, is the line's.
        int pos = 1;
        if (l.Toks.Count > 1) ExpectTok(l, ref pos, "CASE");
        if (l.Toks.Count < 3)
            throw Die(l, "expected SELECT CASE expression");
        CompileExpr(l, ref pos, 1, outq, sc);
        if (pos != l.Toks.Count) throw Die(l, l.Toks[pos], "malformed SELECT CASE expression");

        string hidden = "\u0001SEL" + selCounter++;  // unspellable name
        var info = new SelectInfo { File = l.File, Line = l.Toks[0].Line, Col = l.Toks[0].Col };
        var t0 = At(new Node(NType.Take, line) { File = l.File, Select = info }, l.Toks[0]);
        t0.Names.Add(hidden);
        outq.Add(t0);

        i++;
        if (i >= lines.Count || lines[i].Indent <= indent)
            throw Die(l, "expected indented CASE clauses after SELECT CASE");
        int caseIndent = lines[i].Indent;

        var conds = new List<Quot>();
        var bodies = new List<Quot>();
        bool hasElse = false;

        while (i < lines.Count && lines[i].Indent == caseIndent)
        {
            Line c = lines[i];
            if (!Is(c.Toks[0], "CASE"))
                throw Die(c, "expected CASE inside SELECT CASE");
            if (hasElse) throw Die(c, c.Toks[0], "CASE after CASE ELSE");
            // A Case with nothing after it is placed at the Case, the one
            // token there is.
            if (c.Toks.Count < 2) throw Die(c, c.Toks[0], MalformedCase(c));
            int cline = c.LineNo;
            Quot? cond = null;
            if (Is(c.Toks[1], "ELSE"))
            {
                // Case Else ends its line: a token after it is the fault.
                if (c.Toks.Count > 2)
                    throw Die(c, c.Toks[2], $"unexpected '{c.Toks[2].Text}' after CASE ELSE");
                hasElse = true;
                info.HasElse = true;
            }
            else if ((c.Toks.Count > 2 && !c.Toks[1].IsStr &&
                      FindTypeIn(c, c.Toks[1].Text) != null && Is(c.Toks[2], "(")) ||
                     (!c.Toks[1].IsStr && IsListPatStart(c)))
            {
                /* destructuring pattern: CASE TYPE(pat, ...) [WHERE expr],
                 * CASE EMPTY [WHERE expr] or CASE PREPEND(head, tail)
                 * [WHERE expr]. Binders are in scope for the guard and the
                 * body; a failing WHERE falls through to the next clause. */
                int cp = 1;
                patBinders = new HashSet<string>();
                Pat pat = ParsePat(c, ref cp);
                patBinders = null;

                var psc = new HashSet<string>(sc);
                CollectPatNames(pat, psc);

                /* guard body: runs only if the pattern matched */
                var inner = new Quot();
                bool guarded = cp < c.Toks.Count && Is(c.Toks[cp], "WHERE");
                info.Cases.Add((pat, guarded));
                if (guarded)
                {
                    cp++;
                    CompileExpr(c, ref cp, 1, inner, psc);
                }
                else
                {
                    inner.Add(new Node(NType.Bool, cline) { File = c.File,  BVal = true });
                }
                if (cp != c.Toks.Count) throw Die(c, c.Toks[cp], "malformed CASE pattern");

                /* condition: pattern matches AND guard passes */
                cond = new Quot();
                cond.Add(At(Node.Word(hidden, cline, c.File), c.Toks[0]));
                cond.Add(At(new Node(NType.Pat, cline) { File = c.File,  P = pat }, c.Toks[1]));
                var gif = new Node(NType.If, cline) { File = c.File,  Q = inner, ElseQ = new Quot() };
                gif.ElseQ.Add(new Node(NType.Bool, cline) { File = c.File,  BVal = false });
                cond.Add(gif);

                /* body: rebind via the same pattern, drop its TRUE */
                i++;
                if (i >= lines.Count || lines[i].Indent <= caseIndent)
                    throw Die(c, "expected indented block after CASE");
                Quot ub = ParseExprBlock(lines[i].Indent, psc);
                var pbody = new Quot();
                pbody.Add(At(Node.Word(hidden, cline, c.File), c.Toks[0]));
                pbody.Add(At(new Node(NType.Pat, cline) { File = c.File,  P = pat }, c.Toks[1]));
                pbody.Add(Node.Word("DROP", cline, c.File));
                foreach (Node item in ub.Items) pbody.Add(item);
                conds.Add(cond);
                bodies.Add(pbody);
                continue;                        // clause fully handled
            }
            else
            {
                info.Cases.AddRange(ValueCases(c));
                cond = new Quot();
                int cp = 1;
                if (cp < c.Toks.Count && Is(c.Toks[cp], "IS")) cp++;
                if (cp < c.Toks.Count && OpPrec(c.Toks[cp]) == 3)
                {
                    /* CASE [IS] <op> expr */
                    string op = c.Toks[cp++].Text;
                    cond.Add(Node.Word(hidden, cline, c.File));
                    Token opv = cp < c.Toks.Count ? c.Toks[cp] : c.Toks[^1];
                    CompileExpr(c, ref cp, 1, cond, sc);
                    cond.Add(At(Node.Word(op, cline, c.File), opv));
                }
                else
                {
                    // Each comparison is placed at the value it tests, so
                    // a value of the wrong type is reported where it is
                    // written.
                    cond.Add(Node.Word(hidden, cline, c.File));
                    Token v1 = cp < c.Toks.Count ? c.Toks[cp] : c.Toks[^1];
                    CompileExpr(c, ref cp, 1, cond, sc);
                    if (cp < c.Toks.Count && Is(c.Toks[cp], "TO"))
                    {
                        cp++;                    /* CASE a TO b */
                        cond.Add(At(Node.Word(">=", cline, c.File), v1));
                        cond.Add(Node.Word(hidden, cline, c.File));
                        Token v2 = cp < c.Toks.Count ? c.Toks[cp] : c.Toks[^1];
                        CompileExpr(c, ref cp, 1, cond, sc);
                        cond.Add(At(Node.Word("<=", cline, c.File), v2));
                        cond.Add(Node.Word("AND", cline, c.File));
                    }
                    else
                    {
                        cond.Add(At(Node.Word("=", cline, c.File), v1));
                        /* CASE e1, e2, ...: each value is worked out and
                         * tested only when none before it matched. */
                        var alts = new List<Quot>();
                        while (cp < c.Toks.Count && Is(c.Toks[cp], ","))
                        {
                            cp++;
                            var alt = new Quot();
                            alt.Add(Node.Word(hidden, cline, c.File));
                            Token vk = cp < c.Toks.Count ? c.Toks[cp] : c.Toks[^1];
                            CompileExpr(c, ref cp, 1, alt, sc);
                            alt.Add(At(Node.Word("=", cline, c.File), vk));
                            alts.Add(alt);
                        }
                        Quot? rest = null;
                        for (int k = alts.Count - 1; k >= 0; k--)
                        {
                            if (rest != null) alts[k].Add(OrElse(rest, cline, c.File));
                            rest = alts[k];
                        }
                        if (rest != null) cond.Add(OrElse(rest, cline, c.File));
                    }
                }
                if (cp != c.Toks.Count) throw Die(c, c.Toks[cp], MalformedCase(c));
            }
            i++;
            if (i >= lines.Count || lines[i].Indent <= caseIndent)
                throw Die(c, "expected indented block after CASE");
            Quot body = ParseExprBlock(lines[i].Indent, new HashSet<string>(sc));
            if (cond != null) conds.Add(cond);
            bodies.Add(body);
        }
        if (bodies.Count == 0) throw Die(l, "SELECT CASE needs at least one CASE");

        /* fold the clauses into nested IFs, back to front */
        Quot elseq;
        int ncases = conds.Count;
        if (hasElse)
        {
            elseq = bodies[^1];
        }
        else
        {
            elseq = new Quot();
            elseq.Add(At(new Node(NType.Str, line) { File = l.File,  Str = "SELECT CASE: no matching CASE" }, l.Toks[0]));
            elseq.Add(At(Node.Word("ERROR", line, l.File), l.Toks[0]));
        }
        for (int k = ncases - 1; k >= 0; k--)
        {
            var wrap = new Quot();
            foreach (Node item in conds[k].Items) wrap.Add(item);
            var n = At(new Node(NType.If, line) { File = l.File,  Q = bodies[k], ElseQ = elseq }, l.Toks[0]);
            wrap.Add(n);
            elseq = wrap;
        }
        foreach (Node item in elseq.Items) outq.Add(item);
    }

    /// <summary>True when the test before it was; otherwise the answer of
    /// <paramref name="rest"/>, which runs only then.</summary>
    static Node OrElse(Quot rest, int line, string? file)
    {
        var yes = new Quot();
        yes.Add(new Node(NType.Bool, line) { File = file, BVal = true });
        return new Node(NType.If, line) { File = file, Q = yes, ElseQ = rest };
    }

    void ParseExprStatement(int indent, Quot outq, HashSet<string> sc)
    {
        Line l = lines[i];

        if (Is(l.Toks[0], "ELSE"))
            throw Die(l, l.Toks[0], "ELSE without matching IF");

        if (Is(l.Toks[0], "SELECT"))
        {
            ParseSelectStatement(indent, outq, sc);
            return;
        }

        if (Is(l.Toks[0], "TAKE"))
            throw Die(l, l.Toks[0], "TAKE belongs to concatenative bodies; use LET or named parameters here");

        if (Is(l.Toks[0], "LET"))
        {
            if (l.Toks.Count < 4 || !Is(l.Toks[2], "="))
                throw BadLet(l);
            if (NotAName(l.Toks[1]))
                throw Die(l, l.Toks[1], $"LET expects a name, got '{l.Toks[1].Text}'");
            string name = l.Toks[1].Text;
            int lpos = 3;
            CompileExpr(l, ref lpos, 1, outq, sc);
            if (lpos != l.Toks.Count)
                throw Die(l, l.Toks[lpos], "unexpected tokens after LET expression");
            var t = At(new Node(NType.Take, l.LineNo) { File = l.File }, l.Toks[1]);
            t.Names.Add(name);
            outq.Add(t);
            sc.Add(name);
            i++;
            return;
        }

        if (Is(l.Toks[0], "IF"))
        {
            if (!Is(l.Toks[^1], "THEN"))
                throw Die(l, l.Toks[^1], "IF line must end with THEN");
            // Only a postfix body takes its condition from the stack: here
            // it stands between If and Then.
            if (l.Toks.Count == 2)
                throw Die(l, l.Toks[0], "IF needs a condition before THEN");
            int ipos = 1;
            CompileExpr(l, ref ipos, 1, outq, sc);
            if (ipos != l.Toks.Count - 1)
                throw Die(l, l.Toks[ipos], "malformed IF condition");
            var n = At(new Node(NType.If, l.LineNo) { File = l.File }, l.Toks[0]);
            i++;
            if (i >= lines.Count || lines[i].Indent <= indent)
                throw Die(l, "expected indented block after IF");
            // A Let in a branch is the branch's own: after the If, its
            // name means what it meant before.
            n.Q = ParseExprBlock(lines[i].Indent, new HashSet<string>(sc));
            n.ElseQ = new Quot();
            if (i < lines.Count && lines[i].Indent == indent && Is(lines[i].Toks[0], "ELSE"))
            {
                if (lines[i].Toks.Count != 1)
                    throw Die(lines[i], lines[i].Toks[1], "ELSE must be alone on its line");
                i++;
                if (i >= lines.Count || lines[i].Indent <= indent)
                    throw Die(l, "expected indented block after ELSE");
                n.ElseQ = ParseExprBlock(lines[i].Indent, new HashSet<string>(sc));
            }
            outq.Add(n);
            return;
        }

        /* one or more expression units, left to right (adjacency = stack
         * flow, enabling pipeline chaining like RANGE(1, N) FILTER(ISEVEN)) */
        int pos = 0;
        while (pos < l.Toks.Count)
            CompileExpr(l, ref pos, 1, outq, sc);
        i++;

        /* deeper-indented lines continue the statement */
        while (i < lines.Count && lines[i].Indent > indent)
        {
            Line c = lines[i];
            if (Is(c.Toks[0], "LET") || Is(c.Toks[0], "IF") || Is(c.Toks[0], "ELSE"))
                throw Die(c, "unexpected indent");
            int cp = 0;
            while (cp < c.Toks.Count)
                CompileExpr(c, ref cp, 1, outq, sc);
            i++;
        }
    }

    Quot ParseExprBlock(int indent, HashSet<string> sc)
    {
        var q = new Quot();
        while (i < lines.Count)
        {
            Line l = lines[i];
            if (l.Indent < indent) break;
            if (l.Indent > indent)
                throw Die(l, "unexpected indent");
            if (Is(l.Toks[0], "ELSE")) break;    // caller handles
            ParseExprStatement(indent, q, sc);
        }
        return q;
    }

    // ---- top-level parser --------------------------------------------

    /* DEF NAME(P1 AS T1, ...) AS R — applicative definition. `name` is the
       already-claimed (namespace-qualified) spelling. */
    void ParseApplicativeDef(string name)
    {
        Line l = lines[i];
        int pos = 3;                             // after '('
        var take = At(new Node(NType.Take, l.LineNo) { File = l.File }, l.Toks[1]);
        var sig = new DefSig { Applicative = true, Disp = l.Toks[1].Orig, File = l.File, Line = l.Toks[1].Line, Col = l.Toks[1].Col };
        // Every top-level Let is in scope, those written below the Def too.
        var sc = new HashSet<string>(globalScope);
        sc.UnionWith(allLets);
        while (pos < l.Toks.Count && !Is(l.Toks[pos], ")"))
        {
            Token t = l.Toks[pos];
            if (t.IsStr || IsNum(t, out _) || IsPunct(t) || Is(t, "AS"))
                throw Die(l, t, $"expected parameter name, got '{t.Text}'");
            take.Names.Add(t.Text);
            sig.Params.Add(t.Text);
            sig.ParamTypes.Add(null);
            sc.Add(t.Text);
            pos++;
            if (pos < l.Toks.Count && Is(l.Toks[pos], "AS"))
            {
                pos++;
                sig.ParamTypes[^1] = ReadType(l, ref pos, false);
            }
            AfterItem(l, ref pos, ")");
        }
        if (pos >= l.Toks.Count)
            throw Die(l, l.Toks[2], "missing ) in DEF header");
        pos++;                                   // ')'
        if (pos < l.Toks.Count && Is(l.Toks[pos], "AS"))
        {
            pos++;
            sig.Return = ReadType(l, ref pos, true);
        }
        prog.DefSigs[name] = sig;

        i++;
        if (i >= lines.Count || lines[i].Indent == 0)
            throw Die(l, l.Toks[1], $"DEF {name} has an empty body (body must be indented)");
        var body = new Quot();
        if (take.Names.Count > 0) body.Add(take);
        Quot b = ParseExprBlock(lines[i].Indent, sc);
        foreach (Node item in b.Items) body.Add(item);
        prog.Defs[name] = body;
    }

    /* skip what is left of an annotation that could not be read: up to a
       bracket-depth-0 ',' or ')', or to the end of the line */
    static void SkipType(Line l, ref int pos, bool toEnd)
    {
        int bd = 0;
        while (pos < l.Toks.Count)
        {
            Token tt = l.Toks[pos];
            if (!toEnd && bd == 0 && (Is(tt, ",") || Is(tt, ")"))) break;
            if (Is(tt, "[")) bd++;
            else if (Is(tt, "]")) bd--;
            pos++;
        }
    }

    sealed class BadType(Token at) : Exception
    {
        public readonly Token At = at;
    }

    /// <summary>Read the annotation after an As: one type, ending at a
    /// ',' or ')' or, for a return or a field, at the end of the line. An
    /// annotation that cannot be read is recorded for the checker to
    /// report, the rest of it is skipped, and it counts as absent.</summary>
    TypeExpr? ReadType(Line l, ref int pos, bool toEnd)
    {
        try
        {
            TypeExpr t = TypeAt(l, ref pos);
            bool ends = pos >= l.Toks.Count ||
                        (!toEnd && (Is(l.Toks[pos], ",") || Is(l.Toks[pos], ")")));
            if (!ends) throw new BadType(l.Toks[pos]);
            return t;
        }
        catch (BadType b)
        {
            prog.AnnotationErrors.Add((l.File, b.At.Line, b.At.Col,
                $"cannot read this type annotation at '{b.At.Orig}'"));
            SkipType(l, ref pos, toEnd);
            return null;
        }
    }

    /// <summary>A bare Any on a Type's field is a parameter of the Type,
    /// as a field with no As is: it is named for the field, so the Type's
    /// manifest carries it by name.</summary>
    static TypeExpr? OwnAnys(TypeExpr? e, string field)
    {
        int k = 0;
        void Walk(TypeExpr x)
        {
            if (x.Ins != null)
            {
                foreach (TypeExpr y in x.Ins) Walk(y);
                foreach (TypeExpr y in x.Outs!) Walk(y);
                return;
            }
            if (x.IsVar && x.Name.Length == 0)
            {
                x.Name = "@" + field + (k == 0 ? "" : "#" + (k + 1));
                x.Disp = null;
                k++;
            }
            if (x.Args != null) foreach (TypeExpr y in x.Args) Walk(y);
        }
        if (e != null) Walk(e);
        return e;
    }

    /* one type, read without regard to case: NAME, NAME Of type, a type
       variable Any NAME, a bare Any, or a stack effect
       [ type ... -- type ... ] */
    static TypeExpr TypeAt(Line l, ref int pos)
    {
        if (pos >= l.Toks.Count) throw new BadType(l.Toks[^1]);
        Token t = l.Toks[pos];
        if (Is(t, "["))
        {
            pos++;
            var e = new TypeExpr { Ins = new List<TypeExpr>(), Outs = new List<TypeExpr>(),
                                   File = l.File, Line = t.Line, Col = t.Col };
            List<TypeExpr> into = e.Ins;
            bool sawDash = false;
            while (true)
            {
                if (pos >= l.Toks.Count) throw new BadType(t);
                Token u = l.Toks[pos];
                if (Is(u, "]")) { pos++; break; }
                if (Is(u, "--"))
                {
                    if (sawDash) throw new BadType(u);
                    sawDash = true;
                    into = e.Outs;
                    pos++;
                    continue;
                }
                into.Add(TypeAt(l, ref pos));
            }
            if (!sawDash) throw new BadType(t);
            return e;
        }
        if (t.IsStr || IsNum(t, out _) || IsPunct(t) || Is(t, "--") || Is(t, "OF"))
            throw new BadType(t);
        pos++;
        if (Is(t, "ANY"))
        {
            // Any and a name is a type variable; a bare Any is a type of
            // its own. Any cannot name a variable, so Any Any is two.
            var v = new TypeExpr { IsVar = true, File = l.File, Line = t.Line, Col = t.Col };
            if (pos < l.Toks.Count)
            {
                Token nm = l.Toks[pos];
                if (!nm.IsStr && !IsNum(nm, out _) && !IsPunct(nm) && !Is(nm, "--") && !Is(nm, "OF") && !Is(nm, "ANY"))
                {
                    v.Name = nm.Text;
                    v.Disp = nm.Orig;
                    pos++;
                }
            }
            return v;
        }
        var n = new TypeExpr
        {
            Name = t.Text,
            Disp = t.Orig,
            File = l.File, Line = t.Line, Col = t.Col,
        };
        if (pos < l.Toks.Count && Is(l.Toks[pos], "OF"))
        {
            pos++;
            n.Arg = TypeAt(l, ref pos);
        }
        return n;
    }

    void ParseProgram()
    {
        // Every Node carries the file it was written in, so recording the
        // file's namespace once here is all resolution needs to tell which
        // namespace a use site is spelled in.
        foreach (Line ln in lines) prog.FileQual[ln.File] = ln.Qual;
        prog.MainFile = lines.FirstOrDefault(ln => !ln.Included)?.File;
        foreach (Line ln in lines)
            if (ln.Indent == 0 && ln.Toks.Count > 1 && Is(ln.Toks[0], "LET") && !NotAName(ln.Toks[1]))
                allLets.Add(ShoddyProgram.Qualify(ln.Qual, ln.Toks[1].Text));

        i = 0;
        while (i < lines.Count)
        {
            Line l = lines[i];
            if (Is(l.Toks[0], "ELSE"))
                throw Die(l, l.Toks[0], "ELSE without matching IF");
            if (l.Indent != 0)
                throw Die(l, "unexpected indent at top level (expected DEF at left margin)");

            if (Is(l.Toks[0], "LET"))            // top-level constant
            {
                if (l.Toks.Count < 4 || !Is(l.Toks[2], "="))
                    throw BadLet(l);
                Token gtok = l.Toks[1];
                string gname = ClaimName(l, gtok, "Let");
                prog.InitQuot ??= new Quot();
                int pos = 3;
                letBeingRead = gtok;
                CompileExpr(l, ref pos, 1, prog.InitQuot, globalScope);
                letBeingRead = null;
                if (pos != l.Toks.Count)
                    throw Die(l, l.Toks[pos], "unexpected tokens after LET expression");
                var t = At(new Node(NType.Take, l.LineNo) { File = l.File }, gtok);
                t.Names.Add(gname);
                prog.InitQuot.Add(t);
                globalScope.Add(gname);
                i++;
                continue;
            }

            if (Is(l.Toks[0], "TYPE"))           // record declaration
            {
                ParseTypeDecl();
                continue;
            }

            // REDEF is DEF with the duplicate/builtin check waived.
            bool redef = Is(l.Toks[0], "REDEF");
            if (!Is(l.Toks[0], "DEF") && !redef)
                throw Die(l, "expected DEF at top level");
            if (l.Toks.Count < 2)
                throw Die(l, "DEF needs a name");
            string name = ClaimName(l, l.Toks[1], "Def", redef);

            /* Dispatch on the header:
             *   DEF NAME                   -> concatenative body
             *   DEF NAME ( a b -- c )      -> concatenative body
             *   DEF NAME(params) [AS type] -> applicative body */
            bool applicative = false;
            if (l.Toks.Count > 2)
            {
                if (!Is(l.Toks[2], "("))
                    throw Die(l, l.Toks[2], "unexpected tokens after DEF name");
                applicative = true;
                int bd = 0;
                for (int k = 3; k < l.Toks.Count; k++)
                {
                    Token t = l.Toks[k];
                    if (Is(t, "[")) bd++;
                    else if (Is(t, "]")) bd--;
                    else if (bd == 0 && Is(t, "--")) { applicative = false; break; }
                    else if (bd == 0 && Is(t, ")")) break;
                }
            }

            if (applicative)
            {
                ParseApplicativeDef(name);
                continue;
            }

            prog.DefSigs[name] = new DefSig { Disp = l.Toks[1].Orig, File = l.File, Line = l.Toks[1].Line, Col = l.Toks[1].Col };
            i++;
            if (i >= lines.Count || lines[i].Indent == 0)
                throw Die(l, l.Toks[1], $"DEF {name} has an empty body (body must be indented)");
            prog.Defs[name] = ParseBlock(lines[i].Indent);
        }
    }

    void ParseTypeDecl()
    {
        Line l = lines[i];
        // A Type with no name is refused at the = that stands where the
        // name goes, before the = can be claimed as a name.
        if (l.Toks.Count > 1 && Is(l.Toks[1], "="))
            throw Die(l, l.Toks[1], "TYPE has no name");
        if (l.Toks.Count != 2 && !(l.Toks.Count > 3 && Is(l.Toks[2], "=")))
        {
            // A word after the name that is not = is the fault. A Type
            // with no name, or with nothing after its =, is the line's.
            const string shape = "expected TYPE NAME or TYPE NAME = VARIANT | ...";
            throw l.Toks.Count > 2 && !Is(l.Toks[2], "=") ? Die(l, l.Toks[2], shape) : Die(l, shape);
        }
        Token tn = l.Toks[1];
        string tname = ClaimName(l, tn, "Type");

        if (l.Toks.Count > 2 && Is(l.Toks[2], "="))
        {
            /* sum type: TYPE NAME = V1(F, ...) | V2(...) | V3
             * Each variant becomes its own constructor/pattern, and the
             * union keeps their names, for the checker's coverage test and
             * for an annotation that names the union. A bare variant has
             * zero fields. */
            var union = new UnionDef { Name = tname, Disp = tn.Orig, File = l.File, Line = tn.Line, Col = tn.Col };
            prog.Unions[tname] = union;
            int p = 3, nvars = 0;
            while (p < l.Toks.Count)
            {
                Token vt0 = l.Toks[p];
                if (vt0.IsStr || IsNum(vt0, out _) || IsPunct(vt0) || Is(vt0, "|"))
                    throw Die(l, vt0, $"expected variant name, got '{vt0.Text}'");
                // Each variant is its own constructor, so each claims a name
                // of its own — and each gets the file's namespace.
                string vn = ClaimName(l, vt0, "Type");
                var vt = new TypeDef { Name = vn, Disp = vt0.Orig, Union = tname, File = l.File, Line = vt0.Line, Col = vt0.Col };
                prog.Types.Add(vt);
                union.Variants.Add(vn);
                p++;
                if (p < l.Toks.Count && Is(l.Toks[p], "("))
                {
                    p++;
                    while (p < l.Toks.Count && !Is(l.Toks[p], ")"))
                    {
                        Token fn = l.Toks[p];
                        if (fn.IsStr || IsNum(fn, out _) || IsPunct(fn) || Is(fn, "AS"))
                            throw Die(l, fn, $"expected field name, got '{fn.Text}'");
                        if (vt.FieldIndex(fn.Text) >= 0)
                            throw Die(l, fn, $"duplicate field {fn.Text}");
                        vt.FDisp.Add(fn.Orig);
                        vt.Fields.Add(fn.Text);
                        vt.FieldTypes.Add(null);
                        prog.NoteAccessor(l.Qual, fn.Text);
                        p++;
                        if (p < l.Toks.Count && Is(l.Toks[p], "AS"))
                        {
                            p++;
                            vt.FieldTypes[^1] = OwnAnys(ReadType(l, ref p, false), vt.Fields[^1]);
                        }
                        AfterItem(l, ref p, ")");
                    }
                    if (p >= l.Toks.Count)
                        throw Die(l, vt0, "missing ) in variant");
                    p++;
                }
                nvars++;
                if (p < l.Toks.Count)
                {
                    if (!Is(l.Toks[p], "|"))
                        throw Die(l, l.Toks[p], "expected | between variants");
                    p++;
                    if (p >= l.Toks.Count)
                        throw Die(l, l.Toks[p - 1], "trailing | in sum type");
                }
            }
            if (nvars == 0)
                throw Die(l, "sum type needs at least one variant");
            i++;
            return;
        }

        var t = new TypeDef { Name = tname, Disp = tn.Orig, File = l.File, Line = tn.Line, Col = tn.Col };
        prog.Types.Add(t);
        i++;
        if (i >= lines.Count || lines[i].Indent == 0)
            throw Die(l, tn, $"TYPE {tname} has no fields (fields must be indented)");
        int find = lines[i].Indent;
        while (i < lines.Count && lines[i].Indent == find)
        {
            Line f = lines[i];
            Token fn = f.Toks[0];
            if (fn.IsStr || IsNum(fn, out _) || IsPunct(fn))
                throw Die(f, fn, $"expected field name, got '{fn.Text}'");
            if (t.FieldIndex(fn.Text) >= 0)
                throw Die(f, fn, $"duplicate field {fn.Text}");
            if (f.Toks.Count > 1 && !Is(f.Toks[1], "AS"))
                throw Die(f, f.Toks[1], "expected AS after field name");
            t.FDisp.Add(fn.Orig);
            t.Fields.Add(fn.Text);
            int fp = 2;
            t.FieldTypes.Add(f.Toks.Count > 1 ? OwnAnys(ReadType(f, ref fp, true), fn.Text) : null);
            prog.NoteAccessor(f.Qual, fn.Text);
            i++;
        }
        if (i < lines.Count && lines[i].Indent != 0)
            throw Die(lines[i], "unexpected indent");
    }
}
