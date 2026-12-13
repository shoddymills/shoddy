// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Text.RegularExpressions;
using Shoddy.Devil;
using Shoddy.Runtime;

namespace Shoddy.Compiler;

/// <summary>One checker message: where it is, and what it says. Printed as
/// <c>file:line:column: error: text</c>.</summary>
public sealed record TypeMessage(string? File, int Line, int Col, string Text)
{
    public override string ToString() => $"{File ?? "?"}:{Line}:{Col}: error: {Text}";
}

/// <summary>
/// The type checker: a pass after the parser and before the linter and
/// code generation. It infers a type for every Def, value and field access
/// by running the parser's postfix word list as a stack of types instead of
/// values, unifying as it goes (Hindley–Milner, one Def at a time, each Def
/// generalized once typed so it can be used at many types).
///
/// <para>A Def is checked with its strongly connected component, after
/// every Def and top-level Let it depends on. A recursive Def is checked
/// against a placeholder of the arity the linter's stack simulation gives
/// it. The first message inside a Def ends the check of that Def, so one
/// mistake gives one message rather than a cascade.</para>
///
/// <para>What it records on the program for code generation to read: the
/// type each node leaves (<see cref="Node.TypeText"/>), the Type behind
/// each accessor (<see cref="Node.AccessorType"/>), the List or array choice
/// at each list-or-array builtin (<see cref="Node.SeqChoice"/>), and each
/// Def's type (<see cref="ShoddyProgram.DefTypes"/>), which a machine's
/// manifest carries.</para>
/// </summary>
public static class TypeChecker
{
    /// <summary>Check a program. <paramref name="mainFile"/> places the
    /// messages that belong to no line, such as a machine with no types.</summary>
    public static List<TypeMessage> Check(ShoddyProgram prog, string? mainFile = null)
    {
        var c = new Checker(prog, mainFile);
        c.Run();
        prog.Checked = true;
        return c.Messages
            .Distinct()
            .OrderBy(m => m.File ?? "", StringComparer.Ordinal)
            .ThenBy(m => m.Line).ThenBy(m => m.Col)
            .ToList();
    }

    /// <summary>The build's gate: check the program and, on any message,
    /// print every one to stderr and refuse. Nothing is built from a
    /// program the checker refuses; stdout stays the program's.</summary>
    public static void Gate(ShoddyProgram prog, string? mainFile)
    {
        List<TypeMessage> ms = Check(prog, mainFile);
        if (ms.Count == 0) return;
        foreach (TypeMessage m in ms) Console.Error.WriteLine(m);
        throw new ShoddyError(0, $"{ms.Count} type error{(ms.Count == 1 ? "" : "s")}: nothing was built");
    }

    /// <summary>Defs the checker gave no type, and why, for the library
    /// survey: a Def left untyped with no message means the checker met
    /// something it does not model.</summary>
    public static List<(string Def, string Why)> Untyped(ShoddyProgram prog, string? mainFile = null)
    {
        var c = new Checker(prog, mainFile);
        c.Run();
        return c.Silent;
    }

    /// <summary>The builtins whose type no single signature states: each
    /// runs a quotation whose effect decides what it does to the stack.</summary>
    public static readonly HashSet<string> Special = new() { "CALL", "IFTE", "TIMES", "EACH" };

    /// <summary>The builtins that take a List or an array: the checker
    /// records at each call which one it is.</summary>
    public static readonly HashSet<string> ListOrArray = new()
    {
        "MAP", "FILTER", "FOLD", "EACH", "LENGTH", "ISEMPTY", "FIRST", "NTH", "SETNTH",
        "REVERSE", "CONCAT", "SORT", "ZIPWITH", "TOARRAY", "TOLIST", "JOIN", "FROMCODES",
        "BYTESOF", "BYTESPICK", "IMAGECOLORED", "SCRIBBLERINDEXED",
    };

    /// <summary>The type of every builtin but <see cref="Special"/>, as a
    /// stack effect, bottom of the stack first. A lower-case name is a type
    /// variable; one named ord… is a Number or a String; a lower-case name
    /// before Of is a List or an array (Seq), each call settling which. A
    /// test holds this table to <see cref="Engine.BuiltinWords"/>.</summary>
    public static readonly Dictionary<string, string> Builtins = BuildTable();

    static Dictionary<string, string> BuildTable()
    {
        var t = new Dictionary<string, string>();
        void Set(string effect, params string[] words) { foreach (string w in words) t[w] = effect; }

        Set("[ a -- a a ]", "DUP");
        Set("[ a -- ]", "DROP", "PRINT", "WRITE");
        Set("[ a b -- b a ]", "SWAP");
        Set("[ a b -- a b a ]", "OVER");
        Set("[ a b c -- b c a ]", "ROT");
        Set("[ a b -- b ]", "NIP");
        Set("[ a b -- b a b ]", "TUCK");
        Set("[ -- Number ]", "DEPTH", "PI", "RND", "TICKS");
        Set("[ Number Number -- Number ]", "+", "-", "*", "/", "MOD", "WRAP", "MIN", "MAX", "^",
            "ATN2", "GAMMAP", "BITAND", "BITOR", "BITXOR");
        Set("[ Number Number Number -- Number ]", "BETAI", "COLOR");
        Set("[ Number Number Number Number -- Number ]", "COLORA");
        Set("[ Number -- Number ]", "NEGATE", "ABS", "SGN", "SQR", "FLOOR", "CEIL", "ROUND", "FIX",
            "SIN", "COS", "TAN", "ATN", "ASIN", "ACOS", "TANH", "EXP", "LOG", "LOG10", "ERF",
            "BITCOUNT", "REDOF", "GREENOF", "BLUEOF", "ALPHAOF", "BPOS", "BSIZE", "SOUNDQUEUED");
        Set("[ Number -- ]", "SEED", "SLEEP", "BCLOSE", "TCPCLOSE", "NOTEOFF", "SOUNDSTOP");
        Set("[ String -- ]", "ERROR", "DELETEFILE");
        Set("[ Boolean String -- ]", "ASSERT");
        Set("[ String String -- Number ]", "INSTR");
        Set("[ String String Number -- Number ]", "INSTRFROM");
        Set("[ a a -- Boolean ]", "=", "<>");
        Set("[ ord ord -- Boolean ]", "<", ">", "<=", ">=");
        Set("[ Boolean Boolean -- Boolean ]", "AND", "OR");
        Set("[ Boolean -- Boolean ]", "NOT");
        Set("[ -- Boolean ]", "TRUE", "FALSE", "NETALLOWED");
        Set("[ String String -- String ]", "&");
        Set("[ String -- Number ]", "LEN", "VAL", "ASC");
        Set("[ Number -- String ]", "STR", "CHR");
        Set("[ String -- Boolean ]", "ISNUMERIC", "FILEEXISTS", "TRYDELETEFILE");
        Set("[ String Number -- Number ]", "VALOR", "CODEAT");
        Set("[ String Number -- String ]", "LEFT", "RIGHT");
        Set("[ String Number Number -- String ]", "MID");
        Set("[ String -- Array Of Number ]", "CODES");
        Set("[ s Of Number -- String ]", "FROMCODES");
        Set("[ String -- String ]", "UPPER", "LOWER", "READFILE", "INPUT");
        Set("[ s Of String String -- String ]", "JOIN");
        Set("[ String String -- List Of String ]", "SPLIT");
        Set("[ String -- Result Of String ]", "TRYREADFILE");
        Set("[ String -- Result Of List Of String ]", "TRYREADLINES");
        Set("[ String String -- ]", "WRITEFILE", "APPENDFILE");
        Set("[ String String -- Boolean ]", "TRYWRITEFILE");
        Set("[ String -- Number ]", "BOPEN");
        Set("[ String -- Result Of Number ]", "TRYBOPEN");
        Set("[ Number Number -- ]", "SEEK", "SOUND", "NOTEON", "SOUNDGAIN", "SOUNDWAVE");
        Set("[ Number Number -- Bytes ]", "BREAD", "BYTESNEW", "TCPRECVBYTES");
        Set("[ Number Bytes -- ]", "BWRITE", "TCPSENDBYTES");
        Set("[ Number String Number -- ]", "PUTSTR");
        Set("[ Number Number -- String ]", "GETSTR", "TCPRECV");
        Set("[ s Of Number -- Bytes ]", "BYTESOF");
        Set("[ Bytes -- Array Of Number ]", "BYTESARRAY");
        Set("[ Bytes -- Number ]", "BYTESLEN", "NUMOFBYTES");
        Set("[ Bytes Number -- Number ]", "BYTEAT");
        Set("[ Bytes Number Number -- Bytes ]", "BYTESSET", "BYTESPART");
        Set("[ Bytes Number Number Number -- Bytes ]", "BYTESFILL");
        Set("[ Bytes Number Bytes -- Bytes ]", "BYTESPUT");
        Set("[ Bytes Bytes -- Bytes ]", "BYTESJOIN", "BYTESLOOKUP", "BYTESAND", "BYTESOR", "BYTESXOR");
        Set("[ String -- Bytes ]", "BYTESOFTEXT", "READBYTES");
        Set("[ Bytes -- String ]", "BYTESTEXT");
        Set("[ Number -- Bytes ]", "BYTESOFNUM");
        Set("[ Bytes Bytes Number -- Bytes ]", "BYTESSPREAD");
        Set("[ Bytes s Of Number -- Bytes ]", "BYTESPICK");
        Set("[ Bytes Number -- Bytes ]", "BYTESTURN");
        Set("[ String -- Result Of Bytes ]", "TRYREADBYTES");
        Set("[ String Bytes -- ]", "WRITEBYTES", "APPENDBYTES");
        Set("[ String Bytes -- Boolean ]", "TRYWRITEBYTES");
        Set("[ Number Number Number -- Image ]", "IMAGENEW");
        Set("[ Scribbler -- Image ]", "IMAGEOF");
        Set("[ Number Number [ Number Number -- Number ] -- Image ]", "IMAGEFROM");
        Set("[ Image Number Number Number Number -- Image ]", "IMAGEPART");
        Set("[ Image Boolean Boolean -- Image ]", "IMAGEFLIP");
        Set("[ Image s Of Number -- Image ]", "IMAGECOLORED");
        Set("[ Image -- Number ]", "IMAGEWIDTH", "IMAGEHEIGHT");
        Set("[ Image Number Number -- Number ]", "IMAGECOLOR");
        Set("[ Bytes Number Number String -- Image ]", "IMAGEOFBYTES");
        Set("[ Image String -- Bytes ]", "IMAGEBYTES");
        Set("[ String Number -- Number ]", "TCPCONNECT", "TCPLISTEN");
        Set("[ String Number -- Result Of Number ]", "TRYTCPCONNECT");
        Set("[ String Number Boolean String -- Result Of String ]", "TRYTCPREQUEST");
        Set("[ Number -- Number ]", "TCPACCEPT");
        Set("[ Number String -- ]", "TCPSEND", "TCPSECURE");
        Set("[ Number -- Boolean ]", "TCPEOF", "TCPPOLL", "SCRIBBLERSHUT");
        Set("[ Number -- String ]", "TCPPEER");
        Set("[ String -- InputText ]", "INPUTLINE");
        Set("[ -- String ]", "INKEY");
        Set("[ -- List Of String ]", "ARGS");
        Set("[ s Of t [ t -- u ] -- s Of u ]", "MAP");
        Set("[ s Of t [ t -- Boolean ] -- s Of t ]", "FILTER");
        Set("[ s Of t a [ a t -- a ] -- a ]", "FOLD");
        Set("[ Number Number -- List Of Number ]", "RANGE");
        Set("[ s Of t -- Number ]", "LENGTH");
        Set("[ s Of t -- s Of t ]", "REVERSE");
        Set("[ s Of t s Of t -- s Of t ]", "CONCAT");
        Set("[ s Of ord -- s Of ord ]", "SORT");
        Set("[ s Of t -- Boolean ]", "ISEMPTY");
        Set("[ s Of t -- t ]", "FIRST");
        Set("[ s Of t Number -- t ]", "NTH");
        Set("[ s Of t Number t -- s Of t ]", "SETNTH");
        Set("[ Number t -- Array Of t ]", "DIM");
        Set("[ s Of t -- Array Of t ]", "TOARRAY");
        Set("[ s Of t -- List Of t ]", "TOLIST");
        Set("[ List Of t -- List Of t ]", "REST", "SHUFFLE");
        Set("[ t List Of t -- List Of t ]", "PREPEND");
        Set("[ List Of t Number -- List Of t ]", "TAKEN", "DROPN", "DROPAT", "SAMPLE");
        Set("[ s Of t r Of u [ t u -- v ] -- List Of v ]", "ZIPWITH");
        Set("[ -- Array Of Number ]", "CLOCK");
        Set("[ Number Number -- Scribbler ]", "SCRIBBLEROPEN", "SCRIBBLERCANVAS");
        Set("[ Number Number -- Result Of Number ]", "TRYSCRIBBLEROPEN");
        Set("[ Number -- Scribbler ]", "SCRIBBLEROF");
        Set("[ Scribbler Number Number Number Number Number -- Scribbler ]", "SCRIBBLERPIXEL");
        Set("[ Scribbler Number Number Number -- Scribbler ]", "SCRIBBLERFILL");
        Set("[ Scribbler Number Number Number Number Number Number String -- Scribbler ]", "SCRIBBLERTEXT");
        Set("[ Scribbler Number Number -- Array Of Number ]", "SCRIBBLERGETPIXEL");
        Set("[ Scribbler -- Number ]", "SCRIBBLERWIDTH", "SCRIBBLERHEIGHT");
        Set("[ Scribbler -- Scribbler ]", "SCRIBBLERBLIT", "SCRIBBLERCLOSE");
        Set("[ Scribbler String -- Scribbler ]", "SCRIBBLERTITLE", "SCRIBBLERSAVE");
        Set("[ Scribbler -- ScribblerRaw ]", "SCRIBBLERPOLL", "SCRIBBLERWAIT");
        Set("[ Scribbler Number -- Scribbler ]", "SCRIBBLERSETINTERVAL");
        Set("[ Scribbler Number Number -- Scribbler ]", "SCRIBBLERPLACE");
        Set("[ Scribbler Image Number Number Number Number -- Scribbler ]", "SCRIBBLERIMAGE");
        Set("[ Scribbler Image Number Number Number Number s Of Number -- Scribbler ]", "SCRIBBLERINDEXED");
        Set("[ Number Number Number -- ]", "SOUNDQUEUE");
        return t;
    }

    /// <summary>Type name -> the machine source that declares it, from
    /// every machine folder the lexer searches: what lets "unknown type"
    /// name the Include that would supply the Type.</summary>
    internal static Dictionary<string, string> MachineTypeIndex()
    {
        lock (indexLock)
        {
            if (typeIndex != null) return typeIndex;
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            var decl = new Regex(@"^\s*Type\s+([A-Za-z_][A-Za-z0-9_]*)\s*(=\s*(.*))?$", RegexOptions.IgnoreCase);
            var variant = new Regex(@"(?:^|\|)\s*([A-Za-z_][A-Za-z0-9_]*)");
            foreach (string dir in Lexer.LibDirs())
            {
                if (!Directory.Exists(dir)) continue;
                foreach (string file in Directory.GetFiles(dir, "*.shoddy").OrderBy(p => p, StringComparer.Ordinal))
                {
                    string src = Path.GetFileName(file);
                    foreach (string line in File.ReadLines(file))
                    {
                        Match m = decl.Match(line);
                        if (!m.Success) continue;
                        map.TryAdd(m.Groups[1].Value.ToUpperInvariant(), src);
                        if (!m.Groups[3].Success) continue;
                        string rest = Regex.Replace(m.Groups[3].Value, @"\([^)]*\)", "");
                        foreach (Match v in variant.Matches(rest))
                            map.TryAdd(v.Groups[1].Value.ToUpperInvariant(), src);
                    }
                }
            }
            return typeIndex = map;
        }
    }

    static readonly object indexLock = new();
    static Dictionary<string, string>? typeIndex;
}

// ===================================================================
// the type terms

abstract class Ty { }

enum VarKind { Any, Ord, Seq }

/// <summary>A type variable, bound once unification decides it. Ord
/// limits it to Number or String; Seq to List or array.</summary>
sealed class TV : Ty
{
    public Ty? Ref;
    public VarKind Kind;
    public TV(VarKind k = VarKind.Any) { Kind = k; }
}

/// <summary>A named type and its arguments: a primitive, a Type's family
/// (record or sum), the List and array kinds, and @SEQ(kind, item).</summary>
sealed class TC : Ty
{
    public readonly string Name;
    public readonly Ty[] Args;
    public TC(string name, params Ty[] args) { Name = name; Args = args; }
}

/// <summary>A quotation's type: what it takes and what it leaves, bottom
/// of the stack first. Div marks one that always ends in an error.</summary>
sealed class TF : Ty
{
    public readonly List<Ty> Ins, Outs;
    public bool Div;
    public TF(List<Ty> ins, List<Ty> outs, bool div = false) { Ins = ins; Outs = outs; Div = div; }
}

sealed class Scheme
{
    public readonly Ty Body;
    public readonly HashSet<TV> Generic;
    public Scheme(Ty body, HashSet<TV> generic) { Body = body; Generic = generic; }
}

/// <summary>A record Type, or a sum type with its constructors: the unit a
/// value's type names. Params are the type variables of its fields, and a
/// field with no annotation is a parameter of its own, shared by field name
/// across the constructors.</summary>
sealed class Family
{
    public required string Key;
    public required string Disp;
    public readonly List<TypeDef> Ctors = new();
    public readonly List<string> Params = new();
    public bool Machine;
}

sealed class Mismatch : Exception { }
sealed class Abort : Exception { }

// ===================================================================

sealed class Checker
{
    readonly ShoddyProgram prog;
    readonly string? mainFile;
    public readonly List<TypeMessage> Messages = new();
    public readonly List<(string Def, string Why)> Silent = new();

    static readonly TC Num = new("NUMBER"), Str = new("STRING"), Bool = new("BOOLEAN"),
        Bytes = new("BYTES"), Image = new("IMAGE"), Scrib = new("SCRIBBLER"),
        ListK = new("@LIST"), ArrayK = new("@ARRAY");

    static readonly Dictionary<string, string> PrimDisp = new()
    {
        ["NUMBER"] = "Number", ["STRING"] = "String", ["BOOLEAN"] = "Boolean",
        ["BYTES"] = "Bytes", ["IMAGE"] = "Image", ["SCRIBBLER"] = "Scribbler",
    };

    enum Mode { Source, Builtin, Manifest }

    public Checker(ShoddyProgram prog, string? mainFile)
    {
        this.prog = prog;
        this.mainFile = mainFile;
    }

    // ---- per-Def state -------------------------------------------------

    sealed class Deferred
    {
        public required Node At;
        public required Ty Arg;
        public required List<Family> Cands;
        public required string Field;
        public required Action<Family> Act;
    }

    sealed class Ctx
    {
        public required string Name;
        public readonly List<Deferred> Deferred = new();
        public readonly List<(SelectInfo Info, Ty Scrutinee)> Selects = new();
        public readonly List<(Node At, Ty Kind)> Seqs = new();
        public readonly Dictionary<Node, Ty> Texts = new();
        public readonly List<(Node At, Family Fam)> Accessors = new();
    }

    Ctx ctx = new() { Name = "" };
    Node? cur;

    sealed class Frame
    {
        public List<Ty> Stack = new();
        public readonly List<Ty> Below = new();
        public bool Div;
    }

    // ---- the run -------------------------------------------------------

    readonly Dictionary<string, Scheme> defSchemes = new();
    readonly HashSet<string> poisoned = new();
    readonly Dictionary<string, TF> placeholders = new();
    readonly HashSet<string> inScc = new();
    readonly Dictionary<string, Scheme?> globalSchemes = new();
    readonly Dictionary<string, Ty> globalMono = new();
    Dictionary<string, Lint.DefEffect>? effects;

    Dictionary<string, Lint.DefEffect> Effects => effects ??= Lint.DefEffects(prog);

    public void Run()
    {
        foreach ((string? file, int line, int col, string text) in prog.AnnotationErrors)
            Messages.Add(new TypeMessage(file, line, col, text));
        foreach (string m in prog.UntypedMachines)
            Messages.Add(new TypeMessage(mainFile, 1, 1,
                $"machine {m} has no types in its manifest. Rebuild it with mill machine"));

        // An annotation on a Type's field names a Type the checker must find.
        foreach (TypeDef t in prog.Types)
            foreach (TypeExpr? fe in t.FieldTypes)
                if (fe != null) Convert(fe, new Dictionary<string, Ty>(), Mode.Source, true);

        // Top-level Lets: InitQuot split at each Take.
        var segments = new Dictionary<string, List<Node>>();
        if (prog.InitQuot != null)
        {
            var seg = new List<Node>();
            foreach (Node n in prog.InitQuot.Items)
            {
                if (n.T == NType.Take && n.Names.Count == 1)
                {
                    seg.Add(n);
                    segments[n.Names[0]] = seg;
                    seg = new List<Node>();
                }
                else seg.Add(n);
            }
        }
        foreach (string g in segments.Keys) globalMono[g] = new TV();

        // The dependency graph: Defs and globals, by the words they name.
        var nodes = new List<string>();
        foreach (string d in prog.Defs.Keys) nodes.Add("D:" + d);
        foreach (string g in segments.Keys) nodes.Add("G:" + g);
        var edges = new Dictionary<string, HashSet<string>>();
        foreach (string d in prog.Defs.Keys) edges["D:" + d] = Deps(prog.Defs[d].Items, segments);
        foreach ((string g, List<Node> seg) in segments) edges["G:" + g] = Deps(seg, segments);

        foreach (List<string> scc in Tarjan(nodes, edges))
            CheckScc(scc, edges, segments);

        foreach ((string name, Scheme s) in defSchemes)
            prog.DefTypes[name] = Show(s.Body, new Dictionary<TV, string>(), manifest: true);
        foreach (TypeDef t in prog.Types)
            prog.FieldTypeTexts[t.Name] = t.Fields.Select((_, i) =>
                t.FieldType(i) is TypeExpr te ? Declared(te).Text() : "").ToArray();
    }

    static readonly HashSet<string> Primitive = new()
    {
        "NUMBER", "STRING", "BOOLEAN", "BYTES", "IMAGE", "SCRIBBLER", "LIST", "ARRAY", "SEQ",
    };

    /// <summary>An annotation as a manifest carries it: each Type it names
    /// written as that Type was declared, so a program that includes the
    /// machine finds it by that name whatever namespace the machine used.
    /// Type variables keep their names, which the Type's parameters follow.</summary>
    TypeExpr Declared(TypeExpr e)
    {
        if (e.IsEffect)
            return new TypeExpr { Ins = e.Ins!.Select(Declared).ToList(), Outs = e.Outs!.Select(Declared).ToList() };
        var r = new TypeExpr { Name = e.Name, Disp = e.Disp, IsVar = e.IsVar, Args = e.Args?.Select(Declared).ToList() };
        if (!e.IsVar && !Primitive.Contains(e.Name) && FamilyNamed(e.Name, e.File, Mode.Source) is Family f)
        {
            r.Name = f.Disp.ToUpperInvariant();
            r.Disp = f.Disp;
        }
        return r;
    }

    HashSet<string> Deps(IEnumerable<Node> items, Dictionary<string, List<Node>> segments)
    {
        var deps = new HashSet<string>();
        void Walk(IEnumerable<Node> ns)
        {
            foreach (Node n in ns)
            {
                if (n.T == NType.Word)
                {
                    string name = prog.ResolveName(n.Str!, n.File);
                    if (prog.Defs.ContainsKey(name)) deps.Add("D:" + name);
                    if (segments.ContainsKey(name)) deps.Add("G:" + name);
                }
                if (n.Q != null) Walk(n.Q.Items);
                if (n.ElseQ != null) Walk(n.ElseQ.Items);
            }
        }
        Walk(items);
        return deps;
    }

    /// <summary>Tarjan's strongly connected components, without recursion:
    /// a mill has thousands of Defs. Components come out dependencies
    /// first.</summary>
    static List<List<string>> Tarjan(List<string> nodes, Dictionary<string, HashSet<string>> edges)
    {
        var index = new Dictionary<string, int>();
        var low = new Dictionary<string, int>();
        var onStack = new HashSet<string>();
        var stack = new Stack<string>();
        var result = new List<List<string>>();
        int counter = 0;
        foreach (string root in nodes)
        {
            if (index.ContainsKey(root)) continue;
            var work = new Stack<(string Node, IEnumerator<string> It)>();
            index[root] = low[root] = counter++;
            stack.Push(root); onStack.Add(root);
            work.Push((root, edges[root].Where(edges.ContainsKey).GetEnumerator()));
            while (work.Count > 0)
            {
                (string v, IEnumerator<string> it) = work.Peek();
                if (it.MoveNext())
                {
                    string w = it.Current;
                    if (!index.ContainsKey(w))
                    {
                        index[w] = low[w] = counter++;
                        stack.Push(w); onStack.Add(w);
                        work.Push((w, edges[w].Where(edges.ContainsKey).GetEnumerator()));
                    }
                    else if (onStack.Contains(w)) low[v] = Math.Min(low[v], index[w]);
                    continue;
                }
                work.Pop();
                if (work.Count > 0) { string p = work.Peek().Node; low[p] = Math.Min(low[p], low[v]); }
                if (low[v] == index[v])
                {
                    var comp = new List<string>();
                    string x;
                    do { x = stack.Pop(); onStack.Remove(x); comp.Add(x); } while (x != v);
                    result.Add(comp);
                }
            }
        }
        return result;
    }

    void CheckScc(List<string> scc, Dictionary<string, HashSet<string>> edges,
                  Dictionary<string, List<Node>> segments)
    {
        bool recursive = scc.Count > 1 || edges[scc[0]].Contains(scc[0]);
        inScc.Clear();
        placeholders.Clear();
        // A recursive Def with no return annotation is first taken to leave
        // what the lint's effects say, or one value. Where that fails, the
        // failing Defs, and then every such Def of the group, are taken to
        // leave the other of none and one. The reading that leaves fewest
        // Defs untyped stands, then the one with fewest messages, then the
        // earliest.
        var guessed = new Dictionary<string, int>();
        if (recursive)
            foreach (string m in scc)
            {
                if (!m.StartsWith("D:")) continue;
                string d = m[2..];
                inScc.Add(d);
                TF? ph = Placeholder(d);
                if (ph == null) continue;
                placeholders[d] = ph;
                if (prog.DefSigs.GetValueOrDefault(d) is { Applicative: true, Return: null } && ph.Outs.Count <= 1)
                    guessed[d] = ph.Outs.Count;
            }

        var types = new Dictionary<string, Ty>();
        void Attempt(HashSet<string> none)
        {
            foreach ((string d, int outs) in guessed)
                placeholders[d] = FreshFn(placeholders[d].Ins.Count, none.Contains(d) ? 1 - outs : outs);
            types.Clear();
            foreach (string m in scc)
            {
                if (m.StartsWith("G:")) CheckGlobal(m[2..], segments[m[2..]]);
                else
                {
                    TF? t = CheckDef(m[2..]);
                    if (t != null) types[m[2..]] = t;
                }
            }
        }
        int messages = Messages.Count, silent = Silent.Count;
        var before = new HashSet<string>(poisoned);
        void Rewind()
        {
            Messages.RemoveRange(messages, Messages.Count - messages);
            Silent.RemoveRange(silent, Silent.Count - silent);
            poisoned.IntersectWith(before);
        }
        (int Untyped, int Said) Outcome() =>
            (scc.Count(m => poisoned.Contains(m.StartsWith("G:") ? m : m[2..])), Messages.Count - messages);
        Attempt(new HashSet<string>());
        var failed = new HashSet<string>(guessed.Keys.Where(poisoned.Contains));
        if (failed.Count > 0 && !scc.Any(m => m.StartsWith("G:")))
        {
            var readings = new List<HashSet<string>> { new(), failed };
            if (failed.Count < guessed.Count) readings.Add(new HashSet<string>(guessed.Keys));
            HashSet<string> best = readings[0];
            (int Untyped, int Said) bestOutcome = Outcome();
            foreach (HashSet<string> r in readings.Skip(1))
            {
                Rewind();
                Attempt(r);
                (int Untyped, int Said) o = Outcome();
                if (o.Untyped < bestOutcome.Untyped || (o.Untyped == bestOutcome.Untyped && o.Said < bestOutcome.Said))
                    (best, bestOutcome) = (r, o);
            }
            if (best != readings[^1])
            {
                Rewind();
                Attempt(best);
            }
        }
        foreach ((string d, Ty t) in types) defSchemes[d] = Generalize(t);
        foreach (string m in scc)
            if (m.StartsWith("G:"))
            {
                string g = m[2..];
                globalSchemes[g] = poisoned.Contains("G:" + g) ? null : Generalize(globalMono[g]);
            }
        inScc.Clear();
        placeholders.Clear();
    }

    TF? Placeholder(string d)
    {
        if (Effects.TryGetValue(d, out Lint.DefEffect e)) return FreshFn(e.Pops, e.Pushes);
        if (prog.DefSigs.TryGetValue(d, out DefSig? s) && s.Applicative)
            return FreshFn(s.Params.Count, 1);
        return null;
    }

    static TF FreshFn(int ins, int outs) =>
        new(Enumerable.Range(0, ins).Select(_ => (Ty)new TV()).ToList(),
            Enumerable.Range(0, outs).Select(_ => (Ty)new TV()).ToList());

    void CheckGlobal(string g, List<Node> seg)
    {
        ctx = new Ctx { Name = g };
        var f = new Frame();
        var env = new Dictionary<string, Ty>();
        try
        {
            for (int k = 0; k < seg.Count - 1; k++) Step(seg[k], f, env);
            Ty t = Pop(f);
            Finish();
            Expect(globalMono[g], t, seg[^1]);
        }
        catch (Abort)
        {
            poisoned.Add("G:" + g);
        }
    }

    TF? CheckDef(string name)
    {
        ctx = new Ctx { Name = name };
        Quot body = prog.Defs[name];
        DefSig? sig = prog.DefSigs.GetValueOrDefault(name);
        var env = new Dictionary<string, Ty>();
        var ann = new Dictionary<string, Ty>();
        var f = new Frame();
        try
        {
            int start = 0;
            if (sig is { Applicative: true } && body.Items.Count > 0 &&
                body.Items[0].T == NType.Take && body.Items[0].Names.Count == sig.Params.Count)
            {
                Node tk = body.Items[0];
                var popped = new Ty[tk.Names.Count];
                for (int k = popped.Length - 1; k >= 0; k--) popped[k] = Pop(f);
                for (int k = 0; k < popped.Length; k++)
                {
                    if (sig.ParamTypes[k] is TypeExpr te)
                        ExpectAt(Convert(te, ann, Mode.Source, true), popped[k], te.File, te.Line, te.Col);
                    env[tk.Names[k]] = popped[k];
                }
                start = 1;
            }
            for (int k = start; k < body.Items.Count; k++) Step(body.Items[k], f, env);

            var fn = new TF(Enumerable.Reverse(f.Below).ToList(), f.Stack, f.Div);
            if (sig?.Return is TypeExpr rt)
            {
                Ty r = Convert(rt, ann, Mode.Source, true);
                if (fn.Outs.Count == 1) ExpectAt(r, fn.Outs[0], rt.File, rt.Line, rt.Col);
                else if (!fn.Div)
                {
                    ReportAt(rt.File, rt.Line, rt.Col, $"expected {Show(r)}, found {ShowSeq(fn.Outs)}");
                    throw new Abort();
                }
            }
            if (placeholders.TryGetValue(name, out TF? ph) && sig != null)
                ExpectAt(ph, fn, sig.File, sig.Line, sig.Col);
            Finish();
            return fn;
        }
        catch (Abort)
        {
            poisoned.Add(name);
            return null;
        }
    }

    /// <summary>The end of a Def: settle the accessors still waiting on
    /// their argument's type, test each Select Case's coverage, and write
    /// what was found onto the nodes.</summary>
    void Finish()
    {
        bool moved = true;
        while (moved && ctx.Deferred.Count > 0)
        {
            moved = false;
            foreach (Deferred d in ctx.Deferred.ToList())
            {
                Family? fam = Owner(d.Arg, d.Cands, d.At);
                if (fam == null) continue;
                ctx.Deferred.Remove(d);
                d.Act(fam);
                moved = true;
            }
        }
        if (ctx.Deferred.Count > 0)
        {
            Deferred d = ctx.Deferred[0];
            Report(d.At, $"field {d.Field} is declared in Types {AndList(d.Cands.Select(c => c.Disp))}. " +
                         "Annotate the argument so its Type is known");
            throw new Abort();
        }

        foreach ((SelectInfo info, Ty s) in ctx.Selects)
        {
            if (info.HasElse) continue;
            if (Prune(s) is not TC c || !families.TryGetValue(c.Name, out Family? fam)) continue;
            if (fam.Ctors.Count < 2) continue;
            var covered = new HashSet<string>();
            foreach ((Pat? p, bool guarded) in info.Cases)
                if (p is { Type: not null } && !guarded && p.Subs.All(Irrefutable))
                    if (prog.FindType(p.Type) is TypeDef td) covered.Add(td.Name);
            var missing = fam.Ctors.Where(t => !covered.Contains(t.Name)).Select(t => t.Disp ?? t.Name).ToList();
            if (missing.Count == 0) continue;
            ReportAt(info.File, info.Line, info.Col,
                $"Select Case on {fam.Disp} has no Case for {AndList(missing)} and no Case Else");
            throw new Abort();
        }

        foreach ((Node n, Ty k) in ctx.Seqs)
            n.SeqChoice = Prune(k) is TC c ? (c.Name == ListK.Name ? "LIST" : "ARRAY") : "SEQ";
        foreach ((Node n, Family fam) in ctx.Accessors) n.AccessorType = fam.Disp;
        foreach ((Node n, Ty t) in ctx.Texts) n.TypeText = Show(t);
    }

    static bool Irrefutable(Pat p) => p.Type == null && !p.List;

    static string AndList(IEnumerable<string> xs)
    {
        List<string> l = xs.ToList();
        return l.Count <= 1 ? string.Concat(l) : string.Join(", ", l.Take(l.Count - 1)) + " and " + l[^1];
    }

    // ---- messages ------------------------------------------------------

    void Report(Node n, string text) =>
        ReportAt(n.File, n.PLine > 0 ? n.PLine : n.Line, n.Col > 0 ? n.Col : 1, text);

    void ReportAt(string? file, int line, int col, string text) =>
        Messages.Add(new TypeMessage(file, line, col > 0 ? col : 1, text));

    void Silently(string why)
    {
        Silent.Add((ctx.Name, why));
        throw new Abort();
    }

    void Expect(Ty expected, Ty found, Node at)
    {
        try { Unify(expected, found); }
        catch (Mismatch)
        {
            Report(at, $"expected {Show(expected)}, found {Show(found)}");
            throw new Abort();
        }
    }

    void ExpectAt(Ty expected, Ty found, string? file, int line, int col)
    {
        try { Unify(expected, found); }
        catch (Mismatch)
        {
            ReportAt(file, line, col, $"expected {Show(expected)}, found {Show(found)}");
            throw new Abort();
        }
    }

    // ---- the stack -----------------------------------------------------

    static Ty Pop(Frame f)
    {
        if (f.Stack.Count > 0)
        {
            Ty t = f.Stack[^1];
            f.Stack.RemoveAt(f.Stack.Count - 1);
            return t;
        }
        var v = new TV();
        f.Below.Add(v);
        return v;
    }

    void Push(Frame f, Ty t)
    {
        f.Stack.Add(t);
        if (cur != null) ctx.Texts[cur] = t;
    }

    void Apply(TF fn, Frame f, Node n)
    {
        for (int i = fn.Ins.Count - 1; i >= 0; i--) Expect(fn.Ins[i], Pop(f), n);
        foreach (Ty o in fn.Outs) Push(f, o);
        if (fn.Div) f.Div = true;
    }

    void Step(Node n, Frame f, Dictionary<string, Ty> env)
    {
        Node? saved = cur;
        cur = n.T is NType.Word or NType.Num or NType.Str or NType.Bool or NType.Quot or NType.List ? n : null;
        try { StepCore(n, f, env); }
        finally { cur = saved; }
    }

    void StepCore(Node n, Frame f, Dictionary<string, Ty> env)
    {
        switch (n.T)
        {
            case NType.Num: Push(f, Num); return;
            case NType.Str: Push(f, Str); return;
            case NType.Bool: Push(f, Bool); return;
            case NType.Val: Push(f, ValueType(n.Val!)); return;
            case NType.Quot: Push(f, QuotType(n.Q!, env)); return;
            case NType.List:
            {
                var el = new TV();
                foreach (Node e in n.Q!.Items) Expect(el, OneValue(e.Q!, env, e), e);
                Push(f, Seq(ListK, el));
                return;
            }
            case NType.Take:
            {
                var popped = new Ty[n.Names.Count];
                for (int k = popped.Length - 1; k >= 0; k--) popped[k] = Pop(f);
                for (int k = 0; k < popped.Length; k++) env[n.Names[k]] = popped[k];
                if (n.Select != null && popped.Length == 1) ctx.Selects.Add((n.Select, popped[0]));
                return;
            }
            case NType.Bind:
            {
                Ty t = Pop(f);
                foreach (string nm in n.Names) env[nm] = t;
                if (n.Names.Count == 0 && n.Str != null) env[n.Str] = t;
                return;
            }
            case NType.IsType: Pop(f); Push(f, Bool); return;
            case NType.With: With(n, f); return;
            case NType.Pat:
            {
                Ty s = Pop(f);
                PatType(n.P!, s, env, n);
                Push(f, Bool);
                return;
            }
            case NType.If: If(n, f, env); return;
            case NType.Word: Word(n, f, env); return;
            default: Silently($"node {n.T}"); return;
        }
    }

    Ty ValueType(Value v) => v.T switch
    {
        VType.Num => Num,
        VType.Str => Str,
        VType.Bool => Bool,
        VType.Bytes => Bytes,
        VType.Image => Image,
        VType.Scribbler => Scrib,
        VType.Rec when v.RType != null && FamilyOf(v.RType) is Family fam => Instantiate(fam).Ty,
        _ => new TV(),
    };

    TF QuotType(Quot q, Dictionary<string, Ty> env)
    {
        var g = new Frame();
        var inner = new Dictionary<string, Ty>(env);
        foreach (Node n in q.Items) Step(n, g, inner);
        return new TF(Enumerable.Reverse(g.Below).ToList(), g.Stack, g.Div);
    }

    Ty OneValue(Quot q, Dictionary<string, Ty> env, Node at)
    {
        var g = new Frame();
        var inner = new Dictionary<string, Ty>(env);
        foreach (Node n in q.Items) Step(n, g, inner);
        if (g.Div && g.Stack.Count == 0) return new TV();
        if (g.Below.Count > 0 || g.Stack.Count != 1)
        {
            Report(at, "cannot work out a type for this expression");
            throw new Abort();
        }
        return g.Stack[0];
    }

    void If(Node n, Frame f, Dictionary<string, Ty> env)
    {
        Expect(Bool, Pop(f), n);
        var a = new Frame { Stack = new List<Ty>(f.Stack) };
        var b = new Frame { Stack = new List<Ty>(f.Stack) };
        var ea = new Dictionary<string, Ty>(env);
        foreach (Node x in n.Q!.Items) Step(x, a, ea);
        var eb = new Dictionary<string, Ty>(env);
        if (n.ElseQ != null) foreach (Node x in n.ElseQ.Items) Step(x, b, eb);

        if (a.Div && b.Div) { Adopt(f, a); f.Div = true; return; }
        if (a.Div) { Adopt(f, b); return; }
        if (b.Div) { Adopt(f, a); return; }

        int common = Math.Min(a.Below.Count, b.Below.Count);
        for (int i = 0; i < common; i++) Expect(a.Below[i], b.Below[i], n);
        List<Ty> aFull = a.Stack, bFull = b.Stack;
        List<Ty> below = a.Below;
        if (a.Below.Count > b.Below.Count)
            bFull = Enumerable.Reverse(a.Below.Skip(common)).Concat(b.Stack).ToList();
        else if (b.Below.Count > a.Below.Count)
        {
            aFull = Enumerable.Reverse(b.Below.Skip(common)).Concat(a.Stack).ToList();
            below = b.Below;
        }
        if (aFull.Count != bFull.Count)
        {
            Report(n, "cannot work out a type for this expression");
            throw new Abort();
        }
        for (int i = 0; i < aFull.Count; i++) Expect(aFull[i], bFull[i], n);
        f.Stack = aFull;
        f.Below.AddRange(below);
    }

    static void Adopt(Frame f, Frame x)
    {
        f.Stack = x.Stack;
        f.Below.AddRange(x.Below);
    }

    // ---- words ---------------------------------------------------------

    void Word(Node n, Frame f, Dictionary<string, Ty> env)
    {
        string written = n.Str!;
        if (env.TryGetValue(written, out Ty? local)) { Push(f, local); return; }
        if (prog.Ambiguity(written, n.File) != null) Silently($"ambiguous word {written}");
        string name = prog.ResolveName(written, n.File);

        if (globalMono.ContainsKey(name))
        {
            if (globalSchemes.TryGetValue(name, out Scheme? gs))
                Push(f, gs == null ? new TV() : Instantiate(gs));
            else Push(f, globalMono[name]);
            return;
        }
        if (prog.Defs.ContainsKey(name)) { Apply(DefFn(name), f, n); return; }
        if (prog.ExternalDefs.ContainsKey(name)) { Apply(ExternalFn(name), f, n); return; }
        if (prog.FindType(name) is TypeDef td) { Construct(td, f, n); return; }
        if (Engine.BuiltinWords.Contains(name)) { Builtin(name, f, n); return; }
        if (prog.Accessors.TryGetValue(name, out string? fld) || prog.AnyTypeHasField(name))
        {
            Access(fld ?? name, f, n);
            return;
        }
        Silently($"unknown word {written}");
    }

    TF DefFn(string name)
    {
        if (inScc.Contains(name))
        {
            if (placeholders.TryGetValue(name, out TF? ph)) return ph;
            Silently($"recursive Def {name} of unknown effect");
        }
        if (defSchemes.TryGetValue(name, out Scheme? s)) return (TF)Instantiate(s);
        if (Effects.TryGetValue(name, out Lint.DefEffect e)) return FreshFn(e.Pops, e.Pushes);
        Silently($"calls {name}, which has no type");
        return null!;
    }

    readonly Dictionary<string, Scheme> externals = new();

    TF ExternalFn(string name)
    {
        if (!externals.TryGetValue(name, out Scheme? s))
        {
            if (prog.ExternalDefTypes.TryGetValue(name, out string? text))
            {
                Ty t = Convert(TypeExpr.Parse(text), new Dictionary<string, Ty>(), Mode.Manifest, false);
                s = Generalize(t);
                externals[name] = s;
            }
        }
        if (s != null && Instantiate(s) is TF fn) return fn;
        if (prog.ExternalEffects.TryGetValue(name, out (int Pops, int Pushes) e)) return FreshFn(e.Pops, e.Pushes);
        Silently($"machine word {name} has no type");
        return null!;
    }

    void Construct(TypeDef td, Frame f, Node n)
    {
        Family? fam = FamilyOf(td);
        if (fam == null) { Silently($"no family for {td.Name}"); return; }
        (TC ty, Dictionary<string, Ty> map) = Instantiate(fam);
        var fields = new List<Ty>();
        for (int i = 0; i < td.Fields.Count; i++) fields.Add(FieldType(td, i, map));
        Apply(new TF(fields, new List<Ty> { ty }), f, n);
    }

    readonly Dictionary<string, TypeExpr> builtinExprs = new();

    void Builtin(string name, Frame f, Node n)
    {
        switch (name)
        {
            case "CALL": Call(f, n); return;
            case "IFTE": Ifte(f, n); return;
            case "TIMES": Times(f, n); return;
            case "EACH": Each(f, n); return;
        }
        if (!TypeChecker.Builtins.TryGetValue(name, out string? text)) { Silently($"builtin {name} has no type"); return; }
        if (!builtinExprs.TryGetValue(name, out TypeExpr? te))
            builtinExprs[name] = te = TypeExpr.Parse(text);
        var map = new Dictionary<string, Ty>();
        var fn = (TF)Convert(te, map, Mode.Builtin, false);
        if (name == "ERROR") fn.Div = true;
        Apply(fn, f, n);
        if (map.TryGetValue("s", out Ty? k)) ctx.Seqs.Add((n, k));
    }

    void Call(Frame f, Node n)
    {
        Ty q = Prune(Pop(f));
        if (q is TV v)
        {
            if (n.CallArgs is int k && k >= 1)
            {
                TF fn = FreshFn(k - 1, 1);
                Unify(v, fn);
                Apply(fn, f, n);
                return;
            }
            Report(n, "cannot work out a type for this expression");
            throw new Abort();
        }
        if (q is TF tf) { Apply(tf, f, n); return; }
        Report(n, $"expected [ -- ], found {Show(q)}");
        throw new Abort();
    }

    TF AsFn(Ty q, Node n, TF ifUnknown)
    {
        q = Prune(q);
        if (q is TF tf) return tf;
        if (q is TV) { Expect(q, ifUnknown, n); return ifUnknown; }
        Report(n, $"expected [ -- ], found {Show(q)}");
        throw new Abort();
    }

    void Ifte(Frame f, Node n)
    {
        Ty fq = Prune(Pop(f)), tq = Prune(Pop(f));
        Expect(Bool, Pop(f), n);
        if (tq is TV && fq is TV)
        {
            Report(n, "cannot work out a type for this expression");
            throw new Abort();
        }
        TF a = tq is TF ta ? ta : AsFn(tq, n, (TF)fq);
        TF b = fq is TF tb ? tb : AsFn(fq, n, a);
        Expect(a, b, n);
        Apply(a.Div ? b : a, f, n);
    }

    void Times(Frame f, Node n)
    {
        TF q = AsFn(Pop(f), n, new TF(new List<Ty>(), new List<Ty>()));
        Expect(Num, Pop(f), n);
        if (q.Ins.Count != q.Outs.Count)
        {
            Report(n, "cannot work out a type for this expression");
            throw new Abort();
        }
        for (int i = 0; i < q.Ins.Count; i++) Expect(q.Ins[i], q.Outs[i], n);
        Apply(q, f, n);
    }

    void Each(Frame f, Node n)
    {
        var item = new TV();
        TF q = AsFn(Pop(f), n, new TF(new List<Ty> { item }, new List<Ty>()));
        var kind = new TV(VarKind.Seq);
        Expect(Seq(kind, item), Pop(f), n);
        ctx.Seqs.Add((n, kind));
        if (q.Ins.Count != q.Outs.Count + 1)
        {
            Report(n, "cannot work out a type for this expression");
            throw new Abort();
        }
        Expect(q.Ins[^1], item, n);
        for (int i = 0; i < q.Outs.Count; i++) Expect(q.Ins[i], q.Outs[i], n);
        Apply(new TF(q.Ins.Take(q.Outs.Count).ToList(), q.Outs), f, n);
    }

    // ---- fields --------------------------------------------------------

    readonly Dictionary<string, List<Family>> byField = new();

    List<Family> FieldFamilies(string field)
    {
        if (byField.TryGetValue(field, out List<Family>? l)) return l;
        l = new List<Family>();
        IEnumerable<TypeDef> all = prog.Types.Where(t => !Prelude.HidesFields(t.Name))
            .Concat(prog.ExternalTypes.Values.Select(x => x.Shape));
        foreach (TypeDef t in all)
            if (t.FieldIndex(field) >= 0 && FamilyOf(t) is Family fam && !l.Contains(fam))
                l.Add(fam);
        return byField[field] = l;
    }

    Family? Owner(Ty arg, List<Family> cands, Node at)
    {
        if (cands.Count == 1) return cands[0];
        if (Prune(arg) is not TC c) return null;
        Family? fam = cands.FirstOrDefault(x => x.Key == c.Name);
        if (fam != null) return fam;
        Report(at, $"expected {string.Join(" or ", cands.Select(x => x.Disp))}, found {Show(c)}");
        throw new Abort();
    }

    Ty FieldOf(Family fam, string field, Ty arg, Node at)
    {
        (TC ty, Dictionary<string, Ty> map) = Instantiate(fam);
        Expect(ty, arg, at);
        TypeDef ctor = fam.Ctors.First(t => t.FieldIndex(field) >= 0);
        return FieldType(ctor, ctor.FieldIndex(field), map);
    }

    string FieldDisp(Family fam, string field)
    {
        TypeDef ctor = fam.Ctors.First(t => t.FieldIndex(field) >= 0);
        int i = ctor.FieldIndex(field);
        return i < ctor.FDisp.Count ? ctor.FDisp[i] : field;
    }

    void Access(string field, Frame f, Node n)
    {
        List<Family> cands = FieldFamilies(field);
        if (cands.Count == 0) Silently($"field {field} of no Type");
        Ty arg = Pop(f);
        Family? fam = Owner(arg, cands, n);
        if (fam != null)
        {
            ctx.Accessors.Add((n, fam));
            Push(f, FieldOf(fam, field, arg, n));
            return;
        }
        var res = new TV();
        Push(f, res);
        ctx.Deferred.Add(new Deferred
        {
            At = n, Arg = arg, Cands = cands, Field = FieldDisp(cands[0], field),
            Act = fm => { ctx.Accessors.Add((n, fm)); Expect(res, FieldOf(fm, field, arg, n), n); },
        });
    }

    void With(Node n, Frame f)
    {
        var vals = new Ty[n.Names.Count];
        for (int k = vals.Length - 1; k >= 0; k--) vals[k] = Pop(f);
        Ty rec = Pop(f);
        List<Family> cands = FieldFamilies(n.Names[0])
            .Where(fm => n.Names.All(nm => fm.Ctors.Any(c => c.FieldIndex(nm) >= 0))).ToList();
        if (cands.Count == 0) Silently($"With on fields of no Type");
        void Act(Family fam)
        {
            (TC ty, Dictionary<string, Ty> map) = Instantiate(fam);
            Expect(ty, rec, n);
            for (int k = 0; k < vals.Length; k++)
            {
                TypeDef ctor = fam.Ctors.First(c => c.FieldIndex(n.Names[k]) >= 0);
                Expect(FieldType(ctor, ctor.FieldIndex(n.Names[k]), map), vals[k], n);
            }
        }
        Family? owner = Owner(rec, cands, n);
        if (owner != null) Act(owner);
        else ctx.Deferred.Add(new Deferred
        {
            At = n, Arg = rec, Cands = cands, Field = FieldDisp(cands[0], n.Names[0]), Act = Act,
        });
        Push(f, rec);
    }

    void PatType(Pat p, Ty s, Dictionary<string, Ty> env, Node at)
    {
        if (p.List)
        {
            var el = new TV();
            Expect(Seq(ListK, el), s, at);
            if (p.Subs.Count == 2)
            {
                PatType(p.Subs[0], el, env, at);
                PatType(p.Subs[1], Seq(ListK, el), env, at);
            }
            return;
        }
        if (p.Type != null)
        {
            TypeDef? td = prog.FindType(p.Type);
            Family? fam = td == null ? null : FamilyOf(td);
            if (td == null || fam == null) { Silently($"pattern on {p.Type}"); return; }
            (TC ty, Dictionary<string, Ty> map) = Instantiate(fam);
            Expect(ty, s, at);
            for (int i = 0; i < p.Subs.Count && i < td.Fields.Count; i++)
                PatType(p.Subs[i], FieldType(td, i, map), env, at);
            return;
        }
        env[p.Name!] = s;
    }

    // ---- families ------------------------------------------------------

    readonly Dictionary<string, Family> families = new();
    readonly Dictionary<TypeDef, Family> ctorFamily = new(ReferenceEqualityComparer.Instance);
    int recordCounter;

    bool IsProgramType(TypeDef td) => prog.Types.Any(t => ReferenceEquals(t, td));

    Family? FamilyOf(TypeDef td)
    {
        if (ctorFamily.TryGetValue(td, out Family? got)) return got;
        bool own = IsProgramType(td);
        if (td.Union != null)
        {
            if (own && prog.Unions.TryGetValue(td.Union, out UnionDef? u))
                return UnionFamily("P:" + u.Name, u, v => prog.FindType(v), false);
            if (!own && prog.KnownUnions.TryGetValue(td.Union, out UnionDef? k))
                return UnionFamily("M:" + k.Name, k, v => prog.KnownShapes.GetValueOrDefault(v) ?? FindExternal(v), true);
        }
        var fam = new Family { Key = $"R:{td.Name}#{recordCounter++}", Disp = td.Disp ?? td.Name, Machine = !own };
        fam.Ctors.Add(td);
        Finalize(fam);
        return fam;
    }

    TypeDef? FindExternal(string name) =>
        prog.ExternalTypes.Values.Select(x => x.Shape).FirstOrDefault(s => s.Name == name);

    Family UnionFamily(string key, UnionDef u, Func<string, TypeDef?> ctorOf, bool machine)
    {
        if (families.TryGetValue(key, out Family? f)) return f;
        f = new Family { Key = key, Disp = u.Disp ?? u.Name, Machine = machine };
        foreach (string v in u.Variants)
            if (ctorOf(v) is TypeDef td) f.Ctors.Add(td);
        Finalize(f);
        return f;
    }

    void Finalize(Family f)
    {
        families[f.Key] = f;
        foreach (TypeDef c in f.Ctors)
        {
            ctorFamily[c] = f;
            for (int i = 0; i < c.Fields.Count; i++)
            {
                TypeExpr? te = c.FieldType(i);
                if (te == null) AddParam(f, "@" + c.Fields[i]);
                else foreach (string v in VarNames(te)) AddParam(f, v);
            }
        }
    }

    static void AddParam(Family f, string p) { if (!f.Params.Contains(p)) f.Params.Add(p); }

    static IEnumerable<string> VarNames(TypeExpr e)
    {
        if (e.Ins != null)
        {
            foreach (TypeExpr x in e.Ins.Concat(e.Outs!))
                foreach (string v in VarNames(x)) yield return v;
            yield break;
        }
        if (e.IsVar) yield return e.Name;
        if (e.Args != null)
            foreach (TypeExpr a in e.Args)
                foreach (string v in VarNames(a)) yield return v;
    }

    (TC Ty, Dictionary<string, Ty> Map) Instantiate(Family fam, Func<int, Ty?>? argOf = null)
    {
        var map = new Dictionary<string, Ty>();
        var args = new Ty[fam.Params.Count];
        for (int k = 0; k < args.Length; k++)
        {
            args[k] = argOf?.Invoke(k) ?? new TV();
            map[fam.Params[k]] = args[k];
        }
        return (new TC(fam.Key, args), map);
    }

    Ty FieldType(TypeDef ctor, int i, Dictionary<string, Ty> map)
    {
        TypeExpr? te = ctor.FieldType(i);
        if (te == null) return map["@" + ctor.Fields[i]];
        Mode mode = te.File != null ? Mode.Source : IsProgramType(ctor) ? Mode.Builtin : Mode.Manifest;
        return Convert(te, map, mode, false);
    }

    Family? FamilyNamed(string name, string? file, Mode mode)
    {
        if (mode == Mode.Manifest)
        {
            if (prog.KnownUnions.TryGetValue(name, out UnionDef? k))
                return UnionFamily("M:" + k.Name, k, v => prog.KnownShapes.GetValueOrDefault(v) ?? FindExternal(v), true);
            if (prog.KnownShapes.TryGetValue(name, out TypeDef? ks)) return FamilyOf(ks);
        }
        string r = mode == Mode.Source ? prog.ResolveName(name, file) : name;
        if (prog.Unions.TryGetValue(r, out UnionDef? u))
            return UnionFamily("P:" + u.Name, u, v => prog.FindType(v), false);
        if (prog.ExternalUnions.TryGetValue(r, out UnionDef? x))
            return UnionFamily("M:" + x.Name, x, v => prog.KnownShapes.GetValueOrDefault(v) ?? FindExternal(v), true);
        if (prog.FindType(r) is TypeDef td) return FamilyOf(td);
        return null;
    }

    // ---- annotations to types -----------------------------------------

    static TC Seq(Ty kind, Ty item) => new("@SEQ", kind, item);

    readonly HashSet<(string?, int, int)> reportedTypes = new();

    Ty Convert(TypeExpr e, Dictionary<string, Ty> vars, Mode mode, bool report)
    {
        if (e.IsEffect)
            return new TF(e.Ins!.Select(x => Convert(x, vars, mode, report)).ToList(),
                          e.Outs!.Select(x => Convert(x, vars, mode, report)).ToList());
        Ty ArgOr(int k) => e.Args != null && k < e.Args.Count ? Convert(e.Args[k], vars, mode, report) : new TV();
        if (e.IsVar)
        {
            if (!vars.TryGetValue(e.Name, out Ty? v))
            {
                v = new TV(mode != Mode.Source && e.Name.StartsWith("ord", StringComparison.Ordinal)
                    ? VarKind.Ord : VarKind.Any);
                vars[e.Name] = v;
            }
            if (e.Args is { Count: > 0 })
            {
                if (Prune(v) is TV tv && tv.Kind == VarKind.Any) tv.Kind = VarKind.Seq;
                return Seq(v, ArgOr(0));
            }
            return v;
        }
        switch (e.Name)
        {
            case "NUMBER": return Num;
            case "STRING": return Str;
            case "BOOLEAN": return Bool;
            case "BYTES": return Bytes;
            case "IMAGE": return Image;
            case "SCRIBBLER": return Scrib;
            case "LIST": return Seq(ListK, ArgOr(0));
            case "ARRAY": return Seq(ArrayK, ArgOr(0));
            case "SEQ": return Seq(new TV(VarKind.Seq), ArgOr(0));
        }
        Family? fam = FamilyNamed(e.Name, e.File, mode);
        if (fam != null)
            return Instantiate(fam, k => e.Args != null && k < e.Args.Count ? ArgOr(k) : null).Ty;
        if (report && reportedTypes.Add((e.File, e.Line, e.Col)))
        {
            string disp = e.Disp ?? e.Name;
            string text = $"unknown type: {disp}";
            if (prog.Unseeded.TryGetValue(e.Name, out (string Declares, string? Via) a))
            {
                string via = a.Via == null ? "" : $", which {a.Via} includes but does not export";
                text += $". It is declared in {a.Declares}{via}. Add: Include \"{a.Declares}\"";
            }
            else if (TypeChecker.MachineTypeIndex().TryGetValue(e.Name, out string? src))
                text += $". It is declared in {src}. Add: Include \"{src}\"";
            ReportAt(e.File, e.Line, e.Col, text);
        }
        return new TV();
    }

    // ---- unification ---------------------------------------------------

    static Ty Prune(Ty t)
    {
        while (t is TV { Ref: not null } v) t = v.Ref!;
        return t;
    }

    void Unify(Ty a, Ty b)
    {
        a = Prune(a);
        b = Prune(b);
        if (ReferenceEquals(a, b)) return;
        if (a is TV va) { Bind(va, b); return; }
        if (b is TV vb) { Bind(vb, a); return; }
        if (a is TC ca && b is TC cb)
        {
            if (ca.Name != cb.Name || ca.Args.Length != cb.Args.Length) throw new Mismatch();
            for (int i = 0; i < ca.Args.Length; i++) Unify(ca.Args[i], cb.Args[i]);
            return;
        }
        if (a is TF fa && b is TF fb) { UnifyFn(fa, fb); return; }
        throw new Mismatch();
    }

    /// <summary>Two quotation types agree when they agree on what they do
    /// to the top of the stack: [ a -- b ] is also [ x a -- x b ] for any
    /// x below, so the shorter is extended with the same fresh items on
    /// both sides. One that always ends in an error agrees with any.</summary>
    void UnifyFn(TF a, TF b)
    {
        if (a.Div || b.Div)
        {
            int n = Math.Min(a.Ins.Count, b.Ins.Count);
            for (int i = 1; i <= n; i++) Unify(a.Ins[^i], b.Ins[^i]);
            if (a.Div && b.Div) return;
            return;
        }
        if (a.Ins.Count - a.Outs.Count != b.Ins.Count - b.Outs.Count) throw new Mismatch();
        List<Ty> ai = a.Ins, ao = a.Outs, bi = b.Ins, bo = b.Outs;
        int d = ai.Count - bi.Count;
        if (d > 0) (bi, bo) = Pad(bi, bo, d);
        else if (d < 0) (ai, ao) = Pad(ai, ao, -d);
        for (int i = 0; i < ai.Count; i++) Unify(ai[i], bi[i]);
        for (int i = 0; i < ao.Count; i++) Unify(ao[i], bo[i]);
    }

    static (List<Ty>, List<Ty>) Pad(List<Ty> ins, List<Ty> outs, int k)
    {
        var extra = Enumerable.Range(0, k).Select(_ => (Ty)new TV()).ToList();
        return (extra.Concat(ins).ToList(), extra.Concat(outs).ToList());
    }

    static void Bind(TV v, Ty t)
    {
        if (t is TV w)
        {
            w.Kind = MergeKind(v.Kind, w.Kind);
            v.Ref = w;
            return;
        }
        if (Occurs(v, t)) throw new Mismatch();
        if (v.Kind == VarKind.Ord && !(t is TC { Name: "NUMBER" or "STRING" })) throw new Mismatch();
        if (v.Kind == VarKind.Seq && !(t is TC { Name: "@LIST" or "@ARRAY" })) throw new Mismatch();
        v.Ref = t;
    }

    static VarKind MergeKind(VarKind a, VarKind b)
    {
        if (a == b || b == VarKind.Any) return a;
        if (a == VarKind.Any) return b;
        throw new Mismatch();
    }

    static bool Occurs(TV v, Ty t)
    {
        t = Prune(t);
        if (ReferenceEquals(t, v)) return true;
        return t switch
        {
            TC c => c.Args.Any(x => Occurs(v, x)),
            TF f => f.Ins.Any(x => Occurs(v, x)) || f.Outs.Any(x => Occurs(v, x)),
            _ => false,
        };
    }

    // ---- schemes -------------------------------------------------------

    static Scheme Generalize(Ty t)
    {
        var free = new HashSet<TV>();
        void Walk(Ty x)
        {
            x = Prune(x);
            switch (x)
            {
                case TV v: free.Add(v); break;
                case TC c: foreach (Ty a in c.Args) Walk(a); break;
                case TF f: foreach (Ty a in f.Ins) Walk(a); foreach (Ty a in f.Outs) Walk(a); break;
            }
        }
        Walk(t);
        return new Scheme(t, free);
    }

    static Ty Instantiate(Scheme s)
    {
        var map = new Dictionary<TV, TV>();
        Ty Copy(Ty x)
        {
            x = Prune(x);
            switch (x)
            {
                case TV v:
                    if (!s.Generic.Contains(v)) return v;
                    if (!map.TryGetValue(v, out TV? n)) map[v] = n = new TV(v.Kind);
                    return n;
                case TC c:
                    return c.Args.Length == 0 ? c : new TC(c.Name, c.Args.Select(Copy).ToArray());
                case TF f:
                    return new TF(f.Ins.Select(Copy).ToList(), f.Outs.Select(Copy).ToList(), f.Div);
            }
            return x;
        }
        return Copy(s.Body);
    }

    // ---- showing a type ------------------------------------------------

    string Show(Ty t) => Show(t, new Dictionary<TV, string>(), manifest: false);

    string ShowSeq(List<Ty> ts) =>
        ts.Count == 0 ? "nothing" : string.Join(" ", ts.Select(x => Show(x)));

    /// <summary>A type as an annotation writes it. For a manifest, a List
    /// or array left open keeps its variable's name, so two that must be
    /// the same kind stay so, and <see cref="TypeExpr.Parse"/> reads it
    /// back; elsewhere it reads Seq, as an annotation writes it.</summary>
    string Show(Ty t, Dictionary<TV, string> names, bool manifest)
    {
        t = Prune(t);
        switch (t)
        {
            case TV v:
                if (!names.TryGetValue(v, out string? nm))
                {
                    string prefix = v.Kind switch { VarKind.Ord => "ord", VarKind.Seq => "s", _ => "t" };
                    nm = prefix + (names.Count + 1);
                    names[v] = nm;
                }
                return nm;
            case TC c:
                if (PrimDisp.TryGetValue(c.Name, out string? p)) return p;
                if (c.Name == "@SEQ")
                {
                    Ty k = Prune(c.Args[0]);
                    string head = k is TC kc ? (kc.Name == "@LIST" ? "List" : "Array")
                        : manifest ? Show(k, names, manifest) : "Seq";
                    return head + " Of " + Show(c.Args[1], names, manifest);
                }
                string disp = families.TryGetValue(c.Name, out Family? fam) ? fam.Disp : c.Name;
                if (c.Args.Length == 0) return disp;
                if (c.Args.Length == 1) return disp + " Of " + Show(c.Args[0], names, manifest);
                return disp + " Of ( " + string.Join(" ", c.Args.Select(a => Show(a, names, manifest))) + " )";
            case TF f:
                var parts = new List<string> { "[" };
                parts.AddRange(f.Ins.Select(x => Show(x, names, manifest)));
                parts.Add("--");
                parts.AddRange(f.Outs.Select(x => Show(x, names, manifest)));
                parts.Add("]");
                return string.Join(" ", parts);
        }
        return "?";
    }
}
