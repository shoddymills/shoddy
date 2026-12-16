// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Shoddy.Tests.Conformance;

/// <summary>
/// F02 story S1, the conformance suite and its runner: one test for each
/// criterion, named by its number, and one row for each case of the suite.
/// Joins the "golden" collection because every case is a child process.
/// </summary>
[Collection("golden")]
public class S01Tests
{
    readonly ITestOutputHelper output;

    public S01Tests(ITestOutputHelper output) => this.output = output;

    static string J(params string[] lines) => string.Join('\n', lines) + "\n";

    /// <summary>A folder of cases written for one test. The suite's own
    /// cases are in conformance/; these prove the runner.</summary>
    sealed class Folder : IDisposable
    {
        readonly string dir =
            Path.Combine(Path.GetTempPath(), "shoddy-conformance-cases", Guid.NewGuid().ToString("N"));

        public Folder() => Directory.CreateDirectory(dir);

        /// <summary>Writes the two files and gives the expect file.</summary>
        public string Write(string name, string program, string expect)
        {
            File.WriteAllText(Path.Combine(dir, name + ".shoddy"), program);
            string file = Path.Combine(dir, name + ".expect");
            File.WriteAllText(file, expect);
            return file;
        }

        public Case Add(string name, string program, string expect) => Case.Read(Write(name, program, expect));

        public void Dispose()
        {
            try
            {
                Directory.Delete(dir, true);
            }
            catch (IOException)
            {
                // Under the temp folder, and nothing reads it again.
            }
        }
    }

    public static IEnumerable<object[]> CaseNames() =>
        Suite.ExpectFiles().Select(file => new object[] { Path.GetFileNameWithoutExtension(file) });

    /// <summary>The suite itself: each case, run under each kind of build.</summary>
    [Theory]
    [MemberData(nameof(CaseNames))]
    public void EachCaseOfTheSuiteGivesItsExpectedResult(string name)
    {
        CaseResult result = Suite.Results[name];
        if (result.LeftOut != null)
        {
            output.WriteLine(result.Report());
            return;
        }
        Suite.Check(result);
    }

    [Fact]
    public void S1_1_EachCaseIsAProgramBesideItsFlagsArgumentsInputEnvironmentAndExpectedResult()
    {
        // The suite as it is listed: two files for each case, named for a
        // criterion, each expect file readable, and each program including
        // nothing but the standard library.
        List<string> wrong = Suite.Listing();
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Assert.NotEmpty(Suite.ExpectFiles());

        using var folder = new Folder();
        using var runner = new Runner();

        // Every labelled part reaches the program, and every expected part
        // is compared: flags, arguments, input, the output with no final
        // line end, the stop text and the exit code.
        Case everyPart = folder.Add("S1_1_every_part",
            J("Def Main()",
              "    Print(Length(Args()))",
              "    Print(Nth(Args(), 2))",
              "    Print(NetAllowed())",
              "    Print(\"HELLO \" & Input(\"NAME? \"))",
              "    Write(\"AND STOPS\")",
              "    Error(\"AS EXPECTED\")"),
            J("flags: --allow-net",
              "args: alpha \"two words\"",
              "limit: 30",
              "exit: 1",
              "--- input",
              "ANN",
              "--- output, no final line end",
              "2",
              "two words",
              "True",
              "NAME? HELLO ANN",
              "AND STOPS",
              "--- stop",
              "ERROR (line 7): AS EXPECTED"));
        Assert.Equal(new[] { "--allow-net" }, everyPart.Flags);
        Assert.Equal(new[] { "alpha", "two words" }, everyPart.Args);
        Assert.Equal(30, everyPart.Limit);
        Assert.Equal(1, everyPart.Exit);
        Suite.Check(runner.Run(everyPart));

        // The environment: a variable the case sets is seen, and no
        // variable of this host is. An Include nothing uses is a lint
        // warning, which SHODDY_LINT=0 silences under run and weave.
        Case environment = folder.Add("S1_1_environment",
            J("Include \"math.shoddy\"", "", "Def Main()", "    Print(\"seen\")"),
            J("env: SHODDY_LINT=0", "exit: 0", "--- output", "seen"));
        Suite.Check(runner.Run(environment));
        Case plain = folder.Add("S1_1_plain",
            J("Def Main()", "    Print(NetAllowed())"),
            J("exit: 0", "--- output", "False"));
        Suite.Check(runner.Run(plain));

        // A refusal: the text, the exit code, nothing printed and nothing
        // built.
        Case refused = folder.Add("S1_1_refused",
            J("Def Main()", "    Print(\"NEVER\")", "    Print(1 + \"a\")"),
            J("exit: 1",
              "--- refusal",
              "S1_1_refused.shoddy:3:13: error: expected Number, found String",
              "ERROR: 1 type error: nothing was built"));
        Assert.True(refused.Refusal);
        CaseResult refusal = runner.Run(refused);
        Suite.Check(refusal);
        Assert.All(refusal.Kinds, found => Assert.False(found.Built));

        // A file the format does not allow is refused, and never read as
        // something else.
        string program = J("Def Main()", "    Print(1)");
        foreach ((string name, string expect) in new[]
                 {
                     ("S1_1_no_exit", J("--- output", "1")),
                     ("S1_1_unknown_label", J("exits: 0")),
                     ("S1_1_unknown_part", J("exit: 0", "--- outptu", "1")),
                     ("S1_1_unknown_need", J("needs: printer", "exit: 0")),
                     ("S1_1_stop_and_refusal", J("exit: 1", "--- stop", "A", "--- refusal", "B")),
                     ("S1_1_exit_twice", J("exit: 0", "exit: 1")),
                     ("S1_1_output_with_refusal", J("exit: 1", "--- output", "1", "--- refusal", "B")),
                 })
        {
            string file = folder.Write(name, program, expect);
            Assert.Throws<FormatException>(() => Case.Read(file));
        }
    }

    [Fact]
    public void S1_2_EachCaseRunsUnderMillRunAndWovenWithTheLibraryAsSourceAndCompiledAndGivesTheSameResult()
    {
        int including = 0;
        foreach (CaseResult result in Suite.Results.Values.Where(x => x.LeftOut == null))
        {
            Assert.True(result.Broken == null, result.Report());
            Assert.Equal(new[] { Kind.RunCompiled, Kind.RunSource, Kind.WovenCompiled, Kind.WovenSource },
                         result.Kinds.Select(found => found.Kind).ToArray());
            foreach (Found other in result.Kinds.Skip(1))
                Assert.True(other.Same(result.Kinds[0]),
                    $"{result.Name} gave one result under {result.Kinds[0].Kind.Words()} " +
                    $"and another under {other.Kind.Words()}\n{result.Report()}");

            // A case that includes a machine is two different builds for
            // the two forms of the library. The mill's own line after a
            // weave says which it made: it names a library it linked.
            if (!result.Includes || result.Case!.Refusal) continue;
            including++;
            Assert.Contains("(against ", result.Kinds[2].WeaveLine);
            Assert.DoesNotContain("(against ", result.Kinds[3].WeaveLine);
            Assert.Equal(6, result.Kinds.SelectMany(found => found.Processes).Distinct().Count());
        }
        Assert.True(including > 0, "no case of the suite includes a machine, so the library as source was never used");
    }

    [Fact]
    public void S1_3_ACaseWhoseResultDiffersFailsTheBuildAndNamesTheCaseTheResultExpectedAndTheResultFound()
    {
        using var folder = new Folder();
        using var runner = new Runner();
        Case differs = folder.Add("S1_3_differs",
            J("Def Main()", "    Print(4)", "    Error(\"BOOM\")"),
            J("exit: 0", "--- output", "3"));

        CaseResult result = runner.Run(differs);
        Assert.False(result.Passed);

        // The same check each case of the suite goes through fails the
        // test, and so the build.
        XunitException failure = Assert.ThrowsAny<XunitException>(() => Suite.Check(result));
        Assert.Contains("S1_3_differs", failure.Message);
        Assert.Contains("exit expected: 0", failure.Message);
        Assert.Contains("exit found: 1", failure.Message);
        Assert.Contains("output expected: \"3\\n\"", failure.Message);
        Assert.Contains("output found: \"4\\n\"", failure.Message);
        Assert.Contains("stop text expected: \"\"", failure.Message);
        Assert.Contains("stop text found: \"ERROR (line 3): BOOM\\n\"", failure.Message);
        foreach (Kind kind in Enum.GetValues<Kind>()) Assert.Contains(kind.Words(), failure.Message);
    }

    [Fact]
    public void S1_4_ACaseThatDoesNotEndOrEndsItsProcessFailsByNameAndTheCasesAfterItRun()
    {
        using var folder = new Folder();
        string[] spins =
        {
            "Def Spin(n As Number) As Number",
            "    Spin(n + 1)",
            "",
            "Def Main()",
            "    Print(Spin(0))",
        };
        Case never = folder.Add("S1_4_a_never_ends", J(spins), J("limit: 2", "exit: 0"));
        Case dies = folder.Add("S1_4_b_process_ends", J(spins), J("exit: 0"));
        Case after = folder.Add("S1_4_c_runs_after", J("Def Main()", "    Print(1)"), J("exit: 0", "--- output", "1"));

        using var runner = new Runner();
        // Each process of the second case is ended from outside as it
        // starts, as a crash of the engine would end it.
        runner.Started = (started, _, process) =>
        {
            if (started.Name == "S1_4_b_process_ends") process.Kill(entireProcessTree: true);
        };
        List<CaseResult> results = runner.RunAll(new[] { never, dies, after }, atOnce: 1);

        // The case that does not end fails by name, at its limit.
        CaseResult first = results[0];
        Assert.False(first.Passed);
        Assert.Contains("S1_4_a_never_ends", first.Report());
        Assert.Contains("did not end within its limit of 2 s", first.Report());
        Assert.All(first.Kinds, found => Assert.True(found.TimedOut));
        Assert.InRange(first.Kinds[0].Seconds.Single(), 2.0, 10.0);

        // The case whose process ended fails by name, and not at a limit.
        CaseResult second = results[1];
        Assert.False(second.Passed);
        Assert.Contains("S1_4_b_process_ends", second.Report());
        Assert.All(second.Kinds, found => Assert.False(found.TimedOut));
        Assert.All(second.Kinds, found => Assert.NotEqual(0, found.Exit));

        // The case after them still runs.
        Suite.Check(results[2]);
        Assert.True(results[2].Passed);

        // Each case had processes of its own.
        List<List<string>> processes =
            results.Select(x => x.Kinds.SelectMany(found => found.Processes).Distinct().ToList()).ToList();
        Assert.All(processes, own => Assert.NotEmpty(own));
        Assert.Equal(processes.Sum(own => own.Count), processes.SelectMany(own => own).Distinct().Count());
    }

    [Fact]
    public void S1_5_ACaseSaysWhatItNeedsAndAHostWithoutItLeavesTheCaseOutByName()
    {
        // Every case of the suite says what its program reaches, no more
        // and no less. A refused program never runs, so it needs nothing.
        var wrong = new List<string>();
        foreach (string file in Suite.ExpectFiles())
        {
            Case listed = Case.Read(file);
            SortedSet<string> reaches = listed.Refusal ? new SortedSet<string>() : Suite.NeedsOf(listed.Program);
            if (!reaches.SetEquals(listed.Needs))
                wrong.Add($"{listed.Name} says it needs [{string.Join(" ", listed.Needs)}] " +
                          $"and its program reaches [{string.Join(" ", reaches)}]");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));

        using var folder = new Folder();

        // Each of the seven needs is found from a word that reaches it.
        string everyNeed = folder.Write("S1_5_every_need",
            J("Def Main()",
              "    Print(ReadFile(\"A.TXT\"))",
              "    Print(TryTcpConnect(\"localhost\", 9))",
              "    Print(ScribblerWidth(ScribblerCanvas(4, 4)))",
              "    Sound(440, 10)",
              "    Print(InKey())",
              "    Print(Ticks())",
              "    Print(Rnd())"),
            J("needs: file net scribbler buzzer terminal clock random", "exit: 0"));
        Assert.Equal(Case.NeedNames.OrderBy(need => need, StringComparer.Ordinal).ToArray(),
                     Suite.NeedsOf(Path.ChangeExtension(everyNeed, ".shoddy")).ToArray());

        // The standard streams are no need: every host has them.
        string streams = folder.Write("S1_5_standard_streams",
            J("Def Main()", "    Write(Input(\"NAME? \"))", "    Print(InEnded(InputLine(\"\")))"),
            J("exit: 0"));
        Assert.Empty(Suite.NeedsOf(Path.ChangeExtension(streams, ".shoddy")));

        // A word of a library machine counts for what its own body
        // reaches. Another word of the same machine that reaches nothing
        // counts for nothing.
        string drawn = folder.Write("S1_5_library_word_draws",
            J("Include \"math.shoddy\"", "", "Def Main()", "    Print(RandInt(1, 1))"),
            J("needs: random", "exit: 0", "--- output", "1"));
        Assert.Equal(new[] { "random" }, Suite.NeedsOf(Path.ChangeExtension(drawn, ".shoddy")).ToArray());
        string pure = folder.Write("S1_5_library_word_pure",
            J("Include \"math.shoddy\"", "", "Def Main()", "    Print(Clamp(5, 1, 3))"),
            J("exit: 0", "--- output", "3"));
        Assert.Empty(Suite.NeedsOf(Path.ChangeExtension(pure, ".shoddy")));

        // A host without what a case needs leaves the case out by name,
        // starts nothing for it, and runs the cases it can.
        Case needsFile = folder.Add("S1_5_needs_file",
            J("Def Main()", "    WriteFile(\"MADE.TXT\", \"KEPT\")", "    Print(ReadFile(\"MADE.TXT\"))"),
            J("needs: file", "exit: 0", "--- output", "KEPT"));
        Assert.Equal(new[] { "file" }, Suite.NeedsOf(needsFile.Program).ToArray());
        Case noNeed = folder.Add("S1_5_no_need", J("Def Main()", "    Print(1)"), J("exit: 0", "--- output", "1"));

        using var without = new Runner();
        without.Has.Remove("file");
        CaseResult left = without.Run(needsFile);
        Assert.NotNull(left.LeftOut);
        Assert.Empty(left.Kinds);
        Assert.Contains("S1_5_needs_file", left.Report());
        Assert.Contains("needs file", left.Report());
        CaseResult ran = without.Run(noNeed);
        Assert.True(ran.Passed, ran.Report());

        // A host that has files runs the same case.
        using var whole = new Runner();
        CaseResult kept = whole.Run(needsFile);
        Assert.True(kept.Passed, kept.Report());

        // The cases of the suite this host left out, each by name.
        foreach (CaseResult result in Suite.Results.Values.Where(x => x.LeftOut != null))
            output.WriteLine(result.Report());
    }

    [Fact]
    public void S1_6_EachCriterionOfABuiltStoryHasACaseOrAnEngineTestWithItsNumberInTheName()
    {
        List<Suite.Criterion> criteria = Suite.Criteria();
        var wrong = new List<string>();

        // The list is whole: stories from 1 with no gap, each story's
        // criteria from 1 with no gap. A story is built whole, so it is
        // marked whole or not at all.
        List<int> stories = criteria.Select(c => c.Story).Distinct().ToList();
        if (!stories.SequenceEqual(Enumerable.Range(1, stories.Count)))
            wrong.Add("criteria.txt: the stories are not numbered from 1 with no gap");
        foreach (IGrouping<int, Suite.Criterion> story in criteria.GroupBy(c => c.Story))
        {
            if (!story.Select(c => c.Number).SequenceEqual(Enumerable.Range(1, story.Count())))
                wrong.Add($"criteria.txt: the criteria of S{story.Key} are not numbered from 1 with no gap");
            if (story.Any(c => c.Built) && !story.All(c => c.Built))
                wrong.Add($"criteria.txt: S{story.Key} is marked in part, and a story is built whole");
        }
        Assert.Contains(criteria, c => c.Story == 1 && c.Built);

        List<(int Story, int Number, string Name)> cases = Suite.ExpectFiles()
            .Select(file => Path.GetFileNameWithoutExtension(file))
            .Select(name => (Name: name, Id: Regex.Match(name, @"^S(\d+)_(\d+)_")))
            .Where(x => x.Id.Success)
            .Select(x => (int.Parse(x.Id.Groups[1].Value), int.Parse(x.Id.Groups[2].Value), x.Name))
            .ToList();
        List<(int Story, int Number, string Name)> tests = Suite.EngineTests();

        // Each criterion of a built story has the proof the list gives it.
        foreach (Suite.Criterion built in criteria.Where(c => c.Built))
        {
            if (built.ByCase && !cases.Any(k => k.Story == built.Story && k.Number == built.Number))
                wrong.Add($"{built.Id} is marked case, and no case is named S{built.Story}_{built.Number}_...");
            if (built.ByEngine && !tests.Any(t => t.Story == built.Story && t.Number == built.Number))
                wrong.Add($"{built.Id} is marked engine, and no engine test is named S{built.Story}_{built.Number}_...");
        }

        // And nothing is named for a criterion the list does not mark so.
        foreach ((int story, int number, string name) in cases)
            if (!criteria.Any(c => c.Story == story && c.Number == number && c.ByCase))
                wrong.Add($"case {name} is named for a criterion that criteria.txt does not mark case");
        foreach ((int story, int number, string name) in tests)
            if (!criteria.Any(c => c.Story == story && c.Number == number && c.ByEngine))
                wrong.Add($"engine test {name} is named for a criterion that criteria.txt does not mark engine");

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public void S1_7_EachExampleInTheSpecAndTheQuickReferenceThatShowsAResultIsRunAndGivesIt()
    {
        var wrong = new List<string>();
        var marked = new HashSet<string>(StringComparer.Ordinal);
        foreach (string page in new[] { "spec.html", "quickref.html" })
        {
            List<Suite.Example> examples = Suite.Examples(page, wrong);
            Assert.True(examples.Count > 0, $"docs/{page} marks no example");
            foreach (Suite.Example example in examples)
            {
                marked.Add(example.Name);
                if (!example.Name.StartsWith("S1_7_", StringComparison.Ordinal) ||
                    !Suite.Results.TryGetValue(example.Name, out CaseResult? result) || result.Case == null)
                {
                    wrong.Add($"docs/{page} marks {example.Name}, and the suite has no such case of S1.7");
                    continue;
                }

                // The case runs the code the page shows, and expects the
                // result the page shows.
                string program = Suite.Squash(File.ReadAllText(result.Case.Program));
                if (example.Code != null && !program.Contains(example.Code, StringComparison.Ordinal))
                    wrong.Add($"docs/{page} shows the code '{example.Code}', and case {example.Name} does not run it");
                if (example.Result == null)
                    wrong.Add($"docs/{page} marks the code of {example.Name} and no result");
                else if (!Suite.Shows(example.Result, result.Case.Output))
                    wrong.Add($"docs/{page} shows the result '{example.Result}', " +
                              $"and case {example.Name} expects {Runner.Quote(result.Case.Output)}");

                // And the engine gives it, under each kind of build.
                if (!result.Passed) wrong.Add(result.Report());
            }
        }

        // A case of S1.7 is an example of a page.
        foreach (string name in Suite.Results.Keys.Where(n => n.StartsWith("S1_7_", StringComparison.Ordinal)))
            if (!marked.Contains(name))
                wrong.Add($"case {name} is an example of neither page: no page marks it");

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }
}
