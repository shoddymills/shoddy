// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Runtime;

namespace Shoddy.Tests;

/// <summary>
/// The INKEY builtin on its redirected-input path, run through a whole
/// woven program: when the engine's reader is not the live console, InKey
/// gives one key per call as the spec's key table lists it, and Chr(4)
/// at the end of the input, which is what makes key-driven programs
/// testable headless (feed a StringReader). An escape sequence is one
/// key in the table's one form, whichever form the terminal sent.
/// </summary>
public class InKeyTests
{
    [Fact]
    public void ConsumesOneKeyPerCallThenReportsTheEnd()
    {
        // three calls against two fed characters: "a", "b", then Chr(4)
        string output = Run(
            "Def Main()\n    Print(InKey() & InKey() & \"|\" & Str(Asc(InKey())) & \"|\")\n",
            "ab");
        Assert.Equal("ab|4|\n", output);
    }

    [Fact]
    public void ReportsTheEndOfInputWithoutBlocking()
    {
        string output = Run(
            "Def Main()\n    Print(\"got[\" & Str(Asc(InKey())) & \"]\")\n",
            "");
        Assert.Equal("got[4]\n", output);
    }

    [Fact]
    public void ArrowSequenceArrivesWholeUnderRedirectedInput()
    {
        // the application-mode right arrow, exactly as the console path
        // encodes it — one InKey answers the whole sequence
        string output = Run(
            "Def Main()\n    Let k = InKey()\n    If k = Chr(27) & \"OC\" Then\n        Print(\"whole\")\n    Else\n        Print(\"split\")\n",
            "\x1bOC");
        Assert.Equal("whole\n", output);
    }

    [Fact]
    public void CsiArrowFormArrivesWholeInTheTablesForm()
    {
        // ESC [ D, the arrow's normal-mode form, is the same key as ESC O D
        string output = Run(
            "Def Main()\n    Let k = InKey()\n    If k = Chr(27) & \"OD\" Then\n        Print(\"whole\")\n    Else\n        Print(\"split\")\n",
            "\x1b[D");
        Assert.Equal("whole\n", output);
    }

    [Fact]
    public void ABareEscapeStaysASingleKey()
    {
        string output = Run(
            "Def Main()\n    Print(Str(Len(InKey())))\n",
            "\x1b");
        Assert.Equal("1\n", output);
    }

    [Fact]
    public void EscapeWithACharacterStraightAfterIsOneUnknownKey()
    {
        // ESC then q together is what a terminal sends for Alt+Q, a key
        // the table does not list: one unknown key, then the end
        string output = Run(
            "Def Main()\n    Let a = InKey()\n    Let b = InKey()\n    Print(Ifte(a = Chr(27) & \"?\", \"unknown\", \"other\") & Str(Asc(b)))\n",
            "\x1bq");
        Assert.Equal("unknown4\n", output);
    }

    // ---- helper --------------------------------------------------------

    static string Run(string src, string feed)
    {
        string ws = Path.Combine(Path.GetTempPath(), "shoddy-inkey", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(ws);
        string f = Path.Combine(ws, "prog.shoddy");
        File.WriteAllText(f, src);

        var machines = new MachineSet();
        var lines = Lexer.ReadProgram(f, machines.TryResolve);
        var prog = new ShoddyProgram();
        machines.SeedInto(prog);
        Parser.Parse(lines, prog);
        var output = new StringWriter();
        int exit = Weaver.Execute(prog, machines.Machines, output, new StringReader(feed), Array.Empty<string>());
        Assert.True(exit == 0, $"expected exit 0, got {exit}");
        return output.ToString();
    }
}
