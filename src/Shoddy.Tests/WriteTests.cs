// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Runtime;

namespace Shoddy.Tests;

/// <summary>
/// Write, the console word that puts a value out with no newline after
/// it. Print is Write and a newline; a prompt whose answer follows on the
/// same line, an echo of one key, or a line built in pieces needs the half
/// without the newline. Each test weaves a program to memory and reads
/// what it wrote, the `mill run` path. The story is S2.1 of the sophie
/// mill, which asked for the word.
/// </summary>
public class WriteTests
{
    [Fact]
    public void S2_1_WriteLeavesNoNewline()
    {
        string src = "Def Main()\n    Write(\"a\")\n    Print(\"b\")\n";
        Assert.Equal("ab\n", RunSource("write-ab", src));
    }

    [Fact]
    public void S2_1_WriteFormatsAValueAsPrintDoes()
    {
        string src = "Def Main()\n    Write(1.5)\n    Write(\" \")\n    Write(True)\n    Write(\"\")\n    Print(\"\")\n";
        Assert.Equal("1.5 True\n", RunSource("write-values", src));
    }

    [Fact]
    public void S2_1_APromptAndItsEchoShareALine()
    {
        string src = "Def Main()\n    Write(\"> \")\n    Write(\"PRINT 2+2\")\n    Print(\"\")\n    Print(\"         4\")\n";
        Assert.Equal("> PRINT 2+2\n         4\n", RunSource("write-prompt", src));
    }

    /// <summary>Weave and run a program given as source, from a fresh
    /// directory beside the repo's machines so an Include resolves.</summary>
    static string RunSource(string name, string src)
    {
        string dir = Path.Combine(Path.GetTempPath(), "shoddy-woven", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string sb = Path.Combine(dir, name + ".shoddy");
        File.WriteAllText(sb, src);
        var machines = new MachineSet();
        List<Line> lines = Lexer.ReadProgram(sb, machines.TryResolve);
        var prog = new ShoddyProgram();
        machines.SeedInto(prog);
        ShoddyProgram parsed = Parser.Parse(lines, prog);
        var output = new StringWriter();
        Assert.Equal(0, Weaver.Execute(parsed, machines.Machines, output, TextReader.Null, null));
        return output.ToString();
    }
}
