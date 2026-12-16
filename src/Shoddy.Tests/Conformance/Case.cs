// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Shoddy.Tests.Conformance;

/// <summary>
/// One case of the conformance suite: NAME.shoddy beside NAME.expect.
/// conformance/README.md states the format. This reader refuses whatever
/// that page does not allow, so a misspelt label is an error and never a
/// part that was quietly left out. The file is read as bytes, because the
/// output part is compared with the program's output byte for byte.
/// </summary>
sealed class Case
{
    /// <summary>The seven things a case can say it needs.</summary>
    public static readonly string[] NeedNames =
        { "file", "net", "scribbler", "buzzer", "terminal", "clock", "random" };

    public const int DefaultLimit = 10;
    const string NoFinalLineEnd = ", no final line end";

    public string Name { get; private set; } = "";
    /// <summary>The program, NAME.shoddy.</summary>
    public string Program { get; private set; } = "";
    public IReadOnlyList<string> Needs { get; private set; } = Array.Empty<string>();
    public IReadOnlyList<string> Flags { get; private set; } = Array.Empty<string>();
    public IReadOnlyList<string> Args { get; private set; } = Array.Empty<string>();
    public IReadOnlyList<(string Name, string Value)> Env { get; private set; } = Array.Empty<(string, string)>();
    /// <summary>Seconds each process of the case may run.</summary>
    public int Limit { get; private set; } = DefaultLimit;
    public int Exit { get; private set; }
    public byte[] Input { get; private set; } = Array.Empty<byte>();
    public byte[] Output { get; private set; } = Array.Empty<byte>();
    /// <summary>The whole error stream expected: the stop text, or the
    /// refusal text when <see cref="Refusal"/> is set.</summary>
    public string Errors { get; private set; } = "";
    public bool Refusal { get; private set; }

    public static Case Read(string expectFile)
    {
        var c = new Case
        {
            Name = Path.GetFileNameWithoutExtension(expectFile),
            Program = Path.ChangeExtension(expectFile, ".shoddy"),
        };
        string file = Path.GetFileName(expectFile);
        FormatException Bad(int line, string what) =>
            new($"{file}{(line > 0 ? $", line {line}" : "")}: {what}");

        byte[] all = File.ReadAllBytes(expectFile);
        if (all.Length > 0 && all[^1] != (byte)'\n') throw Bad(0, "the file does not end with a line end");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var env = new List<(string, string)>();
        string? part = null;
        bool cut = false;
        var body = new MemoryStream();

        void Close()
        {
            if (part == null) return;
            byte[] bytes = body.ToArray();
            body.SetLength(0);
            if (cut)
            {
                if (bytes.Length == 0) throw Bad(0, $"the {part} part is marked 'no final line end' and is empty");
                bytes = bytes[..^1];
            }
            switch (part)
            {
                case "input": c.Input = bytes; break;
                case "output": c.Output = bytes; break;
                case "stop": c.Errors = Encoding.UTF8.GetString(bytes); break;
                default: c.Errors = Encoding.UTF8.GetString(bytes); c.Refusal = true; break;
            }
        }

        void Label(int at, string text)
        {
            Match m = Regex.Match(text, "^([a-z]+): (.+)$");
            if (!m.Success) throw Bad(at, $"'{text}' is not a labelled line, such as 'exit: 0'");
            string key = m.Groups[1].Value, value = m.Groups[2].Value;
            if (key != "env" && !seen.Add(key)) throw Bad(at, $"{key} is given twice");
            switch (key)
            {
                case "needs":
                    c.Needs = Words(value);
                    foreach (string need in c.Needs)
                        if (!NeedNames.Contains(need))
                            throw Bad(at, $"'{need}' is not a need; the needs are {string.Join(", ", NeedNames)}");
                    if (c.Needs.Distinct().Count() != c.Needs.Count) throw Bad(at, "a need is given twice");
                    break;
                case "flags":
                    c.Flags = Words(value);
                    break;
                case "args":
                    c.Args = SplitArgs(value) ?? throw Bad(at, "a double quote is not closed");
                    break;
                case "env":
                    int eq = value.IndexOf('=');
                    if (eq <= 0) throw Bad(at, "env is written NAME=value");
                    env.Add((value[..eq], value[(eq + 1)..]));
                    break;
                case "limit":
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int limit) || limit < 1)
                        throw Bad(at, "limit is a whole number of seconds, 1 or more");
                    c.Limit = limit;
                    break;
                case "exit":
                    if (!int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int exit))
                        throw Bad(at, "exit is a whole number");
                    c.Exit = exit;
                    break;
                default:
                    throw Bad(at, $"'{key}' is not a label; the labels are needs, flags, args, env, limit and exit");
            }
        }

        int lineNo = 0;
        for (int start = 0; start < all.Length;)
        {
            int end = Array.IndexOf(all, (byte)'\n', start);
            byte[] line = all[start..end];
            start = end + 1;
            lineNo++;
            bool marker = line.Length >= 4 && line[0] == '-' && line[1] == '-' && line[2] == '-' && line[3] == ' ';
            if (marker)
            {
                Close();
                string label = Encoding.UTF8.GetString(line, 4, line.Length - 4);
                cut = label.EndsWith(NoFinalLineEnd, StringComparison.Ordinal);
                if (cut) label = label[..^NoFinalLineEnd.Length];
                if (label is not ("input" or "output" or "stop" or "refusal"))
                    throw Bad(lineNo, $"'--- {label}' is not a part; the parts are input, output, stop and refusal");
                string once = label is "stop" or "refusal" ? "stop or refusal" : label;
                if (!seen.Add("--- " + once)) throw Bad(lineNo, $"the {once} part is given twice");
                part = label;
            }
            else if (part != null)
            {
                body.Write(line, 0, line.Length);
                body.WriteByte((byte)'\n');
            }
            else
            {
                Label(lineNo, Encoding.UTF8.GetString(line));
            }
        }
        Close();

        if (!seen.Contains("exit")) throw Bad(0, "there is no exit line");
        if (c.Refusal && c.Output.Length > 0)
            throw Bad(0, "a refused build prints nothing, so a case with a refusal part has no output part");
        c.Env = env;
        return c;
    }

    static List<string> Words(string value) =>
        value.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();

    /// <summary>Arguments split at spaces, double quotes keeping the
    /// spaces inside one argument. Null when a quote is left open.</summary>
    static List<string>? SplitArgs(string value)
    {
        var args = new List<string>();
        var current = new StringBuilder();
        bool quoted = false, any = false;
        foreach (char ch in value)
        {
            if (ch == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (ch == ' ' && !quoted)
            {
                if (any) args.Add(current.ToString());
                current.Clear();
                any = false;
            }
            else
            {
                current.Append(ch);
                any = true;
            }
        }
        if (quoted) return null;
        if (any) args.Add(current.ToString());
        return args;
    }
}
