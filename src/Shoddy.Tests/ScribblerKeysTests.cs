// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using Shoddy.Mill;
using Silk.NET.Input;

namespace Shoddy.Tests;

/// <summary>
/// The mill's Silk.NET Key -> ScribblerKeys mapping, which is the number a
/// program sees in ScribblerKeyDown and ScribblerKeyUp. A pure function, so
/// no window is opened. The codes are written here as literals, not as
/// ScribblerKeys constants: they are a published table, and a test that
/// read the constants would pass through a renumbering.
/// </summary>
public class ScribblerKeysTests
{
    static readonly (Key Key, int Code)[] Table = BuildTable();

    static (Key, int)[] BuildTable()
    {
        var t = new List<(Key, int)>();
        for (int i = 0; i < 26; i++) t.Add((Key.A + i, 'A' + i));
        for (int i = 0; i < 10; i++) t.Add((Key.Number0 + i, '0' + i));
        for (int i = 0; i < 12; i++) t.Add((Key.F1 + i, 281 + i));
        t.AddRange(new (Key, int)[]
        {
            (Key.Backspace, 8), (Key.Tab, 9), (Key.Enter, 13), (Key.Escape, 27), (Key.Space, 32),
            (Key.Insert, 256), (Key.Delete, 257), (Key.Home, 258), (Key.End, 259),
            (Key.PageUp, 260), (Key.PageDown, 261),
            (Key.Left, 262), (Key.Right, 263), (Key.Up, 264), (Key.Down, 265),
            (Key.ShiftLeft, 301), (Key.ShiftRight, 302), (Key.ControlLeft, 303), (Key.ControlRight, 304),
            (Key.AltLeft, 305), (Key.AltRight, 306), (Key.SuperLeft, 307), (Key.SuperRight, 308),

            // Punctuation: the ASCII code of the unshifted US character.
            (Key.Apostrophe, 39), (Key.Comma, 44), (Key.Minus, 45), (Key.Period, 46),
            (Key.Slash, 47), (Key.Semicolon, 59), (Key.Equal, 61), (Key.LeftBracket, 91),
            (Key.BackSlash, 92), (Key.RightBracket, 93), (Key.GraveAccent, 96),
            // The extra ISO key left of Z (\| on a UK board).
            (Key.World2, 266),

            // Keypad: distinct from the main-block key that types the same character.
            (Key.KeypadDecimal, 330), (Key.KeypadAdd, 331), (Key.KeypadSubtract, 332),
            (Key.KeypadMultiply, 333), (Key.KeypadDivide, 334), (Key.KeypadEnter, 335),
        });
        for (int i = 0; i < 10; i++) t.Add((Key.Keypad0 + i, 320 + i));
        return t.ToArray();
    }

    [Fact]
    public void EveryNamedKeyReportsItsPublishedCode()
    {
        var wrong = Table
            .Where(e => ScribblerWindow.MapKey(e.Key) != e.Code)
            .Select(e => $"{e.Key}: expected {e.Code}, got {ScribblerWindow.MapKey(e.Key)}")
            .ToList();
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public void NoTwoKeysShareACode()
    {
        // Over every Silk key, not only the table: a key added later must
        // not land on a code another key already reports.
        var clashes = Enum.GetValues<Key>()
            .Distinct()
            .Select(k => (Key: k, Code: ScribblerWindow.MapKey(k)))
            .Where(e => e.Code != 0)
            .GroupBy(e => e.Code)
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key}: {string.Join(", ", g.Select(e => e.Key))}")
            .ToList();
        Assert.True(clashes.Count == 0, string.Join("\n", clashes));
    }

    [Fact]
    public void KeypadEnterIsNotEnter()
    {
        Assert.Equal(13, ScribblerWindow.MapKey(Key.Enter));
        Assert.Equal(335, ScribblerWindow.MapKey(Key.KeypadEnter));
    }

    [Fact]
    public void AKeyOutsideTheTableReportsZero()
    {
        Assert.Equal(0, ScribblerWindow.MapKey(Key.Unknown));
        Assert.Equal(0, ScribblerWindow.MapKey(Key.KeypadEqual));   // the Mac keypad's =, not in the table
    }
}
