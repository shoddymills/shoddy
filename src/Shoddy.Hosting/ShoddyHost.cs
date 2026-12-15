// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using Shoddy.Runtime;

namespace Shoddy.Hosting;

/// <summary>
/// Options a host supplies at load: where the engine's I/O goes, the
/// program arguments, and the resources behind granted capabilities.
/// The grant itself is build-time permission (ShoddyWeave's gate); the
/// resource is this run-time argument — the two are deliberately
/// separate things (C2.4a).
/// </summary>
public sealed class ShoddyHostOptions
{
    public TextWriter? Output { get; set; }
    public TextReader? Input { get; set; }
    public string[]? Args { get; set; }

    /// <summary>The capabilities this host's engine is granted, and no
    /// other engine: each one of terminal, clock, random, file, net,
    /// scribbler and buzzer (<see cref="Grants.Names"/>). Every one but
    /// net to begin with; add net with <c>Capabilities = { "net" }</c> in
    /// an initializer, and take one away with Remove. A plain word whose
    /// capability is not granted stops the program, naming the word and
    /// the capability, and a guarded word answers Err.</summary>
    public HashSet<string> Capabilities { get; } =
        new(Grants.Names.Where(n => n != "net"), StringComparer.OrdinalIgnoreCase);

    /// <summary>Root certificates a server's certificate may chain to,
    /// beside those the system trusts: for a host that runs its own
    /// certificate authority. A certificate whose name does not match is
    /// refused all the same. Nothing turns certificate checking off.</summary>
    public X509Certificate2Collection TrustedRoots { get; } = new();

    /// <summary>The directory the mill's files live under, and may not
    /// reach outside of. Validated to exist at load — a granted `file`
    /// capability with no root must fail here, at startup, not by
    /// writing beside the executable.
    ///
    /// IT IS A BOUNDARY, not merely a base. Every file word in the
    /// engine resolves its path against this directory and is refused if
    /// the result lands outside it — `..`, an absolute path elsewhere,
    /// and a symbolic link along the way all included. Before this it
    /// was only a base, and only for the paths a host resolved itself:
    /// the runtime resolved everything else against the process working
    /// directory, so `"../../elsewhere.png" PLOTSAVE` left the root
    /// behind. A host no longer needs to chdir for containment, and one
    /// that does gets the same answer.
    ///
    /// The boundary is not a defence against a hostile process sharing
    /// the root — see Shoddy.Runtime.FileRoot for exactly what it does
    /// and does not promise.</summary>
    public string? FileRoot { get; set; }
}

/// <summary>
/// Manifest-driven word lookup over woven machine assemblies: the Mode N
/// surface. Load reads each assembly's ShoddyDef manifest — attribute
/// reading only, no Roslyn, nothing from the toolchain (B2.4) — and owns
/// the one Engine the words run against. Words go one at a time: the
/// engine is a single value stack, not a thread-safe service.
/// </summary>
public sealed class ShoddyHost : IDisposable
{
    readonly Engine rt;
    readonly Dictionary<string, ShoddyWord> words = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Mills whose build granted `file`: registered by the
    /// wiring ShoddyWeave generates, so a Load that supplies no root
    /// fails here, at startup, with the mill named — never by silently
    /// writing beside the executable (C2.4a).</summary>
    static readonly List<string> FileRootNeeds = new();

    /// <summary>Called by generated wiring, not by hand: declares that
    /// this process's build granted `file` to <paramref name="mill"/>,
    /// so every Load must supply a FileRoot.</summary>
    public static void RequireFileRoot(string mill)
    {
        lock (FileRootNeeds) FileRootNeeds.Add(mill);
    }

    public static ShoddyHost Load(params Assembly[] machines) =>
        Load(new ShoddyHostOptions(), machines);

    /// <summary>Every machine each assembly carries: a woven core holds
    /// one, a library holds many. To take some of a library's machines
    /// and not the rest, pass <see cref="Pick"/>s instead.</summary>
    public static ShoddyHost Load(ShoddyHostOptions options, params Assembly[] machines)
    {
        if (machines is null) throw new ArgumentNullException(nameof(machines));
        return Load(options, machines.Select(a => (ShoddyMachinePick)a).ToArray());
    }

    /// <summary>One machine out of an assembly that carries several, by
    /// the name of its source: Pick(library, "reckoner").</summary>
    public static ShoddyMachinePick Pick(Assembly assembly, string machine)
    {
        if (assembly is null) throw new ArgumentNullException(nameof(assembly));
        if (string.IsNullOrEmpty(machine))
            throw new ArgumentException("a machine name is required", nameof(machine));
        return new ShoddyMachinePick(assembly, machine);
    }

    public static ShoddyHost Load(ShoddyHostOptions options, params ShoddyMachinePick[] machines)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (machines is null || machines.Length == 0)
            throw new ArgumentException("at least one machine assembly is required", nameof(machines));
        if (options.FileRoot != null && !Directory.Exists(options.FileRoot))
            throw new DirectoryNotFoundException(
                $"the file root '{options.FileRoot}' does not exist. A granted `file` " +
                "capability needs a real directory");
        CheckCapabilities(options);
        if (options.FileRoot is null)
        {
            lock (FileRootNeeds)
                if (FileRootNeeds.Count > 0)
                    throw new InvalidOperationException(
                        $"this project granted `file` to mill '{FileRootNeeds[0]}', so every " +
                        "ShoddyHost.Load must supply a FileRoot. The grant is permission given at build time, " +
                        "and the root is this argument given at run time (C2.4a). Set " +
                        "ShoddyHostOptions.FileRoot to the directory the mill's declared " +
                        "paths live under.");
        }
        return new ShoddyHost(options, machines);
    }

    /// <summary>The grants are checked at startup, so an unknown
    /// capability is the host's mistake, not the program's.</summary>
    static void CheckCapabilities(ShoddyHostOptions options)
    {
        foreach (string c in options.Capabilities)
            if (!Grants.Names.Contains(c, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException(
                    $"'{c}' is not a capability. The capabilities are: {string.Join(", ", Grants.Names)}",
                    nameof(options));
    }

    static Grants GrantsOf(ShoddyHostOptions options) =>
        new(options.Capabilities, options.FileRoot, options.TrustedRoots);

    ShoddyHost(ShoddyHostOptions options, ShoddyMachinePick[] machines)
    {
        // The engine takes exactly these grants, so a host that loads two
        // mills with different grants or roots gets two engines, each held
        // to its own.
        rt = new Engine(options.Output, options.Input, options.Args, GrantsOf(options));

        // Mirror the woven preamble's debug half: register an (empty)
        // file table — which also roots the frame stack, so a word from
        // an INSTRUMENTED machine weave can call rt.Dbg without dying —
        // and pick up a pending sink if a launcher installed one. A
        // release-woven machine touches none of this and pays nothing.
        rt.Files(Array.Empty<string>());
        if (Engine.PendingSink != null) rt.Sink = Engine.PendingSink;

        foreach (ShoddyMachinePick pick in machines)
            foreach (Type klass in pick.Classes())
                foreach (ShoddyDefAttribute d in klass.GetCustomAttributes<ShoddyDefAttribute>())
                {
                    MethodInfo? m = klass.GetMethod(d.Method,
                        BindingFlags.Public | BindingFlags.Static);
                    if (m is null) continue;
                    words[d.Name] = new ShoddyWord(rt, d.Name, m, d.Pops, d.Pushes);
                }
    }

    /// <summary>The word, case-folded like every Shoddy name. Unknown
    /// words throw with the machine-manifest vocabulary in mind — a
    /// null here would only defer the failure to a worse place.</summary>
    public ShoddyWord Word(string name)
    {
        if (name is null) throw new ArgumentNullException(nameof(name));
        return words.TryGetValue(name, out ShoddyWord? w)
            ? w
            : throw new KeyNotFoundException(
                $"no word '{name}' in the loaded machines' manifests");
    }

    /// <summary>Every word the loaded machines export, folded.</summary>
    public IReadOnlyCollection<string> Words => words.Keys;

    /// <summary>Close every file and socket the words left open, writing
    /// out what was written to them. Safe to call more than once.</summary>
    public void Dispose() => rt.CloseAll();

    // ---- Mode T ----

    /// <summary>Run a woven console mill through pipes: the assembly's
    /// <c>Woven.Run(TextWriter, TextReader, string[], Grants)</c> with the
    /// process's grants (<see cref="Grants.Process"/>), on its own
    /// thread with the program stack (Engine.ProgramStackBytes), so a
    /// deep recursion returns here exactly as it does under `mill run`.
    /// The piped-reader contract is the host's half: a reader
    /// whose Peek() answers -1 when nothing is pending (INKEY's
    /// redirected path then yields ""), and whose Read/ReadLine block
    /// until input arrives. Cancellation is cooperative — the mill
    /// unblocks when the host's pipe does, so cancel by ending the
    /// input stream; a token cancelled before the run starts prevents
    /// it.</summary>
    public static Task<int> RunWovenAsync(Assembly woven,
        TextWriter output, TextReader input, string[] args,
        CancellationToken cancellationToken = default) =>
        RunWovenAsync(woven, output, input, args, (Grants?)null, cancellationToken);

    /// <summary><see cref="RunWovenAsync(Assembly, TextWriter, TextReader, string[], CancellationToken)"/>
    /// with the capabilities, file root and trusted roots of
    /// <paramref name="grants"/>, exactly as Load takes them, in place of the
    /// process's. Its Output, Input and Args are not used.</summary>
    public static Task<int> RunWovenAsync(Assembly woven,
        TextWriter output, TextReader input, string[] args, ShoddyHostOptions grants,
        CancellationToken cancellationToken = default)
    {
        if (grants is null) throw new ArgumentNullException(nameof(grants));
        CheckCapabilities(grants);
        return RunWovenAsync(woven, output, input, args, GrantsOf(grants), cancellationToken);
    }

    static Task<int> RunWovenAsync(Assembly woven,
        TextWriter output, TextReader input, string[] args, Grants? grants,
        CancellationToken cancellationToken)
    {
        if (woven is null) throw new ArgumentNullException(nameof(woven));
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (input is null) throw new ArgumentNullException(nameof(input));
        // The Woven type is found per-assembly by name, never referenced
        // in code — which is what lets several woven game assemblies
        // coexist in one host.
        Type entry = woven.GetType("Woven")
            ?? throw new ArgumentException(
                $"'{woven.GetName().Name}' is not a woven console mill (no Woven type)");
        MethodInfo run = entry.GetMethod("Run",
                BindingFlags.Public | BindingFlags.Static,
                new[] { typeof(TextWriter), typeof(TextReader), typeof(string[]), typeof(Grants) })
            ?? throw new ArgumentException(
                $"'{woven.GetName().Name}': Woven has no Run(TextWriter, TextReader, string[], Grants)");
        Grants given = grants ?? Grants.Process;
        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (cancellationToken.IsCancellationRequested)
        {
            done.SetCanceled(cancellationToken);
            return done.Task;
        }
        // A thread, not Task.Run: a thread-pool thread's stack cannot be
        // sized, and the woven program needs the one every launcher gives.
        var thread = new Thread(() =>
        {
            try
            {
                done.SetResult((int)run.Invoke(null,
                    new object[] { output, input, args ?? Array.Empty<string>(), given })!);
            }
            catch (Exception e)
            {
                done.SetException(e);
            }
        }, Engine.ProgramStackBytes) { IsBackground = true, Name = "shoddy-program" };
        thread.Start();
        return done.Task;
    }

    /// <summary>The R2 resolution, explicit and documented: a Mode T
    /// program run with no grants of its own takes the process's
    /// (<see cref="Grants.Process"/>), and granting `net` to a Mode T
    /// mill adds the network to them for the process's lifetime. Two
    /// concurrent Mode T mills in one process share them; a host that
    /// needs them apart passes each its own ShoddyHostOptions to
    /// RunWovenAsync.
    /// Mode N engines are unaffected: each takes exactly the grants its
    /// Load was given.</summary>
    public static void ArmNetForProcess() => Grants.Process = Grants.Process.WithNet();
}

/// <summary>The machines a host loads out of one assembly: all of them
/// (an assembly converts implicitly, which is what a woven core — one
/// class, one assembly — always means), or one of a library's many,
/// named by its source through <see cref="ShoddyHost.Pick"/>.</summary>
public sealed class ShoddyMachinePick
{
    readonly Assembly assembly;
    readonly string? name;

    internal ShoddyMachinePick(Assembly assembly, string? name)
    {
        this.assembly = assembly;
        this.name = name;
    }

    public static implicit operator ShoddyMachinePick(Assembly assembly) =>
        new(assembly ?? throw new ArgumentNullException(nameof(assembly)), null);

    /// <summary>The machine classes this pick names. Manifests are read
    /// from the class, so a core and a library read alike.</summary>
    internal List<Type> Classes()
    {
        var all = new List<Type>();
        foreach (Type t in assembly.GetExportedTypes())
            if (t.IsDefined(typeof(ShoddyMachineAttribute), inherit: false))
                all.Add(t);
        if (all.Count == 0)
            throw new ArgumentException(
                $"'{assembly.GetName().Name}' is not a Shoddy machine (no manifest)");
        if (name == null) return all;
        string want = Path.GetFileNameWithoutExtension(name);
        List<Type> chosen = all.Where(t => string.Equals(
                Path.GetFileNameWithoutExtension(t.GetCustomAttribute<ShoddyMachineAttribute>()!.Source),
                want, StringComparison.OrdinalIgnoreCase)).ToList();
        if (chosen.Count == 0)
            throw new ArgumentException(
                $"'{assembly.GetName().Name}' carries no machine named {want}. It carries: " +
                string.Join(", ", all.Select(t =>
                    Path.GetFileNameWithoutExtension(t.GetCustomAttribute<ShoddyMachineAttribute>()!.Source))));
        return chosen;
    }
}

/// <summary>One word of a loaded machine, callable from any .NET
/// language. Call is the marshalling layer: machine words are emitted as
/// <c>static void M(Engine rt)</c> working the engine's stack, and this
/// pushes the arguments, invokes, and pops the answer so a caller never
/// sees the stack at all.</summary>
public sealed class ShoddyWord
{
    readonly Engine rt;
    readonly string name;
    readonly MethodInfo method;
    readonly int pops, pushes;

    internal ShoddyWord(Engine rt, string name, MethodInfo method, int pops, int pushes)
    {
        this.rt = rt;
        this.name = name;
        this.method = method;
        this.pops = pops;
        this.pushes = pushes;
    }

    /// <summary>The word's declared stack effect, when its manifest
    /// carries one; (-1, -1) when the linter could not infer it.</summary>
    public (int Pops, int Pushes) Effect => (pops, pushes);

    /// <summary>Push the arguments in order, run the word, pop the
    /// answer. A word that answers nothing returns an empty value; a
    /// word that leaves more than one value is refused by name, because
    /// a silently dropped value is a debugging session.</summary>
    public ShoddyValue Call(params ShoddyValue[] args)
    {
        if (args is null) throw new ArgumentNullException(nameof(args));
        if (pops >= 0 && args.Length != pops)
            throw new ArgumentException(
                $"{name} takes {pops} argument{(pops == 1 ? "" : "s")}, got {args.Length}");
        int before = rt.Depth;
        foreach (ShoddyValue a in args)
            rt.Push(a.V ?? throw new ArgumentException(
                "an argument is empty. It was default-constructed, not built or returned"));
        try
        {
            method.Invoke(null, new object[] { rt });
        }
        catch (TargetInvocationException e) when (e.InnerException != null)
        {
            // The word's own abort (Error(msg) → ShoddyError) reaches the
            // caller undecorated, line number and all.
            System.Runtime.ExceptionServices.ExceptionDispatchInfo
                .Capture(e.InnerException).Throw();
            throw;   // unreachable
        }
        int produced = rt.Depth - before;
        if (produced == 0) return default;
        if (produced == 1) return new ShoddyValue(rt.Pop(0));
        // Restore balance before refusing, so one bad call does not
        // poison the next.
        while (rt.Depth > before) rt.Pop(0);
        throw new InvalidOperationException(
            $"{name} left {produced} values on the stack. Call needs exactly one");
    }
}
