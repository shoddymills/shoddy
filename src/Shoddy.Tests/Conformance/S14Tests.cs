// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Net;
using System.Text.RegularExpressions;
using Xunit;

namespace Shoddy.Tests.Conformance;

/// <summary>
/// F02 story S14, every page says what the engine does: the engine tests.
/// A page is the spec, the quick reference, the guide, the errors page,
/// every machine, mill and seed page, and every machine, mill and seed
/// source. These tests read the pages as text, with markup removed, and
/// hold them to the engine's own sources. The cases in conformance/s14/
/// prove the behaviour S14.3 states.
/// </summary>
public class S14Tests
{
    static readonly string Root = RepoRoot.Dir;

    static string Text(string html) =>
        Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", "")), @"\s+", " ");

    static string Page(string rel) => Text(File.ReadAllText(Path.Combine(Root, rel)));

    static string Source(string rel) => File.ReadAllText(Path.Combine(Root, rel));

    /// <summary>Every page, as S14 defines one, by its path from the root.</summary>
    static IEnumerable<string> Pages()
    {
        foreach (string p in new[] { "docs/spec.html", "docs/quickref.html", "docs/guide.html", "docs/errors.html", "docs/hosting.html" })
            yield return p;
        foreach (string dir in new[] { "docs/machines", "docs/mills" })
            foreach (string f in Directory.GetFiles(Path.Combine(Root, dir), "*.html"))
                yield return Path.GetRelativePath(Root, f).Replace('\\', '/');
        foreach (string dir in new[] { "machines", "mills" })
            foreach (string f in Directory.GetFiles(Path.Combine(Root, dir), "*.shoddy", SearchOption.AllDirectories))
                yield return Path.GetRelativePath(Root, f).Replace('\\', '/');
    }

    /// <summary>Fails naming every item, when there are any.</summary>
    static void None(string what, IEnumerable<string> items)
    {
        var all = items.ToList();
        Assert.True(all.Count == 0, what + ":\n" + string.Join("\n", all));
    }

    static string Read(string rel) => rel.EndsWith(".html") ? Page(rel) : Regex.Replace(Source(rel), @"\s+", " ");

    // ---- S14.1 --------------------------------------------------------

    /// <summary>Answers that stories S2 to S13 replaced. No page may keep one.</summary>
    static readonly string[] OldAnswers =
    {
        "frequency must be positive",
        "duration must be at least 0 ms",
        "A FREQUENCY CANNOT BE NEGATIVE",
        "CANNOT LAST LESS THAN NO TIME",
        "NETWORK IS DISABLED",
        "the network is off. Start the mill",
        "SHODDY_ALLOW_NET",
        "SHODDY_TLS_INSECURE",
        "BYTESOFTEXT: character",
        "is not bound until later in the file",
        "NO SUCH HOST OR REFUSED",
        "Only a function compares by identity",
        "about 1e-14 over the ranges",
        "applies to notes queued after it as well as the one sounding",
        "The mill lets queued notes finish before it exits",
    };

    [Fact]
    public void S14_1_NoPageKeepsAnAnswerTheEngineNoLongerGives()
    {
        var found = new List<string>();
        foreach (string page in Pages())
        {
            string text = Read(page);
            foreach (string old in OldAnswers)
                if (text.Contains(old, StringComparison.Ordinal))
                    found.Add($"{page}: \"{old}\"");
        }
        Assert.True(found.Count == 0, "pages that keep an old answer:\n" + string.Join("\n", found));
    }

    // ---- S14.2 --------------------------------------------------------

    [Fact]
    public void S14_2_TheSurveysWrongStatementsAreCorrectedInEveryCopy()
    {
        // Val reads only a source literal: no page calls it strtod or says
        // it answers 0 for text that is not a number.
        foreach (string page in Pages().Where(p => p.EndsWith(".html")))
        {
            string text = Read(page);
            Assert.DoesNotMatch(new Regex(@"Val\w* (answers|gives|returns) 0 "), text);
            Assert.DoesNotContain("only a self call", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("only self calls", text, StringComparison.OrdinalIgnoreCase);
        }
        Assert.DoesNotContain("strtod", Page("docs/spec.html"));
        Assert.DoesNotContain("strtod", Page("docs/machines/json.html"));

        // Functions and scribblers both compare by identity.
        Assert.Contains("A scribbler also compares by identity", Page("docs/spec.html"));

        // Erf reaches 1 in a Number, so no page says it stays inside -1 to 1.
        Assert.DoesNotContain("strictly between -1 and 1", Page("docs/machines/stats.html"));
        Assert.DoesNotContain("strictly between \u22121 and 1", Page("docs/machines/stats.html"));
    }

    // ---- S14.4 --------------------------------------------------------

    [Fact]
    public void S14_4_TheCostTableNamesEveryListAndArrayWordAndEachIsABuiltin()
    {
        string spec = File.ReadAllText(Path.Combine(Root, "docs/spec.html"));
        int at = spec.IndexOf("The cost of every list and array word", StringComparison.Ordinal);
        Assert.True(at >= 0, "the spec has no cost table");
        int end = spec.IndexOf("<h2", at, StringComparison.Ordinal);
        string table = spec[at..end];
        var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match row in Regex.Matches(table, @"<tr><td><code>([^<]+)</code>"))
            foreach (string w in WebUtility.HtmlDecode(row.Groups[1].Value).Split(' ', StringSplitOptions.RemoveEmptyEntries))
                named.Add(w);

        string[] every =
        {
            "First", "Rest", "Prepend", "Length", "IsEmpty", "Nth", "SetNth", "Concat", "Append",
            "Reverse", "ToArray", "ToList", "Map", "Filter", "Fold", "Each", "ZipWith", "Taken",
            "DropN", "DropAt", "Shuffle", "Sample", "Range", "Dim", "Sort", "&", "Len", "Join", "Split",
        };
        None("cost table lacks", every.Where(w => !named.Contains(w)));
    }

    // ---- S14.5 --------------------------------------------------------

    /// <summary>Every reason a guarded word can answer, as the engine
    /// writes it.</summary>
    static readonly string[] Reasons =
    {
        "IS NOT GRANTED", "OUTSIDE THE FILE ROOT",
        "IS A DIRECTORY", "NO SUCH FILE", "ACCESS DENIED", "UNREADABLE", "NO SUCH FOLDER", "UNWRITABLE",
        "NOT VALID UTF-8", "ALREADY OPEN", "TOO MANY OPEN FILES", "TOO LONG",
        "TIMED OUT", "REFUSED", "NO SUCH HOST", "RESET BY THE PEER", "CLOSED BY THE PEER", "UNREACHABLE",
        "THE CONNECTION BROKE PART WAY THROUGH", "TOO LARGE", "TOO MANY OPEN SOCKETS",
        "TLS HANDSHAKE TIMED OUT", "TLS HANDSHAKE FAILED (WRONG HOST NAME, OR AN UNTRUSTED CERTIFICATE)",
        "IS SMALLER THAN 1x1", "IS LARGER THAN 8192x8192", "ALL 16 WINDOWS ARE OPEN", "THERE IS NO DISPLAY",
        "THIS HOST HAS NO WINDOW",
    };

    /// <summary>Every reason text the engine can put in an Err, with its
    /// interpolated sizes and counts filled in: the parenthesised reason of
    /// each CANNOT text, each literal a reason helper answers, and each
    /// literal given to PushConnErr or assigned to a why.</summary>
    static HashSet<string> EngineReasons()
    {
        string engine = Source("src/Shoddy.Runtime/Engine.cs")
            .Replace("{ScribblerHandle.MaxOpen}", "16").Replace("{ScribblerHandle.MaxSide}", "8192")
            .Replace("{wid}x{hgt} ", "");
        var given = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(engine, @"CANNOT [A-Z ]+(?:'\{\w+\}' )?\(([A-Z][A-Z0-9 \-]+)\)"))
            given.Add(m.Groups[1].Value);
        foreach (Match m in Regex.Matches(engine, @"CANNOT OPEN A WINDOW\. (THIS HOST HAS NO WINDOW)"))
            given.Add(m.Groups[1].Value);
        foreach (Match m in Regex.Matches(engine, @"PushConnErr\(\w+, \w+, ""([^""]+)""\)"))
            given.Add(m.Groups[1].Value);
        foreach (Match m in Regex.Matches(engine, @"\bwhy = ""([^""]+)"""))
            given.Add(m.Groups[1].Value);
        foreach (Match m in Regex.Matches(engine, @"forTry \? \$""([^""]+)"""))
            given.Add(m.Groups[1].Value);
        foreach (string helper in new[] { "ReadWhy(", "WriteWhy(", "NetWhy(Exception", "NetWhyOf(" })
        {
            int at = engine.IndexOf($"static string {helper}", StringComparison.Ordinal);
            Assert.True(at >= 0, helper);
            int end = engine.IndexOf("\n\n", at, StringComparison.Ordinal);
            foreach (Match m in Regex.Matches(engine[at..end], "\"([A-Z][A-Z0-9 ,\\-\\(\\)]+)\""))
                given.Add(m.Groups[1].Value);
        }
        return given;
    }

    [Fact]
    public void S14_5_EveryReasonAGuardedWordCanAnswerIsOnTheSpecAndTheErrorsPage()
    {
        // The engine gives no reason the list lacks, and every listed
        // reason is one the engine gives.
        var given = EngineReasons();
        None("the engine gives a reason not listed", given.Where(g => !Reasons.Contains(g)));
        None("the engine no longer gives", Reasons.Where(r => r != "IS NOT GRANTED" && !given.Contains(r)));
        Assert.Contains("$\"{capability.ToUpperInvariant()} IS NOT GRANTED\"", Source("src/Shoddy.Runtime/Grants.cs"));

        string spec = Page("docs/spec.html"), errors = Page("docs/errors.html");
        var missing = new List<string>();
        foreach (string r in Reasons)
        {
            if (!spec.Contains(r, StringComparison.Ordinal)) missing.Add($"spec: {r}");
            if (!errors.Contains(r, StringComparison.Ordinal)) missing.Add($"errors page: {r}");
        }
        Assert.True(missing.Count == 0, string.Join("\n", missing));
    }

    // ---- S14.6 --------------------------------------------------------

    [Theory]
    [InlineData("TryAppendLine", "docs/machines/file.html")]
    [InlineData("TryAppendFile", "docs/machines/file.html")]
    [InlineData("TryTcpRecv", "docs/machines/net.html")]
    [InlineData("TryTcpSend", "docs/machines/net.html")]
    [InlineData("ClockUtc", "docs/machines/clock.html")]
    public void S14_6_EachNewWordIsOnTheSpecTheQuickReferenceAndItsMachinePageAndIsTyped(string word, string machinePage)
    {
        foreach (string page in new[] { "docs/spec.html", "docs/quickref.html", machinePage })
            Assert.True(Page(page).Contains(word, StringComparison.Ordinal), $"{page} does not give {word}");
        Assert.Contains($"\"{word.ToUpperInvariant()}\"", Source("src/Shoddy.Compiler/TypeChecker.cs"));
        Assert.Contains($"case \"{word.ToUpperInvariant()}\"", Source("src/Shoddy.Runtime/Engine.cs"));
    }

    // ---- S14.7 --------------------------------------------------------

    /// <summary>Stop and refusal texts this feature added or changed,
    /// with their fixed part.</summary>
    static readonly string[] Messages =
    {
        "the calls went too deep",
        "is too large for a Number",
        "is not a finite number",
        "the method did not converge for these arguments",
        "needs a whole number, got",
        "is below 1",
        "is negative",
        "is outside 0 to 255",
        "the result is too large",
        "this line is not valid UTF-8 text",
        "two commas with nothing between them",
        "the pattern binds",
        "mixes named and positional arguments",
        "is not a Unicode code point",
        "BYTESTEXT: not valid UTF-8",
        "the input is not valid UTF-8 text",
        "which this host did not grant",
        "ScribblerOpen: size must be at most {n}x{n}, got",
        "ScribblerOpen: all {n} windows are open. Close one before opening another",
        "ScribblerOpen: there is no display to open a window on",
        "ScribblerWait: the window is hidden by --no-window and no timer is set, so no event can arrive",
        "ScribblerSetInterval: the interval must be 0 or more, got",
        "SETFPS: THE RATE MUST BE ABOVE 0",
        "DRAWLINE: AN END IS NOT A WHOLE NUMBER",
        "Sound: frequency must be from 1 to 20000 Hz, got",
        "Sound: duration must be from 0 to 300000 ms, got",
        "NoteOn: frequency must be from 1 to 20000 Hz, got",
        "SoundQueue: frequency must be 0 for a rest, or from 1 to 20000 Hz, got",
        "SoundQueue: duration must be from 0 to 300000 ms, got",
        "THE FREQUENCY MUST BE 0 FOR A REST, OR FROM 1 TO 20000 HZ",
        "THE LENGTH MUST BE FROM 0 TO 300000 MS",
        "DELETEFILE: cannot delete '{path}'",
        "TRYAPPENDLINE: the line holds a line end",
    };

    [Fact]
    public void S14_7_EveryMessageThisFeatureAddsIsOnTheErrorsPage()
    {
        string errors = Page("docs/errors.html");
        None("the errors page lacks", Messages.Where(m => !errors.Contains(m, StringComparison.Ordinal)));
    }
}
