// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Diagnostics;
using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Runtime;
using Xunit;

namespace Shoddy.Tests.Conformance;

/// <summary>
/// F02 story S13, each run owns its sound and each word has stated
/// limits: the engine tests. A fake sink stands where a sound device
/// would, so what the shared engine asks of a device is seen without one.
/// The pool is voices 0 to 15, and channel ch is voice 15 + ch.
/// </summary>
[Collection("golden")]
public class S13Tests
{
    // ---- the fake sink ------------------------------------------------

    sealed class FakeSink : IAudioSink
    {
        public sealed class Voice
        {
            public short[]? Pcm;
            public bool Loop;
            public double Gain = 1;
            public double EndAt;
            public readonly List<short[]> Queued = new();
        }

        public readonly List<Voice> Voices = new();
        public readonly List<string> Log = new();
        public double FirstPlayAt = -1;
        public bool Disposed;

        public int CreateVoice()
        {
            Voices.Add(new Voice());
            return Voices.Count - 1;
        }

        public void Play(int voice, short[] pcm, int sampleRate, bool loop, double gain, double pitch)
        {
            Voice v = Voices[voice];
            v.Pcm = pcm;
            v.Loop = loop;
            v.Gain = gain;
            v.Queued.Clear();
            double now = Ticker.Now;
            if (FirstPlayAt < 0) FirstPlayAt = now;
            v.EndAt = loop ? double.MaxValue : now + pcm.Length * 1000.0 / sampleRate;
            Log.Add($"Play {voice} {(loop ? "loop" : "once")} gain {gain}");
        }

        public void Queue(int voice, short[] pcm, int sampleRate)
        {
            Voice v = Voices[voice];
            double now = Ticker.Now;
            if (FirstPlayAt < 0) FirstPlayAt = now;
            if (v.Loop || v.EndAt < now) { v.Loop = false; v.EndAt = now; }
            v.EndAt += pcm.Length * 1000.0 / sampleRate;
            v.Queued.Add(pcm);
            Log.Add($"Queue {voice}");
        }

        public void SetGain(int voice, double gain)
        {
            Voices[voice].Gain = gain;
            Log.Add($"Gain {voice} {gain}");
        }

        public void SetPitch(int voice, double pitch) { }

        public void Stop(int voice)
        {
            Voice v = Voices[voice];
            v.Pcm = null;
            v.Loop = false;
            v.EndAt = 0;
            v.Queued.Clear();
        }

        public bool IsPlaying(int voice) => Voices[voice].Loop || Ticker.Now < Voices[voice].EndAt;

        public void Dispose() => Disposed = true;
    }

    const int Ch1 = 16;     // channel 1's voice

    /// <summary>Run <paramref name="test"/> with the shared engine over a
    /// fresh fake sink, and take the engine down after.</summary>
    static void WithSink(Action<FakeSink> test)
    {
        var sink = new FakeSink();
        BuzzerEngine.Install(() => sink);
        try { test(sink); }
        finally { BuzzerEngine.Shutdown(drain: false); }
    }

    /// <summary>Weave and run a program, as a host runs one.</summary>
    static (int Exit, string Out, string Err) Run(string body)
    {
        string ws = ScribblerTests.MachineWorkspace();
        string path = Path.Combine(ws, "prog.shoddy");
        File.WriteAllText(path, "Def Main()\n" + body + "\n");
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
        }
    }

    static void Ran(string body)
    {
        var (exit, _, err) = Run(body);
        Assert.True(exit == 0, $"expected exit 0, got {exit}: {err}");
    }

    static void Call(Engine rt, string word, params double[] args)
    {
        foreach (double a in args) rt.PushNum(a);
        rt.Builtin(word, 1);
    }

    static string Stops(string word, params double[] args) =>
        Assert.Throws<ShoddyError>(() => Call(new Engine(TextWriter.Null), word, args)).Message;

    // ---- S13.1 --------------------------------------------------------

    [Fact]
    public void S13_1_TheSecondRunStartsSilentWithTheDefaultGain()
    {
        WithSink(sink =>
        {
            Ran("    SoundGain(1, 0.25)\n    SoundWave(1, 2)\n    NoteOn(1, 440)\n    Sound(880, 50)");
            Assert.All(Enumerable.Range(0, sink.Voices.Count), v => Assert.False(sink.IsPlaying(v)));
            Assert.Equal(1, sink.Voices[Ch1].Gain);

            sink.Log.Clear();
            Ran("    NoteOn(1, 440)");
            // The held note of the second run sounds at gain 1, on the
            // square wave, which has two levels and no others.
            Assert.Contains($"Play {Ch1} loop gain 1", sink.Log);
        });
    }

    [Fact]
    public void S13_1_ARunThatStartsSilencesWhatAnEarlierRunLeftSounding()
    {
        WithSink(sink =>
        {
            // A run that never ended: its held note, its gain and its
            // wave are still in place when the next run starts.
            BuzzerRegistry.Gain!(1, 0.25);
            BuzzerRegistry.Wave!(1, 2);
            BuzzerRegistry.NoteOn!(1, 440);
            BuzzerRegistry.Queue!(2, 440, 500);
            BuzzerRegistry.Sound!(880, 500);
            Assert.True(sink.IsPlaying(Ch1));

            BuzzerRegistry.RunStarts!();
            Assert.All(Enumerable.Range(0, sink.Voices.Count), v => Assert.False(sink.IsPlaying(v)));
            Assert.All(Enumerable.Range(Ch1, 8), v => Assert.Equal(1, sink.Voices[v].Gain));

            BuzzerRegistry.NoteOn!(1, 440);
            Assert.Equal(1, sink.Voices[Ch1].Gain);
            Assert.Equal(2, sink.Voices[Ch1].Pcm!.Distinct().Count());     // square, not sine
        });
    }

    // ---- S13.2 --------------------------------------------------------

    [Fact]
    public void S13_2_SoundAndQueuesPlayToTheirEndAndTheRunEndsThen()
    {
        WithSink(sink =>
        {
            Ran("    Sound(440, 300)\n    SoundQueue(2, 440, 200)\n    SoundQueue(2, 0, 200)");
            double waited = Ticker.Now - sink.FirstPlayAt;
            Assert.True(waited >= 395, $"the run ended {waited} ms after the sound began, before its end");
            Assert.True(waited < 400 + 100 + 250, $"the run ended {waited} ms after the sound began, long past its end");
        });
    }

    [Fact]
    public void S13_2_WithNoSoundDeviceTheRunEndsAtOnce()
    {
        double asked = -1;
        BuzzerEngine.Install(() =>
        {
            asked = Ticker.Now;
            throw new InvalidOperationException("no audio device");
        });
        try
        {
            Ran("    Sound(440, 3000)\n    SoundQueue(1, 440, 3000)");
            Assert.True(asked >= 0, "the sink was never asked for");
            Assert.True(Ticker.Now - asked < 1000, $"the run ended {Ticker.Now - asked} ms after the sound began");
        }
        finally { BuzzerEngine.Shutdown(drain: false); }
    }

    [Fact]
    public void S13_2_AStoppedRunDoesNotWaitForItsSound()
    {
        WithSink(sink =>
        {
            var (exit, _, _) = Run("    Sound(440, 3000)\n    Error(\"STOP\")");
            Assert.Equal(1, exit);
            Assert.True(Ticker.Now - sink.FirstPlayAt < 1500);
            Assert.All(Enumerable.Range(0, sink.Voices.Count), v => Assert.False(sink.IsPlaying(v)));
        });
    }

    // ---- S13.3 --------------------------------------------------------

    [Fact]
    public void S13_3_AHeldNoteStopsWhenMainReturns()
    {
        WithSink(sink =>
        {
            Ran("    NoteOn(1, 440)\n    NoteOn(2, 220)");
            Assert.False(sink.IsPlaying(Ch1));
            Assert.False(sink.IsPlaying(Ch1 + 1));
            // It stopped with its fade, not with a cut.
            Assert.Contains($"Play {Ch1} once gain 1", sink.Log);
        });
    }

    [Fact]
    public void S13_3_AHeldNoteStopsWhenMainReturnsWithAWindowStillOpen()
    {
        ScribblerHandle? open = null;
        ScribblerRegistry.OpenCount = 0;
        ScribblerRegistry.CreateScribbler = (w, h) =>
            open = new ScribblerHandle { Width = w, Height = h, Pixels = new byte[w * h * 4] };
        try
        {
            WithSink(sink =>
            {
                Ran("    Let sc = ScribblerOpen(32, 32)\n    NoteOn(1, 440)");
                Assert.NotNull(open);
                Assert.False(open!.Closed);
                Assert.False(sink.IsPlaying(Ch1));
            });
        }
        finally
        {
            ScribblerRegistry.CreateScribbler = null;
            ScribblerRegistry.OpenCount = 0;
        }
    }

    // ---- S13.4 --------------------------------------------------------

    [Fact]
    public void S13_4_ASoundQueueOfNoTimeLeavesAHeldNoteSounding()
    {
        WithSink(sink =>
        {
            var rt = new Engine(TextWriter.Null);
            Call(rt, "NOTEON", 1, 440);
            Assert.True(sink.Voices[Ch1].Loop);

            Call(rt, "SOUNDQUEUE", 1, 440, 0);
            Assert.True(sink.Voices[Ch1].Loop, "the held note was released");
            Assert.Empty(sink.Voices[Ch1].Queued);
            Assert.DoesNotContain($"Queue {Ch1}", sink.Log);

            // The shared engine keeps the rule for any host that calls it.
            BuzzerRegistry.Queue!(1, 440, 0.01);
            Assert.True(sink.Voices[Ch1].Loop, "the held note was released");
        });
    }

    // ---- S13.5 --------------------------------------------------------

    [Fact]
    public void S13_5_QueuedNotesPlayAtTheGainSetAfterThem()
    {
        WithSink(sink =>
        {
            var rt = new Engine(TextWriter.Null);
            Call(rt, "SOUNDGAIN", 1, 0.5);
            Call(rt, "SOUNDQUEUE", 1, 440, 100);
            Call(rt, "SOUNDQUEUE", 1, 330, 100);
            Call(rt, "SOUNDQUEUE", 1, 220, 100);
            Assert.Equal(0.5, sink.Voices[Ch1].Gain);

            Call(rt, "SOUNDGAIN", 1, 0.2);
            Assert.Equal(3, sink.Voices[Ch1].Queued.Count);
            // The gain is the voice's, and a queued note has none of its
            // own, so every note still waiting plays at 0.2.
            Assert.Equal(0.2, sink.Voices[Ch1].Gain);
            Call(rt, "SOUNDQUEUE", 1, 110, 100);
            Assert.Equal(0.2, sink.Voices[Ch1].Gain);
        });
    }

    // ---- S13.6 --------------------------------------------------------

    [Theory]
    [InlineData("SOUND", new double[] { 0.5, 10 }, "Sound: frequency must be from 1 to 20000 Hz, got 0.5")]
    [InlineData("SOUND", new double[] { 20001, 10 }, "Sound: frequency must be from 1 to 20000 Hz, got 20001")]
    [InlineData("SOUND", new double[] { 440, -1 }, "Sound: duration must be from 0 to 300000 ms, got -1")]
    [InlineData("SOUND", new double[] { 440, 300001 }, "Sound: duration must be from 0 to 300000 ms, got 300001")]
    [InlineData("NOTEON", new double[] { 1, 0.5 }, "NoteOn: frequency must be from 1 to 20000 Hz, got 0.5")]
    [InlineData("NOTEON", new double[] { 1, 20000.5 }, "NoteOn: frequency must be from 1 to 20000 Hz, got 20000.5")]
    [InlineData("SOUNDQUEUE", new double[] { 1, 0.5, 10 }, "SoundQueue: frequency must be 0 for a rest, or from 1 to 20000 Hz, got 0.5")]
    [InlineData("SOUNDQUEUE", new double[] { 1, 20001, 10 }, "SoundQueue: frequency must be 0 for a rest, or from 1 to 20000 Hz, got 20001")]
    [InlineData("SOUNDQUEUE", new double[] { 1, 440, 300001 }, "SoundQueue: duration must be from 0 to 300000 ms, got 300001")]
    [InlineData("SOUNDGAIN", new double[] { 1, 1.5 }, "SoundGain: volume must be 0..1, got 1.5")]
    [InlineData("SOUNDWAVE", new double[] { 1, 3 }, "SoundWave: wave must be 0 (square), 1 (triangle) or 2 (sine), got 3")]
    [InlineData("NOTEOFF", new double[] { 9 }, "NoteOff: channel must be 1..8, got 9")]
    public void S13_6_ASoundWordOutsideItsRangeStopsAndNamesTheRange(string word, double[] args, string message)
    {
        Assert.Equal(message, Stops(word, args));
    }

    [Fact]
    public void S13_6_TheEndsOfEachRangeAreAccepted()
    {
        var rt = new Engine(TextWriter.Null);
        Call(rt, "SOUND", 1, 0);
        Call(rt, "SOUND", 20000, 300000);
        Call(rt, "NOTEON", 1, 1);
        Call(rt, "NOTEON", 1, 20000);
        Call(rt, "SOUNDQUEUE", 2, 0, 300000);
        Call(rt, "SOUNDQUEUE", 3, 1, 0);
        Call(rt, "SOUNDQUEUE", 4, 20000, 1);
    }

    // ---- S13.7 --------------------------------------------------------

    [Fact]
    public void S13_7_ReleasingAHeldNoteReturnsWithoutWaitingForTheFade()
    {
        WithSink(sink =>
        {
            BuzzerRegistry.NoteOn!(1, 440);
            BuzzerRegistry.NoteOff!(1);
            // The fade is playing, and NoteOff came back before it ended.
            Assert.True(sink.IsPlaying(Ch1));
            Assert.False(sink.Voices[Ch1].Loop);
            short[] fade = sink.Voices[Ch1].Pcm!;
            Assert.InRange(fade.Length, 200, 260);
            Assert.True(Math.Abs((int)fade[^1]) < Math.Abs((int)fade.Max(s => Math.Abs((int)s))) / 10);

            // Two hundred releases, each of which once waited ~5 ms.
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 200; i++)
            {
                BuzzerRegistry.NoteOn!(1 + i % 8, 220 + i);
                BuzzerRegistry.NoteOff!(1 + i % 8);
            }
            Assert.True(sw.ElapsedMilliseconds < 500, $"200 releases took {sw.ElapsedMilliseconds} ms");
        });
    }
}
