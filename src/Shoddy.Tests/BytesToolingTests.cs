// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Reflection;
using System.Text.Json;
using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Hosting;
using Shoddy.Runtime;

namespace Shoddy.Tests;

/// <summary>
/// The Bytes value as the tools meet it: a machine that takes, gives and
/// holds one, a host that makes and reads one, the debugger's view of
/// one, and the capability lint over the five file words. Stories S1.5
/// to S1.7 of the bytes feature file, each test named for its story.
///
/// The last test holds the blocks themselves to a flat array. A Bytes
/// value is blocks of 4,096 bytes, and every word that changes, cuts or
/// joins one has a case at a block edge that no short value reaches.
///
/// (In "golden" because machines are woven and loaded in this process,
/// and assemblies resolve by simple name process-wide.)
/// </summary>
[Collection("golden")]
public class BytesToolingTests
{
    static string J(params string[] lines) => string.Join('\n', lines) + "\n";

    static string Workspace(string kind)
    {
        string ws = Path.Combine(Path.GetTempPath(), "shoddy-bytes-" + kind, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(ws);
        return ws;
    }

    static (ShoddyProgram, MachineSet) Parse(string file, List<string> libraries)
    {
        var machines = new MachineSet(false, libraries);
        List<Line> lines = Lexer.ReadProgram(file, machines.TryResolve);
        var prog = new ShoddyProgram();
        machines.SeedInto(prog);
        return (Parser.Parse(lines, prog), machines);
    }

    static string BuildMachine(string path, List<string> libraries)
    {
        var (prog, set) = Parse(path, libraries);
        string dll = Weaver.WeaveMachine(prog, path, MillVerbs.MachineOut(path, null, false), set.Machines);
        libraries.Add(dll);
        return dll;
    }

    static string RunProgram(string ws, string path, List<string> libraries)
    {
        var (prog, set) = Parse(path, libraries);
        string outDir = Path.Combine(ws, "out");
        Directory.CreateDirectory(outDir);
        string dll = Path.Combine(outDir, Path.GetFileNameWithoutExtension(path) + ".dll");
        Weaver.Weave(prog, dll, set.Machines);
        Assembly asm = Assembly.Load(File.ReadAllBytes(dll));
        MethodInfo run = asm.GetType("Woven")!.GetMethod("Run", new[] { typeof(TextWriter), typeof(TextReader), typeof(string[]) })!;
        var output = new StringWriter();
        int rc = (int)run.Invoke(null, new object?[] { output, TextReader.Null, Array.Empty<string>() })!;
        Assert.Equal(0, rc);
        return output.ToString();
    }

    // ---- S1.6 a machine that takes, gives and holds Bytes ------------------

    const string HeldMachine = """
        Let table = BytesOf({ 1, 2, 3, 250 })
        Let blank = BytesNew(5000, 7)
        Let nothing = BytesOf({ })

        Def BhTable() As Bytes
            table

        Def BhBlank() As Bytes
            blank

        Def BhNothing() As Bytes
            nothing

        Def BhTotal(b As Bytes) As Number
            Fold(BytesArray(b), 0, +)

        Def BhTwice(b As Bytes) As Bytes
            BytesJoin(b, b)
        """;

    static string HeldProgram(string machine) => J(
        $"Include \"{machine}.shoddy\"",
        "",
        "Def Main()",
        "    Print(BhTable())",
        "    Print(BhTable() = BytesOf({ 1, 2, 3, 250 }))",
        "    Print(BytesLen(BhBlank()))",
        "    Print(ByteAt(BhBlank(), 1) + ByteAt(BhBlank(), 4097) + ByteAt(BhBlank(), 5000))",
        "    Print(BhBlank() = BytesNew(5000, 7))",
        "    Print(BytesLen(BhNothing()))",
        "    Print(BhTotal(BhTable()))",
        "    Print(BhTwice(BhTable()) = BytesOf({ 1, 2, 3, 250, 1, 2, 3, 250 }))",
        "    Print(BhTotal(BytesSet(BhTable(), 4, 0)))",
        "    Print(ByteAt(BhTable(), 4))");

    const string HeldExpected = "Bytes(4)\nTrue\n5000\n21\nTrue\n0\n256\nTrue\n6\n250\n";

    [Fact]
    public void S1_6_AMachineHoldsBytesAsAConstantAndGivesThatValueBack()
    {
        string ws = Workspace("const");
        var libraries = new List<string>();
        string name = "byteheld" + Guid.NewGuid().ToString("N")[..8];
        BuildMachine(Path.Combine(ws, name + ".shoddy").Also(p => File.WriteAllText(p, J(HeldMachine))), libraries);
        string prog = Path.Combine(ws, "useheld.shoddy");
        File.WriteAllText(prog, HeldProgram(name));
        Assert.Equal(HeldExpected, RunProgram(ws, prog, libraries));
    }

    [Fact]
    public void S1_6_AMillGetsTheSameAnswersFromAMachineWovenOrSpliced()
    {
        // The same two sources twice. With no library built the Include
        // splices the machine's source into the program. With the machine
        // woven first the program calls its assembly. A Bytes value
        // crosses that line in both directions, and the answers match.
        string ws = Workspace("machine");
        var libraries = new List<string>();
        string name = "bytemach" + Guid.NewGuid().ToString("N")[..8];
        string machine = Path.Combine(ws, name + ".shoddy");
        File.WriteAllText(machine, J(HeldMachine));
        string prog = Path.Combine(ws, "usemach.shoddy");
        File.WriteAllText(prog, HeldProgram(name));

        string spliced = RunProgram(ws, prog, libraries);
        BuildMachine(machine, libraries);
        string woven = RunProgram(ws, prog, libraries);

        Assert.Equal(HeldExpected, spliced);
        Assert.Equal(spliced, woven);
    }

    [Fact]
    public void S1_6_OnlyBytesOfAndBytesNewMayMakeAConstant()
    {
        string ws = Workspace("refuse");
        string machine = Path.Combine(ws, "byterefuse.shoddy");
        File.WriteAllText(machine, J(
            "Let poked = BytesSet(BytesNew(4, 0), 1, 9)",
            "",
            "Def BrPoked() As Bytes",
            "    poked"));
        ShoddyError e = Assert.Throws<ShoddyError>(() => BuildMachine(machine, new List<string>()));
        Assert.Contains("a machine's top-level Let must bind a constant; this one calls BYTESSET", e.Message);

        string bad = Path.Combine(ws, "bytebad.shoddy");
        File.WriteAllText(bad, J(
            "Let wrong = BytesOf({ 1, 300 })",
            "",
            "Def BbWrong() As Bytes",
            "    wrong"));
        ShoddyError e2 = Assert.Throws<ShoddyError>(() => BuildMachine(bad, new List<string>()));
        Assert.Contains("the constant 'WRONG' cannot be computed: BYTESOF: value 300 is outside 0 to 255", e2.Message);
    }

    // ---- S1.6 a host makes a Bytes value and reads one ---------------------

    const string HostSource = """
        Def ByLen(b As Bytes) As Number
            BytesLen(b)

        Def ByPoke(b As Bytes) As Bytes
            BytesSet(b, 1, 200)

        Def ByMake(n As Number) As Bytes
            BytesNew(n, 9)
        """;

    static ShoddyHost Host(string name)
    {
        string ws = Workspace("host");
        string sb = Path.Combine(ws, name + ".shoddy");
        File.WriteAllText(sb, J(HostSource));
        return ShoddyHost.Load(Assembly.LoadFrom(BuildMachine(sb, new List<string>())));
    }

    [Fact]
    public void S1_6_AHostMakesBytesHandsThemToAWordAndReadsWhatComesBack()
    {
        ShoddyHost host = Host("bytehosta");
        byte[] given = { 1, 2, 3 };
        ShoddyValue made = ShoddyValue.Bytes(given);

        Assert.Equal(3, host.Word("ByLen").Call(made).AsNum());
        Assert.Equal(new byte[] { 200, 2, 3 }, host.Word("ByPoke").Call(made).AsBytes());
        Assert.Equal(new byte[] { 9, 9, 9, 9 }, host.Word("ByMake").Call(ShoddyValue.Num(4)).AsBytes());
        Assert.Empty(host.Word("ByMake").Call(ShoddyValue.Num(0)).AsBytes());

        // A value across a block edge, in and out.
        byte[] wide = Enumerable.Range(0, 9000).Select(n => (byte)(n % 251)).ToArray();
        byte[] poked = host.Word("ByPoke").Call(ShoddyValue.Bytes(wide)).AsBytes();
        Assert.Equal(200, poked[0]);
        Assert.Equal(wide.AsSpan(1).ToArray(), poked.AsSpan(1).ToArray());

        Assert.Equal("BYTES", made.TypeName());
        Assert.Equal("Bytes(3)", made.ToString());
    }

    [Fact]
    public void S1_6_TheHostsArrayAndTheValueDoNotShareStorage()
    {
        // A Bytes value never changes once made. Neither the array a host
        // handed in nor the one it read out may reach back into it.
        byte[] given = { 1, 2, 3 };
        ShoddyValue made = ShoddyValue.Bytes(given);
        given[0] = 99;
        byte[] read = made.AsBytes();
        Assert.Equal(new byte[] { 1, 2, 3 }, read);
        read[1] = 77;
        Assert.Equal(new byte[] { 1, 2, 3 }, made.AsBytes());
    }

    [Fact]
    public void S1_6_ReadingTheBytesOfAnotherKindIsRefusedAsAsNumRefusesAString()
    {
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(
            () => ShoddyValue.Str("AB").AsBytes());
        Assert.Contains("expected BYTES, got STRING", e.Message);
        Assert.Throws<InvalidOperationException>(() => ShoddyValue.Num(65).AsBytes());
        Assert.Throws<InvalidOperationException>(() => ShoddyValue.Bytes(new byte[] { 65 }).AsStr());
        Assert.Throws<ArgumentNullException>(() => ShoddyValue.Bytes(null!));
    }

    // ---- S1.6 the debugger ---------------------------------------------------

    [Fact]
    public void S1_6_TheDebuggerShowsBytesAsPrintDoesAndNamesTheKind()
    {
        string dir = Workspace("perch");
        string prog = Path.Combine(dir, "held.shoddy");
        File.WriteAllText(prog, J(
            "Def Main()",
            "    Let b = BytesNew(4, 7)",
            "    Let held = { b }",
            "    Print(BytesLen(b))"));

        using var s = PerchSession.Start(dir, prog);
        s.Launch(prog);
        s.Breakpoints(prog, new { line = 4 });
        s.ConfigurationDone();
        using (JsonDocument stopped = s.WaitForEvent("stopped"))
            Assert.Equal("breakpoint", stopped.RootElement.GetProperty("body").GetProperty("reason").GetString());

        int frame = s.TopFrame().GetProperty("id").GetInt32();
        int locals = s.Scopes(frame)[0];
        s.Request("variables", new { variablesReference = locals });
        int heldRef;
        using (JsonDocument vs = s.WaitForResponse("variables"))
        {
            Dictionary<string, JsonElement> byName = vs.RootElement.GetProperty("body").GetProperty("variables")
                .EnumerateArray().ToDictionary(v => v.GetProperty("name").GetString()!, v => v.Clone());
            Assert.Equal("Bytes(4)", byName["B"].GetProperty("value").GetString());
            Assert.Equal("BYTES", byName["B"].GetProperty("type").GetString());
            // A leaf: there is nothing inside it to open.
            Assert.Equal(0, byName["B"].GetProperty("variablesReference").GetInt32());
            Assert.Equal("[ Bytes(4) ]", byName["HELD"].GetProperty("value").GetString());
            heldRef = byName["HELD"].GetProperty("variablesReference").GetInt32();
        }
        Assert.Equal("Bytes(4)", s.Variables(heldRef)["[1]"].Value);
        Assert.Equal("4", s.Evaluate(frame, "BytesLen(b)"));

        s.Request("continue", new { threadId = 1 });
        Assert.Equal(0, s.ExitCode());
        Assert.Contains("4", s.Finish());
    }

    // ---- S1.5 and S1.7 the capability lint -------------------------------------

    static List<string> LintMill(string source, string? capabilities)
    {
        string mill = Workspace("lint");
        string shell = Path.Combine(mill, "widget.shoddy");
        File.WriteAllText(shell, source);
        if (capabilities != null)
            File.WriteAllText(Path.Combine(mill, Manifest.FileName),
                "{ \"name\": \"widget\", \"shell\": \"widget.shoddy\", \"modes\": [\"T\"], " +
                "\"machines\": [], \"capabilities\": { " + capabilities + " } }");
        var machines = new MachineSet();
        List<Line> lines = Lexer.ReadProgram(shell, (p, q) => MachineResolve.Resolve(machines, p, q));
        var prog = new ShoddyProgram();
        machines.SeedInto(prog);
        return CapabilityLint.Run(Parser.Parse(lines, prog), machines, shell);
    }

    [Theory]
    [InlineData("READBYTES", "Def Main()\n    Assert(BytesLen(ReadBytes(\"in.bin\")) >= 0, \"READ\")\n")]
    [InlineData("TRYREADBYTES", "Def Probe() As Result\n    TryReadBytes(\"in.bin\")\n\nDef Main()\n    Assert(Probe() = Probe(), \"READ\")\n")]
    [InlineData("WRITEBYTES", "Def Main()\n    WriteBytes(\"out.bin\", BytesNew(1, 0))\n")]
    [InlineData("TRYWRITEBYTES", "Def Main()\n    Assert(TryWriteBytes(\"out.bin\", BytesNew(1, 0)), \"WROTE\")\n")]
    [InlineData("APPENDBYTES", "Def Main()\n    AppendBytes(\"out.bin\", BytesNew(1, 0))\n")]
    public void S1_5_AMillWithoutFileThatCallsAFileWordIsWarnedAndTheWordIsNamed(string word, string source)
    {
        List<string> without = LintMill(source, "\"clock\": { \"optional\": true }");
        Assert.Contains(without, w => w.Contains($"capability: file is used ({word}) but not declared"));

        Assert.DoesNotContain(LintMill(source, "\"file\": true"), w => w.Contains("file is used"));
        Assert.Empty(LintMill(source, null));       // no manifest: nothing is said
    }

    [Fact]
    public void S1_7_NoOtherNewWordNeedsACapability()
    {
        string source = J(
            "Def Work() As Number",
            "    Let b = BytesPut(BytesFill(BytesSet(BytesNew(8, 0), 1, 9), 2, 2, 7), 5, BytesOf({ 1, 2 }))",
            "    Let t = BytesText(BytesJoin(BytesPart(b, 1, 4), BytesOfText(\"HI\")))",
            "    BytesLen(b) + ByteAt(b, 1) + Length(BytesArray(b)) + Len(t)",
            "",
            "Def Main()",
            "    Assert(Work() > 0, \"WORKED\")");
        Assert.Empty(LintMill(source, ""));
    }

    // ---- the blocks, held to a flat array ---------------------------------------

    [Fact]
    public void S1_2_EveryChangeCutAndJoinAgreesWithAFlatArrayAcrossBlockEdges()
    {
        var rnd = new Random(20261128);
        int[] sizes = { 0, 1, 2, 4095, 4096, 4097, 8191, 8192, 8193, 12288, 20000 };

        byte[] Bytes(int n) { var a = new byte[n]; rnd.NextBytes(a); return a; }
        void Same(byte[] want, Blob got, string what)
        {
            Assert.True(want.Length == got.Length, $"{what}: length {got.Length}, wanted {want.Length}");
            Assert.True(want.AsSpan().SequenceEqual(got.ToArray()), $"{what}: the bytes differ");
            Assert.True(got.SameBytes(Blob.FromArray(want)), $"{what}: not equal to the same bytes made flat");
            if (want.Length > 0)
            {
                int k = rnd.Next(want.Length);
                Assert.Equal(want[k], got.At(k));
                Assert.Equal(want[^1], got.At(want.Length - 1));
            }
        }

        foreach (int size in sizes)
        {
            byte[] flat = Bytes(size);
            Blob blob = Blob.FromArray(flat);
            Same(flat, blob, $"made at {size}");
            Same(Enumerable.Repeat((byte)7, size).ToArray(), Blob.Filled(size, 7), $"filled at {size}");

            for (int round = 0; round < 40; round++)
            {
                // A single change, and the value it came from is unchanged.
                if (size > 0)
                {
                    int at = rnd.Next(size);
                    byte v = (byte)rnd.Next(256);
                    byte[] want = (byte[])flat.Clone();
                    want[at] = v;
                    Same(want, blob.Set(at, v), $"set {at} of {size}");
                    Same(flat, blob, $"the original after set {at} of {size}");
                }

                // A range, biased to start or end on a block edge.
                int start = rnd.Next(4) == 0 ? Math.Min(size, 4096 * rnd.Next(4)) : rnd.Next(size + 1);
                int count = rnd.Next(4) == 0
                    ? Math.Min(size - start, 4096 * rnd.Next(3))
                    : rnd.Next(size - start + 1);

                byte[] filled = (byte[])flat.Clone();
                Array.Fill(filled, (byte)3, start, count);
                Same(filled, blob.Fill(start, count, 3), $"fill {count} at {start} of {size}");

                byte[] piece = Bytes(count);
                byte[] put = (byte[])flat.Clone();
                piece.CopyTo(put, start);
                Same(put, blob.Put(start, Blob.FromArray(piece)), $"put {count} at {start} of {size}");

                Same(flat.AsSpan(start, count).ToArray(), blob.Part(start, count), $"part {count} at {start} of {size}");

                // A part put back where it came from, and the two halves rejoined.
                Same(flat, blob.Put(start, blob.Part(start, count)), $"part put back at {start} of {size}");
                Same(flat, Blob.Join(blob.Part(0, start), blob.Part(start, size - start)), $"rejoined at {start} of {size}");

                byte[] tail = Bytes(rnd.Next(3) == 0 ? 4096 : rnd.Next(5000));
                Same(flat.Concat(tail).ToArray(), Blob.Join(blob, Blob.FromArray(tail)), $"join {size} and {tail.Length}");
            }
            Same(flat, blob, $"the original at {size} after every change");
        }

        Assert.False(Blob.FromArray(new byte[] { 1, 2 }).SameBytes(Blob.FromArray(new byte[] { 1, 3 })));
        Assert.False(Blob.FromArray(new byte[] { 1, 2 }).SameBytes(Blob.FromArray(new byte[] { 1, 2, 0 })));
    }
}

static class BytesTestExtensions
{
    /// <summary>Do one thing with a value and hand it on.</summary>
    public static T Also<T>(this T value, Action<T> act) { act(value); return value; }
}
