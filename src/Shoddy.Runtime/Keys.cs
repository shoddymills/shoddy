// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Globalization;
using System.Text;

namespace Shoddy.Runtime;

/// <summary>The keys <c>InKey</c> gives, as the spec's key table lists
/// them. Every source of keys, the live console on every platform and
/// input from a pipe or a host, comes to the same values through
/// <see cref="KeyReader"/>.</summary>
public static class Keys
{
    public const string Unknown = "\x1b?";
    public const string EndOfInput = "\x04";
    public const string Enter = "\r";
    public const string Backspace = "\x7f";
    public const string Esc = "\x1b";
    public const string BackTab = "\x1b[Z";
    public const string Home = "\x1b[1~";
    public const string Insert = "\x1b[2~";
    public const string Delete = "\x1b[3~";
    public const string End = "\x1b[4~";
    public const string PageUp = "\x1b[5~";
    public const string PageDown = "\x1b[6~";

    /// <summary>How long a lone Esc is held for the rest of a longer key.</summary>
    public const int EscHoldMs = 50;

    /// <summary>F1 to F12, counted from 1.</summary>
    public static string F(int n) => n switch
    {
        >= 1 and <= 4 => "\x1bO" + (char)('P' + n - 1),
        5 => "\x1b[15~",
        >= 6 and <= 10 => "\x1b[" + (n + 11).ToString(CultureInfo.InvariantCulture) + "~",
        11 => "\x1b[23~",
        12 => "\x1b[24~",
        _ => Unknown,
    };

    /// <summary>The length of the escape sequence at the start of
    /// <paramref name="p"/>, which starts with Esc, or 0 while it is not
    /// yet complete. A sequence that breaks off ends before the character
    /// that broke it.</summary>
    public static int SequenceLength(string p)
    {
        if (p.Length < 2) return 0;
        char b = p[1];
        if (b == '[')
        {
            if (p.Length < 3) return 0;
            if (p[2] == '[') return p.Length < 4 ? 0 : 4;
            int i = 2;
            while (i < p.Length && p[i] >= 0x30 && p[i] <= 0x3F) i++;
            while (i < p.Length && p[i] >= 0x20 && p[i] <= 0x2F) i++;
            if (i == p.Length) return 0;
            return p[i] >= 0x40 && p[i] <= 0x7E ? i + 1 : i;
        }
        if (b == 'O') return p.Length < 3 ? 0 : 3;
        if (b == '\x1b') return 1;
        if (char.IsHighSurrogate(b)) return p.Length < 3 ? 0 : 3;
        return 2;
    }

    /// <summary>The key a whole escape sequence stands for: the table's
    /// value, or <see cref="Unknown"/>.</summary>
    public static string OfSequence(string s)
    {
        if (s == Esc) return Esc;
        if (s.Length == 3 && s[1] == 'O')
            return s[2] switch
            {
                'A' or 'B' or 'C' or 'D' or 'P' or 'Q' or 'R' or 'S' => "\x1bO" + s[2],
                'H' => Home,
                'F' => End,
                'M' => Enter,
                _ => Unknown,
            };
        if (s.Length >= 3 && s[1] == '[')
        {
            if (s.Length == 4 && s[2] == '[')
                return s[3] is >= 'A' and <= 'E' ? F(s[3] - 'A' + 1) : Unknown;
            string body = s[2..^1];
            char fin = s[^1];
            if (body.Length == 0)
                return fin switch
                {
                    'A' or 'B' or 'C' or 'D' or 'P' or 'Q' or 'R' or 'S' => "\x1bO" + fin,
                    'H' => Home,
                    'F' => End,
                    'Z' => BackTab,
                    _ => Unknown,
                };
            if (fin == '~' && int.TryParse(body, NumberStyles.None, CultureInfo.InvariantCulture, out int n))
                return n switch
                {
                    1 or 7 => Home,
                    2 => Insert,
                    3 => Delete,
                    4 or 8 => End,
                    5 => PageUp,
                    6 => PageDown,
                    >= 11 and <= 14 => F(n - 10),
                    15 => F(5),
                    >= 17 and <= 21 => F(n - 11),
                    23 => F(11),
                    24 => F(12),
                    _ => Unknown,
                };
        }
        return Unknown;
    }

    /// <summary>A key the console has read, as the text the table gives
    /// for it. A key with a modifier the table does not list is
    /// <see cref="Unknown"/>.</summary>
    public static string OfConsoleKey(ConsoleKeyInfo k)
    {
        bool alt = (k.Modifiers & ConsoleModifiers.Alt) != 0;
        bool ctrl = (k.Modifiers & ConsoleModifiers.Control) != 0;
        bool shift = (k.Modifiers & ConsoleModifiers.Shift) != 0;
        bool plain = !alt && !ctrl && !shift;
        switch (k.Key)
        {
            case ConsoleKey.UpArrow: return plain ? "\x1bOA" : Unknown;
            case ConsoleKey.DownArrow: return plain ? "\x1bOB" : Unknown;
            case ConsoleKey.RightArrow: return plain ? "\x1bOC" : Unknown;
            case ConsoleKey.LeftArrow: return plain ? "\x1bOD" : Unknown;
            case >= ConsoleKey.F1 and <= ConsoleKey.F12: return plain ? F(k.Key - ConsoleKey.F1 + 1) : Unknown;
            case ConsoleKey.Home: return plain ? Home : Unknown;
            case ConsoleKey.End: return plain ? End : Unknown;
            case ConsoleKey.Insert: return plain ? Insert : Unknown;
            case ConsoleKey.Delete: return plain ? Delete : Unknown;
            case ConsoleKey.PageUp: return plain ? PageUp : Unknown;
            case ConsoleKey.PageDown: return plain ? PageDown : Unknown;
            case ConsoleKey.Enter: return alt ? Unknown : Enter;
            case ConsoleKey.Backspace: return alt ? Unknown : ctrl ? "\b" : Backspace;
            case ConsoleKey.Tab: return alt || ctrl ? Unknown : shift ? BackTab : "\t";
            case ConsoleKey.Escape: return Esc;
        }
        if (alt && !ctrl) return Unknown;
        char ch = k.KeyChar;
        if (ch == '\0') return Unknown;
        if (ch == '\n') return Enter;
        return ch.ToString();
    }
}

/// <summary>The reader behind <c>InKey</c>, and behind <c>Input</c> and
/// <c>InputLine</c> once <c>InKey</c> has been used on input that is not
/// the live console, so that no character is read by both. It never
/// waits for a key: input from a pipe or a host is read by a thread of
/// its own, and the live console only when a key is there. It decodes
/// one key at a time, holding a lone Esc for <see cref="Keys.EscHoldMs"/>
/// in case the rest of a longer key follows.</summary>
public sealed class KeyReader : TextReader
{
    readonly TextReader? inner;        // null: the live console
    readonly bool pumped;
    readonly char[] chunk = Array.Empty<char>();   // what one read of a pumped source takes in
    readonly StringBuilder buf = new();
    int head;                          // buf[head..] is what has not been taken
    readonly object gate = new();
    bool ended;
    Exception? fault;
    double lastArrival;
    bool afterCr;

    /// <summary>Keys from <paramref name="source"/>, or from the live
    /// console when it is null.</summary>
    public KeyReader(TextReader? source)
    {
        inner = source;
        if (source != null && source is not StringReader && !ReferenceEquals(source, TextReader.Null))
        {
            pumped = true;
            // Decided here, not on the thread: a program's first InKey
            // finds the keys already piped only if the thread is reading
            // them by then.
            chunk = new char[BlockReadAnswersWhatArrived(source) ? 4096 : 1];
            new Thread(Pump) { IsBackground = true, Name = "shoddy input" }.Start();
        }
    }

    /// <summary>True when the keys come from the live console.</summary>
    public bool Live => inner == null;

    int Avail => buf.Length - head;

    void Drop(int n)
    {
        head += n;
        if (head == buf.Length) { buf.Clear(); head = 0; }
        else if (head > 4096 && head > buf.Length / 2) { buf.Remove(0, head); head = 0; }
    }

    string Take(int n)
    {
        string s = buf.ToString(head, n);
        Drop(n);
        return s;
    }

    /// <summary>Whether a block read of <paramref name="r"/> answers what
    /// has arrived. A reader that declares its own Read(char[], int, int),
    /// as StreamReader and the console's reader do, gives what is there
    /// and waits only when nothing is. TextReader's own does not return
    /// until it has filled the whole buffer or the input ends, and a host's
    /// reader overrides only Read() and Peek() (ShoddyHost's contract).</summary>
    static bool BlockReadAnswersWhatArrived(TextReader r) =>
        r.GetType().GetMethod(nameof(TextReader.Read), new[] { typeof(char[]), typeof(int), typeof(int) })!
            .DeclaringType != typeof(TextReader);

    /// <summary>Everything that has arrived goes in at once, so two keys
    /// sent together are there together. A reader whose block read would
    /// wait to fill its buffer is read one character at a time, or a key
    /// typed while the program runs would wait behind thousands that never
    /// come.</summary>
    void Pump()
    {
        while (true)
        {
            int n;
            try { n = chunk.Length == 1 ? OneChar() : inner!.Read(chunk, 0, chunk.Length); }
            catch (Exception e)
            {
                lock (gate)
                {
                    if (e is DecoderFallbackException) fault = e;
                    ended = true;
                    Monitor.PulseAll(gate);
                }
                return;
            }
            lock (gate)
            {
                if (n <= 0) ended = true;
                else { buf.Append(chunk, 0, n); lastArrival = Ticker.Now; }
                Monitor.PulseAll(gate);
            }
            if (n <= 0) return;
        }
    }

    int OneChar()
    {
        int c = inner!.Read();
        if (c < 0) return 0;
        chunk[0] = (char)c;
        return 1;
    }

    /// <summary>Take in, without waiting, whatever has arrived.</summary>
    void Gather()
    {
        if (pumped) return;
        if (inner == null)
        {
            while (Console.KeyAvailable)
            {
                buf.Append(Keys.OfConsoleKey(Console.ReadKey(intercept: true)));
                lastArrival = Ticker.Now;
            }
            return;
        }
        bool any = false;
        while (!ended)
        {
            int c = inner.Read();
            if (c < 0) ended = true;
            else { buf.Append((char)c); any = true; }
        }
        if (any) lastArrival = Ticker.Now;
    }

    /// <summary>The next key, "" when none is ready, or
    /// <see cref="Keys.EndOfInput"/> once the input has ended, every time.
    /// Throws the decoder's exception where the input stops being valid
    /// UTF-8.</summary>
    public string NextKey()
    {
        lock (gate)
        {
            Gather();
            while (true)
            {
                if (Avail == 0)
                {
                    if (!ended) return "";
                    if (fault != null) throw fault;
                    return Keys.EndOfInput;
                }
                char c = buf[head];
                if (c == '\n' && afterCr) { afterCr = false; Drop(1); continue; }
                afterCr = c == '\r';
                if (c == '\r' || c == '\n') { Drop(1); return Keys.Enter; }
                if (c == '\0') { Drop(1); return Keys.Unknown; }
                if (char.IsHighSurrogate(c))
                {
                    if (Avail >= 2 && char.IsLowSurrogate(buf[head + 1])) return Take(2);
                    if (!ended) return "";
                    Drop(1);
                    return Keys.Unknown;
                }
                if (char.IsLowSurrogate(c)) { Drop(1); return Keys.Unknown; }
                if (c != '\x1b') return Take(1);
                string front = buf.ToString(head, Math.Min(Avail, 32));
                int n = Keys.SequenceLength(front);
                if (n == 0)
                {
                    if (front.Length < 32 && !ended && Ticker.Now - lastArrival < Keys.EscHoldMs) return "";
                    n = front.Length;      // all that came of a key that never finished
                }
                return Keys.OfSequence(Take(n));
            }
        }
    }

    void Await()
    {
        if (Avail > 0) return;
        if (!pumped)
        {
            if (inner != null && !ended)
            {
                int c = inner.Read();
                if (c < 0) ended = true; else buf.Append((char)c);
            }
            return;
        }
        while (Avail == 0 && !ended) Monitor.Wait(gate);
    }

    int EndOrFault()
    {
        if (fault != null) throw fault;
        return -1;
    }

    public override int Peek()
    {
        lock (gate)
        {
            Await();
            return Avail > 0 ? buf[head] : EndOrFault();
        }
    }

    public override int Read()
    {
        lock (gate)
        {
            Await();
            if (Avail == 0) return EndOrFault();
            char c = buf[head];
            Drop(1);
            return c;
        }
    }

    public override string? ReadLine()
    {
        lock (gate)
        {
            if (afterCr)
            {
                afterCr = false;
                Await();
                if (Avail > 0 && buf[head] == '\n') Drop(1);
            }
        }
        return base.ReadLine();
    }
}
