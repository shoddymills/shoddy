// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Runtime;
using Xunit;

namespace Shoddy.Tests.Conformance;

/// <summary>
/// The conformance suite of this repository: the folder conformance/, its
/// cases, its list of criteria, and one run of every case, made once and
/// read by every test that asks.
/// </summary>
static class Suite
{
    public static readonly string Dir = Path.Combine(RepoRoot.Dir, "conformance");

    static string Rel(string path) => Path.GetRelativePath(RepoRoot.Dir, path).Replace('\\', '/');

    /// <summary>A file a person put there. A dot file is the desktop's own.</summary>
    static IEnumerable<string> Visible(IEnumerable<string> files) =>
        files.Where(f => !Path.GetFileName(f).StartsWith('.')).OrderBy(f => f, StringComparer.Ordinal);

    /// <summary>The expect file of every case, in the order of the case
    /// names.</summary>
    public static List<string> ExpectFiles() =>
        Directory.Exists(Dir)
            ? Directory.GetFiles(Dir, "*.expect", SearchOption.AllDirectories)
                .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal).ToList()
            : new List<string>();

    static readonly Lazy<Dictionary<string, CaseResult>> results = new(RunEveryCase);

    /// <summary>Every case by name, after one run of the suite.</summary>
    public static IReadOnlyDictionary<string, CaseResult> Results => results.Value;

    static Dictionary<string, CaseResult> RunEveryCase()
    {
        var all = new Dictionary<string, CaseResult>(StringComparer.Ordinal);
        var cases = new List<Case>();
        var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in ExpectFiles())
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (!named.Add(name)) continue;   // a second case of one name: Listing reports it
            try
            {
                cases.Add(Case.Read(file));
            }
            catch (Exception e) when (e is FormatException or IOException)
            {
                all[name] = new CaseResult { Name = name, Broken = e.Message };
            }
        }
        using var runner = new Runner();
        foreach (CaseResult r in runner.RunAll(cases, Math.Clamp(Environment.ProcessorCount / 2, 1, 8)))
            all[r.Name] = r;
        return all;
    }

    /// <summary>Fails the test, and so the build, for a case that was run
    /// and did not give its expected result. The message is the case's
    /// report: its name, what was expected and what was found.</summary>
    public static void Check(CaseResult r)
    {
        if (r.LeftOut == null && !r.Passed) Assert.Fail(r.Report());
    }

    /// <summary>What is wrong with the suite as a folder of cases. Empty
    /// when nothing is.</summary>
    public static List<string> Listing()
    {
        var wrong = new List<string>();
        if (!Directory.Exists(Dir))
        {
            wrong.Add("there is no conformance folder");
            return wrong;
        }

        var library = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string machines = Path.Combine(RepoRoot.Dir, "machines");
        foreach (string dir in new[] { machines, Path.Combine(machines, "seeds") })
            foreach (string f in Directory.GetFiles(dir, "*.shoddy"))
                library.Add(Path.GetFileName(f));

        foreach (string f in Visible(Directory.GetFiles(Dir)))
            if (Path.GetFileName(f) is not ("README.md" or "criteria.txt"))
                wrong.Add($"{Rel(f)} is not part of the suite");

        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string d in Directory.GetDirectories(Dir).OrderBy(path => path, StringComparer.Ordinal))
        {
            Match story = Regex.Match(Path.GetFileName(d), @"^s(\d\d)$");
            if (!story.Success)
            {
                wrong.Add($"{Rel(d)}: a story folder is named s01, s02 and so on");
                continue;
            }
            if (Directory.GetDirectories(d).Length > 0) wrong.Add($"{Rel(d)} holds a folder, and a case is two files");
            foreach (string f in Visible(Directory.GetFiles(d)))
            {
                string ext = Path.GetExtension(f), name = Path.GetFileNameWithoutExtension(f);
                if (ext is not (".shoddy" or ".expect"))
                {
                    wrong.Add($"{Rel(f)} is neither a program nor an expect file");
                    continue;
                }
                string other = Path.ChangeExtension(f, ext == ".shoddy" ? ".expect" : ".shoddy");
                if (!File.Exists(other)) wrong.Add($"{Rel(f)} has no {Path.GetFileName(other)} beside it");
                Match id = Regex.Match(name, @"^S(\d+)_(\d+)_[a-z0-9_]+$");
                if (!id.Success)
                    wrong.Add($"{Rel(f)}: a case is named for its criterion, as S4_3_what_it_shows");
                else if (int.Parse(id.Groups[1].Value) != int.Parse(story.Groups[1].Value))
                    wrong.Add($"{Rel(f)} is in the folder of another story");

                if (ext == ".expect")
                {
                    if (names.TryGetValue(name, out string? first)) wrong.Add($"{Rel(f)} has the name of {first}");
                    else names[name] = Rel(f);
                    try
                    {
                        Case.Read(f);
                    }
                    catch (FormatException e)
                    {
                        wrong.Add(e.Message);
                    }
                }
                else
                {
                    foreach (Match include in Regex.Matches(File.ReadAllText(f), "^Include\\s+\"([^\"]+)\"",
                                                            RegexOptions.Multiline | RegexOptions.IgnoreCase))
                        if (!library.Contains(include.Groups[1].Value))
                            wrong.Add($"{Rel(f)} includes {include.Groups[1].Value}, which is not a machine of the standard library");
                }
            }
        }
        return wrong;
    }

    /// <summary>What a program needs of its host, from the engine's own
    /// table of capabilities: the builtins it calls, and what the machine
    /// words it calls reach. `terminal` is counted only for a program that
    /// reads keys. The table gives it to Print, Write, Input and InputLine
    /// as well, and those work on the standard streams of any host.</summary>
    public static SortedSet<string> NeedsOf(string program)
    {
        string source = File.ReadAllText(program);
        bool includes = Regex.IsMatch(source, "^\\s*Include\\s+\"", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        var needs = new SortedSet<string>(includes ? ReachedByTheMill(program) : Reached(program),
                                          StringComparer.Ordinal);
        needs.Remove("terminal");
        if (ReadsKeys(source)) needs.Add("terminal");
        return needs;
    }

    /// <summary>What a program that includes no machine reaches, read
    /// here.</summary>
    static IEnumerable<string> Reached(string program)
    {
        var machines = new MachineSet();
        List<Line> lines = Lexer.ReadProgram(program, (path, qual) => MachineResolve.Resolve(machines, path, qual));
        var seeded = new ShoddyProgram();
        machines.SeedInto(seeded);
        return CapabilityLint.Used(Parser.Parse(lines, seeded), machines).Keys;
    }

    /// <summary>What a program that includes machines of the standard
    /// library reaches, asked of the mill as a process of its own. The
    /// library is loaded there and not here: one process loads one library
    /// of a name, and other tests of this host load a library they built.
    /// With a manifest beside the program that declares nothing, the mill
    /// warns once for each capability the program reaches.</summary>
    static IEnumerable<string> ReachedByTheMill(string program)
    {
        string name = Path.GetFileName(program);
        string folder = Path.Combine(Path.GetTempPath(), "shoddy-conformance-needs", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.Copy(program, Path.Combine(folder, name));
            File.WriteAllText(Path.Combine(folder, Manifest.FileName), "{ \"capabilities\": {} }\n");
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
            {
                WorkingDirectory = folder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (string variable in psi.Environment.Keys
                         .Where(k => k.StartsWith("SHODDY", StringComparison.OrdinalIgnoreCase)).ToList())
                psi.Environment.Remove(variable);
            psi.ArgumentList.Add(TestHost.MillDll);
            psi.ArgumentList.Add("gen");
            psi.ArgumentList.Add(name);

            using var mill = new System.Diagnostics.Process { StartInfo = psi };
            mill.Start();
            Task<string> generated = mill.StandardOutput.ReadToEndAsync();
            Task<string> said = mill.StandardError.ReadToEndAsync();
            if (!mill.WaitForExit(60_000))
            {
                try
                {
                    mill.Kill(entireProcessTree: true);
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception
                                              or AggregateException)
                {
                    // It ended as the limit passed.
                }
                throw new InvalidOperationException($"the mill did not say within 60 s what {name} reaches");
            }
            mill.WaitForExit();
            Task.WaitAll(generated, said);
            if (mill.ExitCode != 0)
                throw new InvalidOperationException($"the mill could not say what {name} reaches: {said.Result}");
            return Regex.Matches(said.Result, @"^capability: ([a-z0-9]+) is used \(", RegexOptions.Multiline)
                .Select(warned => warned.Groups[1].Value).ToList();
        }
        finally
        {
            try
            {
                Directory.Delete(folder, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A file still held by the process as it ends. The folder
                // is under the temp folder, and nothing reads it again.
            }
        }
    }

    static bool ReadsKeys(string source)
    {
        foreach (string raw in source.Split('\n'))
        {
            string line = Regex.Replace(raw, "\"[^\"]*\"", "\"\"");
            line = Regex.Replace(line, @"('|\bRem\b).*$", "", RegexOptions.IgnoreCase);
            if (Regex.IsMatch(line, @"\bInKey\b", RegexOptions.IgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>One line of criteria.txt.</summary>
    public sealed record Criterion(int Story, int Number, bool ByCase, bool ByEngine)
    {
        public string Id => $"S{Story}.{Number}";
        public bool Built => ByCase || ByEngine;
    }

    public static List<Criterion> Criteria()
    {
        var list = new List<Criterion>();
        foreach (string line in File.ReadAllLines(Path.Combine(Dir, "criteria.txt")))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            Match m = Regex.Match(line, @"^S(\d+)\.(\d+)( case)?( engine)?$");
            if (!m.Success)
                throw new FormatException($"criteria.txt: '{line}' is not a criterion line, such as 'S4.3 case'");
            list.Add(new Criterion(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value),
                                   m.Groups[3].Success, m.Groups[4].Success));
        }
        return list;
    }

    /// <summary>The engine tests of the feature: every test of this
    /// namespace whose name begins with the number of a criterion.</summary>
    public static List<(int Story, int Number, string Name)> EngineTests()
    {
        var tests = new List<(int, int, string)>();
        foreach (Type type in typeof(Suite).Assembly.GetTypes().Where(t => t.Namespace == typeof(Suite).Namespace))
        {
            foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance |
                                                          BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (method.GetCustomAttributes(typeof(FactAttribute), true).Length == 0) continue;
                Match id = Regex.Match(method.Name, @"^S(\d+)_(\d+)_");
                if (id.Success)
                    tests.Add((int.Parse(id.Groups[1].Value), int.Parse(id.Groups[2].Value), $"{type.Name}.{method.Name}"));
            }
        }
        return tests;
    }

    /// <summary>An example a page marks: the code it shows, when it shows
    /// code, and the result it shows.</summary>
    public sealed record Example(string Name, string? Code, string? Result);

    /// <summary>
    /// The examples of a docs page that show a result. The page marks each
    /// one with the name of its case: data-case on the element that holds
    /// the code, and data-result on the element that holds the result. A
    /// result the page gives in words carries the value in data-value.
    /// </summary>
    public static List<Example> Examples(string page, List<string> wrong)
    {
        string html = File.ReadAllText(Path.Combine(RepoRoot.Dir, "docs", page));
        var codes = new Dictionary<string, string>(StringComparer.Ordinal);
        var shown = new Dictionary<string, string>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (Match m in Regex.Matches(html,
                     "<(?<tag>[a-z]+)\\b(?<attrs>[^>]*\\bdata-(?<what>case|result)=\"(?<name>[^\"]*)\"[^>]*)>(?<body>.*?)</\\k<tag>>",
                     RegexOptions.Singleline))
        {
            string name = m.Groups["name"].Value;
            string text = Squash(WebUtility.HtmlDecode(Regex.Replace(m.Groups["body"].Value, "<[^>]+>", "")));
            if (!order.Contains(name)) order.Add(name);
            if (m.Groups["what"].Value == "case")
            {
                if (!codes.TryAdd(name, text)) wrong.Add($"docs/{page} marks the code of {name} twice");
            }
            else
            {
                Match value = Regex.Match(m.Groups["attrs"].Value, "\\bdata-value=\"([^\"]*)\"");
                if (!shown.TryAdd(name, value.Success ? WebUtility.HtmlDecode(value.Groups[1].Value) : text))
                    wrong.Add($"docs/{page} marks the result of {name} twice");
            }
        }
        return order.Select(n => new Example(n, codes.GetValueOrDefault(n), shown.GetValueOrDefault(n))).ToList();
    }

    /// <summary>Text with every run of white space as one space.</summary>
    public static string Squash(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    /// <summary>
    /// Whether the output a case expects is the result a page shows. The
    /// case prints the value, so the output is the result and a line end.
    /// A result in double quotes is a String, which Print writes without
    /// them. A result that ends in three dots gives the first digits only.
    /// </summary>
    public static bool Shows(string result, byte[] output)
    {
        string printed = Encoding.UTF8.GetString(output);
        if (result.EndsWith("...", StringComparison.Ordinal))
            return printed.StartsWith(result[..^3], StringComparison.Ordinal) &&
                   printed.IndexOf('\n') == printed.Length - 1;
        if (result.Length >= 2 && result[0] == '"' && result[^1] == '"') result = result[1..^1];
        return printed == result + "\n";
    }
}
