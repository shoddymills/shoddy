// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Diagnostics;
using System.Text;

namespace Shoddy.Runtime;

// The scribbler seam: the contract between the runtime (which owns the
// pixel buffer and never references a windowing library) and the mill
// (which owns the window and only ever *reads* the buffer to blit it).
// Follows the Engine.PendingSink precedent for a static seam.

/// <summary>The monotonic clock behind the TICKS builtin and every event
/// timestamp — one Stopwatch, started at type load. Never wall-clock,
/// never runs backwards.</summary>
public static class Ticker
{
    static readonly Stopwatch Sw = Stopwatch.StartNew();
    public static double Now => Sw.Elapsed.TotalMilliseconds;
}

/// <summary>Thrown by a host's window maker when there is no display to
/// open a window on. SCRIBBLEROPEN turns it into its stop and
/// TRYSCRIBBLEROPEN into its Err, so the cause is named on every
/// host.</summary>
public sealed class NoDisplayException : Exception
{
    public NoDisplayException() : base("there is no display to open a window on") { }
}

/// <summary>A scribbler: a software pixel buffer the runtime draws into,
/// optionally backed by a window the mill blits it to. The one place
/// Shoddy departs from pure functional values — equality is reference
/// identity and the buffer mutates in place.
///
/// The event queue lives here, not in a host, so that every host keeps
/// the same rules: the same cap, the same drop rule, the same coalescing
/// and one Typed event for each code point. A host only says what
/// happened.</summary>
public sealed class ScribblerHandle
{
    /// <summary>The most events a queue holds. When it is full, the
    /// oldest event that is not a Tick or a Quit is dropped to make room;
    /// a Tick or a Quit is never dropped.</summary>
    public const int QueueCap = 2048;

    /// <summary>The longest side a window may have, in pixels.</summary>
    public const int MaxSide = 8192;

    /// <summary>The most windows one program may hold open at once.</summary>
    public const int MaxOpen = 16;

    public byte[] Pixels = Array.Empty<byte>();   // RGBA, row-major, top-down
    public int Width, Height;
    public string Title = "";

    // Where SCRIBBLERPLACE last asked the window to sit, in desktop pixels.
    // Recorded here as well as posted to the window so that a headless
    // handle still answers the question, and so a placement made before the
    // window exists is not lost. Both -1 until asked; a window manager is
    // free to ignore the request and nothing reads these back from it.
    public int PlaceX = -1, PlaceY = -1;

    // True for a scribbler made by SCRIBBLERCANVAS: a buffer with no window
    // on any host. It is never counted in OpenCount, so SCRIBBLERCLOSE on
    // one changes no count, and the words that need a window return it
    // and do nothing, as every headless handle's do.
    public bool Canvas;

    /// <summary>True when the window was made hidden by --no-window: no
    /// one can click or type in it, so only a timer can send an
    /// event.</summary>
    public bool Hidden;

    /// <summary>The tick interval SCRIBBLERSETINTERVAL last set, in whole
    /// milliseconds; 0 when ticks are off.</summary>
    public int IntervalMs;

    // The queue and the coalescing state, all under one lock: a host
    // thread adds and the program's thread takes, and the lock is what
    // lets a still-queued MouseMove be updated in place without racing
    // the take.
    readonly LinkedList<ScribblerEvent> events = new();
    ScribblerEvent? lastEnqueued, lastTick;

    // Released once for every event added, and once on teardown.
    // SCRIBBLERWAIT blocks on this; nothing else may.
    public readonly SemaphoreSlim Signal = new(0);

    // Set by the mill's rendering layer when a window backs this handle;
    // null when headless.
    public Action<byte[], int, int>? OnBlit;
    public Action? OnClose;
    public Action<string>? OnSetTitle;
    public Action<int>? OnSetInterval;            // (milliseconds, 0 = off)
    public Action<int, int>? OnPlace;             // (desktop x, desktop y)

    int closed;

    /// <summary>True once the window is gone (or SCRIBBLERCLOSE ran).
    /// A wait that wakes to an empty queue on a closed handle yields
    /// Quit instead of blocking forever.</summary>
    public bool Closed => Volatile.Read(ref closed) != 0;

    /// <summary>Marks the handle closed; true for the first caller only.
    /// Whoever wins does the OpenCount decrement and the teardown Signal
    /// release — this is what makes SCRIBBLERCLOSE and a user-initiated
    /// window close idempotent against each other.</summary>
    public bool MarkClosed() => Interlocked.Exchange(ref closed, 1) == 0;

    /// <summary>Every pixel write in the runtime goes through here —
    /// SCRIBBLERPIXEL, SCRIBBLERFILL and Font8x8 all share it.
    /// Out-of-bounds writes are dropped silently.</summary>
    public void SetPixelClamped(int x, int y, byte r, byte g, byte b)
    {
        if (x < 0 || y < 0 || x >= Width || y >= Height) return;
        int i = (y * Width + x) * 4;
        Pixels[i] = r; Pixels[i + 1] = g; Pixels[i + 2] = b; Pixels[i + 3] = 255;
    }

    /// <summary>The program closed the window, by SCRIBBLERCLOSE or
    /// SCRIBBLERSHUT. The first close does the bookkeeping, asks the host
    /// to take the window off the screen and wakes any waiter; a later one
    /// does nothing. No Quit is queued: the program asked for this.</summary>
    public void CloseByProgram()
    {
        if (!MarkClosed()) return;
        if (!Canvas) ScribblerRegistry.NoteClosed();   // a canvas was never counted
        OnClose?.Invoke();
        Signal.Release();
    }

    /// <summary>The user closed the window. A Quit is queued so a wait
    /// loop reaches its way out, then the same bookkeeping as a program
    /// close. Nothing happens when the program closed it first.</summary>
    public bool CloseByUser()
    {
        if (Closed) return false;
        Enqueue(new ScribblerEvent { Type = ScribblerEvent.Kind.Quit, At = Ticker.Now });
        if (!MarkClosed()) return false;
        ScribblerRegistry.NoteClosed();
        Signal.Release();
        return true;
    }

    /// <summary>The number of events waiting.</summary>
    public int Pending
    {
        get { lock (events) return events.Count; }
    }

    /// <summary>Add one event. A mouse position is held inside the
    /// picture, so every host reports the same values for a pointer that
    /// strays past the edge. When the queue is full the oldest event that
    /// is not a Tick or a Quit makes room.</summary>
    public void Enqueue(ScribblerEvent ev)
    {
        if (ev.Type is ScribblerEvent.Kind.MouseDown or ScribblerEvent.Kind.MouseMove
                    or ScribblerEvent.Kind.MouseUp)
        {
            ev.X = Math.Clamp(ev.X, 0, Math.Max(0, Width - 1));
            ev.Y = Math.Clamp(ev.Y, 0, Math.Max(0, Height - 1));
        }
        lock (events)
        {
            if (events.Count >= QueueCap)
            {
                LinkedListNode<ScribblerEvent>? n = events.First;
                while (n != null && n.Value.Type is ScribblerEvent.Kind.Tick or ScribblerEvent.Kind.Quit)
                    n = n.Next;
                if (n != null) events.Remove(n);
            }
            events.AddLast(ev);
            lastEnqueued = ev;
            if (ev.Type == ScribblerEvent.Kind.Tick) lastTick = ev;
        }
        Signal.Release();
    }

    /// <summary>A pointer move. Consecutive moves coalesce: a move still
    /// waiting at the back of the queue takes the new position, since
    /// only the newest matters and a minute of waving would otherwise
    /// leave thousands of stale events.</summary>
    public void EnqueueMove(int x, int y, ScribblerEvent.Mod mods)
    {
        lock (events)
        {
            ScribblerEvent? last = lastEnqueued;
            if (last != null && last.Type == ScribblerEvent.Kind.MouseMove && !last.Taken)
            {
                last.X = Math.Clamp(x, 0, Math.Max(0, Width - 1));
                last.Y = Math.Clamp(y, 0, Math.Max(0, Height - 1));
                last.Mods = mods;
                last.At = Ticker.Now;
                return;
            }
        }
        Enqueue(new ScribblerEvent
        {
            Type = ScribblerEvent.Kind.MouseMove, X = x, Y = y, Mods = mods, At = Ticker.Now,
        });
    }

    /// <summary>A timer tick. At most one is ever waiting: when the
    /// program cannot keep up, a missed tick is not queued, so one slow
    /// frame cannot grow a backlog. The program sees the gap in At.</summary>
    public void EmitTick(double now)
    {
        lock (events)
            if (lastTick != null && !lastTick.Taken) return;
        Enqueue(new ScribblerEvent { Type = ScribblerEvent.Kind.Tick, At = now });
    }

    /// <summary>Typed text: one Typed event for each code point, so a
    /// character above U+FFFF arrives as one event on every host. A
    /// broken surrogate arrives as U+FFFD.</summary>
    public void EnqueueTyped(string text, ScribblerEvent.Mod mods)
    {
        foreach (Rune r in text.EnumerateRunes())
            Enqueue(new ScribblerEvent
            {
                Type = ScribblerEvent.Kind.Typed, KeyChar = r.ToString(), Mods = mods, At = Ticker.Now,
            });
    }

    /// <summary>Take the oldest event, marking it taken.</summary>
    public bool TryTake(out ScribblerEvent ev)
    {
        lock (events)
        {
            LinkedListNode<ScribblerEvent>? n = events.First;
            if (n == null) { ev = null!; return false; }
            events.RemoveFirst();
            ev = n.Value;
            ev.Taken = true;
            return true;
        }
    }
}

public sealed class ScribblerEvent
{
    public enum Kind { None, MouseDown, MouseMove, MouseUp,
                       KeyDown, KeyUp, Typed, Tick, Quit }

    [Flags] public enum Mod { None = 0, Shift = 1, Ctrl = 2, Alt = 4, Super = 8 }

    public Kind Type;
    public int X, Y, Button;     // Button: 1=left 2=right 3=middle
    public int Key;              // KeyDown/KeyUp: a ScribblerKeys code
    public string KeyChar = "";  // Typed: the character; "" for every other kind
    public Mod Mods;
    public double At;            // TICKS value when the event was generated

    /// <summary>Set under the handle's lock the moment the event is
    /// taken. The handle coalesces by updating a still-queued MouseMove in
    /// place and by skipping a Tick while one is still queued; this flag
    /// is how it knows.</summary>
    public bool Taken;
}

/// <summary>Shoddy's own key codes — stable numbers, never renumbered,
/// never a windowing library's enum leaked through the seam. Letters,
/// digits and the classic control keys sit on their ASCII codes, and so
/// does each punctuation key, on the code of its unshifted US character;
/// named keys live at 256 and up, the keypad at 320 to 335. A code names
/// a physical key, never a character. Anything unmapped reports 0.</summary>
public static class ScribblerKeys
{
    // Letters are 'A'..'Z' (65..90), digits '0'..'9' (48..57).
    public const int Backspace = 8;
    public const int Tab = 9;
    public const int Enter = 13;
    public const int Escape = 27;
    public const int Space = 32;

    // Punctuation, by position: a UK board's #~ key is Backslash, the key
    // a US board has in that place.
    public const int Apostrophe = 39;
    public const int Comma = 44;
    public const int Minus = 45;
    public const int Period = 46;
    public const int Slash = 47;
    public const int Semicolon = 59;
    public const int Equal = 61;
    public const int LeftBracket = 91;
    public const int Backslash = 92;
    public const int RightBracket = 93;
    public const int Grave = 96;

    public const int Insert = 256;
    public const int Delete = 257;
    public const int Home = 258;
    public const int End = 259;
    public const int PageUp = 260;
    public const int PageDown = 261;
    public const int Left = 262;
    public const int Right = 263;
    public const int Up = 264;
    public const int Down = 265;
    /// <summary>The extra key left of Z on an ISO board (\| on a UK one).</summary>
    public const int IsoBackslash = 266;

    public const int F1 = 281;
    public const int F2 = 282;
    public const int F3 = 283;
    public const int F4 = 284;
    public const int F5 = 285;
    public const int F6 = 286;
    public const int F7 = 287;
    public const int F8 = 288;
    public const int F9 = 289;
    public const int F10 = 290;
    public const int F11 = 291;
    public const int F12 = 292;

    public const int LeftShift = 301;
    public const int RightShift = 302;
    public const int LeftCtrl = 303;
    public const int RightCtrl = 304;
    public const int LeftAlt = 305;
    public const int RightAlt = 306;
    public const int LeftSuper = 307;
    public const int RightSuper = 308;

    // The keypad, distinct from the main-block keys that type the same
    // characters, and the same whatever the NumLock state.
    public const int Keypad0 = 320;
    public const int Keypad1 = 321;
    public const int Keypad2 = 322;
    public const int Keypad3 = 323;
    public const int Keypad4 = 324;
    public const int Keypad5 = 325;
    public const int Keypad6 = 326;
    public const int Keypad7 = 327;
    public const int Keypad8 = 328;
    public const int Keypad9 = 329;
    public const int KeypadDecimal = 330;
    public const int KeypadAdd = 331;
    public const int KeypadSubtract = 332;
    public const int KeypadMultiply = 333;
    public const int KeypadDivide = 334;
    public const int KeypadEnter = 335;
}

public static class ScribblerRegistry
{
    // Set once by the mill at startup. Null when no window backend is running
    // (a woven program run via dotnet, mill machine, headless tests).
    public static Func<int, int, ScribblerHandle>? CreateScribbler;

    // Incremented by SCRIBBLEROPEN, decremented by NoteClosed (via
    // MarkClosed, exactly once per handle). Read by the INPUT builtin —
    // the console and the window are separate input channels and reading
    // the blocked one is refused.
    public static int OpenCount;

    // Released once per NoteClosed; WaitAllClosed drains it. Stale counts
    // (closes nobody was waiting for) cause spurious wakes, never missed
    // ones — the waiter loops on OpenCount.
    static readonly SemaphoreSlim closedTick = new(0);

    /// <summary>The MarkClosed winner's bookkeeping: decrement OpenCount
    /// and wake anyone waiting for the last scribbler to close. Called by
    /// SCRIBBLERCLOSE and by window teardown — never both for one handle;
    /// MarkClosed arbitrates.</summary>
    public static void NoteClosed()
    {
        Interlocked.Decrement(ref OpenCount);
        closedTick.Release();
    }

    /// <summary>Block at zero CPU until no scribbler is open. Returns
    /// immediately when none is. The perch uses this to keep a debug
    /// session alive while a returned program's window is still up —
    /// the same "draw a picture, return" semantics `mill run` gives.</summary>
    public static void WaitAllClosed()
    {
        while (Volatile.Read(ref OpenCount) > 0) closedTick.Wait();
    }
}
