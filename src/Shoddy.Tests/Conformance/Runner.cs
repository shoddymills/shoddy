// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Shoddy.Tests.Conformance;

/// <summary>The four kinds of build each case is run under.</summary>
enum Kind { RunCompiled, RunSource, WovenCompiled, WovenSource }

static class KindWords
{
    public static string Words(this Kind kind) => kind switch
    {
        Kind.RunCompiled => "mill run with the library compiled",
        Kind.RunSource => "mill run with the library as source",
        Kind.WovenCompiled => "a woven program with the library compiled",
        _ => "a woven program with the library as source",
    };
}

/// <summary>What one kind of build gave for a case.</summary>
sealed class Found
{
    public Kind Kind;
    public bool TimedOut;
    /// <summary>A fault of the run itself, where there is no result to
    /// compare.</summary>
    public string? Fault;
    public int Exit;
    public byte[] Output = Array.Empty<byte>();
    public string Errors = "";
    /// <summary>Woven kinds: the mill's own line on the error stream of
    /// the weave. It says whether a compiled library was linked.</summary>
    public string WeaveLine = "";
    /// <summary>Woven kinds: whether the weave left any file.</summary>
    public bool Built;
    /// <summary>Each process started, as its id and its start time. An id
    /// alone can be given again to a later process.</summary>
    public List<string> Processes = new();
    /// <summary>Seconds each of those processes ran.</summary>
    public List<double> Seconds = new();
    /// <summary>Where it differs from what the case expects. Empty when
    /// it gave the expected result.</summary>
    public List<string> Differences = new();

    /// <summary>The same run, recorded under a second kind: a case that
    /// includes nothing is one command for both forms of the library.</summary>
    public Found As(Kind kind)
    {
        var f = (Found)MemberwiseClone();
        f.Kind = kind;
        f.Differences = new List<string>();
        return f;
    }

    public bool Same(Found other) =>
        TimedOut == other.TimedOut && Fault == other.Fault && Exit == other.Exit &&
        Output.AsSpan().SequenceEqual(other.Output) && Errors == other.Errors;
}

/// <summary>A case after the suite ran: left out, or run under each kind.</summary>
sealed class CaseResult
{
    public string Name = "";
    public Case? Case;
    /// <summary>Why the case could not be run at all: its expect file is
    /// wrong, or its program is missing.</summary>
    public string? Broken;
    /// <summary>Why the case was left out: what it needs that the host
    /// does not have.</summary>
    public string? LeftOut;
    /// <summary>The program includes a machine, so the two forms of the
    /// library are two different builds.</summary>
    public bool Includes;
    /// <summary>One for each kind, in the order of <see cref="Kind"/>.</summary>
    public Found[] Kinds = Array.Empty<Found>();

    public bool Passed =>
        Broken == null && LeftOut == null && Kinds.Length == 4 && Kinds.All(k => k.Differences.Count == 0);

    /// <summary>The case by name, and for each kind that differs, what was
    /// expected and what was found.</summary>
    public string Report()
    {
        if (Broken != null) return $"conformance case {Name} could not be run: {Broken}";
        if (LeftOut != null) return $"conformance case {Name} was left out: it {LeftOut}";
        if (Passed) return $"conformance case {Name} passed";
        var text = new StringBuilder($"conformance case {Name} failed\n");
        foreach (IGrouping<string, Found> group in Kinds.Where(k => k.Differences.Count > 0)
                                                         .GroupBy(k => string.Join("\n", k.Differences)))
        {
            text.Append("under ").Append(string.Join(", and under ", group.Select(k => k.Kind.Words()))).Append(":\n");
            foreach (string line in group.Key.Split('\n')) text.Append("  ").Append(line).Append('\n');
        }
        return text.ToString();
    }
}

/// <summary>
/// Runs a case as conformance/README.md says: the real mill, a process for
/// each run, the case's flags, arguments, input and environment, and a
/// time limit. Each case is run four ways: under `mill run` and woven, each
/// with the standard library compiled and as source.
///
/// The library as source is the machine sources copied beside the case.
/// The mill splices a file it finds beside the program, and links the
/// compiled machine for a file it finds only in its library, so the same
/// Include gives each form with no switch on the mill.
/// </summary>
sealed class Runner : IDisposable
{
    /// <summary>The mill, as `dotnet MillDll ...` runs it.</summary>
    public string MillDll = TestHost.MillDll;

    /// <summary>The machine sources, copied beside a case to give it the
    /// library as source.</summary>
    public string Machines = Path.Combine(TestHost.Dir, "machines");

    /// <summary>What this host has, of the things a case can need.</summary>
    public HashSet<string> Has = HostHas();

    /// <summary>Called as each process starts. A test uses it to end a
    /// process from outside, as a crash of the engine would.</summary>
    public Action<Case, Kind, Process>? Started;

    readonly string scratch = Path.Combine(Path.GetTempPath(), "shoddy-conformance", Guid.NewGuid().ToString("N"));

    /// <summary>What the desktop mill has under a test host. Never a
    /// terminal: a case is run with its streams redirected. A window needs
    /// a display, by the rule `build.sh prove` uses.</summary>
    public static HashSet<string> HostHas()
    {
        var has = new HashSet<string>(StringComparer.Ordinal) { "file", "net", "buzzer", "clock", "random" };
        bool display = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        if (display) has.Add("scribbler");
        return has;
    }

    public void Dispose() => Remove(scratch);

    /// <summary>Every case, in order. Cases run several at a time, except
    /// one that binds a port, opens a window, plays a sound or reads keys:
    /// those share the host with each other, so they run one at a time.</summary>
    public List<CaseResult> RunAll(IReadOnlyList<Case> cases, int atOnce)
    {
        var results = new CaseResult?[cases.Count];
        static bool Alone(Case c) => c.Needs.Any(n => n is "net" or "scribbler" or "buzzer" or "terminal");
        List<int> together = Enumerable.Range(0, cases.Count).Where(i => !Alone(cases[i])).ToList();
        if (atOnce <= 1)
        {
            foreach (int i in together) results[i] = Run(cases[i]);
        }
        else
        {
            Parallel.ForEach(together, new ParallelOptions { MaxDegreeOfParallelism = atOnce },
                             i => results[i] = Run(cases[i]));
        }
        for (int i = 0; i < cases.Count; i++) results[i] ??= Run(cases[i]);
        return results.Select(r => r!).ToList();
    }

    public CaseResult Run(Case c)
    {
        var r = new CaseResult { Name = c.Name, Case = c };
        string[] missing = c.Needs.Where(n => !Has.Contains(n)).ToArray();
        if (missing.Length > 0)
        {
            r.LeftOut = $"needs {string.Join(" and ", missing)}, which this host does not have";
            return r;
        }
        try
        {
            r.Includes = Regex.IsMatch(File.ReadAllText(c.Program), @"^Include\b",
                                       RegexOptions.Multiline | RegexOptions.IgnoreCase);
            Found run = UnderMill(c, Kind.RunCompiled);
            Found runSource = r.Includes ? UnderMill(c, Kind.RunSource) : run.As(Kind.RunSource);
            Found woven = Woven(c, Kind.WovenCompiled);
            Found wovenSource = r.Includes ? Woven(c, Kind.WovenSource) : woven.As(Kind.WovenSource);
            r.Kinds = new[] { run, runSource, woven, wovenSource };
            foreach (Found f in r.Kinds) Compare(c, f);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            r.Broken = e.Message;
        }
        finally
        {
            Remove(Path.Combine(scratch, c.Name));
        }
        return r;
    }

    /// <summary>Where a result differs from the case's expect file.</summary>
    static void Compare(Case c, Found f)
    {
        if (f.Fault != null)
        {
            f.Differences.Add(f.Fault);
            return;
        }
        if (f.TimedOut)
        {
            f.Differences.Add($"did not end within its limit of {c.Limit} s");
            return;
        }
        string text = c.Refusal ? "refusal text" : "stop text";
        if (f.Exit != c.Exit)
        {
            f.Differences.Add($"exit expected: {c.Exit}");
            f.Differences.Add($"exit found: {f.Exit}");
        }
        if (!f.Output.AsSpan().SequenceEqual(c.Output))
        {
            f.Differences.Add($"output expected: {Quote(c.Output)}");
            f.Differences.Add($"output found: {Quote(f.Output)}");
        }
        if (f.Errors != c.Errors)
        {
            f.Differences.Add($"{text} expected: {Quote(Encoding.UTF8.GetBytes(c.Errors))}");
            f.Differences.Add($"{text} found: {Quote(Encoding.UTF8.GetBytes(f.Errors))}");
        }
        if (c.Refusal && f.Built) f.Differences.Add("the refused build left files in its output folder");
    }

    /// <summary>Bytes as a quoted string on one line, so a line end, a
    /// tab and a byte that is not printable ASCII can each be seen.</summary>
    public static string Quote(byte[] bytes)
    {
        var s = new StringBuilder("\"");
        foreach (byte b in bytes)
        {
            switch (b)
            {
                case (byte)'\n': s.Append("\\n"); break;
                case (byte)'\r': s.Append("\\r"); break;
                case (byte)'\t': s.Append("\\t"); break;
                case (byte)'"': s.Append("\\\""); break;
                case (byte)'\\': s.Append("\\\\"); break;
                default:
                    if (b >= 0x20 && b < 0x7F) s.Append((char)b);
                    else s.Append("\\x").Append(b.ToString("X2", CultureInfo.InvariantCulture));
                    break;
            }
        }
        return s.Append('"').ToString();
    }

    /// <summary>A folder of its own for one kind of one case: work/, the
    /// working folder with the program in it, and woven/ for a weave.</summary>
    string Work(Case c, Kind kind, out string woven)
    {
        string root = Path.Combine(scratch, c.Name, kind.ToString());
        string work = Path.Combine(root, "work");
        woven = Path.Combine(root, "woven");
        Directory.CreateDirectory(work);
        if (kind is Kind.RunSource or Kind.WovenSource)
        {
            foreach (string dir in new[] { Machines, Path.Combine(Machines, "seeds") })
            {
                if (!Directory.Exists(dir)) continue;
                foreach (string source in Directory.GetFiles(dir, "*.shoddy"))
                    File.Copy(source, Path.Combine(work, Path.GetFileName(source)), true);
            }
        }
        File.Copy(c.Program, Path.Combine(work, Path.GetFileName(c.Program)), true);
        return work;
    }

    /// <summary>A process in the case's working folder, with the case's
    /// environment. Every SHODDY variable of this host is removed first,
    /// so a case sees only what its own env lines set.</summary>
    static ProcessStartInfo Dotnet(Case c, string work, bool woven)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = work,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string name in psi.Environment.Keys
                     .Where(k => k.StartsWith("SHODDY", StringComparison.OrdinalIgnoreCase)).ToList())
            psi.Environment.Remove(name);
        // --allow-net is a flag of the mill. A woven program is told the
        // same thing through the variable the mill itself sets.
        if (woven && c.Flags.Contains("--allow-net")) psi.Environment["SHODDY_ALLOW_NET"] = "1";
        foreach ((string name, string value) in c.Env) psi.Environment[name] = value;
        return psi;
    }

    Found UnderMill(Case c, Kind kind)
    {
        var f = new Found { Kind = kind };
        string work = Work(c, kind, out _);
        ProcessStartInfo psi = Dotnet(c, work, woven: false);
        psi.ArgumentList.Add(MillDll);
        psi.ArgumentList.Add("run");
        foreach (string flag in c.Flags) psi.ArgumentList.Add(flag);
        psi.ArgumentList.Add(Path.GetFileName(c.Program));
        foreach (string arg in c.Args) psi.ArgumentList.Add(arg);
        Take(f, Start(c, psi, c.Input, f), work);
        return f;
    }

    Found Woven(Case c, Kind kind)
    {
        var f = new Found { Kind = kind };
        string work = Work(c, kind, out string woven);
        ProcessStartInfo weave = Dotnet(c, work, woven: false);
        weave.ArgumentList.Add(MillDll);
        weave.ArgumentList.Add("weave");
        foreach (string flag in c.Flags) weave.ArgumentList.Add(flag);
        weave.ArgumentList.Add(Path.GetFileName(c.Program));
        weave.ArgumentList.Add("-o");
        weave.ArgumentList.Add(woven);
        Ran wove = Start(c, weave, Array.Empty<byte>(), f);
        if (wove.TimedOut || wove.Fault != null || wove.Exit != 0)
        {
            // The weave is the result: a refusal, or a mill that failed.
            Take(f, wove, work);
            f.Built = Directory.Exists(woven) && Directory.EnumerateFileSystemEntries(woven).Any();
            return f;
        }

        // A weave that worked prints its own line and nothing else. A
        // warning beside it would be lost if it were not looked for here.
        string said = Clean(wove.Err, work);
        string[] lines = said.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        f.WeaveLine = lines.FirstOrDefault(l => l.StartsWith("mill: wove ", StringComparison.Ordinal)) ?? "";
        if (f.WeaveLine == "" || lines.Length != 1 || wove.Out.Length > 0)
        {
            f.Fault = $"the weave printed {Quote(wove.Out)} and {Quote(Encoding.UTF8.GetBytes(said))}, " +
                      "where only its own 'mill: wove' line is expected";
            return f;
        }
        f.Built = true;

        ProcessStartInfo run = Dotnet(c, work, woven: true);
        run.ArgumentList.Add(Path.Combine(woven, Path.GetFileNameWithoutExtension(c.Program) + ".dll"));
        foreach (string arg in c.Args) run.ArgumentList.Add(arg);
        Take(f, Start(c, run, c.Input, f), work);
        return f;
    }

    static void Take(Found f, Ran ran, string work)
    {
        f.TimedOut = ran.TimedOut;
        f.Fault = ran.Fault;
        f.Exit = ran.Exit;
        f.Output = ran.Out;
        f.Errors = Clean(ran.Err, work);
    }

    /// <summary>The error stream as the expect file writes it: line ends
    /// as line feeds, and the working folder removed from the front of a
    /// file name. On macOS the temp folder has a second spelling, under
    /// /private, and a message may carry either.</summary>
    static string Clean(byte[] errors, string work)
    {
        string text = Encoding.UTF8.GetString(errors).Replace("\r\n", "\n");
        foreach (string folder in new[] { "/private" + work, work })
            text = text.Replace(folder + Path.DirectorySeparatorChar, "");
        return text;
    }

    sealed record Ran(int Exit, byte[] Out, byte[] Err, bool TimedOut, string? Fault);

    /// <summary>One process, ended at the case's limit if it has not
    /// ended by itself. Both streams are read while it runs, so neither
    /// pipe can fill and block it.</summary>
    Ran Start(Case c, ProcessStartInfo psi, byte[] input, Found f)
    {
        var clock = Stopwatch.StartNew();
        using var p = new Process { StartInfo = psi };
        p.Start();
        string at;
        try
        {
            at = p.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            at = DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
        }
        f.Processes.Add($"{p.Id}@{at}");
        Started?.Invoke(c, f.Kind, p);

        Task<byte[]> output = Drain(p.StandardOutput.BaseStream);
        Task<byte[]> errors = Drain(p.StandardError.BaseStream);
        Task fed = Task.Run(() =>
        {
            try
            {
                p.StandardInput.BaseStream.Write(input, 0, input.Length);
                p.StandardInput.Close();
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // The program ended without reading all of its input.
            }
        });

        bool ended = p.WaitForExit(c.Limit * 1000);
        if (!ended)
        {
            try
            {
                p.Kill(entireProcessTree: true);
            }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException)
            {
                // It ended as the limit passed.
            }
            p.WaitForExit();
        }
        bool closed = Task.WaitAll(new Task[] { output, errors, fed }, TimeSpan.FromSeconds(10));
        f.Seconds.Add(clock.Elapsed.TotalSeconds);
        if (!closed)
            return new Ran(0, Array.Empty<byte>(), Array.Empty<byte>(), !ended, "the streams of the process did not close");
        return new Ran(ended ? p.ExitCode : 0, output.Result, errors.Result, !ended, null);
    }

    static async Task<byte[]> Drain(Stream stream)
    {
        var all = new MemoryStream();
        await stream.CopyToAsync(all).ConfigureAwait(false);
        return all.ToArray();
    }

    static void Remove(string folder)
    {
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A file still held by a process that is ending. The folder is
            // under the temp folder, and nothing reads it again.
        }
    }
}
