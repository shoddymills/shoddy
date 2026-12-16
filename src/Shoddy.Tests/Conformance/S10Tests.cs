// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Runtime;
using Xunit;

namespace Shoddy.Tests.Conformance;

/// <summary>
/// F02 story S10, keys, text and time the same on every platform: the
/// engine tests. Keys are fed to the engine as a pipe or a host would feed
/// them, and the console's own keys through the one mapping every platform
/// uses. The cases in conformance/s10/ prove the console bytes.
/// </summary>
public class S10Tests
{
    // ---- the engine ----------------------------------------------------

    static string Key(Engine rt)
    {
        rt.Builtin("INKEY", 1);
        return rt.Pop(1).Str!;
    }

    static Engine Piped(string input) => new(TextWriter.Null, new StringReader(input));

    /// <summary>Input that arrives over time, as a pipe gives it: what is
    /// sent is read when it is sent, and nothing more until the next.</summary>
    sealed class Feed : TextReader
    {
        readonly BlockingCollection<string> q = new();
        string rest = "";

        public void Send(string s) => q.Add(s);
        public void End() => q.CompleteAdding();

        public override int Read(char[] buffer, int index, int count)
        {
            if (rest.Length == 0)
            {
                if (!q.TryTake(out string? s, Timeout.Infinite)) return 0;
                rest = s;
            }
            int n = Math.Min(count, rest.Length);
            rest.CopyTo(0, buffer, index, n);
            rest = rest[n..];
            return n;
        }

        public override int Read()
        {
            var one = new char[1];
            return Read(one, 0, 1) == 0 ? -1 : one[0];
        }
    }

    /// <summary>A host's reader as ShoddyHost documents it: Peek answers
    /// at once, Read blocks for one character, and nothing else is
    /// overridden, so TextReader's own block read waits to fill its whole
    /// buffer. A host's on-screen terminal feeds keys this way.</summary>
    sealed class HostQueue : TextReader
    {
        readonly ConcurrentQueue<char> pending = new();
        readonly SemaphoreSlim available = new(0);
        volatile bool complete;

        public void Send(string s)
        {
            foreach (char ch in s) { pending.Enqueue(ch); available.Release(); }
        }

        public void End() { complete = true; available.Release(); }

        public override int Peek() => pending.TryPeek(out char ch) ? ch : -1;

        public override int Read()
        {
            while (true)
            {
                if (pending.TryDequeue(out char ch)) return ch;
                if (complete) return -1;
                available.Wait();
            }
        }
    }

    /// <summary>The first key that is not "", within a second.</summary>
    static string Next(Engine rt)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 1000)
        {
            string k = Key(rt);
            if (k != "") return k;
            Thread.Sleep(2);
        }
        return "";
    }

    const string Esc = "\x1b";

    // ---- S10.1 ---------------------------------------------------------

    public static IEnumerable<object[]> Table() => new[]
    {
        new object[] { "a", "a" },
        new object[] { "é", "é" },
        new object[] { "😀", "😀" },
        new object[] { "\r", "\r" },
        new object[] { "\n", "\r" },
        new object[] { "\r\n", "\r" },
        new object[] { Esc + "OM", "\r" },
        new object[] { "\t", "\t" },
        new object[] { Esc + "[Z", Esc + "[Z" },
        new object[] { "\x7f", "\x7f" },
        new object[] { "\x01", "\x01" },
        new object[] { "\x1a", "\x1a" },
        new object[] { Esc, Esc },
        new object[] { Esc + "[A", Esc + "OA" },
        new object[] { Esc + "OA", Esc + "OA" },
        new object[] { Esc + "[B", Esc + "OB" },
        new object[] { Esc + "OB", Esc + "OB" },
        new object[] { Esc + "[C", Esc + "OC" },
        new object[] { Esc + "OC", Esc + "OC" },
        new object[] { Esc + "[D", Esc + "OD" },
        new object[] { Esc + "OD", Esc + "OD" },
        new object[] { Esc + "OP", Esc + "OP" },
        new object[] { Esc + "[11~", Esc + "OP" },
        new object[] { Esc + "[[A", Esc + "OP" },
        new object[] { Esc + "OQ", Esc + "OQ" },
        new object[] { Esc + "[12~", Esc + "OQ" },
        new object[] { Esc + "OR", Esc + "OR" },
        new object[] { Esc + "[13~", Esc + "OR" },
        new object[] { Esc + "OS", Esc + "OS" },
        new object[] { Esc + "[14~", Esc + "OS" },
        new object[] { Esc + "[15~", Esc + "[15~" },
        new object[] { Esc + "[[E", Esc + "[15~" },
        new object[] { Esc + "[17~", Esc + "[17~" },
        new object[] { Esc + "[18~", Esc + "[18~" },
        new object[] { Esc + "[19~", Esc + "[19~" },
        new object[] { Esc + "[20~", Esc + "[20~" },
        new object[] { Esc + "[21~", Esc + "[21~" },
        new object[] { Esc + "[23~", Esc + "[23~" },
        new object[] { Esc + "[24~", Esc + "[24~" },
        new object[] { Esc + "[1~", Esc + "[1~" },
        new object[] { Esc + "[7~", Esc + "[1~" },
        new object[] { Esc + "[H", Esc + "[1~" },
        new object[] { Esc + "OH", Esc + "[1~" },
        new object[] { Esc + "[2~", Esc + "[2~" },
        new object[] { Esc + "[3~", Esc + "[3~" },
        new object[] { Esc + "[4~", Esc + "[4~" },
        new object[] { Esc + "[8~", Esc + "[4~" },
        new object[] { Esc + "[F", Esc + "[4~" },
        new object[] { Esc + "OF", Esc + "[4~" },
        new object[] { Esc + "[5~", Esc + "[5~" },
        new object[] { Esc + "[6~", Esc + "[6~" },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void S10_1_EveryKeyFromAPipeGivesTheTablesValue(string sent, string value)
    {
        var rt = Piped(sent);
        Assert.Equal(value, Key(rt));
        Assert.Equal("\x04", Key(rt));
    }

    [Fact]
    public void S10_1_EveryKeyFromTheConsoleGivesTheTablesValue()
    {
        // Every platform's console reads a key as a ConsoleKeyInfo, and one
        // mapping turns it into the table's value.
        static string Of(char c, ConsoleKey k, bool shift = false, bool alt = false, bool ctrl = false) =>
            Keys.OfConsoleKey(new ConsoleKeyInfo(c, k, shift, alt, ctrl));
        Assert.Equal("\r", Of('\r', ConsoleKey.Enter));
        Assert.Equal("\r", Of('\n', ConsoleKey.Enter));
        Assert.Equal("\t", Of('\t', ConsoleKey.Tab));
        Assert.Equal(Esc + "[Z", Of('\t', ConsoleKey.Tab, shift: true));
        Assert.Equal("\x7f", Of('\b', ConsoleKey.Backspace));
        Assert.Equal(Esc, Of('\x1b', ConsoleKey.Escape));
        Assert.Equal("a", Of('a', ConsoleKey.A));
        Assert.Equal("A", Of('A', ConsoleKey.A, shift: true));
        Assert.Equal("é", Of('é', ConsoleKey.E));
        Assert.Equal("\x01", Of('\x01', ConsoleKey.A, ctrl: true));
        Assert.Equal(Esc + "OA", Of('\0', ConsoleKey.UpArrow));
        Assert.Equal(Esc + "OB", Of('\0', ConsoleKey.DownArrow));
        Assert.Equal(Esc + "OC", Of('\0', ConsoleKey.RightArrow));
        Assert.Equal(Esc + "OD", Of('\0', ConsoleKey.LeftArrow));
        string[] f = { "OP", "OQ", "OR", "OS", "[15~", "[17~", "[18~", "[19~", "[20~", "[21~", "[23~", "[24~" };
        for (int i = 0; i < 12; i++)
            Assert.Equal(Esc + f[i], Of('\0', ConsoleKey.F1 + i));
        Assert.Equal(Esc + "[1~", Of('\0', ConsoleKey.Home));
        Assert.Equal(Esc + "[2~", Of('\0', ConsoleKey.Insert));
        Assert.Equal(Esc + "[3~", Of('\0', ConsoleKey.Delete));
        Assert.Equal(Esc + "[4~", Of('\0', ConsoleKey.End));
        Assert.Equal(Esc + "[5~", Of('\0', ConsoleKey.PageUp));
        Assert.Equal(Esc + "[6~", Of('\0', ConsoleKey.PageDown));
    }

    [Fact]
    public void S10_1_AKeyWithNoCharacterIsTheUnknownKeyNotNoKey()
    {
        Assert.Equal(Keys.Unknown, Keys.OfConsoleKey(new ConsoleKeyInfo('\0', ConsoleKey.F13, false, false, false)));
        Assert.Equal(Keys.Unknown, Keys.OfConsoleKey(new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, true)));
        Assert.Equal(Keys.Unknown, Keys.OfConsoleKey(new ConsoleKeyInfo('x', ConsoleKey.X, false, true, false)));
    }

    [Fact]
    public void S10_1_KeysInARowComeOneAtATime()
    {
        var rt = Piped("a" + Esc + "[A\r\n" + "b" + Esc + "OP😀");
        string[] want = { "a", Esc + "OA", "\r", "b", Esc + "OP", "😀", "\x04" };
        foreach (string k in want) Assert.Equal(k, Key(rt));
    }

    // ---- S10.2 ---------------------------------------------------------

    [Theory]
    [InlineData("\x1b[1;5A")]
    [InlineData("\x1b[99~")]
    [InlineData("\x1b[200~")]
    [InlineData("\x1bOx")]
    [InlineData("\x1bx")]
    [InlineData("\x1b[?25h")]
    [InlineData("\x1b[[Z")]
    public void S10_2_AnEscapeSequenceNotInTheTableIsOneUnknownKey(string sent)
    {
        var rt = Piped(sent + "z");
        Assert.Equal(Esc + "?", Key(rt));
        Assert.Equal("z", Key(rt));
        Assert.Equal("\x04", Key(rt));
    }

    [Fact]
    public void S10_2_ASequenceThatArrivesInPiecesIsStillOneKey()
    {
        var feed = new Feed();
        var rt = new Engine(TextWriter.Null, feed);
        feed.Send(Esc + "[1");
        feed.Send(";5");
        feed.Send("A");
        Assert.Equal(Esc + "?", Next(rt));
        feed.Send(Esc + "[2");
        feed.Send("4~");
        Assert.Equal(Esc + "[24~", Next(rt));
        feed.End();
        Assert.Equal("\x04", Next(rt));
    }

    [Fact]
    public void S10_1_AKeyFromAHostReaderArrivesWhileTheProgramRuns()
    {
        var host = new HostQueue();
        var rt = new Engine(TextWriter.Null, host);
        Assert.Equal("", Key(rt));
        host.Send("p");
        Assert.Equal("p", Next(rt));
        host.Send(Esc + "OC");
        Assert.Equal(Esc + "OC", Next(rt));
        host.End();
        Assert.Equal("\x04", Next(rt));
    }

    // ---- S10.3 ---------------------------------------------------------

    [Fact]
    public void S10_3_APipeWithNothingWaitingAnswersAtOnce()
    {
        var feed = new Feed();
        var rt = new Engine(TextWriter.Null, feed);
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 20; i++) Assert.Equal("", Key(rt));
        Assert.True(sw.ElapsedMilliseconds < 500, $"twenty reads took {sw.ElapsedMilliseconds} ms");
        feed.Send("k");
        Assert.Equal("k", Next(rt));
        Assert.Equal("", Key(rt));
        feed.End();
        Assert.Equal("\x04", Next(rt));
        for (int i = 0; i < 5; i++) Assert.Equal("\x04", Key(rt));
    }

    [Fact]
    public void S10_3_TheEndOfInputComesEveryTime()
    {
        var rt = Piped("x");
        Assert.Equal("x", Key(rt));
        for (int i = 0; i < 5; i++) Assert.Equal("\x04", Key(rt));
        rt = Piped("");
        for (int i = 0; i < 5; i++) Assert.Equal("\x04", Key(rt));
    }

    [Fact]
    public void S10_3_InputAfterInKeyReadsWhatInKeyLeft()
    {
        var rt = Piped("ab\ncd\n");
        Assert.Equal("a", Key(rt));
        rt.PushStr("");
        rt.Builtin("INPUT", 1);
        Assert.Equal("b", rt.Pop(1).Str);
        rt.PushStr("");
        rt.Builtin("INPUT", 1);
        Assert.Equal("cd", rt.Pop(1).Str);
        Assert.Equal("\x04", Key(rt));
    }

    [Fact]
    public void S10_3_InputLineAfterAnEnterKeyDoesNotSeeHalfOfIt()
    {
        var rt = Piped("\r\nnext\n");
        Assert.Equal("\r", Key(rt));
        rt.PushStr("");
        rt.Builtin("INPUT", 1);
        Assert.Equal("next", rt.Pop(1).Str);
    }

    // ---- S10.4 ---------------------------------------------------------

    [Fact]
    public void S10_4_TheConsoleIsSetToUtf8()
    {
        Encoding outWas = Console.OutputEncoding, inWas = Console.InputEncoding;
        try
        {
            Engine.Utf8Console();
            Assert.Equal(65001, Console.OutputEncoding.CodePage);
            Assert.Empty(Console.OutputEncoding.GetPreamble());
            Assert.Equal(65001, Console.InputEncoding.CodePage);
            Assert.Throws<DecoderFallbackException>(() => Console.InputEncoding.GetString(new byte[] { 0xff }));
        }
        finally
        {
            Console.OutputEncoding = outWas;
            Console.InputEncoding = inWas;
        }
    }

    [Fact]
    public void S10_4_EveryLauncherSetsTheConsoleToUtf8()
    {
        var src = BytesPrograms.Body("Print(1)");
        var prog = Parser.Parse(Lexer.ReadProgram(BytesPrograms.WriteTemp(src)));
        Assert.Contains("Engine.Utf8Console();", Weaver.GenerateSource(prog));
        string mill = File.ReadAllText(Path.Combine(RepoRoot.Dir, "src", "Shoddy.Mill", "Program.cs"));
        Assert.Contains("Engine.Utf8Console();", mill);
        string perch = File.ReadAllText(Path.Combine(RepoRoot.Dir, "src", "Shoddy.Perch", "PerchServer.cs"));
        Assert.Contains("Engine.Utf8Console();", perch);
    }

    [Fact]
    public void S10_4_KeysAboveU_FFFFAreOneKeyEach()
    {
        var rt = Piped("😀𝄞é");
        Assert.Equal("😀", Key(rt));
        Assert.Equal("𝄞", Key(rt));
        Assert.Equal("é", Key(rt));
    }

    // ---- S10.5 ---------------------------------------------------------

    static DateTime When(Value v, DateTimeKind kind)
    {
        double[] f = v.Elems!.Select(e => e.Num).ToArray();
        return new DateTime((int)f[0], (int)f[1], (int)f[2], (int)f[3], (int)f[4], (int)f[5], (int)f[6], kind);
    }

    [Fact]
    public void S10_5_ClockIsLocalAndClockUtcIsUtcInTheSameForm()
    {
        var rt = new Engine(TextWriter.Null);
        rt.Builtin("CLOCK", 1);
        Value local = rt.Pop(1);
        rt.Builtin("CLOCKUTC", 1);
        Value utc = rt.Pop(1);
        Assert.Equal(7, local.Elems!.Length);
        Assert.Equal(7, utc.Elems!.Length);
        DateTime l = When(local, DateTimeKind.Local), u = When(utc, DateTimeKind.Utc);
        Assert.True(Math.Abs((DateTime.Now - l).TotalSeconds) < 5);
        Assert.True(Math.Abs((DateTime.UtcNow - u).TotalSeconds) < 5);
        TimeSpan offset = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
        Assert.True(Math.Abs((l - u - offset).TotalSeconds) < 5, $"local {l}, UTC {u}, offset {offset}");
    }

    [Fact]
    public void S10_5_ThePagesSayWhichTimeEachGives()
    {
        string Page(params string[] p) => Regex.Replace(File.ReadAllText(Path.Combine(new[] { RepoRoot.Dir }.Concat(p).ToArray())), @"\s+", " ");
        string spec = Page("docs", "spec.html");
        Assert.Contains("<code>Clock()</code> &rarr; a 7-element Array of the local wall clock", spec);
        Assert.Contains("<code>ClockUtc()</code> &rarr; the same 7-element <code>Array Of Number</code> in UTC", spec);
        string quick = Page("docs", "quickref.html");
        Assert.Contains("<td>Local wall clock now", quick);
        Assert.Contains("<tr><td>ClockUtc()</td><td>UTC wall clock now &rarr; the same 7-element Array Of Number, in UTC.</td></tr>", quick);
        string clock = Page("docs", "machines", "clock.html");
        Assert.Contains("Local wall-clock now", clock);
        Assert.Contains("<tr><td>ClockUtc()</td><td>Wall-clock now in UTC", clock);
        string machine = Page("machines", "clock.shoddy");
        Assert.Contains("Local wall-clock now", machine);
        Assert.Contains("Wall-clock now in UTC", machine);
    }

    // ---- S10.6 ---------------------------------------------------------

    [Fact]
    public void S10_6_ALoneEscIsHeldFor50MsAndThenGiven()
    {
        var feed = new Feed();
        var rt = new Engine(TextWriter.Null, feed);
        var sw = Stopwatch.StartNew();
        feed.Send(Esc);
        string k = "";
        long at = 0;
        while (sw.ElapsedMilliseconds < 2000)
        {
            k = Key(rt);
            if (k != "") { at = sw.ElapsedMilliseconds; break; }
            Thread.Sleep(1);
        }
        Assert.Equal(Esc, k);
        Assert.True(at >= Keys.EscHoldMs, $"Esc came after {at} ms");
    }

    [Fact]
    public void S10_6_TheRestOfALongerKeyWithin50MsMakesOneKey()
    {
        var feed = new Feed();
        var rt = new Engine(TextWriter.Null, feed);
        feed.Send(Esc);
        Assert.Equal("", Key(rt));
        feed.Send("[");
        Assert.Equal("", Key(rt));
        feed.Send("A");
        Assert.Equal(Esc + "OA", Next(rt));
        feed.End();
        Assert.Equal("\x04", Next(rt));
    }

    [Fact]
    public void S10_6_AnEscAtTheEndOfTheInputIsGivenAtOnce()
    {
        var rt = Piped(Esc);
        Assert.Equal(Esc, Key(rt));
        Assert.Equal("\x04", Key(rt));
    }

    // ---- S10.7 ---------------------------------------------------------

    static Engine NotUtf8() =>
        new(TextWriter.Null, new StreamReader(new MemoryStream(new byte[] { (byte)'a', 0xff, (byte)'\n' }), Text.Utf8));

    [Theory]
    [InlineData("INPUT")]
    [InlineData("INPUTLINE")]
    public void S10_7_ALineThatIsNotUtf8Stops(string word)
    {
        var rt = NotUtf8();
        rt.PushStr("");
        Assert.Equal($"{word}: the input is not valid UTF-8 text",
            Assert.Throws<ShoddyError>(() => rt.Builtin(word, 1)).Message);
    }

    [Fact]
    public void S10_7_AKeyThatIsNotUtf8Stops()
    {
        var rt = NotUtf8();
        var sw = Stopwatch.StartNew();
        ShoddyError? stop = null;
        while (stop == null && sw.ElapsedMilliseconds < 2000)
        {
            try { Key(rt); Thread.Sleep(2); }
            catch (ShoddyError e) { stop = e; }
        }
        Assert.NotNull(stop);
        Assert.Equal("INKEY: the input is not valid UTF-8 text", stop!.Message);
    }

    // ---- S10.8 ---------------------------------------------------------

    [Fact]
    public void S10_8_TicksNeverGoesBack()
    {
        var rt = new Engine(TextWriter.Null);
        double last = double.MinValue;
        for (int i = 0; i < 10_000; i++)
        {
            rt.Builtin("TICKS", 1);
            double now = rt.Pop(1).Num;
            Assert.True(now >= last, $"read {i} gave {now} after {last}");
            last = now;
        }
    }

    [Fact]
    public void S10_8_EveryPageSaysOnlyADifferenceOfTicksMeansAnything()
    {
        string Page(params string[] p) => Regex.Replace(File.ReadAllText(Path.Combine(new[] { RepoRoot.Dir }.Concat(p).ToArray())), @"\s+", " ");
        string[][] pages =
        {
            new[] { "docs", "spec.html" },
            new[] { "docs", "quickref.html" },
            new[] { "docs", "machines", "clock.html" },
            new[] { "docs", "machines", "seedclock.html" },
            new[] { "machines", "clock.shoddy" },
            new[] { "machines", "seeds", "seedclock.shoddy" },
        };
        foreach (string[] p in pages)
        {
            string text = Page(p);
            Assert.True(Regex.IsMatch(text, @"only (the|a) difference", RegexOptions.IgnoreCase), $"{string.Join('/', p)} does not say it");
            Assert.DoesNotContain("since the program started", text);
            Assert.DoesNotContain("since program start", text);
        }
    }
}
