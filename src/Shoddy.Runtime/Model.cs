// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

namespace Shoddy.Runtime;

// The shared object model, a 1:1 port of the C reference's data
// structures. Both back-ends (tree-walk interpreter now, CLR compiler in
// phase 2) consume this. Names are folded to uppercase everywhere; the
// as-declared spellings live in TypeDef.Disp/FDisp for display only.

public enum NType { Num, Str, Bool, Word, Quot, If, Take, List, Val, With, IsType, Bind, Pat }

/// <summary>A parsed quotation body: a list of nodes. Front-end only —
/// at runtime quotations are CLR closures (see Value.List/Body).</summary>
public sealed class Quot
{
    public readonly List<Node> Items = new();
    public int Len => Items.Count;
    public void Add(Node n) => Items.Add(n);
}

public sealed class Node
{
    public NType T;
    public double Num;          // Num
    public string? Str;         // Str literal, Word name
    public bool BVal;           // Bool
    public Quot? Q;             // Quot body, If then-branch, List elements
    public Quot? ElseQ;         // If else-branch
    public List<string> Names = new();   // Take, With field names
    public Value? Val;          // Val: a runtime value quoted into code
    public Pat? P;              // Pat: match pattern
    public int Line;
    public string? File;        // source file (lines are per-file) — the
                                // debugger's breakpoints need both
    public int? CallArgs;       // Word only: how many arguments the source
                                // wrote call-style, F(a, b) = 2. Null for a
                                // bare word or any desugared Word. The lint
                                // compares it against the callee's pops —
                                // the count is real arity evidence the
                                // stack machine otherwise erases.

    /// <summary>Where the token this node came from was written: its own
    /// physical line (Line is the logical line's first) and its column,
    /// counted from 1. Zero when the node has no token of its own — a
    /// word the parser made up — and a message then falls back to
    /// Line.</summary>
    public int PLine, Col;

    /// <summary>A Select Case's hidden binding carries what the checker
    /// needs to see whether its Cases cover every constructor.</summary>
    public SelectInfo? Select;

    // ---- what the type checker found, for code generation to read ----
    /// <summary>The type of the value this node leaves on top of the
    /// stack, written as an annotation would write it. Null when the node
    /// leaves nothing or the checker did not reach it.</summary>
    public string? TypeText;
    /// <summary>A field accessor word: the Type whose field it reads.</summary>
    public string? AccessorType;
    /// <summary>A builtin that takes a List or an array: LIST or ARRAY,
    /// whichever the argument is, or SEQ inside a Def over Seq Of Any t,
    /// where each call settles it.</summary>
    public string? SeqChoice;

    public Node(NType t, int line) { T = t; Line = line; }

    public static Node Word(string name, int line, string? file = null) =>
        new(NType.Word, line) { Str = name, File = file };
}

public enum VType { Num, Str, Bool, Quot, Rec, Arr, Scribbler, Bytes, Image }

public sealed class TypeDef
{
    public string Name = "";            // folded — used for matching
    public string? Disp;                // as-declared spelling, for display
    public readonly List<string> Fields = new();   // folded field names
    public readonly List<string> FDisp = new();    // as-declared field spellings
    /// <summary>Each field's annotation, or null where the field carries
    /// no As. A field with none is a type parameter of its Type.</summary>
    public readonly List<TypeExpr?> FieldTypes = new();
    /// <summary>The sum type this constructor belongs to, folded, or null
    /// for a record declared on its own.</summary>
    public string? Union;
    /// <summary>Where the declaration writes the name, for a message about
    /// the name. Null File for a Type the language or a machine declares.</summary>
    public string? File;
    public int Line, Col;

    public int FieldIndex(string f) => Fields.IndexOf(f);

    /// <summary>The field's annotation, or null.</summary>
    public TypeExpr? FieldType(int i) => i < FieldTypes.Count ? FieldTypes[i] : null;
}

/// <summary>A sum type: its name and its constructors, in declared order.
/// Each constructor is a TypeDef of its own whose Union names this.</summary>
public sealed class UnionDef
{
    public string Name = "";            // folded
    public string? Disp;
    public readonly List<string> Variants = new();   // the constructors' TypeDef names
    /// <summary>Where the declaration writes the name, as on TypeDef.</summary>
    public string? File;
    public int Line, Col;
}

/// <summary>A type annotation as written: a type name, `X Of T`, a type
/// variable `Any name`, a bare `Any`, or a stack effect `[ a b -- c ]`.
/// Names are read without regard to case. Parsed from source by the parser
/// and from a machine's manifest by <see cref="Parse"/>, and written back
/// by <see cref="Text"/>, which is the form a manifest carries. A manifest
/// and the builtin table write three things source cannot: `Any&lt; name`, a
/// variable limited to Number or String; `Any name Of T`, a variable
/// limited to List or array, applied to its item; and `--!` in a stack
/// effect that always ends in an error.</summary>
public sealed class TypeExpr
{
    /// <summary>A name, folded. A type variable's is the name after Any,
    /// and empty for a bare Any.</summary>
    public string Name = "";
    public string? Disp;
    public bool IsVar;
    /// <summary>A type variable limited to Number or String.</summary>
    public bool Ord;
    /// <summary>A stack effect that always ends in an error.</summary>
    public bool Div;
    /// <summary>The arguments of `X Of t`, or of `X Of ( t u )`, the form
    /// a manifest writes for a Type with more than one parameter.</summary>
    public List<TypeExpr>? Args;
    /// <summary>The first argument.</summary>
    public TypeExpr? Arg
    {
        get => Args is { Count: > 0 } ? Args[0] : null;
        set => Args = value == null ? null : new List<TypeExpr> { value };
    }
    /// <summary>Non-null for a stack effect: what it takes and what it
    /// leaves, bottom of the stack first.</summary>
    public List<TypeExpr>? Ins, Outs;
    public string? File;
    public int Line, Col;

    public bool IsEffect => Ins != null;

    public string Text()
    {
        if (Ins != null)
        {
            var sb = new System.Text.StringBuilder("[ ");
            foreach (TypeExpr t in Ins) sb.Append(t.Text()).Append(' ');
            sb.Append(Div ? "--!" : "--");
            foreach (TypeExpr t in Outs!) sb.Append(' ').Append(t.Text());
            return sb.Append(" ]").ToString();
        }
        string head = !IsVar ? Disp ?? Name
            : (Ord ? "Any<" : "Any") + (Name.Length == 0 ? "" : " " + (Disp ?? Name));
        if (Args == null || Args.Count == 0) return head;
        if (Args.Count == 1) return head + " Of " + Args[0].Text();
        return head + " Of ( " + string.Join(" ", Args.Select(a => a.Text())) + " )";
    }

    public override string ToString() => Text();

    /// <summary>Read the form <see cref="Text"/> writes. Words are
    /// separated by spaces, and so are the brackets.</summary>
    public static TypeExpr Parse(string text)
    {
        string[] toks = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int pos = 0;
        TypeExpr t = ParseOne(toks, ref pos);
        if (pos != toks.Length) throw new FormatException($"malformed type: {text}");
        return t;
    }

    static TypeExpr ParseOne(string[] toks, ref int pos)
    {
        if (pos >= toks.Length) throw new FormatException("type ends early");
        string tok = toks[pos++];
        if (tok == "[")
        {
            var t = new TypeExpr { Ins = new List<TypeExpr>(), Outs = new List<TypeExpr>() };
            List<TypeExpr> into = t.Ins;
            while (true)
            {
                if (pos >= toks.Length) throw new FormatException("missing ]");
                if (toks[pos] == "]") { pos++; break; }
                if (toks[pos] == "--" || toks[pos] == "--!")
                {
                    t.Div = toks[pos] == "--!";
                    pos++;
                    into = t.Outs;
                    continue;
                }
                into.Add(ParseOne(toks, ref pos));
            }
            return t;
        }
        TypeExpr n;
        if (IsAny(tok))
        {
            n = new TypeExpr { IsVar = true, Ord = tok.EndsWith('<') };
            if (pos < toks.Length && IsVarName(toks[pos]))
            {
                n.Disp = toks[pos];
                n.Name = toks[pos].ToUpperInvariant();
                pos++;
            }
        }
        else n = new TypeExpr { Name = tok.ToUpperInvariant(), Disp = tok };
        if (pos < toks.Length && string.Equals(toks[pos], "Of", StringComparison.OrdinalIgnoreCase))
        {
            pos++;
            if (pos < toks.Length && toks[pos] == "(")
            {
                pos++;
                n.Args = new List<TypeExpr>();
                while (true)
                {
                    if (pos >= toks.Length) throw new FormatException("missing )");
                    if (toks[pos] == ")") { pos++; break; }
                    n.Args.Add(ParseOne(toks, ref pos));
                }
            }
            else n.Arg = ParseOne(toks, ref pos);
        }
        return n;
    }

    static bool IsAny(string tok) =>
        string.Equals(tok, "Any", StringComparison.OrdinalIgnoreCase) || tok == "Any<";

    static bool IsVarName(string tok) =>
        tok is not ("[" or "]" or "(" or ")" or "--" or "--!") && !IsAny(tok) &&
        !string.Equals(tok, "Of", StringComparison.OrdinalIgnoreCase);

    /// <summary>Every type name the annotation mentions, folded.</summary>
    public IEnumerable<TypeExpr> Names()
    {
        if (Ins != null)
        {
            foreach (TypeExpr t in Ins) foreach (TypeExpr n in t.Names()) yield return n;
            foreach (TypeExpr t in Outs!) foreach (TypeExpr n in t.Names()) yield return n;
            yield break;
        }
        if (!IsVar) yield return this;
        if (Args != null) foreach (TypeExpr a in Args) foreach (TypeExpr n in a.Names()) yield return n;
    }
}

/// <summary>A Def's header as written: each parameter with its
/// annotation, if any, and the return annotation, if any. A postfix Def
/// has no parameters and no annotations.</summary>
public sealed class DefSig
{
    public readonly List<string> Params = new();
    public readonly List<TypeExpr?> ParamTypes = new();
    public TypeExpr? Return;
    public bool Applicative;
    /// <summary>The Def's name as written, for a message.</summary>
    public string? Disp;
    public string? File;
    public int Line, Col;
}

/// <summary>One Select Case, as the checker needs it: where it is
/// written, whether it has a Case Else, and each Case's pattern — null
/// for a value Case — with whether a Where guards it.</summary>
public sealed class SelectInfo
{
    public string? File;
    public int Line, Col;
    public bool HasElse;
    public readonly List<(Pat? Pattern, bool Guarded)> Cases = new();
}

public sealed class Value
{
    public VType T;
    public double Num;
    public bool B;
    public TypeDef? RType;      // Rec: which TYPE this record is
    public Value[]? Elems;      // Rec field values / Arr elements
    public ScribblerHandle? Scribbler;  // Scribbler: opaque mutable reference
    public Blob? Bytes;         // Bytes: a row of bytes that never changes
    public Pixmap? Image;       // Image: a rectangle of pixels that never changes

    // A string is flat text, or a rope: the two operands of an `&` that
    // nobody has read yet, and their total length. Reading Str flattens
    // the rope in one pass, keeps the text and drops the operands, so a
    // string built by any number of `&` is copied once, when first read,
    // and never again. Below RopeThreshold characters `&` concatenates at
    // once, so short strings never carry a tree.
    string? str;
    Rope? rope;
    // The number of code points, worked out once (Text.Count) and kept.
    // -1 until first asked. It equals StrLength exactly when the text
    // holds no character above U+FFFF.
    int cpLen = -1;

    public const int RopeThreshold = 64;

    /// <summary>The longest string the runtime can hold, in UTF-16 units.
    /// An &amp; past it stops the program.</summary>
    public const int MaxStrLength = 0x3FFFFFDF;

    /// <summary>The text. On a rope the first read flattens it; every
    /// later read is the stored string.</summary>
    public string? Str
    {
        get
        {
            string? s = str;
            if (s != null) return s;
            Rope? r = rope;
            if (r == null) return str;    // flattened by another thread between the two reads
            s = r.Flatten();
            cpLen = r.CpLength;
            str = s;                      // the text first, then the operands go, so a
            rope = null;                  // reader that sees no rope sees the text
            return s;
        }
    }

    /// <summary>How long the text is, without flattening a rope.</summary>
    public int StrLength => str?.Length ?? rope!.Length;

    /// <summary>How many characters (code points) the text holds, without
    /// flattening a rope.</summary>
    public int CpLength
    {
        get
        {
            if (cpLen >= 0) return cpLen;
            Rope? r = rope;
            if (r != null) return r.CpLength;
            return cpLen = Text.Count(str!);
        }
    }

    internal string? FlatText => str;
    internal Rope? Pending => rope;

    // Quotations are CLR closures: a body Action (null = push each item),
    // a chain of cells for sequence ops and printing, and an identity
    // object — the literal site, or the head cell — which plays the role
    // the parse-time Quot pointer played in the C. `=` compares identities
    // for code and cells, pairwise, for data (Engine.EqualValues).
    public Cell? List;
    public Action? Body;
    public object? CId;

    public static Value OfNum(double d) => new() { T = VType.Num, Num = d };
    public static Value OfStr(string s) => new() { T = VType.Str, str = s };
    /// <summary>a &amp; b, unread: one node over the two operands, nothing copied.</summary>
    public static Value OfRope(Value a, Value b) => new() { T = VType.Str, rope = new Rope(a, b) };
    public static Value OfBool(bool b) => new() { T = VType.Bool, B = b };
    public static Value OfCQuot(object id, Cell list, Action? body = null) =>
        new() { T = VType.Quot, CId = id, List = list, Body = body };
    /// <summary>A quotation literal's items, as the weave hands them over.</summary>
    public static Value OfCQuot(object id, QItem[] items, Action? body = null) =>
        OfCQuot(id, Cell.FromItems(items), body);
    /// <summary>A list of data. Its head cell is its identity, so a list
    /// and its own Rest are different lists and two Rests of one list are
    /// the same list. Each cell is made with its own list value, so this
    /// allocates nothing.</summary>
    public static Value OfList(Cell list) => list.AsList;
    public static Value OfRec(TypeDef t, Value[] fields) => new() { T = VType.Rec, RType = t, Elems = fields };
    public static Value OfArr(Value[] elems) => new() { T = VType.Arr, Elems = elems };
    public static Value OfScribbler(ScribblerHandle h) => new() { T = VType.Scribbler, Scribbler = h };
    public static Value OfBytes(Blob b) => new() { T = VType.Bytes, Bytes = b };
    public static Value OfImage(Pixmap p) => new() { T = VType.Image, Image = p };

    public static string TypeName(VType t) => t switch
    {
        VType.Num => "NUMBER",
        VType.Str => "STRING",
        VType.Bool => "BOOLEAN",
        VType.Quot => "QUOTATION",
        VType.Rec => "RECORD",
        VType.Arr => "ARRAY",
        VType.Scribbler => "SCRIBBLER",
        VType.Bytes => "BYTES",
        VType.Image => "IMAGE",
        _ => "?",
    };
}

/// <summary>One item of a compiled (woven) quotation: either a plain
/// value (pushed when run, printed as its repr) or a code item (a closure
/// to execute, printed as its source word). Mirrors the interpreter's
/// Node items at the level sequence ops and printing observe.</summary>
public sealed class QItem
{
    public readonly Value? Lit;     // value item
    public readonly Action? Act;    // code item
    public readonly string? Disp;   // code item's printed form

    QItem(Value? lit, Action? act, string? disp) { Lit = lit; Act = act; Disp = disp; }

    public static QItem OfValue(Value v) => new(v, null, null);
    public static QItem OfCode(Action act, string disp) => new(null, act, disp);
}

/// <summary>One cell of a list: a head, a tail, and the length from here.
/// A Shoddy list is a chain of these, as in F#, so First, Rest, Prepend,
/// Length and IsEmpty are O(1) and a tail is shared, never copied. The
/// empty list is the one shared <see cref="Empty"/>.
///
/// Nth is served by an index built on the first call: every cell from the
/// head that asked, in order, stored on each of those cells with its own
/// place in it. Lists are immutable, so the index never goes stale, and a
/// Rest of an indexed list already carries it. A list nobody indexes pays
/// nothing. Prepend onto an indexed list makes a head with no index; the
/// next Nth on it walks again, which is the one shape that stays O(n) per
/// step, as it is in every immutable structure.</summary>
public sealed class Cell
{
    public static readonly Cell Empty = new();

    public readonly QItem? Head;        // null only on Empty
    public readonly Cell? Tail;         // null only on Empty
    public readonly int Length;
    /// <summary>Does this head, or any after it, hold a code item? `=`
    /// reads it once to decide identity-or-structure in O(1).</summary>
    public readonly bool AnyCode;
    /// <summary>The list that starts at this cell, as a value. It is made
    /// with the cell, so Rest, Drop and a pattern's tail hand back a cell
    /// that already exists and allocate nothing.</summary>
    public readonly Value AsList;

    // The index: one object holding the array and this cell's place in
    // it, so a reader on another thread (a machine constant is shared)
    // never sees an array from one build with an offset from another.
    Spine? spine;
    sealed class Spine
    {
        public readonly Cell[] Cells;
        public readonly int At;
        public Spine(Cell[] cells, int at) { Cells = cells; At = at; }
    }

    Cell() { AsList = new Value { T = VType.Quot, CId = this, List = this }; }

    public Cell(QItem head, Cell tail)
    {
        AsList = new Value { T = VType.Quot, CId = this, List = this };
        Head = head;
        Tail = tail;
        Length = tail.Length + 1;
        AnyCode = head.Lit == null || tail.AnyCode;
    }

    public bool IsEmpty => Length == 0;

    /// <summary>The cell k places along (0-based, k below Length).</summary>
    public Cell At(int k)
    {
        Spine ix = spine ?? Index();
        return ix.Cells[ix.At + k];
    }

    Spine Index()
    {
        var cells = new Cell[Length];
        int i = 0;
        for (Cell c = this; c.Length > 0; c = c.Tail!)
        {
            cells[i] = c;
            c.spine = new Spine(cells, i);
            i++;
        }
        return spine!;
    }

    /// <summary>The items from here, in order.</summary>
    public IEnumerable<QItem> Items()
    {
        for (Cell c = this; c.Length > 0; c = c.Tail!) yield return c.Head!;
    }

    public static Cell FromValues(IReadOnlyList<Value> vals)
    {
        Cell c = Empty;
        for (int k = vals.Count - 1; k >= 0; k--) c = new Cell(QItem.OfValue(vals[k]), c);
        return c;
    }

    public static Cell FromItems(IReadOnlyList<QItem> items)
    {
        Cell c = Empty;
        for (int k = items.Count - 1; k >= 0; k--) c = new Cell(items[k], c);
        return c;
    }

    /// <summary>The same items, back to front: one walk, prepending.</summary>
    public Cell Reverse()
    {
        Cell r = Empty;
        for (Cell c = this; c.Length > 0; c = c.Tail!) r = new Cell(c.Head!, r);
        return r;
    }

    /// <summary>a's items in front of b: a is rebuilt, b is shared.</summary>
    public static Cell Concat(Cell a, Cell b)
    {
        if (a.Length == 0) return b;
        if (b.Length == 0) return a;
        var buf = new QItem[a.Length];
        int i = 0;
        for (Cell c = a; c.Length > 0; c = c.Tail!) buf[i++] = c.Head!;
        Cell r = b;
        for (int k = buf.Length - 1; k >= 0; k--) r = new Cell(buf[k], r);
        return r;
    }

    /// <summary>This list with the k-th (0-based) item replaced: the first
    /// k cells rebuilt, everything after shared.</summary>
    public Cell SetAt(int k, QItem it)
    {
        var buf = new QItem[k];
        Cell c = this;
        for (int i = 0; i < k; i++) { buf[i] = c.Head!; c = c.Tail!; }
        Cell r = new(it, c.Tail!);
        for (int i = k - 1; i >= 0; i--) r = new Cell(buf[i], r);
        return r;
    }

    /// <summary>This list without its k-th (0-based) item: the first k
    /// cells rebuilt, everything after shared.</summary>
    public Cell RemoveAt(int k)
    {
        var buf = new QItem[k];
        Cell c = this;
        for (int i = 0; i < k; i++) { buf[i] = c.Head!; c = c.Tail!; }
        Cell r = c.Tail!;
        for (int i = k - 1; i >= 0; i--) r = new Cell(buf[i], r);
        return r;
    }

    /// <summary>The list after its first n items; Empty past the end.</summary>
    public Cell Drop(int n)
    {
        Cell c = this;
        while (n > 0 && c.Length > 0) { c = c.Tail!; n--; }
        return c;
    }

    /// <summary>The first n items; the whole list, shared, when n reaches
    /// its length.</summary>
    public Cell Take(int n)
    {
        if (n <= 0) return Empty;
        if (n >= Length) return this;
        var buf = new QItem[n];
        Cell c = this;
        for (int i = 0; i < n; i++) { buf[i] = c.Head!; c = c.Tail!; }
        return FromItems(buf);
    }
}

/// <summary>An unread `&`: its two operands and their total length. The
/// text is built once, by <see cref="Flatten"/>, when a Value first
/// reads it.</summary>
public sealed class Rope
{
    public readonly Value Left;
    public readonly Value Right;
    public readonly int Length;
    /// <summary>The code points of both operands. No string holds a lone
    /// surrogate, so the count of a join is the sum of the counts.</summary>
    public readonly int CpLength;

    public Rope(Value left, Value right)
    {
        Left = left;
        Right = right;
        Length = left.StrLength + right.StrLength;
        CpLength = left.CpLength + right.CpLength;
    }

    /// <summary>One pass, left to right, into a string of the known
    /// length. Iterative on purpose: a fold that appends a million pieces
    /// leaves a tree a million deep down its left side, and a recursive
    /// walk would die on it.</summary>
    public string Flatten() => string.Create(Length, this, static (span, root) =>
    {
        var todo = new Stack<Value>();
        todo.Push(root.Right);
        todo.Push(root.Left);
        int at = 0;
        while (todo.Count > 0)
        {
            Value v = todo.Pop();
            Rope? r = v.Pending;              // operands before text: see Value.Str
            string? s = v.FlatText;
            if (s != null)
            {
                s.AsSpan().CopyTo(span[at..]);
                at += s.Length;
            }
            else
            {
                todo.Push(r!.Right);
                todo.Push(r.Left);
            }
        }
    });
}

/// <summary>A match pattern: a plain binder name; a constructor pattern
/// with sub-patterns for each field (which may nest); or one of the two
/// list patterns, <c>Empty</c> and <c>Prepend(head, tail)</c>, which read
/// as the words that build a list exactly as a record pattern reads as
/// its constructor.</summary>
public sealed class Pat
{
    public string? Type;        // null for a plain binder or a list pattern
    public string? Name;        // binder name when Type is null and List is false
    /// <summary>A list pattern: Empty when Subs is empty, Prepend(head,
    /// tail) when it holds two.</summary>
    public bool List;
    public readonly List<Pat> Subs = new();
}

/// <summary>A def or type exported by a precompiled machine: the parse-
/// time shape plus the C# expression the weave emits to reach it.</summary>
public sealed record ExternalType(TypeDef Shape, string FieldRef);

/// <summary>The types the language itself declares: absence, and failure
/// with a reason. Every program has them with no Include, because a
/// replacement for NULL you have to import is not a replacement for NULL.
///
/// THESE ARE THE ONE SHARED INSTANCE. Record equality is
/// ReferenceEquals(a.RType, b.RType) and a Case pattern resolves to a
/// TypeDef, so if each assembly minted its own SOME then a Some returned
/// by a machine would not match a Case Some in the mill that called it —
/// silently, and only at runtime. Every weave reaches these four fields
/// instead of emitting a copy, exactly as it reaches a machine's exported
/// type through its manifest.
///
/// NO ACCESSOR WORDS ARE GENERATED FOR THEM. A field accessor on a sum
/// type is partial: Value(None()) compiles and dies in Engine.Field with
/// "None has no field Value", which is the very hole Option exists to
/// close. Pattern binders are positional and named at the match site, so
/// Case Some(x) already hands over the value and the accessor would add
/// only a way to skip the match. Parser.ParseTypeDecl calls NoteAccessor
/// per field; predeclaring simply does not.</summary>
public static class Prelude
{
    static TypeDef Make(string disp, params string[] fdisp)
    {
        var t = new TypeDef { Name = disp.ToUpperInvariant(), Disp = disp };
        foreach (string f in fdisp)
        {
            t.Fields.Add(f.ToUpperInvariant());
            t.FDisp.Add(f);
        }
        return t;
    }

    /// <summary>Option = Some(Value) | None.</summary>
    public static readonly TypeDef Some = Make("Some", "Value");
    public static readonly TypeDef None = Make("None");

    /// <summary>Result = Ok(Value) | Err(Why, At). At is 0 when there is no
    /// position, which already reads as "absent" in a tree where IndexOf
    /// returns 0 for not-found. Both fields are free because no accessor
    /// word is generated — otherwise At would collide with scribbler's
    /// event timestamp and Why with every parser's Case binder.</summary>
    public static readonly TypeDef Ok = Make("Ok", "Value");
    public static readonly TypeDef Err = Make("Err", "Why", "At");

    /// <summary>What InputLine returns: whether the read met the end of
    /// the stream, and the line read. A blank line is InEnded False with
    /// an empty InText; the end of the stream is InEnded True with an
    /// empty InText. Unlike the four above, its fields ARE words: a record
    /// with one shape has no partial accessor to hide. Being words, the
    /// names collide with none a program or machine uses.</summary>
    public static readonly TypeDef InputText = Make("InputText", "InEnded", "InText");

    /// <summary>What ScribblerPoll and ScribblerWait return: one event as
    /// the window reported it. EvKind 0 means the queue was empty, and
    /// every other field is then 0 or empty. scribbler.shoddy's
    /// DecodeEvent turns it into the ScribblerEvent sum type, whose fields
    /// keep the short names (X, Y, Button, Key, Mods, At); the Ev prefix
    /// keeps these clear of them and of every other word.</summary>
    public static readonly TypeDef ScribblerRaw =
        Make("ScribblerRaw", "EvKind", "EvX", "EvY", "EvButton", "EvKey", "EvChar", "EvMods", "EvAt");

    public static readonly TypeDef[] All = { Some, None, Ok, Err, InputText, ScribblerRaw };

    /// <summary>The two records whose fields are words. The sum types'
    /// fields are reached only by Select Case.</summary>
    public static readonly TypeDef[] Records = { InputText, ScribblerRaw };

    /// <summary>The language's sum types, by name, with their
    /// constructors.</summary>
    public static readonly (string Name, string Disp, TypeDef[] Variants)[] Unions =
    {
        ("OPTION", "Option", new[] { Some, None }),
        ("RESULT", "Result", new[] { Ok, Err }),
    };

    /// <summary>Whether <paramref name="name"/>, folded, is one of the
    /// language's own Types or constructors, its two sum types
    /// included.</summary>
    public static bool IsOwnName(string name) =>
        All.Any(t => t.Name == name) || Unions.Any(u => u.Name == name);

    static Prelude()
    {
        static TypeExpr N(string s) => TypeExpr.Parse(s);
        Some.FieldTypes.Add(N("Any t"));
        Ok.FieldTypes.Add(N("Any t"));
        Err.FieldTypes.Add(N("String"));
        Err.FieldTypes.Add(N("Number"));
        Some.Union = None.Union = "OPTION";
        Ok.Union = Err.Union = "RESULT";
        InputText.FieldTypes.Add(N("Boolean"));
        InputText.FieldTypes.Add(N("String"));
        foreach (string f in new[] { "Number", "Number", "Number", "Number", "Number", "String", "Number", "Number" })
            ScribblerRaw.FieldTypes.Add(N(f));
    }

    /// <summary>The C# expression a weave emits to reach each one — the
    /// same role a machine manifest's FieldRef plays.</summary>
    public static string? FieldRefFor(string name) => name switch
    {
        "SOME" => "Shoddy.Runtime.Prelude.Some",
        "NONE" => "Shoddy.Runtime.Prelude.None",
        "OK" => "Shoddy.Runtime.Prelude.Ok",
        "ERR" => "Shoddy.Runtime.Prelude.Err",
        "INPUTTEXT" => "Shoddy.Runtime.Prelude.InputText",
        "SCRIBBLERRAW" => "Shoddy.Runtime.Prelude.ScribblerRaw",
        _ => null,
    };

    public static bool Declares(string name) => FieldRefFor(name) != null;

    /// <summary>A constructor of the language's sum types, whose fields
    /// are no words.</summary>
    public static bool HidesFields(string name) => name is "SOME" or "NONE" or "OK" or "ERR";
}

/// <summary>Where a top-level name was declared. Kind reads as a noun
/// phrase in the duplicate message: "Def", "Type", "Let".</summary>
public readonly record struct DeclSite(string Kind, string? File, int Line);

/// <summary>A parsed program: what the front-end hands to a back-end.
/// The External* maps carry the surface of referenced machine DLLs when
/// weaving; they are empty when interpreting (which always splices).</summary>
public sealed class ShoddyProgram
{
    public readonly List<TypeDef> Types = new();
    public readonly Dictionary<string, Quot> Defs = new();   // keys folded
    public Quot? InitQuot;      // top-level Lets, run once before Main

    /// <summary>The file the program was built from, as its nodes name it.
    /// A stop in any other file names that file. Null when the main file
    /// holds nothing but Includes.</summary>
    public string? MainFile;

    /// <summary>Each Def's header as written, keyed as Defs is.</summary>
    public readonly Dictionary<string, DefSig> DefSigs = new();

    /// <summary>The sum types, keyed by their declared (namespaced) name.</summary>
    public readonly Dictionary<string, UnionDef> Unions = new();

    /// <summary>Annotations the parser could not read, as file, line,
    /// column and text. The checker reports them; the parser goes on, and
    /// the annotation counts as absent.</summary>
    public readonly List<(string? File, int Line, int Col, string Text)> AnnotationErrors = new();

    /// <summary>The type of each word of each compiled machine the program
    /// reaches, as its manifest gives it, keyed as ExternalDefs is. A word
    /// absent here comes from a machine whose manifest carries no types.</summary>
    public readonly Dictionary<string, string> ExternalDefTypes = new();

    /// <summary>Every Type of every machine the program reaches, by the
    /// name its machine declared it under, whether or not the program
    /// included that machine: a machine word may answer a Type from a
    /// machine behind it, and the checker has to know its shape.</summary>
    public readonly Dictionary<string, TypeDef> KnownShapes = new();
    public readonly Dictionary<string, UnionDef> KnownUnions = new();

    /// <summary>The sum types of the machines the program included, by
    /// the name the program writes them under, as ExternalTypes holds
    /// their constructors: what an annotation may name.</summary>
    public readonly Dictionary<string, UnionDef> ExternalUnions = new();

    /// <summary>Machines included whose manifest carries no types, by
    /// source name. The checker refuses a program that includes one.</summary>
    public readonly List<string> UntypedMachines = new();

    /// <summary>Set once the type checker has run over this program.</summary>
    public bool Checked;

    /// <summary>What the checker found: each of the program's own Defs
    /// with its type, in the form a manifest carries. A Def the checker
    /// could not type is absent.</summary>
    public readonly Dictionary<string, string> DefTypes = new();

    /// <summary>Each of the program's own Types with its fields'
    /// annotations in the form a manifest carries, every Type name in them
    /// written as the Type was declared; empty for a field with none.</summary>
    public readonly Dictionary<string, string[]> FieldTypeTexts = new();

    public readonly Dictionary<string, string> ExternalDefs = new();      // name -> call target
    public readonly Dictionary<string, ExternalType> ExternalTypes = new();

    /// <summary>Machine word -> its declared stack effect (pops, pushes),
    /// for the words whose manifest carries one. The linter checks call
    /// sites against these; words absent here are skipped, not guessed.</summary>
    public readonly Dictionary<string, (int Pops, int Pushes)> ExternalEffects = new();

    /// <summary>Where each top-level name was declared, for the duplicate
    /// diagnostic. Include splices every file into one line list, so a
    /// collision usually spans two files and the second one alone does not
    /// tell you what you collided with.</summary>
    public readonly Dictionary<string, DeclSite> Sites = new();

    /// <summary>Source file -> the namespace it was included under. Word
    /// nodes carry their file, so this is how resolution recovers which
    /// namespace a use site is written in without threading the qualifier
    /// through every Node.</summary>
    public readonly Dictionary<string, string?> FileQual = new();

    /// <summary>Unqualified name -> every qualified name declared under it.
    /// A bare word resolves while this holds exactly one entry; more than
    /// one is the ambiguity that forces an explicit IN.</summary>
    public readonly Dictionary<string, List<string>> ByBare = new();

    /// <summary>A name that exists in a machine the program did not
    /// include, mapped to the advice for reaching it: the source file that
    /// declares it, and the machine that dragged it in. A machine exports
    /// what it declares, so its own includes are not nameable by whoever
    /// includes it — this is what lets the refusal say which Include to
    /// add instead of only that the word is unknown.</summary>
    public readonly Dictionary<string, (string Declares, string? Via)> Unseeded = new();

    /// <summary>Accessor word -> the field it reads. A type declared in a
    /// file included AS Q is read with QSHORT, not SHORT, so field names
    /// stop being words the whole program can see.
    ///
    /// Only the *word* is namespaced. The field's identity inside the
    /// record is untouched, because WITH names fields directly rather than
    /// resolving them as words — `With(g, Dflag = 3)` keeps working with no
    /// namespace on Dflag, and the runtime still dispatches on the record's
    /// own type.</summary>
    public readonly Dictionary<string, string> Accessors = new();

    public void NoteAccessor(string? qual, string field)
    {
        string word = Qualify(qual, field);
        Accessors.TryAdd(word, field);
        NoteBare(field, word);
    }

    /// <summary>A namespace is pasted straight onto the name, so a file
    /// included AS MSG declaring CAVENEARBY yields MSGCAVENEARBY — the same
    /// name a hand-written prefix would have produced.</summary>
    public static string Qualify(string? qual, string name) =>
        qual == null ? name : qual + name;

    public void NoteBare(string bare, string full)
    {
        if (bare == full) return;
        if (!ByBare.TryGetValue(bare, out List<string>? l))
            ByBare[bare] = l = new List<string>();
        if (!l.Contains(full)) l.Add(full);
    }

    /// <summary>The namespace a word written in <paramref name="file"/> is
    /// spelled in, or null at the top level.</summary>
    public string? QualOf(string? file) =>
        file != null && FileQual.TryGetValue(file, out string? q) ? q : null;

    /// <summary>What a bare word written in <paramref name="file"/> names,
    /// as actually declared — or the word itself when nothing claims it
    /// (builtins and field accessors are resolved further down the chain).
    ///
    /// Qualification is not required at the use site. A bare word resolves
    /// while its meaning is unambiguous, and only a genuine collision
    /// between two namespaces forces an explicit IN. The order is:
    ///
    ///   1. the writer's own namespace  — a file's own names come first, so
    ///      qualifying two files that share a helper name breaks neither
    ///   2. an exact declaration        — what is literally written wins
    ///   3. a unique namespaced name    — the convenience case
    ///   4. ambiguous                   — reported by <see cref="Ambiguity"/>
    /// </summary>
    public string ResolveName(string name, string? file)
    {
        string? q = QualOf(file);
        if (q != null)
        {
            string own = q + name;
            if (Declares(own)) return own;
        }
        if (Declares(name)) return name;
        if (ByBare.TryGetValue(name, out List<string>? cands) && cands.Count == 1)
            return cands[0];
        return name;
    }

    /// <summary>The candidates when a bare word names more than one thing,
    /// or null when it does not. Checked before falling through to builtins
    /// so that an ambiguity is never silently resolved as something else.</summary>
    public List<string>? Ambiguity(string name, string? file)
    {
        string? q = QualOf(file);
        if (q != null && Declares(q + name)) return null;
        if (Declares(name)) return null;
        return ByBare.TryGetValue(name, out List<string>? c) && c.Count > 1 ? c : null;
    }

    /// <summary>The message for a bare word two or more namespaces declare:
    /// the word is unknown as written, and the text names each namespace
    /// and the IN that would choose it, as
    /// <c>unknown word: THING. It is declared in namespaces A and B. Write
    /// THING In A or THING In B</c>.</summary>
    public static string AmbiguityText(string written, List<string> cands)
    {
        var ns = new List<string>();
        foreach (string c in cands)
            ns.Add(c.Length > written.Length && c.EndsWith(written, StringComparison.Ordinal)
                ? c[..^written.Length] : c);
        string names = ns.Count == 1 ? ns[0]
            : string.Join(", ", ns.GetRange(0, ns.Count - 1)) + " and " + ns[^1];
        var choices = new List<string>();
        foreach (string q in ns) choices.Add($"{written} In {q}");
        return $"unknown word: {written}. It is declared in namespaces {names}. " +
               $"Write {string.Join(" or ", choices)}";
    }

    public bool Declares(string name) =>
        HasDef(name) || FindType(name) != null || Sites.ContainsKey(name) ||
        Accessors.ContainsKey(name);

    public void RecordSite(string name, string kind, string? file, int line) =>
        Sites[name] = new DeclSite(kind, file, line);

    /// <summary>Seed the language's own types, before a line of source is
    /// read. They go into Types like any other declaration, so patterns and
    /// constructors resolve normally — but no NoteAccessor call is made, so
    /// Value/Why/At never become words (see Prelude).
    ///
    /// A Site IS recorded, with a null file, so that a program declaring its
    /// own `Type Option = Some(v) | None` collides in ClaimName and is told
    /// so, rather than silently shadowing the language's.</summary>
    public void Predeclare()
    {
        foreach (TypeDef t in Prelude.All)
        {
            if (FindType(t.Name) != null) continue;
            Types.Add(t);
            RecordSite(t.Name, "Type", null, 0);
            if (!Prelude.HidesFields(t.Name))
                foreach (string f in t.Fields) NoteAccessor(null, f);
        }
        foreach ((string name, string disp, TypeDef[] variants) in Prelude.Unions)
        {
            if (Unions.ContainsKey(name)) continue;
            var u = new UnionDef { Name = name, Disp = disp };
            foreach (TypeDef v in variants) u.Variants.Add(v.Name);
            Unions[name] = u;
            RecordSite(name, "Type", null, 0);
        }
    }

    /// <summary>"Def 'HINTS' (cave-tables.shoddy:14)", or a bare kind when
    /// the name came from a machine DLL and has no source line.</summary>
    public string DescribeSite(string name)
    {
        if (!Sites.TryGetValue(name, out DeclSite s))
            return ExternalDefs.ContainsKey(name) || ExternalTypes.ContainsKey(name)
                ? "a machine" : "an earlier declaration";
        string where = s.File == null ? "" : $" ({Path.GetFileName(s.File)}:{s.Line})";
        return $"{s.Kind}{where}";
    }

    public TypeDef? FindType(string name)
    {
        foreach (TypeDef t in Types)
            if (t.Name == name) return t;
        return ExternalTypes.GetValueOrDefault(name)?.Shape;
    }

    public Quot? FindDef(string name) => Defs.GetValueOrDefault(name);

    public bool HasDef(string name) =>
        Defs.ContainsKey(name) || ExternalDefs.ContainsKey(name);

    /// <summary>Does some declared type have this field, so a bare word
    /// should compile to an accessor? This is the fallback that makes a
    /// field name a word without NoteAccessor ever being called — which is
    /// why suppressing the Prelude's accessors has to happen HERE and not
    /// only at declaration. Some(Value) must not make Value a word:
    /// Value(None()) would compile and die at runtime with "None has no
    /// field Value", reopening the hole Option closes. Select Case is the
    /// only way into the language's own types.</summary>
    public bool AnyTypeHasField(string f)
    {
        foreach (TypeDef t in Types)
            if (!Prelude.HidesFields(t.Name) && t.FieldIndex(f) >= 0) return true;
        foreach (ExternalType t in ExternalTypes.Values)
            if (t.Shape.FieldIndex(f) >= 0) return true;
        return false;
    }
}
