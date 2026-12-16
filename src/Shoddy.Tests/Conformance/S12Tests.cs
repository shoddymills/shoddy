// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Diagnostics;
using System.Text.RegularExpressions;
using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Runtime;
using Xunit;

namespace Shoddy.Tests.Conformance;

/// <summary>
/// F02 story S12, a window behaves the same in every host and fails with
/// a message: the engine tests. A fake window maker hands the engine bare
/// handles, so the rules that live in the runtime (the slots and limits,
/// the close paths, the queue, the blit copy, the font) are proved here
/// without a display. The cases in conformance/s12/ prove the drawing
/// words end to end on a canvas.
/// </summary>
[Collection("golden")]
public class S12Tests
{
    // ---- helpers ------------------------------------------------------

    /// <summary>An engine whose window maker hands out bare handles, each
    /// given to <paramref name="made"/> first. The registry is put back
    /// by <see cref="Done"/>.</summary>
    static Engine NewEngine(Action<ScribblerHandle>? made = null)
    {
        ScribblerRegistry.OpenCount = 0;
        ScribblerRegistry.CreateScribbler = (w, h) =>
        {
            var handle = new ScribblerHandle { Width = w, Height = h, Pixels = new byte[w * h * 4] };
            made?.Invoke(handle);
            return handle;
        };
        return new Engine(TextWriter.Null);
    }

    static void Done()
    {
        ScribblerRegistry.CreateScribbler = null;
        ScribblerRegistry.OpenCount = 0;
    }

    static Value Call(Engine rt, string word, params object[] args)
    {
        foreach (object a in args)
        {
            switch (a)
            {
                case int i: rt.PushNum(i); break;
                case double d: rt.PushNum(d); break;
                case string s: rt.PushStr(s); break;
                case Value v: rt.Push(v); break;
                default: throw new ArgumentException(a.GetType().Name);
            }
        }
        rt.Builtin(word, 1);
        return rt.Pop(1);
    }

    static string Stops(Engine rt, string word, params object[] args) =>
        Assert.Throws<ShoddyError>(() => Call(rt, word, args)).Message;

    static bool IsErr(Value r) => r.T == VType.Rec && string.Equals(r.RType!.Name, "ERR", StringComparison.OrdinalIgnoreCase);

    static string ErrOf(Value r)
    {
        Assert.True(IsErr(r), "expected Err");
        return r.Elems![0].Str!;
    }

    static int OkSlot(Value r)
    {
        Assert.False(IsErr(r), IsErr(r) ? r.Elems![0].Str : "");
        return (int)r.Elems![0].Num;
    }

    /// <summary>Weave and run a program that includes the scribbler
    /// machine, with the fake window maker in place.</summary>
    static (int Exit, string Out, string Err) Run(string body, Action<ScribblerHandle>? made = null)
    {
        string ws = ScribblerTests.MachineWorkspace();
        string path = Path.Combine(ws, "prog.shoddy");
        File.WriteAllText(path, "Include \"machines/scribbler.shoddy\"\n\nDef Main()\n" + body + "\n");
        NewEngine(made);
        var err = new StringWriter();
        TextWriter oldErr = Console.Error;
        Console.SetError(err);
        try
        {
            var machines = new MachineSet();
            var lines = Lexer.ReadProgram(path, machines.TryResolve);
            var prog = new ShoddyProgram();
            machines.SeedInto(prog);
            Parser.Parse(lines, prog);
            var output = new StringWriter();
            int exit = Weaver.Execute(prog, machines.Machines, output, TextReader.Null, Array.Empty<string>());
            return (exit, output.ToString().Replace("\r\n", "\n"), err.ToString());
        }
        finally
        {
            Console.SetError(oldErr);
            Done();
        }
    }

    static string Ran(string body, Action<ScribblerHandle>? made = null)
    {
        var (exit, output, err) = Run(body, made);
        Assert.True(exit == 0, $"expected exit 0, got {exit}: {err}");
        return output;
    }

    static string Stopped(string body)
    {
        var (exit, _, err) = Run(body);
        Assert.Equal(1, exit);
        return err;
    }

    static bool Lit(ScribblerHandle h, int x, int y) => h.Pixels[(y * h.Width + x) * 4 + 3] != 0;

    static ScribblerHandle Blank(int w, int h) =>
        new() { Width = w, Height = h, Pixels = new byte[w * h * 4] };

    /// <summary>The lit pixels of one 8x8 cell drawn at the origin, as a
    /// 64-bit picture, bit (row * 8 + col).</summary>
    static ulong Glyph(int cp)
    {
        ScribblerHandle h = Blank(8, 8);
        Font8x8.DrawChar(h, cp, 0, 0, 1, 255, 255, 255);
        ulong bits = 0;
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
                if (Lit(h, x, y)) bits |= 1UL << (y * 8 + x);
        return bits;
    }

    /// <summary>The picture of a block shape: the cell split 4/4 across
    /// and 3/3/2 down, part i filled when bit i is set.</summary>
    static ulong BlockShape(int parts)
    {
        int[] top = { 0, 3, 6 }, height = { 3, 3, 2 };
        ulong bits = 0;
        for (int band = 0; band < 3; band++)
            for (int side = 0; side < 2; side++)
                if ((parts >> (band * 2 + side) & 1) != 0)
                    for (int y = top[band]; y < top[band] + height[band]; y++)
                        for (int x = side * 4; x < side * 4 + 4; x++)
                            bits |= 1UL << (y * 8 + x);
        return bits;
    }

    // ---- S12.1: a shut window leaves the screen -----------------------

    [Fact]
    public void S12_1_ShutTakesTheWindowOffTheScreenAndTheProgramCanEnd()
    {
        ScribblerHandle? made = null;
        int closes = 0;
        Engine rt = NewEngine(h => { made = h; h.OnClose = () => closes++; });
        try
        {
            int slot = OkSlot(Call(rt, "TRYSCRIBBLEROPEN", 8, 8));
            Assert.Equal(1, ScribblerRegistry.OpenCount);

            // A waiter on the window wakes when it is shut.
            var woke = new ManualResetEventSlim(false);
            var waiter = new Thread(() => { made!.Signal.Wait(); woke.Set(); }) { IsBackground = true };
            waiter.Start();

            Assert.True(Call(rt, "SCRIBBLERSHUT", slot).B);
            Assert.Equal(1, closes);                        // the host was asked to take it off the screen
            Assert.True(made!.Closed);
            Assert.True(woke.Wait(5000));
            Assert.Equal(0, ScribblerRegistry.OpenCount);   // nothing holds Main's return open
            ScribblerRegistry.WaitAllClosed();               // returns at once

            // A second shut is a double close: False, and nothing more.
            Assert.False(Call(rt, "SCRIBBLERSHUT", slot).B);
            Assert.Equal(1, closes);
            Assert.Equal(0, made.Pending);                   // the program closed it: no Quit
        }
        finally { Done(); }
    }

    // ---- S12.2: a window closed by the user frees its slot ------------

    [Fact]
    public void S12_2_AWindowTheUserClosedGivesItsSlotBack()
    {
        var made = new List<ScribblerHandle>();
        Engine rt = NewEngine(made.Add);
        try
        {
            for (int i = 1; i <= ScribblerHandle.MaxOpen; i++)
                Assert.Equal(i, OkSlot(Call(rt, "TRYSCRIBBLEROPEN", 4, 4)));
            Assert.True(made[4].CloseByUser());              // the user shuts slot 5
            Assert.Equal(5, OkSlot(Call(rt, "TRYSCRIBBLEROPEN", 4, 4)));

            // ScribblerOpen shares the slots, and gets the freed one too.
            made[9].CloseByUser();
            Value sc = Call(rt, "SCRIBBLEROPEN", 4, 4);
            Assert.Same(made[^1], sc.Scribbler);
            Assert.Same(made[^1], Call(rt, "SCRIBBLEROF", 10).Scribbler);
        }
        finally { Done(); }
    }

    // ---- S12.3: every refusal names its cause --------------------------

    [Fact]
    public void S12_3_EachRefusalToOpenNamesItsCause()
    {
        Engine rt = NewEngine();
        try
        {
            Assert.Equal("ScribblerOpen: size must be at least 1x1, got 0x10", Stops(rt, "SCRIBBLEROPEN", 0, 10));
            Assert.Equal("CANNOT OPEN A WINDOW (0x10 IS SMALLER THAN 1x1)", ErrOf(Call(rt, "TRYSCRIBBLEROPEN", 0, 10)));
            Assert.Equal("ScribblerOpen: size must be at most 8192x8192, got 8193x10", Stops(rt, "SCRIBBLEROPEN", 8193, 10));
            Assert.Equal("CANNOT OPEN A WINDOW (8193x10 IS LARGER THAN 8192x8192)", ErrOf(Call(rt, "TRYSCRIBBLEROPEN", 8193, 10)));
            Assert.Equal(0, ScribblerRegistry.OpenCount);

            for (int i = 0; i < ScribblerHandle.MaxOpen; i++) Call(rt, "SCRIBBLEROPEN", 2, 2);
            Assert.Equal("ScribblerOpen: all 16 windows are open. Close one before opening another", Stops(rt, "SCRIBBLEROPEN", 2, 2));
            Assert.Equal("CANNOT OPEN A WINDOW (ALL 16 WINDOWS ARE OPEN)", ErrOf(Call(rt, "TRYSCRIBBLEROPEN", 2, 2)));
            Assert.Equal(ScribblerHandle.MaxOpen, ScribblerRegistry.OpenCount);
        }
        finally { Done(); }

        rt = NewEngine();
        ScribblerRegistry.CreateScribbler = (_, _) => throw new NoDisplayException();
        try
        {
            Assert.Equal("ScribblerOpen: there is no display to open a window on", Stops(rt, "SCRIBBLEROPEN", 2, 2));
            Assert.Equal("CANNOT OPEN A WINDOW (THERE IS NO DISPLAY)", ErrOf(Call(rt, "TRYSCRIBBLEROPEN", 2, 2)));
            Assert.Equal(0, ScribblerRegistry.OpenCount);
        }
        finally { Done(); }
    }

    // ---- S12.4: each character draws its own shape ---------------------

    [Fact]
    public void S12_4_EachCharacterDrawsItsOwnShapeAndEachBlockItsUnicodeCharacter()
    {
        // 128 to 159 are controls and 160 is a space: nothing is drawn.
        for (int cp = 128; cp <= 160; cp++)
            Assert.Equal(0UL, Glyph(cp));

        // 161 to 191 each draw a shape of their own: never blank, never
        // the block shape the same code used to draw, and no two alike.
        var seen = new Dictionary<ulong, int>();
        for (int cp = 161; cp <= 191; cp++)
        {
            ulong g = Glyph(cp);
            Assert.NotEqual(0UL, g);
            Assert.NotEqual(BlockShape(cp & 0x3F), g);
            if (cp != 0xA6) Assert.True(seen.TryAdd(g, cp), $"U+{cp:X4} draws the same shape as U+{seen.GetValueOrDefault(g):X4}");
        }
        // The broken bar is drawn as this font's bar, which is broken.
        Assert.Equal(Glyph('|'), Glyph(0xA6));

        // The three the story names, drawn through the word itself.
        ScribblerHandle h = Blank(24, 8);
        Font8x8.DrawText(h, "£°©", 0, 0, 1, 255, 255, 255);
        Assert.True(Lit(h, 0, 3) && Lit(h, 3, 3));          // the pound sign's bar
        Assert.True(Lit(h, 8 + 2, 0) && !Lit(h, 8 + 2, 5)); // the degree sign sits high
        Assert.True(Lit(h, 16 + 0, 3) && Lit(h, 16 + 7, 3));// the copyright circle

        // Every block shape is drawn for the Unicode character of that
        // shape: the 60 sextants in order, and the halves and the whole.
        var shapes = new HashSet<int>();
        for (int cp = 0x1FB00; cp <= 0x1FB3B; cp++)
        {
            int parts = Font8x8.SextantBits(cp);
            Assert.InRange(parts, 1, 62);
            Assert.True(shapes.Add(parts));
            Assert.Equal(BlockShape(parts), Glyph(cp));
        }
        Assert.Equal(BlockShape(21), Glyph(0x258C));        // left half
        Assert.Equal(BlockShape(42), Glyph(0x2590));        // right half
        Assert.Equal(BlockShape(63), Glyph(0x2588));        // full block
        Assert.Equal(Enumerable.Range(1, 62).Where(p => p != 21 && p != 42), shapes.OrderBy(p => p));

        // Names from the Unicode table: SEXTANT-1, -35, -235 and -23456.
        Assert.Equal(0b000001, Font8x8.SextantBits(0x1FB00));
        Assert.Equal(0b010100, Font8x8.SextantBits(0x1FB13));
        Assert.Equal(0b010110, Font8x8.SextantBits(0x1FB14));
        Assert.Equal(0b111110, Font8x8.SextantBits(0x1FB3B));
    }

    // ---- S12.5: nothing drew a block by its old code -------------------

    [Fact]
    public void S12_5_NoMachineOrMillDrawsABlockByACodeFrom128To191()
    {
        // The pictures stay the same because nothing drew a block by one
        // of these codes: no source that draws text builds a character
        // from 128 to 191, by Chr or by adding to 128.
        string root = RepoRoot.Dir;
        var sources = new[] { "machines", "mills", "tst", "conformance" }
            .Select(d => Path.Combine(root, d))
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.shoddy", SearchOption.AllDirectories))
            .ToList();
        Assert.NotEmpty(sources);
        int drawing = 0;
        foreach (string f in sources)
        {
            string text = File.ReadAllText(f);
            if (!Regex.IsMatch(text, @"(?i)\b(ScribblerText|DrawText|PlotText|TurtleText)\s*\(")) continue;
            drawing++;
            Assert.DoesNotMatch(@"(?i)\bChr\(\s*(1[2-8]\d|19[01])\s*\)", text);
            Assert.DoesNotMatch(@"(?i)\bChr\(\s*128\s*\+|\+\s*128\s*\)", text);
        }
        Assert.True(drawing > 0, "no source draws text");
    }

    // ---- S12.6: a huge scale returns at once --------------------------

    [Fact]
    public void S12_6_AHugeScaleDrawsOnlyWhatFallsInsideTheWindowAndReturns()
    {
        var clock = Stopwatch.StartNew();
        ScribblerHandle h = Blank(64, 32);
        Font8x8.DrawText(h, "█AB█", 0, 0, 1_000_000_000, 255, 255, 255);
        Assert.True(Lit(h, 0, 0) && Lit(h, 63, 31));     // the full block fills the window

        ScribblerHandle off = Blank(64, 32);
        // A cell 1,600,000,000 wide that ends at -400,000,000: all of it
        // off the window.
        Font8x8.DrawText(off, "█", -2_000_000_000, -2_000_000_000, 200_000_000, 255, 255, 255);
        Assert.All(Enumerable.Range(0, 64 * 32), i => Assert.Equal(0, off.Pixels[i * 4 + 3]));

        // And through the word, on a canvas.
        string output = Ran(string.Join('\n',
            "    Let sc = ScribblerCanvas(64, 32)",
            "    Let s = ScribblerText(sc, 0, 0, 1000000000, 1, 2, 3, \"" + "█" + "\")",
            "    Print(ScribblerGetPixel(s, 63, 31))"));
        Assert.Equal("Array(1, 2, 3)\n", output);
        Assert.True(clock.ElapsedMilliseconds < 5000, $"took {clock.ElapsedMilliseconds} ms");
    }

    // ---- S12.7: a size of 0 changes nothing ----------------------------

    [Fact]
    public void S12_7_ARectangleWithAWidthOrHeightOf0ChangesNoPixel()
    {
        string output = Ran(string.Join('\n',
            "    Let sc = ScribblerCanvas(8, 8)",
            "    Let a = DrawRect(sc, 2, 2, 0, 3, 255, 255, 255)",
            "    Let b = DrawRect(a, 2, 2, 3, 0, 255, 255, 255)",
            "    Let c = FillRect(b, 2, 2, 0, 3, 255, 255, 255)",
            "    Let d = FillRect(c, 2, 2, 3, 0, 255, 255, 255)",
            "    Let e = FillRect(d, 2, 2, -1, 3, 255, 255, 255)",
            "    Print(ScribblerGetPixel(e, 1, 2))",
            "    Print(ScribblerGetPixel(e, 2, 2))",
            "    Print(ScribblerGetPixel(e, 2, 4))",
            "    Print(ScribblerGetPixel(e, 2, 1))",
            "    Print(ScribblerGetPixel(e, 4, 1))",
            "    Print(ScribblerGetPixel(e, 4, 2))",
            "    Let f = DrawRect(e, 2, 2, 1, 1, 9, 9, 9)",
            "    Print(ScribblerGetPixel(f, 2, 2))"));
        Assert.Equal(string.Concat(Enumerable.Repeat("Array(0, 0, 0)\n", 6)) + "Array(9, 9, 9)\n", output);
    }

    // ---- S12.8: a fractional end or a bad channel stops ----------------

    [Fact]
    public void S12_8_AFractionalLineEndOrAChannelOutside0To255Stops()
    {
        Assert.Contains("DRAWLINE: AN END IS NOT A WHOLE NUMBER",
            Stopped("    Let s = DrawLine(ScribblerCanvas(8, 8), 0, 0, 5.5, 3, 1, 1, 1)"));
        Assert.Contains("DRAWLINE: AN END IS NOT A WHOLE NUMBER",
            Stopped("    Let s = DrawLine(ScribblerCanvas(8, 8), 0, 0, 5, 3.25, 1, 1, 1)"));

        // Every drawing word, including the ones that draw nothing here.
        string[] words =
        {
            "ScribblerPixel(sc, 1, 1, 256, 0, 0)",
            "ScribblerFill(sc, 0, -1, 0)",
            "ScribblerText(sc, 0, 0, 1, 0, 0, 300, \"A\")",
            "DrawHLine(sc, 1, 0, 3, 256, 0, 0)",
            "DrawVLine(sc, 1, 0, 3, 0, 256, 0)",
            "DrawLine(sc, 0, 0, 3, 3, 0, 0, 256)",
            "DrawRect(sc, 1, 1, 0, 0, 256, 0, 0)",
            "FillRect(sc, 1, 1, 0, 2, 256, 0, 0)",
            "DrawCircle(sc, 4, 4, -1, 256, 0, 0)",
            "FillCircle(sc, 4, 4, -1, 256, 0, 0)",
            "DrawPolyline(sc, Rest({ Point(1, 1) }), 256, 0, 0)",
            "DrawPolygon(sc, Rest({ Point(1, 1) }), 256, 0, 0)",
            "FloodFill(sc, 50, 50, 256, 0, 0)",
            "FloodFill(sc, 1, 1, 0, 0, 0.5)",
        };
        foreach (string call in words)
        {
            var (exit, _, err) = Run("    Let sc = ScribblerCanvas(8, 8)\n    Let s = " + call);
            Assert.True(exit == 1, $"{call} did not stop");
            Assert.Matches(@"is outside 0 to 255|needs a whole number", err);
        }
    }

    // ---- S12.9: drawing outside the window is left out -----------------

    [Fact]
    public void S12_9_PixelsOutsideTheWindowAreLeftOutAndTheRestDrawn()
    {
        string output = Ran(string.Join('\n',
            "    Let sc = ScribblerCanvas(8, 8)",
            "    Let a = DrawLine(sc, -4, -4, 3, 3, 1, 1, 1)",
            "    Let b = DrawHLine(a, 6, -100, 100, 2, 2, 2)",
            "    Let c = FillRect(b, 6, -3, 10, 5, 3, 3, 3)",
            "    Let d = ScribblerPixel(c, -1, 99, 4, 4, 4)",
            "    Let e = ScribblerText(d, -4, -7, 1, 5, 5, 5, \"_\")",
            "    Let f = FillCircle(e, 0, 7, 3, 6, 6, 6)",
            "    Print(ScribblerGetPixel(f, 3, 3))",
            "    Print(ScribblerGetPixel(f, 4, 6))",
            "    Print(ScribblerGetPixel(f, 7, 1))",
            "    Print(ScribblerGetPixel(f, 3, 0))",
            "    Print(ScribblerGetPixel(f, 0, 7))"));
        Assert.Equal(string.Join('\n',
            "Array(1, 1, 1)",
            "Array(2, 2, 2)",
            "Array(3, 3, 3)",
            "Array(5, 5, 5)",
            "Array(6, 6, 6)",
            ""), output);
    }

    // ---- S12.10: the frame rate ----------------------------------------

    [Fact]
    public void S12_10_ARateOf0OrLessStopsAndARateAbove1000Gives1MsTicks()
    {
        Assert.Contains("SETFPS: THE RATE MUST BE ABOVE 0", Stopped("    Let s = SetFps(ScribblerOpen(4, 4), 0)"));
        Assert.Contains("SETFPS: THE RATE MUST BE ABOVE 0", Stopped("    Let s = SetFps(ScribblerOpen(4, 4), -30)"));
        Assert.Contains("ScribblerSetInterval: the interval must be 0 or more, got -5",
            Stopped("    Let s = ScribblerSetInterval(ScribblerOpen(4, 4), -5)"));

        var asked = new List<int>();
        ScribblerHandle? made = null;
        Ran(string.Join('\n',
            "    Let s = SetFps(ScribblerOpen(4, 4), 5000)",
            "    Let t = SetFps(s, 30)",
            "    Let u = ScribblerSetInterval(t, 0.2)",
            "    Let v = ScribblerSetInterval(u, 0)"),
            h => { made = h; h.OnSetInterval = asked.Add; });
        Assert.Equal(new[] { 1, 33, 1, 0 }, asked);
        Assert.Equal(0, made!.IntervalMs);

        // A 1 ms timer keeps its ticks coming: one waits at a time, and
        // the next comes as soon as it is taken.
        ScribblerHandle h = Blank(4, 4);
        h.EmitTick(1);
        h.EmitTick(2);
        Assert.Equal(1, h.Pending);
        Assert.True(h.TryTake(out ScribblerEvent first));
        h.EmitTick(3);
        Assert.True(h.TryTake(out ScribblerEvent second));
        Assert.Equal((1.0, 3.0), (first.At, second.At));
    }

    // ---- S12.11: a blit shows the picture as it was --------------------

    [Fact]
    public void S12_11_AFrameShowsThePictureAsItWasAtTheBlit()
    {
        var frames = new List<byte[]>();
        ScribblerHandle? made = null;
        Ran(string.Join('\n',
            "    Let sc = ScribblerOpen(2, 1)",
            "    Let a = ScribblerBlit(ScribblerPixel(ScribblerPixel(sc, 0, 0, 10, 20, 30), 1, 0, 40, 50, 60))",
            "    Let b = ScribblerFill(a, 0, 0, 0)",
            "    Let c = ScribblerBlit(ScribblerPixel(b, 1, 0, 7, 7, 7))",
            "    Let d = ScribblerFill(c, 99, 99, 99)"),
            h => { made = h; h.OnBlit = (px, w, hh) => { Assert.Equal((2, 1), (w, hh)); frames.Add(px); }; });
        Assert.Equal(2, frames.Count);
        Assert.Equal(new byte[] { 10, 20, 30, 255, 40, 50, 60, 255 }, frames[0]);
        Assert.Equal(new byte[] { 0, 0, 0, 255, 7, 7, 7, 255 }, frames[1]);
        Assert.NotSame(made!.Pixels, frames[1]);
        Assert.Equal(99, made.Pixels[0]);
    }

    // ---- S12.12: a hidden window with no timer cannot wait -------------

    [Fact]
    public void S12_12_WaitingOnAHiddenWindowWithNoTimerStops()
    {
        ScribblerHandle? made = null;
        Engine rt = NewEngine(h => { made = h; h.Hidden = true; h.OnBlit = (_, _, _) => { }; });
        try
        {
            Value sc = Call(rt, "SCRIBBLEROPEN", 4, 4);
            Assert.Equal("ScribblerWait: the window is hidden by --no-window and no timer is set, so no event can arrive",
                Stops(rt, "SCRIBBLERWAIT", sc));

            // An event already waiting is still given.
            made!.Enqueue(new ScribblerEvent { Type = ScribblerEvent.Kind.KeyDown, Key = 65, At = 1 });
            Assert.Equal(4, Call(rt, "SCRIBBLERWAIT", sc).Elems![0].Num);

            // With a timer set the wait goes ahead, and a tick ends it.
            Call(rt, "SCRIBBLERSETINTERVAL", sc, 10);
            var timer = new Thread(() => { Thread.Sleep(50); made.EmitTick(Ticker.Now); }) { IsBackground = true };
            timer.Start();
            Assert.Equal(7, Call(rt, "SCRIBBLERWAIT", sc).Elems![0].Num);
        }
        finally { Done(); }
    }

    // ---- S12.13: a full queue keeps its ticks and its Quit -------------

    [Fact]
    public void S12_13_AFullQueueKeepsTicksAndQuitAndDropsTheOldestOtherEvent()
    {
        ScribblerHandle h = Blank(4096, 1);
        h.EmitTick(0);                                   // the tick waits at the front
        for (int i = 0; i < ScribblerHandle.QueueCap - 1; i++)
            h.Enqueue(new ScribblerEvent { Type = ScribblerEvent.Kind.MouseDown, X = i, Button = 1 });
        Assert.Equal(ScribblerHandle.QueueCap, h.Pending);

        // Full: a key and a Quit arrive, and the two oldest clicks go.
        h.Enqueue(new ScribblerEvent { Type = ScribblerEvent.Kind.KeyDown, Key = 81 });
        h.CloseByUser();
        Assert.Equal(ScribblerHandle.QueueCap, h.Pending);

        var kinds = new List<ScribblerEvent>();
        while (h.TryTake(out ScribblerEvent ev)) kinds.Add(ev);
        Assert.Equal(ScribblerEvent.Kind.Tick, kinds[0].Type);
        Assert.Equal(2, kinds[1].X);                     // clicks 0 and 1 were dropped
        Assert.Equal(ScribblerEvent.Kind.KeyDown, kinds[^2].Type);
        Assert.Equal(ScribblerEvent.Kind.Quit, kinds[^1].Type);

        // And a full queue of other events never stops the ticks.
        ScribblerHandle g = Blank(4096, 1);
        for (int i = 0; i < ScribblerHandle.QueueCap; i++)
            g.Enqueue(new ScribblerEvent { Type = ScribblerEvent.Kind.MouseDown, X = i });
        for (int round = 0; round < 3; round++)
        {
            g.EmitTick(round);
            Assert.Equal(ScribblerHandle.QueueCap, g.Pending);
            ScribblerEvent? tick = null;
            while (g.TryTake(out ScribblerEvent ev))
                if (ev.Type == ScribblerEvent.Kind.Tick) { tick = ev; break; }
            Assert.NotNull(tick);
            Assert.Equal(round, tick!.At);
            while (g.Pending < ScribblerHandle.QueueCap)
                g.Enqueue(new ScribblerEvent { Type = ScribblerEvent.Kind.MouseDown });
        }
        ScribblerRegistry.OpenCount = 0;                 // CloseByUser counted a window never opened
    }

    // ---- S12.14 to S12.16: the rules every host shares ------------------

    [Fact]
    public void S12_14_TheHandleGivesOneTypedEventForEachCodePointAndHoldsPositionsInside()
    {
        ScribblerHandle h = Blank(10, 5);
        h.EnqueueTyped("a\U0001F600é", ScribblerEvent.Mod.Shift);
        h.Enqueue(new ScribblerEvent { Type = ScribblerEvent.Kind.MouseDown, X = -3, Y = 9, Button = 2 });
        h.EnqueueMove(50, -1, ScribblerEvent.Mod.None);
        h.EnqueueMove(4, 2, ScribblerEvent.Mod.Ctrl);    // merges into the move still waiting
        h.Enqueue(new ScribblerEvent { Type = ScribblerEvent.Kind.MouseUp, X = 12, Y = 2, Button = 2 });

        var got = new List<ScribblerEvent>();
        while (h.TryTake(out ScribblerEvent ev)) got.Add(ev);
        Assert.Equal(new[] { "a", "\U0001F600", "é" }, got.Take(3).Select(e => e.KeyChar));
        Assert.All(got.Take(3), e => Assert.Equal(ScribblerEvent.Mod.Shift, e.Mods));
        Assert.Equal((0, 4, 2), (got[3].X, got[3].Y, got[3].Button));
        Assert.Equal((ScribblerEvent.Kind.MouseMove, 4, 2, ScribblerEvent.Mod.Ctrl), (got[4].Type, got[4].X, got[4].Y, got[4].Mods));
        Assert.Equal((9, 2, 2), (got[5].X, got[5].Y, got[5].Button));
        Assert.Equal(6, got.Count);
    }

    [Fact]
    public void S12_15_AQuitIsQueuedOnlyWhenTheUserClosesAWindow()
    {
        var made = new List<ScribblerHandle>();
        var gone = new List<ScribblerHandle>();
        Engine rt = NewEngine(h => { made.Add(h); h.OnClose = () => gone.Add(h); });
        try
        {
            Value first = Call(rt, "SCRIBBLEROPEN", 4, 4);
            Call(rt, "SCRIBBLEROPEN", 4, 4);
            Call(rt, "SCRIBBLERCLOSE", first);
            Assert.Equal(new[] { made[0] }, gone);       // only that window's page leaves
            Assert.False(made[1].Closed);
            Assert.False(made[0].CloseByUser());          // its page leaving after: no Quit
            Assert.Equal(0, made[0].Pending);

            Assert.True(made[1].CloseByUser());           // the user dismisses the other
            Assert.True(made[1].TryTake(out ScribblerEvent quit));
            Assert.Equal(ScribblerEvent.Kind.Quit, quit.Type);
            Assert.Equal(0, ScribblerRegistry.OpenCount);
        }
        finally { Done(); }
    }

    [Fact]
    public void S12_16_TwoWindowsOpenAtOnceEachReceiveTheirOwnEvents()
    {
        var made = new List<ScribblerHandle>();
        Engine rt = NewEngine(made.Add);
        try
        {
            Value a = Call(rt, "SCRIBBLEROPEN", 4, 4);
            Value b = Call(rt, "SCRIBBLEROPEN", 4, 4);
            made[0].Enqueue(new ScribblerEvent { Type = ScribblerEvent.Kind.KeyDown, Key = 65 });
            made[1].Enqueue(new ScribblerEvent { Type = ScribblerEvent.Kind.KeyDown, Key = 66 });
            Assert.Equal(66, Call(rt, "SCRIBBLERPOLL", b).Elems![4].Num);
            Assert.Equal(65, Call(rt, "SCRIBBLERPOLL", a).Elems![4].Num);
            Assert.False(made[0].Closed || made[1].Closed);
            Assert.Equal(2, ScribblerRegistry.OpenCount);
        }
        finally { Done(); }
    }
}
