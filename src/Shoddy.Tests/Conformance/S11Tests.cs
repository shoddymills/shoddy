// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Hosting;
using Shoddy.Runtime;
using Xunit;

namespace Shoddy.Tests.Conformance;

/// <summary>
/// F02 story S11, a program has only what it was granted: the engine
/// tests. The mill's flags are read from the command line as the mill
/// reads them, the grants are given to engines and hosts directly, and
/// the spec's capability table and its list of outside inputs are read
/// against the engine and the sources. The cases in conformance/s11/
/// prove the mill and the woven program end to end.
/// </summary>
[Collection("golden")]
public class S11Tests
{
    // ---- helpers ------------------------------------------------------

    static void PushAll(Engine rt, object[] args)
    {
        foreach (object a in args)
        {
            switch (a)
            {
                case string s: rt.PushStr(s); break;
                case bool b: rt.PushBool(b); break;
                case int i: rt.PushNum(i); break;
                case double d: rt.PushNum(d); break;
                case Value v: rt.Push(v); break;
                default: throw new ArgumentException(a.GetType().Name);
            }
        }
    }

    static Value Get(Engine rt, string word, params object[] args)
    {
        PushAll(rt, args);
        rt.Builtin(word, 1);
        return rt.Pop(1);
    }

    static string Stops(Engine rt, string word, params object[] args)
    {
        PushAll(rt, args);
        return Assert.Throws<ShoddyError>(() => rt.Builtin(word, 1)).Message;
    }

    static bool IsErr(Value r) => r.T == VType.Rec && string.Equals(r.RType!.Name, "ERR", StringComparison.OrdinalIgnoreCase);

    static string ErrOf(Value r)
    {
        Assert.True(IsErr(r), "expected Err");
        return r.Elems![0].Str!;
    }

    static Value SomeBytes(Engine rt)
    {
        rt.PushNum(2);
        rt.PushNum(0);
        rt.Builtin("BYTESNEW", 1);
        return rt.Pop(1);
    }

    static string NewDir()
    {
        string d = Path.Combine(Path.GetTempPath(), "shoddy-s11", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    static Grants Without(string cap) => new(Grants.Names.Where(n => n != cap));

    static MillVerbs.Command Line(MillVerbs.Options opt, params string[] args) =>
        MillVerbs.Parse(MillVerbs.StripFlags(args, opt))!;

    // ---- S11.1 S11.2 S11.3: the mill's flags --------------------------

    [Fact]
    public void S11_1_AllowNetAfterTheFileIsTheProgramsAndTheNetworkStaysOff()
    {
        var opt = new MillVerbs.Options();
        MillVerbs.Command cmd = Line(opt, "run", "prog.shoddy", "--allow-net");
        Assert.False(opt.AllowNet);
        Assert.Equal("prog.shoddy", cmd.File);
        Assert.Equal(new[] { "--allow-net" }, cmd.ProgArgs);
        // The grants the mill makes from it.
        Assert.False(Grants.Mill(opt.AllowNet).Has("net"));
    }

    public static IEnumerable<object[]> MillFlags() => new[]
    {
        new object[] { new[] { "--allow-net" } },
        new object[] { new[] { "--no-window" } },
        new object[] { new[] { "--no-lint" } },
        new object[] { new[] { "--lint-verbose" } },
        new object[] { new[] { "--lib", "x.dll" } },
        new object[] { new[] { "--libsrc", "src" } },
        new object[] { new[] { "--lib=x.dll" } },
        new object[] { new[] { "--libsrc=src" } },
        new object[] { new[] { "--perch", "4711" } },
        new object[] { new[] { "--version" } },
        new object[] { new[] { "-o", "out" } },
    };

    [Theory]
    [MemberData(nameof(MillFlags))]
    public void S11_2_EveryMillFlagAfterTheFileReachesArgsUnchanged(string[] flag)
    {
        foreach (bool named in new[] { true, false })
        {
            var opt = new MillVerbs.Options();
            int libDirs = Lexer.NamedLibDirs.Count;
            string[] line = (named ? new[] { "run" } : Array.Empty<string>())
                .Concat(new[] { "prog.shoddy" }).Concat(flag).Concat(new[] { "last" }).ToArray();
            MillVerbs.Command cmd = Line(opt, line);
            Assert.Equal("prog.shoddy", cmd.File);
            Assert.Equal(flag.Concat(new[] { "last" }).ToArray(), cmd.ProgArgs);
            Assert.Null(cmd.Perch);
            Assert.False(opt.AllowNet);
            Assert.False(opt.NoWindow);
            Assert.False(opt.LintVerbose);
            Assert.Empty(opt.Libraries);
            Assert.Equal(libDirs, Lexer.NamedLibDirs.Count);
        }
    }

    [Fact]
    public void S11_3_TheMillsFlagsBeforeTheFileAreTheMills()
    {
        var opt = new MillVerbs.Options();
        MillVerbs.Command cmd = Line(opt, "run", "--allow-net", "--no-window", "prog.shoddy", "--allow-net", "a");
        Assert.True(opt.AllowNet);
        Assert.True(opt.NoWindow);
        Assert.Equal(new[] { "--allow-net", "a" }, cmd.ProgArgs);

        var implied = new MillVerbs.Options();
        Assert.Equal("prog.shoddy", Line(implied, "--allow-net", "prog.shoddy").File);
        Assert.True(implied.AllowNet);

        // The other verbs take their flags anywhere, and weave records the grant.
        var weave = new MillVerbs.Options();
        MillVerbs.Command w = Line(weave, "weave", "prog.shoddy", "--allow-net");
        Assert.Equal("weave", w.Verb);
        Assert.True(weave.AllowNet);
    }

    [Fact]
    public void S11_3_AWovenProgramHasTheGrantsItWasWovenWithAndEveryArgument()
    {
        string file = Path.Combine(NewDir(), "w.shoddy");
        File.WriteAllText(file, "Def Main()\n    Print(NetAllowed())\n");
        ShoddyProgram prog = Parser.Parse(Lexer.ReadProgram(file));
        string on = Weaver.GenerateSource(prog, allowNet: true);
        string off = Weaver.GenerateSource(prog);
        Assert.Contains("Shoddy.Runtime.Grants.Mill(net: true)", on);
        Assert.Contains("Shoddy.Runtime.Grants.Mill(net: false)", off);
        // Every argument of the process is the program's, and nothing
        // in the environment is read.
        Assert.Contains("System.Environment.GetCommandLineArgs()[1..], grants)", off);
        Assert.DoesNotContain("GetEnvironmentVariable", on);
        Assert.DoesNotContain("GetEnvironmentVariable", off);
    }

    // ---- S11.4 S11.10: certificates -----------------------------------

    /// <summary>A TLS server on the loopback with the tests' server
    /// certificate: one handshake, then one byte read and "OK" written.</summary>
    sealed class TlsPeer : IDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        readonly Task task;
        public int Port { get; }

        public TlsPeer()
        {
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            task = Task.Run(() =>
            {
                try
                {
                    using Socket s = listener.AcceptSocket();
                    using var ssl = new SslStream(new NetworkStream(s, ownsSocket: false), false);
                    ssl.AuthenticateAsServer(TestCertificate.Server, false, checkCertificateRevocation: false);
                    ssl.ReadExactly(new byte[1]);
                    ssl.Write("OK"u8);
                    ssl.Flush();
                }
                catch (Exception) { /* the client's test says what happened */ }
            });
        }

        public void Dispose()
        {
            try { listener.Stop(); } catch (Exception) { }
            task.Wait(5000);
        }
    }

    [Fact]
    public void S11_4_TheInsecureVariableTurnsNoCheckOff()
    {
        string? was = Environment.GetEnvironmentVariable("SHODDY_TLS_INSECURE");
        Environment.SetEnvironmentVariable("SHODDY_TLS_INSECURE", "1");
        try
        {
            // The server's certificate chains to a root nobody added, so it
            // fails, and the variable changes nothing.
            using (var peer = new TlsPeer())
            {
                var rt = new Engine(TextWriter.Null, grants: Grants.Mill(net: true));
                string why = ErrOf(Get(rt, "TRYTCPREQUEST", "localhost", peer.Port, true, "X"));
                Assert.Equal($"CANNOT REACH 'localhost:{peer.Port}' (TLS HANDSHAKE FAILED (WRONG HOST NAME, OR AN UNTRUSTED CERTIFICATE))", why);
            }
            using (var peer = new TlsPeer())
            {
                var rt = new Engine(TextWriter.Null, grants: Grants.Mill(net: true));
                double h = Get(rt, "TCPCONNECT", "127.0.0.1", peer.Port).Num;
                Stops(rt, "TCPSECURE", h, "localhost");
                rt.CloseAll();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("SHODDY_TLS_INSECURE", was);
        }
        // And no shipped source reads it.
        foreach (string f in ShippedSources())
            Assert.DoesNotContain("TLS_INSECURE", File.ReadAllText(f));
    }

    [Fact]
    public void S11_10_AHostAddsRootsAndCannotTurnTheCheckOff()
    {
        // What a host can set: these and nothing else.
        string[] options = typeof(ShoddyHostOptions)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "Args", "Capabilities", "FileRoot", "Input", "Output", "TrustedRoots" }, options);
        ConstructorInfo ctor = Assert.Single(typeof(Grants).GetConstructors());
        Assert.Equal(new[] { "capabilities", "fileRoot", "trustedRoots" },
            ctor.GetParameters().Select(p => p.Name!).ToArray());
        foreach (Type t in new[] { typeof(Engine), typeof(Grants), typeof(ShoddyHost), typeof(ShoddyHostOptions) })
            foreach (MemberInfo m in t.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
                Assert.False(Regex.IsMatch(m.Name, "Insecure|Validat|AcceptAny|SkipCert", RegexOptions.IgnoreCase),
                    $"{t.Name}.{m.Name} looks like a way to turn certificate checking off");

        // An added root lets a matching certificate through.
        using (var peer = new TlsPeer())
        {
            var rt = new Engine(TextWriter.Null, grants: TestCertificate.NetGrants());
            double h = Get(rt, "TCPCONNECT", "127.0.0.1", peer.Port).Num;
            PushAll(rt, new object[] { h, "localhost" });
            rt.Builtin("TCPSECURE", 1);
            PushAll(rt, new object[] { h, "X" });
            rt.Builtin("TCPSEND", 1);
            Assert.Equal("OK", Get(rt, "TCPRECV", h, 10).Str);
            rt.CloseAll();
        }
        // It does not let a name that does not match through.
        using (var peer = new TlsPeer())
        {
            var rt = new Engine(TextWriter.Null, grants: TestCertificate.NetGrants());
            double h = Get(rt, "TCPCONNECT", "127.0.0.1", peer.Port).Num;
            Stops(rt, "TCPSECURE", h, "elsewhere.invalid");
            rt.CloseAll();
        }
        // The tests reach their TLS servers through the tests' root.
        foreach (string name in new[] { "NetTests.cs", "Conformance/S09Tests.cs" })
        {
            string text = File.ReadAllText(Path.Combine(RepoRoot.Dir, "src", "Shoddy.Tests", name));
            Assert.Contains("TestCertificate", text);
            Assert.DoesNotContain("tlsInsecure", text);
        }
    }

    // ---- S11.5 S11.6: what a host does not grant ----------------------

    [Fact]
    public void S11_5_APlainWordStopsAndAGuardedWordAnswersForEveryCapabilityNotGranted()
    {
        foreach (string cap in Grants.Names)
        {
            foreach ((string word, string c) in Grants.Table)
            {
                if (c != cap) continue;
                var rt = new Engine(TextWriter.Null, TextReader.Null, grants: Without(cap));
                string W = word.ToUpperInvariant();
                if (!Grants.Guarded.Contains(W))
                {
                    Assert.Equal($"{W} needs the {cap} capability, which this host did not grant", Stops(rt, W));
                    continue;
                }
                Value r = W switch
                {
                    "TRYREADFILE" or "TRYREADLINES" or "TRYBOPEN" or "TRYREADBYTES" or "TRYDELETEFILE" or "FILEEXISTS"
                        => Get(rt, W, "notes.txt"),
                    "TRYAPPENDFILE" or "TRYAPPENDLINE" or "TRYWRITEFILE" => Get(rt, W, "notes.txt", "line"),
                    "TRYWRITEBYTES" => Get(rt, W, "notes.txt", SomeBytes(rt)),
                    "TRYTCPCONNECT" => Get(rt, W, "127.0.0.1", 1),
                    "TRYTCPREQUEST" => Get(rt, W, "127.0.0.1", 1, false, "GET"),
                    "TRYTCPSEND" => Get(rt, W, 1, "GET"),
                    "TRYTCPRECV" => Get(rt, W, 1, 10),
                    "TRYSCRIBBLEROPEN" => Get(rt, W, 4, 3),
                    _ => throw new InvalidOperationException($"no arguments for {W}"),
                };
                if (r.T == VType.Bool) Assert.False(r.B, $"{W} answered True with {cap} not granted");
                else Assert.EndsWith($"({cap.ToUpperInvariant()} IS NOT GRANTED)", ErrOf(r));
            }
        }
        Assert.False(File.Exists("notes.txt"));
    }

    const string HostSource = """
        Def GwTicks() As Number
            Ticks()

        Def GwRead(p As String) As String
            Select Case TryReadFile(p)
                Case Err(why, at)
                    why
                Case Else
                    "READ"

        Def GwSave(p As String) As Number
            ScribblerWidth(ScribblerSave(ScribblerCanvas(2, 2), p))
        """;

    static readonly Lazy<Assembly> hostMachine = new(() =>
    {
        string sb = Path.Combine(NewDir(), "s11grants.shoddy");
        File.WriteAllText(sb, HostSource);
        var machines = new MachineSet();
        List<Line> lines = Lexer.ReadProgram(sb, machines.TryResolve);
        var prog = new ShoddyProgram();
        machines.SeedInto(prog);
        string dll = Weaver.WeaveMachine(Parser.Parse(lines, prog), sb,
                                         MillVerbs.MachineOut(sb, null, false), machines.Machines);
        return Assembly.LoadFrom(dll);
    });

    [Fact]
    public void S11_5_AHostThatDoesNotGrantACapabilityHasItRefused()
    {
        var noClock = new ShoddyHostOptions();
        noClock.Capabilities.Remove("clock");
        using (ShoddyHost host = ShoddyHost.Load(noClock, hostMachine.Value))
            Assert.Equal("TICKS needs the clock capability, which this host did not grant",
                Assert.Throws<ShoddyError>(() => host.Word("GwTicks").Call()).Message);

        var noFile = new ShoddyHostOptions();
        noFile.Capabilities.Remove("file");
        using (ShoddyHost host = ShoddyHost.Load(noFile, hostMachine.Value))
            Assert.Equal("CANNOT READ 'notes.txt' (FILE IS NOT GRANTED)",
                host.Word("GwRead").Call(ShoddyValue.Str("notes.txt")).AsStr());

        Assert.Throws<ArgumentException>(() =>
            ShoddyHost.Load(new ShoddyHostOptions { Capabilities = { "telepathy" } }, hostMachine.Value));
    }

    [Fact]
    public async Task S11_5_AWovenProgramRunsWithTheGrantsItsHostGives()
    {
        string sb = Path.Combine(NewDir(), "s11woven.shoddy");
        File.WriteAllText(sb, "Def Main()\n    Print(NetAllowed())\n    Print(Ticks() >= 0)\n");
        var machines = new MachineSet();
        List<Line> lines = Lexer.ReadProgram(sb, machines.TryResolve);
        var prog = new ShoddyProgram();
        machines.SeedInto(prog);
        string dll = Path.ChangeExtension(sb, ".dll");
        Weaver.Weave(Parser.Parse(lines, prog), dll, machines.Machines);
        Assembly woven = Assembly.LoadFrom(dll);

        // The process's grants: every capability but the network.
        var plain = new StringWriter();
        Assert.Equal(0, await ShoddyHost.RunWovenAsync(woven, plain, TextReader.Null, Array.Empty<string>()));
        Assert.Equal("False\nTrue\n", plain.ToString().Replace("\r\n", "\n"));

        // The host's own: the network, and no clock.
        var options = new ShoddyHostOptions { Capabilities = { "net" } };
        options.Capabilities.Remove("clock");
        var granted = new StringWriter();
        Assert.NotEqual(0, await ShoddyHost.RunWovenAsync(woven, granted, TextReader.Null, Array.Empty<string>(), options));
        Assert.StartsWith("True\n", granted.ToString().Replace("\r\n", "\n"));
        Assert.DoesNotContain("\nTrue", granted.ToString().Replace("\r\n", "\n"));

        options.Capabilities.Add("telepathy");
        await Assert.ThrowsAsync<ArgumentException>(() =>
            ShoddyHost.RunWovenAsync(woven, new StringWriter(), TextReader.Null, Array.Empty<string>(), options));
    }

    [Fact]
    public void S11_6_ScribblerSaveNeedsFilesAndStaysInsideTheRoot()
    {
        string root = NewDir();
        var noFile = new ShoddyHostOptions { FileRoot = root };
        noFile.Capabilities.Remove("file");
        using (ShoddyHost host = ShoddyHost.Load(noFile, hostMachine.Value))
            Assert.Equal("SCRIBBLERSAVE needs the file capability, which this host did not grant",
                Assert.Throws<ShoddyError>(() => host.Word("GwSave").Call(ShoddyValue.Str("in.png"))).Message);
        Assert.False(File.Exists(Path.Combine(root, "in.png")));

        using (ShoddyHost host = ShoddyHost.Load(new ShoddyHostOptions { FileRoot = root }, hostMachine.Value))
        {
            Assert.Equal("SCRIBBLERSAVE: '../out.png' is outside the file root",
                Assert.Throws<ShoddyError>(() => host.Word("GwSave").Call(ShoddyValue.Str("../out.png"))).Message);
            Assert.Equal(2, host.Word("GwSave").Call(ShoddyValue.Str("in.png")).AsNum());
        }
        Assert.True(File.Exists(Path.Combine(root, "in.png")));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(root)!, "out.png")));
    }

    // ---- S11.7 S11.8: the file root -----------------------------------

    [Fact]
    public void S11_7_TheRootComparesNamesAsItsVolumeDoes()
    {
        string box = NewDir();
        string root = Path.Combine(box, "Root");
        Directory.CreateDirectory(root);
        // What the volume does, found by a file of our own.
        File.WriteAllText(Path.Combine(root, "probe.txt"), "");
        bool insensitive = File.Exists(Path.Combine(root, "PROBE.TXT"));

        FileRoot held = FileRoot.Of(root)!;
        Assert.Equal(!insensitive, held.CaseSensitive);

        string sibling = Path.Combine(box, "rOOT");
        if (insensitive)
        {
            // The root written in another case is the root.
            FileRoot other = FileRoot.Of(sibling)!;
            Assert.NotNull(other.Contain(Path.Combine(root, "x.txt")));
            var rt = new Engine(TextWriter.Null, grants: new Grants(Grants.Names, sibling));
            Assert.True(Get(rt, "TRYWRITEFILE", Path.Combine(root, "x.txt"), "kept").B);
            Assert.True(File.Exists(Path.Combine(root, "x.txt")));
        }
        else
        {
            // A sibling that differs only in case is another folder.
            Directory.CreateDirectory(sibling);
            Assert.Null(held.Contain(Path.Combine(sibling, "x.txt")));
            var rt = new Engine(TextWriter.Null, grants: new Grants(Grants.Names, root));
            Assert.False(Get(rt, "TRYWRITEFILE", Path.Combine(sibling, "x.txt"), "escaped").B);
            Assert.Equal($"WRITEFILE: '{Path.Combine(sibling, "x.txt")}' is outside the file root",
                Stops(rt, "WRITEFILE", Path.Combine(sibling, "x.txt"), "escaped"));
            Assert.False(File.Exists(Path.Combine(sibling, "x.txt")));
        }
    }

    [Fact]
    public void S11_8_AMessageShowsThePathAsTheProgramGaveIt()
    {
        string root = NewDir();
        var rt = new Engine(TextWriter.Null, grants: new Grants(Grants.Names, root));
        Value canvas = Get(rt, "SCRIBBLERCANVAS", 2, 2);
        var said = new List<string>
        {
            Stops(rt, "READFILE", "missing.txt"),
            Stops(rt, "READBYTES", "missing.txt"),
            Stops(rt, "DELETEFILE", "missing.txt"),
            Stops(rt, "WRITEFILE", "no/such/folder.txt", "x"),
            Stops(rt, "APPENDFILE", "no/such/folder.txt", "x"),
            Stops(rt, "WRITEBYTES", "no/such/folder.txt", SomeBytes(rt)),
            Stops(rt, "APPENDBYTES", "no/such/folder.txt", SomeBytes(rt)),
            Stops(rt, "BOPEN", "no/such/folder.txt"),
            Stops(rt, "SCRIBBLERSAVE", canvas, "no/such/folder.png"),
            Stops(rt, "READFILE", "../outside.txt"),
            ErrOf(Get(rt, "TRYREADFILE", "missing.txt")),
            ErrOf(Get(rt, "TRYREADLINES", "missing.txt")),
            ErrOf(Get(rt, "TRYREADBYTES", "missing.txt")),
            ErrOf(Get(rt, "TRYBOPEN", "missing.txt")),
            ErrOf(Get(rt, "TRYAPPENDFILE", "no/such/folder.txt", "x")),
            ErrOf(Get(rt, "TRYAPPENDLINE", "no/such/folder.txt", "x")),
            ErrOf(Get(rt, "TRYREADFILE", "../outside.txt")),
        };
        string real = FileRoot.Of(root)!.Path;
        foreach (string s in said)
        {
            Assert.Matches("'(missing\\.txt|no/such/folder\\.(txt|png)|\\.\\./outside\\.txt)'", s);
            Assert.DoesNotContain(root, s);
            Assert.DoesNotContain(real, s);
            Assert.DoesNotContain(Path.GetFileName(root), s);
        }
        rt.CloseAll();
    }

    // ---- S11.9: every outside input is on the spec's list ---------------

    static string Spec => File.ReadAllText(Path.Combine(RepoRoot.Dir, "docs", "spec.html"));

    /// <summary>The C# the mill, the debugger and the engine are built
    /// from.</summary>
    static IEnumerable<string> ShippedSources()
    {
        foreach (string project in new[] { "Shoddy.Mill", "Shoddy.Mill.Headless", "Shoddy.Compiler",
                                           "Shoddy.Runtime", "Shoddy.Devil", "Shoddy.Perch" })
            foreach (string f in Directory.GetFiles(Path.Combine(RepoRoot.Dir, "src", project), "*.cs",
                                                    SearchOption.AllDirectories))
                if (!f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                    !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                    yield return f;
    }

    /// <summary>The names in the first column of a table of the spec.</summary>
    static HashSet<string> TableNames(string id)
    {
        Match t = Regex.Match(Spec, $"<table id=\"{id}\">(.*?)</table>", RegexOptions.Singleline);
        Assert.True(t.Success, $"the spec has no table {id}");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match row in Regex.Matches(t.Groups[1].Value, "<tr><td>(.*?)</td>", RegexOptions.Singleline))
            foreach (Match code in Regex.Matches(row.Groups[1].Value, "<code>(.*?)</code>"))
                names.Add(code.Groups[1].Value);
        return names;
    }

    [Fact]
    public void S11_9_EveryEnvironmentVariableAndFlagIsOnTheSpecsList()
    {
        HashSet<string> listed = TableNames("outside-inputs-table");
        var env = new HashSet<string>(StringComparer.Ordinal);
        var flags = new HashSet<string>(StringComparer.Ordinal);
        foreach (string f in ShippedSources())
        {
            string text = File.ReadAllText(f);
            foreach (Match m in Regex.Matches(text, "GetEnvironmentVariable\\(\\s*\"([^\"]+)\"\\s*\\)"))
                env.Add(m.Groups[1].Value);
            foreach (Match m in Regex.Matches(text, "\"(SHODDY[A-Z_]+)\""))
                env.Add(m.Groups[1].Value);
            // A read whose name is not written out is one this test cannot
            // check: only the debugger's pass-through of the names above.
            foreach (Match m in Regex.Matches(text, "GetEnvironmentVariable\\(\\s*([^\")\\s][^)]*)\\)"))
                Assert.True(Path.GetFileName(f) == "Dap.cs" && m.Groups[1].Value == "name",
                    $"{Path.GetFileName(f)} reads an environment variable named by {m.Groups[1].Value}");
            string name = Path.GetFileName(f);
            if (name is "MillVerbs.cs" or "Program.cs")
                foreach (Match m in Regex.Matches(text, "\"(--?[a-z][a-z-]*)=?\""))
                    flags.Add(m.Groups[1].Value);
        }
        Assert.NotEmpty(env);
        Assert.NotEmpty(flags);
        foreach (string e in env)
        {
            Assert.True(listed.Contains(e), $"the environment variable {e} is read and not on the spec's list");
            Assert.DoesNotMatch("TLS|CERT|INSECURE|ALLOW", e);
        }
        foreach (string fl in flags)
            Assert.True(listed.Contains(fl), $"the flag {fl} is read and not on the spec's list");

        // Only the grant flag reaches a grant: every place the mill, the
        // debugger or a weave makes grants takes them from --allow-net.
        foreach (string f in ShippedSources().Where(f => Path.GetFileName(f) != "Grants.cs"))
            foreach (string line in File.ReadLines(f))
                if (Regex.IsMatch(line, @"Grants\.Mill\(|new Grants\(|WithNet\(\)"))
                    Assert.True(line.Contains("allownet", StringComparison.OrdinalIgnoreCase),
                        $"{Path.GetFileName(f)} makes grants from something other than --allow-net: {line.Trim()}");
    }

    // ---- S11.11: the capability table -----------------------------------

    [Fact]
    public void S11_11_TheSpecsCapabilityTableIsTheEngines()
    {
        Match t = Regex.Match(Spec, "<table id=\"capability-table\">(.*?)</table>", RegexOptions.Singleline);
        Assert.True(t.Success);
        var spec = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match row in Regex.Matches(t.Groups[1].Value,
                     "<tr><td><code>([a-z]+)</code></td><td>(.*?)</td></tr>", RegexOptions.Singleline))
            foreach (Match code in Regex.Matches(row.Groups[2].Value, "<code>(\\w+)</code>"))
                Assert.True(spec.TryAdd(code.Groups[1].Value, row.Groups[1].Value),
                    $"{code.Groups[1].Value} is listed under two capabilities");
        Assert.Equal(Grants.Names.OrderBy(n => n), spec.Values.Distinct().OrderBy(n => n));
        foreach ((string word, string cap) in Grants.Table)
            Assert.True(spec.TryGetValue(word, out string? s) && s == cap,
                $"{word} needs {cap} in the engine and is listed under {s ?? "none"} in the spec");
        foreach (string word in spec.Keys)
            Assert.True(Grants.Table.ContainsKey(word), $"{word} is in the spec's table and needs nothing");

        // As the engine has it: with nothing granted, a builtin the table
        // does not list never stops for a capability.
        foreach (string word in Engine.BuiltinWords)
        {
            if (Grants.Table.ContainsKey(word)) continue;
            var rt = new Engine(TextWriter.Null, TextReader.Null, grants: new Grants(Array.Empty<string>()));
            try { rt.Builtin(word, 1); }
            catch (ShoddyError e) { Assert.DoesNotContain("capability", e.Message); }
        }
    }
}
