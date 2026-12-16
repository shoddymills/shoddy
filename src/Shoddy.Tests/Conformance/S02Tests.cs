// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Diagnostics;
using System.Text.RegularExpressions;
using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Runtime;
using Xunit;

namespace Shoddy.Tests.Conformance;

/// <summary>
/// F02 story S2, tail calls: the engine tests. Every other criterion of
/// the story is a case in conformance/s02/, run by S01Tests with the rest
/// of the suite.
/// </summary>
[Collection("golden")]
public class S02Tests
{
    static string J(params string[] lines) => string.Join('\n', lines) + "\n";

    static string Workspace()
    {
        string ws = Path.Combine(Path.GetTempPath(), "shoddy-conformance-s02", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(ws);
        return ws;
    }

    /// <summary>The mill this test host carries, as a process, with no
    /// SHODDY variable of the host.</summary>
    static (int Exit, string Out, string Err) Dotnet(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = cwd };
        foreach (string name in psi.Environment.Keys
                     .Where(k => k.StartsWith("SHODDY", StringComparison.OrdinalIgnoreCase)).ToList())
            psi.Environment.Remove(name);
        foreach (string arg in args) psi.ArgumentList.Add(arg);
        return ProcessRun.Capture(psi);
    }

    [Fact]
    public void S2_3_ADefAndAWordOfABuiltMachineCallEachOtherInTailPositionForAMillionTurns()
    {
        string ws = Workspace();
        string machines = Path.Combine(ws, "machines");
        Directory.CreateDirectory(machines);
        File.WriteAllText(Path.Combine(machines, "s2hop.shoddy"), J(
            "Rem A machine of one word. Its last act calls the function it was passed.",
            "",
            "Def Hop(n As Number, back As [ Number -- Number ]) As Number",
            "    Call(back, n - 1)"));
        File.WriteAllText(Path.Combine(ws, "loop.shoddy"), J(
            "Include \"machines/s2hop.shoddy\"",
            "",
            "Def Loop(n As Number) As Number",
            "    If n = 0 Then",
            "        8",
            "    Else",
            "        Hop(n, Loop)",
            "",
            "Def Main()",
            "    Print(Loop(1000000))"));

        // The machine is built with mill machine, and the program links it.
        var built = Dotnet(ws, TestHost.MillDll, "machine", Path.Combine("machines", "s2hop.shoddy"),
                           "-o", Path.Combine("machines", "bin"));
        Assert.True(built.Exit == 0, built.Out + built.Err);
        string dll = Path.Combine(machines, "bin", "Shoddy.Machines.S2hop.dll");
        Assert.True(File.Exists(dll), built.Out + built.Err);

        // The paths are given from the working folder, as the Include is,
        // so that the mill sees one spelling of the machines folder.
        string lib = Path.Combine("machines", "bin", "Shoddy.Machines.S2hop.dll");
        var ran = Dotnet(ws, TestHost.MillDll, "run", "--lib", lib, "--libsrc", "machines", "loop.shoddy");
        Assert.True(ran.Exit == 0, ran.Out + ran.Err);
        Assert.Equal("8", ran.Out.Trim());

        // Woven, against the same machine: the weave says it linked a library.
        var wove = Dotnet(ws, TestHost.MillDll, "weave", "--lib", lib, "--libsrc", "machines", "loop.shoddy",
                          "-o", "woven");
        Assert.True(wove.Exit == 0, wove.Out + wove.Err);
        Assert.Contains("(against 1 library)", wove.Err);
        var woven = Dotnet(ws, Path.Combine("woven", "loop.dll"));
        Assert.True(woven.Exit == 0, woven.Out + woven.Err);
        Assert.Equal("8", woven.Out.Trim());
    }

    [Fact]
    public void S2_8_TheSpecSaysACallWhoseResultIsUsedAfterwardsIsNotAJump()
    {
        string spec = Regex.Replace(File.ReadAllText(Path.Combine(RepoRoot.Dir, "docs", "spec.html")), @"\s+", " ");
        Assert.Contains("A call whose result is used afterwards, as in <code>1 + F(n - 1)</code>, is not a jump.",
                        spec);
    }

    [Fact]
    public void S2_10_CallsThatGoTooDeepStopAProgramThatRunsInsideAHostsProcess()
    {
        // mill run and a woven program own their process, and the case
        // S2_10_calls_too_deep proves those. A host that runs a program
        // inside its own process must get the stop as any other stop, and
        // keep running. The thread here has a small stack, so the stop
        // comes from the check of the stack that is left.
        string ws = Workspace();
        string file = Path.Combine(ws, "forever.shoddy");
        File.WriteAllText(file, J(
            "Def Forever(n As Number) As Number",
            "    1 + Forever(n + 1)",
            "",
            "Def Main()",
            "    Print(\"START\")",
            "    Print(Forever(0))"));
        var machines = new MachineSet();
        List<Line> lines = Lexer.ReadProgram(file, machines.TryResolve);
        var seeded = new ShoddyProgram();
        machines.SeedInto(seeded);
        ShoddyProgram parsed = Parser.Parse(lines, seeded);

        var output = new StringWriter();
        var errors = new StringWriter();
        int exit = -1;
        Exception? thrown = null;
        TextWriter was = Console.Error;
        Engine.OwnsProcess = false;
        Console.SetError(errors);
        try
        {
            var thread = new Thread(() =>
            {
                try
                {
                    exit = Weaver.Execute(parsed, machines.Machines, output, TextReader.Null);
                }
                catch (Exception e)
                {
                    thrown = e;
                }
            }, 16 * 1024 * 1024);
            thread.Start();
            thread.Join();
        }
        finally
        {
            Console.SetError(was);
        }

        Assert.Null(thrown);
        Assert.Equal(1, exit);
        Assert.Equal("START", output.ToString().Trim());
        Assert.Equal("ERROR (line 1): the calls went too deep", errors.ToString().Trim());
    }
}
