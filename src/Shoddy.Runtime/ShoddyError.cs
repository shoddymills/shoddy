// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

namespace Shoddy.Runtime;

/// <summary>
/// Any Shoddy-level failure (lex, parse, or runtime). The mill catches it
/// at top level and prints "ERROR (line N): message" to stderr, exit 1 —
/// the same contract as the C interpreter's die(). Line 0 means "no line"
/// and suppresses the parenthetical, as in the C.
///
/// <see cref="File"/> is optional and names the source file the line is in.
/// Include splices every file into one line list, so "line 3" alone can mean
/// line 3 of any of them; errors that can fire across an include boundary
/// carry the file so the reader knows which one.
///
/// <see cref="Col"/> is the column of the token at fault, counted from 1,
/// where one token is at fault and it is on <see cref="Line"/>. Zero means
/// the whole line.
/// </summary>
public sealed class ShoddyError : Exception
{
    public int Line { get; }
    public string? File { get; }
    public int Col { get; init; }

    public ShoddyError(int line, string message) : base(message) => Line = line;

    public ShoddyError(int line, string? file, string message) : base(message)
    {
        Line = line;
        File = file;
    }

    /// <summary>The same stop, placed in <paramref name="file"/>. A woven
    /// body names its own file on a stop that names none, so a stop in a
    /// file the program includes says which file it is.</summary>
    public ShoddyError In(string file) => new(Line, file, Message) { Col = Col };

    /// <summary>Whether this refusal has a whole place: a file, a line and
    /// a column.</summary>
    public bool IsPlaced => File != null && Line > 0 && Col > 0;

    /// <summary>The one form a placed problem is printed in, by
    /// <c>mill check</c>, every build's list, and a refused debug launch:
    /// <c>file:line:column: error: text</c>.</summary>
    public static string Placed(string? file, int line, int col, string text) =>
        $"{file ?? "?"}:{line}:{col}: error: {text}";
}
