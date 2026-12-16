// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Text;
using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Hosting;
using Shoddy.Runtime;
using Xunit;

namespace Shoddy.Tests.Conformance;

/// <summary>
/// F02 story S6, the reading of a source: the engine tests. They cover
/// what a case file cannot hold: a source that is not UTF-8, and a machine
/// constant. The cases in conformance/s06/ prove the rest.
/// </summary>
[Collection("golden")]
public class S06Tests
{
    static string Workspace()
    {
        string ws = Path.Combine(Path.GetTempPath(), "shoddy-s06", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(ws);
        return ws;
    }

    [Fact]
    public void S6_3_ASourceThatIsNotUtf8IsRefusedAtItsLine()
    {
        string path = Path.Combine(Workspace(), "latin1.shoddy");
        var bytes = new List<byte>();
        bytes.AddRange(Encoding.ASCII.GetBytes("Def Main()\n    Print(\"caf"));
        bytes.Add(0xE9);
        bytes.AddRange(Encoding.ASCII.GetBytes("\")\n"));
        File.WriteAllBytes(path, bytes.ToArray());

        var e = Assert.Throws<ShoddyError>(() => Lexer.ReadProgram(path));
        Assert.Equal(2, e.Line);
        Assert.Equal(path, e.File);
        Assert.Equal("this line is not valid UTF-8 text", e.Message);
    }

    [Fact]
    public void S6_12_AMachineConstantThatUsesAReplacedBuiltinIsRefused()
    {
        string path = Path.Combine(Workspace(), "redefmod.shoddy");
        File.WriteAllText(path,
            "Redef Mod(a As Number, b As Number) As Number\n" +
            "    0\n" +
            "\n" +
            "Let K = 7 Mod 3\n");
        var set = new MachineSet();
        var e = Assert.Throws<ShoddyError>(() =>
        {
            var lines = Lexer.ReadProgram(path, set.TryResolve);
            var prog = new ShoddyProgram();
            set.SeedInto(prog);
            Parser.Parse(lines, prog);
            Weaver.WeaveMachine(prog, path, MillVerbs.MachineOut(path, null, false), set.Machines);
        });
        Assert.Equal(4, e.Line);
        Assert.Equal("the constant 'K' uses MOD, which this machine replaces with Redef. A constant cannot use a replaced builtin",
                     e.Message);
    }
}
