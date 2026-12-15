// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Globalization;
using System.Text;
using Shoddy.Runtime;

namespace Shoddy.Compiler;

/// <summary>
/// The weave: emits C# source from a parsed program. Word resolution
/// (case-folded env → globals → defs → machine defs → constructors →
/// builtins → field accessors) happens here, at compile time, mirroring
/// the interpreter's runtime order. TAKE bindings become C# locals — CLR
/// closures replace the captured-environment machinery — and a rebind
/// allocates a fresh local so existing closures keep seeing the old
/// value, exactly like the immutable env chain. Self-tail-recursion
/// compiles to `continue` in a `while (true)` loop: arguments travel on
/// the value stack, so the tail call is just a jump back to the def's
/// own TAKE. Every other call in tail position is a jump too: the body
/// hands the engine the function to run next (Engine.JumpTo) and
/// returns, and the nearest caller that is waiting for a result runs it
/// (Engine.Land). That is one mechanism for a Def of this weave, a word
/// of a compiled machine, and the function CALL or IFTE chose, and the
/// body of a quotation has tail positions as the body of a Def has.
///
/// Two output shapes: a program (static class Woven with Run/Main) or a
/// machine (a public static class under Shoddy.Machines with its manifest
/// as assembly attributes). Every def takes the Engine as a parameter,
/// so machine methods run against whatever program instantiates them.
/// </summary>
public sealed class CodeGen
{
    readonly ShoddyProgram prog;
    readonly string? machineClass;      // short class name; null = program
    readonly StringBuilder sb = new();
    int ind;

    readonly Dictionary<string, string> defIds = new();     // internal defs: the entry methods
    readonly Dictionary<string, string> bodyIds = new();    // internal defs: the body methods
    readonly Dictionary<string, string> jumpIds = new();    // internal defs: the body as a delegate, to jump to
    string? tailExit;                   // what a quotation body does before it jumps away
    readonly Dictionary<string, string> typeExpr = new();   // any type -> C# expr
    readonly Dictionary<string, string> typeField = new();  // internal type -> member
    readonly Dictionary<string, string> globalIds = new();
    readonly HashSet<string> usedIds = new() { "MT", "Run", "Main", "rt" };

    // during initQuot emission: which globals are assigned so far, so a
    // forward reference resolves the way the interpreter's env would
    readonly HashSet<string> assignedGlobals = new();
    bool inInit;

    int siteN, localN, tmpN;

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // Debug (perch) mode: emit rt.Dbg line hooks, Enter/Exit frames,
    // Bind/Mark/Release for the variables view. Output is unchanged —
    // only the instrumentation calls are added.
    readonly bool debug;
    // `mill weave --allow-net`: the woven program's own Main grants the
    // network. Nothing at run time can grant it otherwise.
    readonly bool allowNet;
    readonly IReadOnlyList<MachineInfo>? deps;
    // A machine's own source file, when weaving one. Only names declared
    // *here* go in the manifest: what a machine includes is its own
    // business, and a spliced dependency's words are not this machine's
    // to export. Without this, whether a dependency happened to be
    // compiled decided the exported surface — the same source producing
    // two different public interfaces.
    readonly string? ownFile;
    // Where the machine's sources will sit relative to the folder its
    // DLL is loaded from, once installed: ../../machines for a library
    // carried in a toolchain's lib/debug/. Null means the woven paths
    // stand as they are.
    readonly string? dbgSourceDir;
    // A standalone weave is a whole C# file: usings and a file-scoped
    // namespace. A library unit is one class among many in one file, so
    // it opens and closes its namespace as a block and leaves the
    // usings to the Header written once ahead of them.
    readonly bool standalone;
    readonly List<(string Name, string Id, Lint.DefEffect? Effect)> manifestDefs = new();
    readonly List<TypeDef> manifestTypes = new();
    readonly Dictionary<string, int> fileIds = new();
    readonly List<string> fileList = new();

    /// <summary>Was this name declared in the machine's own source, rather
    /// than in a file it included? Only those belong in the manifest.
    ///
    /// Unknown names answer true: every Def, Type and Let is recorded by
    /// the parser, so a miss means a name this rule was never meant to
    /// judge, and the safe direction is to keep exporting it.
    ///
    /// Note this treats *any* spliced include as a dependency. Machines in
    /// the tree are single-file, so that is exact today; a machine later
    /// split across sibling files would need its own files distinguished
    /// from the machines it includes.</summary>
    bool DeclaredHere(string name)
    {
        // The language's types belong to no machine. Exporting them would
        // give a consumer two SOMEs — its own predeclared one and this
        // machine's — which is the reference-identity failure Prelude
        // exists to prevent.
        if (Prelude.Declares(name)) return false;
        if (ownFile == null) return true;                     // not weaving a machine
        if (!prog.Sites.TryGetValue(name, out DeclSite s)) return true;
        if (s.File == null) return true;
        return string.Equals(Path.GetFullPath(s.File), ownFile,
                             StringComparison.OrdinalIgnoreCase);
    }

    public CodeGen(ShoddyProgram prog, string? machineClass, bool debug,
                   IReadOnlyList<MachineInfo>? deps = null, string? ownFile = null,
                   string? dbgSourceDir = null, bool standalone = true, bool allowNet = false)
    {
        this.prog = prog;
        this.machineClass = machineClass;
        this.debug = debug;
        this.allowNet = allowNet;
        this.deps = deps;
        this.ownFile = ownFile == null ? null : Path.GetFullPath(ownFile);
        this.dbgSourceDir = dbgSourceDir;
        this.standalone = standalone;
        if (debug)
        {
            if (prog.InitQuot != null) CollectFiles(prog.InitQuot);
            foreach (Quot body in prog.Defs.Values) CollectFiles(body);
        }
    }

    void CollectFiles(Quot q)
    {
        foreach (Node n in q.Items)
        {
            if (n.File != null && !fileIds.ContainsKey(n.File))
            {
                fileIds[n.File] = fileList.Count;
                fileList.Add(n.File);
            }
            if (n.Q != null) CollectFiles(n.Q);
            if (n.ElseQ != null) CollectFiles(n.ElseQ);
        }
    }

    // ---- emission helpers ---------------------------------------------

    void W(string line)
    {
        if (line.Length > 0) sb.Append(' ', ind * 4);
        sb.Append(line).Append('\n');
    }

    void Open() { W("{"); ind++; }
    void Close(string suffix = "") { ind--; W("}" + suffix); }

    string Mangle(string prefix, string name)
    {
        var b = new StringBuilder(prefix);
        foreach (char c in name)
        {
            if (c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_') b.Append(c);
            else b.Append('x').Append(((int)c).ToString("X2"));
        }
        if (b.Length == 0 || b[0] is >= '0' and <= '9') b.Insert(0, '_');
        string id = b.ToString();
        string final = id;
        int n = 2;
        while (!usedIds.Add(final)) final = id + "_" + n++;
        return final;
    }

    internal static string StrLit(string s)
    {
        var b = new StringBuilder("\"");
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': b.Append("\\\""); break;
                case '\\': b.Append("\\\\"); break;
                case '\n': b.Append("\\n"); break;
                case '\t': b.Append("\\t"); break;
                case '\r': b.Append("\\r"); break;
                default:
                    if (c < ' ' || c > '\x7e') b.Append("\\u").Append(((int)c).ToString("X4"));
                    else b.Append(c);
                    break;
            }
        }
        return b.Append('"').ToString();
    }

    static string StrArr(IEnumerable<string> ss) =>
        $"new string[] {{ {string.Join(", ", ss.Select(StrLit))} }}";

    static string NumLit(double d) => d.ToString("R", Inv) + "d";

    static string Render(Node n)
    {
        var sw = new StringWriter();
        Printer.NodeRepr(sw, n);
        return sw.ToString();
    }

    // ---- scopes --------------------------------------------------------

    sealed class Scope
    {
        public readonly Dictionary<string, string> Map = new();
        public readonly Scope? Parent;
        public Scope(Scope? parent = null) => Parent = parent;

        public string? Find(string name)
        {
            for (Scope? s = this; s != null; s = s.Parent)
                if (s.Map.TryGetValue(name, out string? id)) return id;
            return null;
        }
    }

    /// <summary>The C# expression that reaches a declared type — a field
    /// of this class, of Prelude, or of the machine that declared it. Keyed
    /// by name because that is what typeExpr is keyed by, and a name can
    /// only mean one type in one weave.</summary>
    string? TypeRefOf(TypeDef t) => typeExpr.GetValueOrDefault(t.Name);

    bool GlobalVisible(string name) =>
        globalIds.ContainsKey(name) && (!inInit || assignedGlobals.Contains(name));

    /// <summary>A file id as emitted: absolute for a program (its
    /// preamble registers at offset 0), offset by the per-engine base
    /// for an instrumented machine (each word's prologue binds _fb).</summary>
    string Fid(int id) => machineClass != null && debug ? $"_fb + {id}" : id.ToString();

    /// <summary>The name a stop in code from <paramref name="file"/> is
    /// placed in: the file's own name, never its folder, so a woven program
    /// is the same wherever it was built. Null in a debug weave, whose
    /// debugger places every stop itself.</summary>
    string? Tag(string? file) => debug || file == null ? null : Path.GetFileName(file);

    /// <summary>The catch that places a stop in the file of the code that
    /// raised it. Every body and every quotation has one, so the innermost
    /// piece of woven code names its own file, and a stop that already
    /// names one passes through.</summary>
    static string TagCatch(string tag) =>
        $"catch (ShoddyError __e) when (__e.File == null) {{ throw __e.In({StrLit(tag)}); }}";

    /// <summary>The file argument a Def's entry passes to Deepen: the
    /// file's name, for a Def outside the program's own file.</summary>
    string DeepFile(string? file) =>
        file == null || (machineClass == null && file == prog.MainFile) ? "" : $", {StrLit(Path.GetFileName(file))}";

    // ---- top level -----------------------------------------------------

    public string Generate()
    {
        bool machine = machineClass != null;
        if (!machine && prog.FindDef("MAIN") == null)
            throw new ShoddyError(0, "no DEF MAIN found");
        if (machine) usedIds.Add(machineClass!);

        foreach (TypeDef t in prog.Types)
        {
            // The language's own types are reached, never minted. Record
            // identity is by reference, so a local copy of SOME would not
            // match a Some that crossed a machine boundary.
            string? pre = Prelude.FieldRefFor(t.Name);
            if (pre != null) { typeExpr[t.Name] = pre; continue; }
            string f = machine ? Mangle("", t.Name) : Mangle("T_", t.Name);
            typeField[t.Name] = f;
            typeExpr[t.Name] = f;
        }
        foreach ((string name, ExternalType et) in prog.ExternalTypes)
            typeExpr[name] = et.FieldRef;
        foreach (string name in prog.Defs.Keys)
        {
            defIds[name] = machine ? Mangle("", name) : Mangle("D_", name);
            bodyIds[name] = Mangle("B_", name);
            // The entry's name and JumpSuffix. A mangled name holds no
            // lower-case letter but x, so this is no other member's name,
            // and a weave that links a machine finds it from the entry.
            jumpIds[name] = defIds[name] + JumpSuffix;
        }
        if (prog.InitQuot != null)
            foreach (Node n in prog.InitQuot.Items)
                if (n.T == NType.Take)
                    foreach (string name in n.Names)
                        globalIds[name] = Mangle("G_", name);

        // A machine has no Run, so it has no init phase to assign a global
        // in — which is what the refusal that used to stand here was really
        // about. A CONSTANT needs no init phase: it is folded now and
        // emitted as a static field initializer, beside the TypeDef fields
        // that have always been built the same way. Anything that is not a
        // constant is still refused, by MachineConstants.Fold, in a message
        // that names the offending word rather than the feature.
        //
        // Folded here, after typeExpr, because a constant may be a record
        // and the emission needs the C# expression that reaches its type.
        List<MachineConstants.Constant> constants = new();
        if (machine && prog.InitQuot != null)
            constants = MachineConstants.Fold(prog, TypeRefOf);

        if (standalone) W(Header);
        if (machine)
        {
            // One class per machine, under Shoddy.Machines. A woven core is
            // the only class in its assembly and gets the file-scoped
            // namespace; a library unit is one of many in one file, so it
            // opens a namespace block and closes it after the class.
            if (standalone) W("namespace Shoddy.Machines;");
            else { W("namespace Shoddy.Machines"); Open(); }
            W("");
            // The manifest, on the class: the source the machine came
            // from; the machines its Include chain reaches (declared, so
            // a pure re-export survives Roslyn dropping an unused
            // reference); each word with its stack effect when the linter
            // could infer one, so downstream programs get their machine
            // calls depth-checked without reading the source; and each
            // type it declares. Each word and field carries its type, as the
            // type checker found it, so a program that includes the machine
            // is checked against it without reading the source.
            if (!prog.Checked) TypeChecker.Check(prog, ownFile);
            W($"[ShoddyMachine({StrLit(ownFile == null ? "" : Path.GetFileName(ownFile))}, Typed = true)]");
            if (deps != null)
                foreach (MachineInfo dm in deps)
                    W($"[ShoddyDependsOn({StrLit(dm.ClassName)})]");
            Dictionary<string, Lint.DefEffect> fx = Lint.DefEffects(prog);
            foreach ((string name, string id) in defIds)
            {
                if (!DeclaredHere(name)) continue;
                string type = prog.DefTypes.TryGetValue(name, out string? dt) ? $", Type = {StrLit(dt)}" : "";
                if (fx.TryGetValue(name, out Lint.DefEffect e))
                {
                    manifestDefs.Add((name, id, e));
                    W($"[ShoddyDef({StrLit(name)}, {StrLit(id)}, Pops = {e.Pops}, Pushes = {e.Pushes}{type})]");
                }
                else
                {
                    manifestDefs.Add((name, id, null));
                    W($"[ShoddyDef({StrLit(name)}, {StrLit(id)}{type})]");
                }
            }
            foreach (TypeDef t in prog.Types)
            {
                if (!DeclaredHere(t.Name)) continue;
                manifestTypes.Add(t);
                string union = t.Union == null ? ""
                    : $", Union = {StrLit(t.Union)}, UnionDisp = {StrLit(UnionDisp(t.Union))}";
                W($"[ShoddyType({StrLit(t.Name)}, {StrLit(t.Disp ?? t.Name)}, " +
                  $"{StrLit(typeField[t.Name])}, {StrArr(t.Fields)}, {StrArr(t.FDisp)}, " +
                  $"FieldTypes = {StrArr(FieldTexts(t))}{union})]");
            }
            W($"public static class {machineClass}");
        }
        else
        {
            W("public static class Woven");
        }
        Open();
        W("static TypeDef MT(string name, string disp, string[] fields, string[] fdisp)");
        Open();
        W("var t = new TypeDef { Name = name, Disp = disp };");
        W("for (int i = 0; i < fields.Length; i++) { t.Fields.Add(fields[i]); t.FDisp.Add(fdisp[i]); }");
        W("return t;");
        Close();
        W("");
        if (constants.Count > 0)
        {
            // A constant list, built the way the runtime builds one: a
            // chain of cells whose head is its identity, so a constant list
            // is indistinguishable from one a program made. No Engine is
            // touched, which is what lets it run in a static field
            // initializer.
            W("static Value CList(params Value[] vs) => Value.OfList(Cell.FromValues(vs));");
            W("");
        }
        // TYPES BEFORE CONSTANTS, AND THIS IS A CONTRACT. A constant built
        // from a type constructor emits Value.OfRec(T_POINT, …), which
        // reads another static field of this same class, and C# runs static
        // field initializers in declaration order: emitted the other way
        // round, T_POINT is null at class load and the failure is a
        // NullReferenceException with nothing pointing at the cause. A
        // Prelude type or another machine's type is safe for a different
        // reason — the CLR runs that class's initializer before the field
        // is read — so only this same-class case needs the ordering.
        int emitted = 0;
        foreach (TypeDef t in prog.Types)
        {
            if (Prelude.Declares(t.Name)) continue;      // reached, not minted
            W($"{(machine || debug ? "public " : "")}static readonly TypeDef {typeField[t.Name]} = " +
              $"MT({StrLit(t.Name)}, {StrLit(t.Disp ?? t.Name)}, {StrArr(t.Fields)}, {StrArr(t.FDisp)});");
            emitted++;
        }
        if (emitted > 0) W("");
        if (machine)
        {
            // One value per process, shared and immutable — that sharing is
            // the point, not a hazard tolerated: it is what makes identity
            // stable, and re-minting per Engine would reopen the hole this
            // exists to close. No `public`: a Let declares a value, not a
            // word, so nothing crosses the manifest. A machine publishes a
            // constant with a Def that returns it.  <-- constants after types
            foreach (MachineConstants.Constant c in constants)
                W($"static readonly Value {globalIds[c.Name]} = {c.Expr};");
        }
        else
        {
            foreach (string g in globalIds.Values)
                W($"static Value {g};");
        }
        if (globalIds.Count > 0) W("");

        // An instrumented machine has no preamble to register its file
        // table, so the table is a class static and every word appends
        // it (once per engine) on entry, carrying the offset in each
        // frame — the per-assembly scheme that lets a debug program and
        // any number of debug machines share one engine's table (D6).
        //
        // Each path is written relative to the folder the DLL will be
        // loaded from (dbgSourceDir, which the caller knows: ../../machines
        // from a toolchain's lib/debug/), and resolved there at run time
        // (Engine.SourcesBeside), because the folder a library is built in
        // and the folder it is installed in are different places. '/'
        // throughout, so a weave made on Windows and one made elsewhere
        // carry the same text. A file from outside the machine's own
        // folder keeps its woven path.
        if (debug && machine)
        {
            if (dbgSourceDir == null || ownFile == null)
                W($"static readonly string[] __DbgFiles = {StrArr(fileList)};");
            else
            {
                string ownDir = Path.GetDirectoryName(ownFile) ?? "";
                string prefix = dbgSourceDir is "" or "." ? "" : dbgSourceDir.TrimEnd('/') + "/";
                IEnumerable<string> relative = fileList.Select(f =>
                    string.Equals(Path.GetDirectoryName(Path.GetFullPath(f)) ?? "", ownDir,
                                  StringComparison.OrdinalIgnoreCase)
                        ? prefix + Path.GetFileName(f)
                        : f);
                W($"static readonly string[] __DbgFiles = global::Shoddy.Runtime.Engine.SourcesBeside(" +
                  $"typeof({machineClass}).Assembly, {StrArr(relative)}, {StrArr(fileList)});");
            }
            W("");
        }

        // A debug weave makes every Def's entry and every type public (a
        // machine's always are): the debugger evaluates an expression by
        // weaving it as a Def of its own that calls into this assembly.
        //
        // Every Def is two methods. The ENTRY keeps the Def's name and
        // signature, so manifests, hosting and the perch see what they
        // always saw. The BODY returns when it has finished, or when it
        // has handed the engine the function it called in tail position,
        // with that call's arguments left on the value stack. The entry
        // runs its body and then whatever was handed over, until nothing
        // is, so a tail call is a return and a jump and not a frame. In
        // a debug weave the frame a tail call leaves is popped before
        // the next is pushed, which is what a debugger of jumped-to code
        // should show. The entry first counts the call and checks the
        // stack that is left, so a deep run of ordinary calls is a Shoddy
        // stop.
        foreach ((string name, Quot body) in prog.Defs)
        {
            W("[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
            W($"{(machine || debug ? "public " : "")}static void {defIds[name]}(Engine rt)  // {name}");
            Open();
            W($"rt.Deepen({(body.Items.Count > 0 ? body.Items[0].Line : 0)}{DeepFile(body.Items.Count > 0 ? body.Items[0].File : null)});");
            // A debug weave is also run by the debugger's evaluator, which
            // goes on after an error, so its count is put back whatever
            // happens.
            if (debug) { W("try"); Open(); }
            W($"{bodyIds[name]}(rt);");
            W("if (rt.Jumping) rt.Land();");
            if (debug) { Close(); W("finally { rt.Rise(); }"); }
            else W("rt.Rise();");
            Close();
            W("");
            W($"{(machine || debug ? "public " : "")}static readonly Action<Engine> {jumpIds[name]} = {bodyIds[name]};");
            W($"static void {bodyIds[name]}(Engine rt)  // {name}: returns when done, or when it has named what runs next");
            Open();
            if (debug)
            {
                if (machine) W("int _fb = rt.FileBase(__DbgFiles);");
                Node? first = body.Items.Count > 0 ? body.Items[0] : null;
                int fid = first?.File != null ? fileIds[first.File] : 0;
                W($"rt.Enter({StrLit(name)}, {Fid(fid)}, {first?.Line ?? 0});");
                W("try");
                Open();
            }
            string? tag = Tag(body.Items.Count > 0 ? body.Items[0].File : null);
            if (tag != null) { W("try"); Open(); }
            W("while (true)");
            Open();
            if (debug) W("rt.Release(0);   // fresh bindings per (tail-call) iteration");
            EmitQuotBody(body, new Scope(), name);
            W("return;");
            Close();
            if (tag != null) { Close(); W(TagCatch(tag)); }
            if (debug)
            {
                Close();
                // Never catches: the filter reports a runtime error to the
                // debugger before this frame unwinds (Engine.DbgError).
                W("catch (Exception __e) when (rt.DbgError(__e)) { throw; }");
                W("finally { rt.Exit(); }");
            }
            Close();
            W("");
        }

        if (!machine)
        {
            // The three-argument Run is a host's (Mode T): the engine takes
            // the process's grants. The four-argument Run takes them given.
            W("public static int Run(TextWriter o, TextReader i, string[] args) => Run(o, i, args, Shoddy.Runtime.Grants.Process);");
            W("");
            W("public static int Run(TextWriter o, TextReader i, string[] args, Shoddy.Runtime.Grants grants)");
            Open();
            W("var rt = new Engine(o, i, args, grants);");
            if (debug)
            {
                W("rt.Sink = Engine.PendingSink;");
                W($"rt.Files({StrArr(fileList)});");
            }
            // The sound belongs to the run: it starts silent, at the
            // defaults, whatever a run before it left.
            W("BuzzerRegistry.RunStarts?.Invoke();");
            W("bool __returned = false;");
            W("try");
            Open();
            EmitInit();
            W($"{defIds["MAIN"]}(rt);");
            W("__returned = true;");
            W("return 0;");
            Close();
            // An error in a top-level Let has no Def frame to report it:
            // the program frame's filter does, before anything unwinds.
            if (debug) W("catch (Exception __e) when (rt.DbgError(__e)) { throw; }");
            // A stop in the program's own file gives its line, and a stop
            // in a file it includes gives that file and the line.
            W("catch (ShoddyError e)");
            Open();
            W("Console.Error.Write(\"ERROR\");");
            W($"if (e.Line > 0) Console.Error.Write(e.File == null || e.File == {StrLit(Tag(prog.MainFile) ?? "")} " +
              "? \" (line \" + e.Line + \")\" : \" (\" + e.File + \":\" + e.Line + \")\");");
            W("Console.Error.WriteLine(\": \" + e.Message);");
            W("return 1;");
            Close();
            // Every handle the program left open is closed when it ends,
            // however it ends, so what it wrote reaches the file. Held
            // notes stop, and when Main returned, the rest of the sound
            // plays to its end before the run is over.
            W("finally { rt.CloseAll(); BuzzerRegistry.RunEnds?.Invoke(__returned); }");
            Close();
            W("");
            // The program runs on a thread with the program stack
            // (Engine.ProgramStackBytes), as every other launcher gives it.
            // The process main thread's 1 MB is what made a recursion
            // twenty thousand deep a process kill.
            W("public static int Main()");
            Open();
            W("Engine.OwnsProcess = true;");
            W("Engine.CloseOnExit();");
            W("Engine.Utf8Console();");
            W("int rc = 0;");
            // Every argument is the program's, and the grants are fixed at
            // weave time: no argument and no environment variable widens them.
            W($"var grants = Shoddy.Runtime.Grants.Mill(net: {(allowNet ? "true" : "false")});");
            W("var t = new System.Threading.Thread(() => rc = Run(Console.Out, Console.In, System.Environment.GetCommandLineArgs()[1..], grants), Engine.ProgramStackBytes);");
            W("t.Start();");
            W("t.Join();");
            W("return rc;");
            Close();
            W("");
        }
        Close();
        if (machine && !standalone) Close();      // the namespace block
        return sb.ToString();
    }

    void EmitInit()
    {
        if (prog.InitQuot == null) return;
        inInit = true;
        var sc = new Scope();
        (string File, int Line)? last = null;
        // The Lets of a file the program includes run inside a catch that
        // places a stop in that file.
        string? openTag = null;
        foreach (Node n in prog.InitQuot.Items)
        {
            string? tag = n.File == prog.MainFile ? null : Tag(n.File);
            if (tag != openTag)
            {
                if (openTag != null) { Close(); W(TagCatch(openTag)); }
                if (tag != null) { W("try"); Open(); }
                openTag = tag;
            }
            // Top-level lines are lines like any other: a breakpoint on a
            // top-level Let stops there, and stepping walks through them.
            if (debug && n.File != null && (last == null || last.Value != (n.File, n.Line)))
            {
                W($"rt.Dbg({Fid(fileIds[n.File])}, {n.Line});");
                EmitReloads(sc);
                last = (n.File, n.Line);
            }
            // A top-level Let binding. A Take of a hidden name is a value
            // the Let holds while it is worked out, and is a local.
            if (n.T == NType.Take && n.Names[0][0] != '\u0001')
            {
                for (int k = n.Names.Count - 1; k >= 0; k--)
                {
                    W($"{globalIds[n.Names[k]]} = rt.Pop({n.Line});");
                    if (debug)
                        W($"rt.BindGlobal({StrLit(n.Names[k])}, {globalIds[n.Names[k]]});");
                    assignedGlobals.Add(n.Names[k]);
                }
            }
            else
            {
                EmitNode(n, sc, null);
            }
        }
        if (openTag != null) { Close(); W(TagCatch(openTag)); }
        inInit = false;
    }

    // ---- statement emission --------------------------------------------

    void EmitQuotBody(Quot q, Scope sc, string? tailDef)
    {
        (string File, int Line)? last = null;    // per-block: branches re-hook
        for (int k = 0; k < q.Items.Count; k++)
        {
            Node n = q.Items[k];
            if (debug && n.File != null && (last == null || last.Value != (n.File, n.Line)))
            {
                W($"rt.Dbg({Fid(fileIds[n.File])}, {n.Line});");
                EmitReloads(sc);
                last = (n.File, n.Line);
            }
            EmitNode(n, sc, k == q.Items.Count - 1 ? tailDef : null);
        }
    }

    /// <summary>After a line hook: if the debugger set a variable while
    /// the program was stopped there, read every local in scope, and every
    /// top-level Let, back from the engine (Engine.TakeEdits). Locals are
    /// C# locals, so this is the only way a set variable reaches the
    /// program. A machine's top-level Lets are constants and are not
    /// reloaded.</summary>
    void EmitReloads(Scope sc)
    {
        var locals = new List<(string Name, string Id)>();
        var seen = new HashSet<string>();
        for (Scope? s = sc; s != null; s = s.Parent)
            foreach ((string name, string id) in s.Map)
                if (name[0] != '\u0001' && seen.Add(name))
                    locals.Add((name, id));
        if (locals.Count > 0)
        {
            W("if (rt.TakeEdits())");
            Open();
            foreach ((string name, string id) in locals)
                W($"{id} = rt.Reload({StrLit(name)}, {id});");
            Close();
        }
        if (machineClass != null) return;
        var globals = globalIds.Where(g => GlobalVisible(g.Key)).ToList();
        if (globals.Count > 0)
        {
            W("if (rt.TakeGlobalEdits())");
            Open();
            foreach ((string name, string id) in globals)
                W($"{id} = rt.ReloadGlobal({StrLit(name)}, {id});");
            Close();
        }
    }

    /// <summary>The C# member each of the program's own Defs is woven to,
    /// valid after <see cref="Generate"/>: the debugger's evaluator calls
    /// them from an expression it weaves separately.</summary>
    public IReadOnlyDictionary<string, string> DefMembers => defIds;

    /// <summary>The C# field each of the program's own types is woven
    /// to, valid after <see cref="Generate"/>.</summary>
    public IReadOnlyDictionary<string, string> TypeMembers => typeField;

    /// <summary>The top of every generated file: the warnings a weave
    /// trips on purpose, and the usings its code assumes. A standalone
    /// weave writes it itself; a library writes it once ahead of every
    /// unit.</summary>
    public const string Header =
        "// woven by mill: generated C#. Do not edit.\n" +
        "#pragma warning disable CS0162, CS0164, CS0219, CS8321\n" +
        "using System;\n" +
        "using System.Collections.Generic;\n" +
        "using System.IO;\n" +
        "using Shoddy.Runtime;\n";

    /// <summary>The manifest this weave put on its class, as the resolver
    /// would read it back from the DLL. Valid after <see cref="Generate"/>;
    /// a library being built seeds its next machine from this, before any
    /// assembly exists.</summary>
    public MachineInfo Manifest(string assemblyName, string dllPath)
    {
        var info = new MachineInfo
        {
            AssemblyName = assemblyName,
            DllPath = dllPath,
            ClassName = $"Shoddy.Machines.{machineClass}",
            Source = ownFile == null ? "" : Path.GetFileName(ownFile),
        };
        if (deps != null)
            foreach (MachineInfo dm in deps) info.DependsOn.Add(dm.ClassName);
        info.Typed = true;
        foreach ((string name, string id, Lint.DefEffect? e) in manifestDefs)
        {
            info.Defs[name] = id;
            if (e != null) info.DefEffects[name] = (e.Value.Pops, e.Value.Pushes);
            if (prog.DefTypes.TryGetValue(name, out string? dt)) info.DefTypes[name] = dt;
        }
        // The shapes as a program reading the DLL would build them: the
        // field types as text, every Type in them by its declared name.
        foreach (TypeDef t in manifestTypes)
            info.AddType(t.Name, t.Disp ?? t.Name, typeField[t.Name], t.Fields, t.FDisp,
                         FieldTexts(t), t.Union ?? "", t.Union == null ? "" : UnionDisp(t.Union));
        return info;
    }

    string[] FieldTexts(TypeDef t) =>
        prog.FieldTypeTexts.TryGetValue(t.Name, out string[]? texts) ? texts : t.Fields.Select(_ => "").ToArray();

    string UnionDisp(string union) =>
        prog.Unions.TryGetValue(union, out UnionDef? u) ? u.Disp ?? u.Name : union;

    void EmitNode(Node n, Scope sc, string? tailDef)
    {
        switch (n.T)
        {
            case NType.Num: W($"rt.PushNum({NumLit(n.Num)});"); return;
            case NType.Str: W($"rt.PushStr({StrLit(n.Str!)});"); return;
            case NType.Bool: W($"rt.PushBool({(n.BVal ? "true" : "false")});"); return;
            case NType.Quot: EmitQuotLiteral(n, sc); return;
            case NType.List: EmitList(n, sc); return;
            case NType.Take:
                for (int k = n.Names.Count - 1; k >= 0; k--)
                {
                    string id = $"v{localN++}_{Ident(n.Names[k])}";
                    W($"var {id} = rt.Pop({n.Line});");
                    sc.Map[n.Names[k]] = id;    // rebind = fresh local; old
                                                // closures keep the old one
                    if (debug && n.Names[k][0] != '\u0001')
                        W($"rt.Bind({StrLit(n.Names[k])}, {id});");
                }
                return;
            case NType.If:
            {
                W($"if (rt.PopBool({n.Line}, \"IF\"))");
                Open();
                int bm = tmpN++;
                if (debug) W($"int bm{bm} = rt.Mark();");
                EmitQuotBody(n.Q!, new Scope(sc), tailDef);
                if (debug) W($"rt.Release(bm{bm});");
                Close();
                W("else");
                Open();
                if (debug) W($"int bm{bm}e = rt.Mark();");
                EmitQuotBody(n.ElseQ!, new Scope(sc), tailDef);
                if (debug) W($"rt.Release(bm{bm}e);");
                Close();
                return;
            }
            case NType.With:
                W($"rt.With({n.Line}, {StrArr(n.Names)});");
                return;
            case NType.Pat: EmitPat(n, sc); return;
            case NType.Word: EmitWord(n, sc, tailDef); return;
            default:
                throw new ShoddyError(n.Line, $"internal: cannot weave node {n.T}");
        }
    }

    static string Ident(string name)
    {
        var b = new StringBuilder();
        foreach (char c in name)
            if (c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_') b.Append(c);
        return b.ToString();
    }

    /// <summary>A word that names more than one namespace's declaration is
    /// refused before it can fall through to a builtin or a field accessor,
    /// which would silently pick a meaning the writer did not choose.</summary>
    void RefuseAmbiguity(Node n)
    {
        List<string>? amb = prog.Ambiguity(n.Str!, n.File);
        if (amb == null) return;
        throw new ShoddyError(n.Line, n.File, ShoddyProgram.AmbiguityText(n.Str!, amb));
    }

    void EmitWord(Node n, Scope sc, string? tailDef)
    {
        string written = n.Str!;
        // Locals are looked up as written: a parameter is never namespaced.
        string? loc = sc.Find(written);
        if (loc != null) { W($"rt.Push({loc});"); return; }

        // Everything below is a top-level name, so it resolves through the
        // namespace the use site is written in.
        RefuseAmbiguity(n);
        string name = prog.ResolveName(written, n.File);

        if (GlobalVisible(name)) { W($"rt.Push({globalIds[name]});"); return; }
        if (defIds.TryGetValue(name, out string? d))
        {
            // tailDef is non-null exactly when this word is the last thing
            // a Def body or a quotation body does (If branches included):
            // a call there has nothing to come back to, so it is a jump.
            // It is the Def's own name in a Def body, and "" in a
            // quotation body, which has no loop of its own to go round.
            if (tailDef != null && name == tailDef) W("continue;  // self tail call: the loop replaces the call");
            else if (tailDef != null) EmitJump($"rt.JumpTo({jumpIds[name]});  // tail call to {name}");
            else W($"{d}(rt);");
            return;
        }
        if (prog.ExternalDefs.TryGetValue(name, out string? x))
        {
            if (tailDef != null) EmitJump($"rt.JumpTo({ExtJump(x)});  // tail call into a machine");
            else W($"{x}(rt);");
            return;
        }
        if (typeExpr.TryGetValue(name, out string? t)) { W($"rt.Ctor({t}, {n.Line});"); return; }
        if (Engine.BuiltinWords.Contains(name))
        {
            // CALL and IFTE in tail position hand over the function they
            // chose, as a call by name does.
            if (tailDef != null && name == "CALL") EmitJump($"rt.JumpCall({n.Line});");
            else if (tailDef != null && name == "IFTE") EmitJump($"rt.JumpIfte({n.Line});");
            else W($"rt.Op({StrLit(name)}, {n.Line});");
            return;
        }
        // The accessor word may be namespaced; the field it reads is not.
        if (prog.Accessors.TryGetValue(name, out string? fld) || prog.AnyTypeHasField(name))
            { W($"rt.Field({StrLit(fld ?? name)}, {n.Line});"); return; }
        // A word a machine declares but does not export is neither a typo
        // nor a name that might turn up at runtime — it is a missing
        // Include, and we know which one. Refuse it here rather than
        // deferring to rt.UnknownWord, because the linter only reports
        // what it can model: an unknown word inside a quotation of unknown
        // effect reaches this line unmentioned and dies mid-run instead.
        if (prog.Unseeded.TryGetValue(name, out (string Declares, string? Via) a))
        {
            string via = a.Via == null ? "" : $", which {a.Via} includes but does not export";
            throw new ShoddyError(n.Line, n.File,
                $"unknown word: {name}. It is declared in {a.Declares}{via}. " +
                $"Add: Include \"{a.Declares}\"");
        }
        W($"rt.UnknownWord({StrLit(name)}, {n.Line});");
    }

    /// <summary>A call in tail position: the body names what runs next
    /// and returns.</summary>
    void EmitJump(string handOver)
    {
        if (tailExit != null) W(tailExit);
        W(handOver);
        W("return;");
    }

    /// <summary>What every weave adds to the name of a Def's entry to
    /// name its body as a delegate: the thing a tail call jumps to.</summary>
    public const string JumpSuffix = "_jump";

    /// <summary>The body of a machine's word, to jump to. The entry would
    /// not do: it waits for its body's result, so a loop of jumps through
    /// it would add a frame each turn.</summary>
    static string ExtJump(string target) => target + JumpSuffix;

    void EmitList(Node n, Scope sc)
    {
        int t = tmpN++;
        Open();
        W($"var els{t} = new List<Value>();");
        foreach (Node el in n.Q!.Items)         // N_QUOT wrappers
        {
            Open();
            W($"int d{t} = rt.Depth;");
            EmitQuotBody(el.Q!, new Scope(sc), null);
            W($"els{t}.Add(rt.TakeOne(d{t}, {n.Line}));");
            Close();
        }
        W($"rt.PushList(els{t}, {n.Line});");
        Close();
    }

    /// <summary>A quotation literal: an item array for sequence ops and
    /// printing, and the whole body as one closure — items resolve without
    /// locals, exactly as the interpreter evaluates extracted items outside
    /// their quotation's environment. Each evaluation is a new function
    /// with an identity of its own (Engine.PushCQuot).</summary>
    void EmitQuotLiteral(Node n, Scope sc)
    {
        int s = siteN++;
        Open();
        W($"var it{s} = new QItem[{n.Q!.Items.Count}];");
        for (int k = 0; k < n.Q.Items.Count; k++)
            EmitQItem(n.Q.Items[k], $"it{s}[{k}]", sc);
        W($"rt.PushCQuot(it{s}, () =>");
        Open();
        if (debug) W($"int qm{s} = rt.Mark();");
        string? tag = Tag(n.File);
        if (tag != null) { W("try"); Open(); }
        // The last act of the body is in tail position, as a Def's is.
        string? outer = tailExit;
        tailExit = debug ? $"rt.Release(qm{s});" : null;
        EmitQuotBody(n.Q, new Scope(sc), "");
        tailExit = outer;
        if (tag != null) { Close(); W(TagCatch(tag)); }
        if (debug) W($"rt.Release(qm{s});");
        Close(");");
        Close();
    }

    void EmitQItem(Node item, string tgt, Scope sc)
    {
        switch (item.T)
        {
            case NType.Num: W($"{tgt} = QItem.OfValue(Value.OfNum({NumLit(item.Num)}));"); return;
            case NType.Str: W($"{tgt} = QItem.OfValue(Value.OfStr({StrLit(item.Str!)}));"); return;
            case NType.Bool: W($"{tgt} = QItem.OfValue(Value.OfBool({(item.BVal ? "true" : "false")}));"); return;
            case NType.Word:
            {
                RefuseAmbiguity(item);
                string name = prog.ResolveName(item.Str!, item.File);
                string act;
                if (GlobalVisible(name)) act = $"() => rt.Push({globalIds[name]})";
                else if (defIds.TryGetValue(name, out string? d)) act = $"() => {d}(rt)";
                else if (prog.ExternalDefs.TryGetValue(name, out string? x)) act = $"() => {x}(rt)";
                else if (typeExpr.TryGetValue(name, out string? t)) act = $"() => rt.Ctor({t}, {item.Line})";
                else if (Engine.BuiltinWords.Contains(name)) act = $"() => rt.Op({StrLit(name)}, {item.Line})";
                else if (prog.Accessors.TryGetValue(name, out string? qf))
                    act = $"() => rt.Field({StrLit(qf)}, {item.Line})";
                else if (prog.AnyTypeHasField(name)) act = $"() => rt.Field({StrLit(name)}, {item.Line})";
                else act = $"() => rt.UnknownWord({StrLit(name)}, {item.Line})";
                W($"{tgt} = QItem.OfCode({act}, {StrLit(name)});");
                return;
            }
            case NType.Quot:
                W($"{tgt} = QItem.OfCode(() =>");
                Open();
                EmitQuotLiteral(item, sc);
                Close($", {StrLit(Render(item))});");
                return;
            default:
                // IF/TAKE/... as extracted items are only meaningful through
                // the body closure; standalone evaluation is an error.
                W($"{tgt} = QItem.OfCode(() => rt.UnknownWord({StrLit(Render(item))}, {item.Line}), " +
                  $"{StrLit(Render(item))});");
                return;
        }
    }

    /// <summary>Pattern match: ( v -- bool ), binding binder names as
    /// fresh locals for the nodes that follow (guard and body).</summary>
    void EmitPat(Node n, Scope sc)
    {
        int t = tmpN++;
        var binders = new List<(string Name, string Id)>();
        CollectBinders(n.P!, binders);
        foreach ((string _, string id) in binders)
            W($"Value {id} = null;");
        W($"Value s{t} = rt.Pop({n.Line});");
        W($"bool m{t} = true;");
        W("do");
        Open();
        int bi = 0;
        GenMatch(n.P!, $"s{t}", t, binders, ref bi);
        Close(" while (false);");
        W($"rt.PushBool(m{t});");
        if (debug && binders.Count > 0)
        {
            W($"if (m{t})");
            Open();
            foreach ((string name, string id) in binders)
                W($"rt.Bind({StrLit(name)}, {id});");
            Close();
        }
        foreach ((string name, string id) in binders)
            sc.Map[name] = id;
    }

    void CollectBinders(Pat p, List<(string, string)> binders)
    {
        if (p.Type != null || p.List)
            foreach (Pat sub in p.Subs) CollectBinders(sub, binders);
        else
            binders.Add((p.Name!, $"v{localN++}_{Ident(p.Name!)}"));
    }

    void GenMatch(Pat p, string src, int t, List<(string Name, string Id)> binders, ref int bi)
    {
        if (p.List)
        {
            // Empty: a list with no cells. Prepend(head, tail): a list with
            // a value at its head — a quotation holding code matches
            // neither — whose head and tail then match their own patterns.
            if (p.Subs.Count == 0)
            {
                W($"if ({src}.T != VType.Quot || {src}.List.Length != 0) {{ m{t} = false; break; }}");
                return;
            }
            W($"if ({src}.T != VType.Quot || {src}.List.Length == 0 || {src}.List.Head.Lit == null) {{ m{t} = false; break; }}");
            string hv = $"s{t}_{tmpN++}";
            W($"var {hv} = {src}.List.Head.Lit;");
            GenMatch(p.Subs[0], hv, t, binders, ref bi);
            string tv = $"s{t}_{tmpN++}";
            W($"var {tv} = Value.OfList({src}.List.Tail);");
            GenMatch(p.Subs[1], tv, t, binders, ref bi);
            return;
        }
        if (p.Type == null)
        {
            W($"{binders[bi++].Id} = {src};");
            return;
        }
        W($"if ({src}.T != VType.Rec || !ReferenceEquals({src}.RType, {typeExpr[p.Type]})) {{ m{t} = false; break; }}");
        for (int k = 0; k < p.Subs.Count; k++)
        {
            Pat sub = p.Subs[k];
            if (sub.Type == null)
            {
                W($"{binders[bi++].Id} = {src}.Elems[{k}];");
            }
            else
            {
                string sv = $"s{t}_{tmpN++}";
                W($"var {sv} = {src}.Elems[{k}];");
                GenMatch(sub, sv, t, binders, ref bi);
            }
        }
    }
}
