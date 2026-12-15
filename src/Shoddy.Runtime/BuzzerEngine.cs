// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

namespace Shoddy.Runtime;

/// <summary>
/// The shared half of the buzzer (B3.2, D18): synthesis and the channel
/// engine, platform-free. A host installs it with a sink factory and
/// every one of the seven BuzzerRegistry delegates comes alive over
/// that sink — an anonymous steal-oldest pool for SOUND, and eight
/// dedicated channels that either hold a looping note (NOTEON/NOTEOFF)
/// or stream a queue of pre-baked notes back-to-back (SOUNDQUEUE), with
/// sticky per-channel gain and waveform and ~5 ms faded releases.
///
/// The sound belongs to the run. A woven program's Run calls
/// <see cref="BuzzerRegistry.RunStarts"/> as it begins, which silences
/// every voice and puts every channel at its defaults, and
/// <see cref="BuzzerRegistry.RunEnds"/> as it ends: held notes stop,
/// and when Main returned, one-off and queued sound plays to its end.
///
/// This is where all the observable behaviour lives, deliberately: the
/// sink's whole job is "play this PCM on this voice at this volume", so
/// every host sounds the same. The desktop mill's OpenAL sink and any
/// other platform's are interchangeable behind <see cref="IAudioSink"/>.
///
/// The sink is created lazily on the first sound call — a program that
/// never beeps never touches a device — and a factory that throws
/// (no sound card, a container, CI) degrades to permanent silence,
/// identical to headless, because a missing device must never kill a
/// program whose logic is fine.
/// </summary>
public static class BuzzerEngine
{
    public const int SampleRate = 44100;
    const double Amplitude = 0.2 * short.MaxValue;  // headroom: 8 channels + pool must sum
    const double RampMs = 5;                        // attack/release — a hard edge clicks
    const int PoolSize = 16;
    const int ChannelCount = 8;
    const int CacheCap = 256;                       // PCM entries, evict least-recent
    const long CacheSampleCap = 16L * 1024 * 1024;  // and at most this many samples held
    const double DrainSlackMs = 100;                // a drain waits at most this past the end
    const double LoopKey = -1, TailKey = -2;        // cache keys for a held loop and its fade
    const double MinLoopMs = 50;                    // held-note loop: whole periods past this

    static Func<IAudioSink>? factory;
    static IAudioSink? sink;
    static bool failed;                             // sink creation failed: permanent silence

    // ---- anonymous effect pool (SOUND) ----
    static readonly int[] poolVoice = new int[PoolSize];
    static readonly long[] poolSeq = new long[PoolSize];    // steal the oldest start
    static readonly double[] poolEndAt = new double[PoolSize];  // Ticker instant each blip ends
    static long seq;

    enum Mode { Idle, Held, Queue }

    sealed class Channel
    {
        public int Voice;
        public Mode Mode;
        public double HeldBufFreq;      // the loop PCM's effective Hz (pitch base)
        public double HeldFreq;         // the Hz NOTEON last asked for (re-voice target)
        public int HeldWave;            // waveform baked into the held loop
        public double GainSet = 1;      // SOUNDGAIN's sticky value; what ramps restore
        public int WaveSet;             // SOUNDWAVE's sticky value: 0 square, 1 tri, 2 sine
        public double QueueEndAt;       // Ticker instant the queue drains (teardown cap)
    }
    static readonly Channel[] chans = new Channel[ChannelCount + 1];   // 1-based

    // ---- synthesis cache: PCM keyed by (freq, ms, wave); ms < 0 keys a loop ----
    sealed class CacheEntry
    {
        public (double F, double Ms, int Wave) Key;
        public short[] Pcm = Array.Empty<short>();
        public double BufFreq;          // effective Hz of the data (loops round to whole periods)
    }
    static readonly Dictionary<(double, double, int), LinkedListNode<CacheEntry>> cache = new();
    static readonly LinkedList<CacheEntry> lru = new();
    static long cacheSamples;

    // ---- the seam -------------------------------------------------------

    /// <summary>Diagnosis, never control: why this process is silent,
    /// or null when sound is healthy (or merely not yet asked for). The
    /// factory-failure degradation is deliberately quiet at the seam —
    /// this is the one place a host can look it up and say so.</summary>
    public static string? Trouble =>
        failed ? "the audio device could not start, so there is no sound for this run"
        : factory == null ? "no audio backend is installed"
        : null;

    /// <summary>The seam's whole story in one line, for a host's
    /// diagnostics surface: installed or not, sink up or not yet
    /// asked, failed and latched silent.</summary>
    public static string State =>
        failed ? "failed: the audio device could not start, so there is no sound for this run"
        : sink != null ? "live: the audio output is running"
        : factory != null ? "ready: no sound requested yet"
        : "no audio backend installed";

    /// <summary>Install the delegates over a sink the factory will
    /// create on the first sound call. Costs nothing until then. A sink
    /// an earlier install made is silenced and closed first.</summary>
    public static void Install(Func<IAudioSink> sinkFactory)
    {
        DropSink();
        factory = sinkFactory;
        failed = false;
        BuzzerRegistry.RunStarts = RunStarts;
        BuzzerRegistry.RunEnds   = RunEnds;
        BuzzerRegistry.Sound   = (f, ms)     => Guard(() => PoolPlay(f, ms));
        BuzzerRegistry.NoteOn  = (ch, f)     => Guard(() => NoteOnCh(ch, f));
        BuzzerRegistry.NoteOff = ch          => Guard(() => NoteOffCh(ch));
        BuzzerRegistry.Queue   = (ch, f, ms) => Guard(() => QueueCh(ch, f, ms));
        BuzzerRegistry.Stop    = ch          => Guard(() => StopCh(ch));
        BuzzerRegistry.Gain    = (ch, v)     => Guard(() => GainCh(ch, v));
        BuzzerRegistry.Wave    = (ch, wv)    => Guard(() => WaveCh(ch, wv));
    }

    /// <summary>Host exit: the run ends as <see cref="RunEnds"/> ends
    /// it, then the delegates go and the sink is closed.</summary>
    public static void Shutdown(bool drain)
    {
        RunEnds(drain);
        BuzzerRegistry.Sound = null; BuzzerRegistry.NoteOn = null;
        BuzzerRegistry.NoteOff = null; BuzzerRegistry.Queue = null;
        BuzzerRegistry.Stop = null; BuzzerRegistry.Gain = null;
        BuzzerRegistry.Wave = null;
        BuzzerRegistry.RunStarts = null; BuzzerRegistry.RunEnds = null;
        factory = null;
        DropSink();
    }

    /// <summary>A run begins: whatever an earlier run left sounding is
    /// silenced, and every channel is back at gain 1 and the square
    /// wave, with nothing held or queued.</summary>
    public static void RunStarts()
    {
        if (sink == null) return;
        try { ResetVoices(); }
        catch { /* sound never fails the program */ }
    }

    /// <summary>A run ends. Held notes stop, with their fade. When Main
    /// returned (<paramref name="drain"/>), every one-off sound and
    /// every queue plays to its end first, and this returns at that end,
    /// or <see cref="DrainSlackMs"/> past it at the latest. "Queue a
    /// tune, return from Main" is a complete program, the audio sibling
    /// of "draw a picture, return". With no sound device this returns at
    /// once. Then every channel is reset, as <see cref="RunStarts"/>
    /// leaves it.</summary>
    public static void RunEnds(bool drain)
    {
        if (sink == null) return;
        try
        {
            bool released = false;
            for (int ch = 1; ch <= ChannelCount; ch++)
                if (chans[ch].Mode == Mode.Held) { ReleaseHeld(chans[ch]); released = true; }
            if (released) Thread.Sleep((int)RampMs + 1);     // the fade plays out
            if (drain)
            {
                for (int i = 0; i < PoolSize; i++)
                    while (sink.IsPlaying(poolVoice[i]) && Ticker.Now < poolEndAt[i] + DrainSlackMs)
                        Thread.Sleep(5);
                for (int ch = 1; ch <= ChannelCount; ch++)
                {
                    Channel c = chans[ch];
                    if (c.Mode != Mode.Queue) continue;
                    while (sink.IsPlaying(c.Voice) && Ticker.Now < c.QueueEndAt + DrainSlackMs)
                        Thread.Sleep(5);
                }
            }
            ResetVoices();
        }
        catch { /* teardown must not fail the host */ }
    }

    /// <summary>Silence every voice and put every channel at its
    /// defaults. The voices themselves are kept.</summary>
    static void ResetVoices()
    {
        for (int i = 0; i < PoolSize; i++)
        {
            sink!.Stop(poolVoice[i]);
            poolSeq[i] = 0;
            poolEndAt[i] = 0;
        }
        for (int ch = 1; ch <= ChannelCount; ch++)
        {
            int voice = chans[ch].Voice;
            sink!.Stop(voice);
            sink.SetGain(voice, 1);
            chans[ch] = new Channel { Voice = voice };
        }
    }

    /// <summary>Silence and close the sink, if one is open.</summary>
    static void DropSink()
    {
        if (sink == null) return;
        try
        {
            ResetVoices();
            sink.Dispose();
        }
        catch { /* teardown must not fail the host */ }
        sink = null;
    }

    // ---- lifecycle -------------------------------------------------------

    static void Guard(Action play)
    {
        if (!Init()) return;                        // silence is a no-op, not an error
        try { play(); }
        catch { /* sound never fails the program */ }
    }

    static bool Init()
    {
        if (sink != null) return true;
        if (failed || factory == null) return false;
        try
        {
            IAudioSink s = factory();
            for (int i = 0; i < PoolSize; i++) poolVoice[i] = s.CreateVoice();
            for (int ch = 1; ch <= ChannelCount; ch++)
                chans[ch] = new Channel { Voice = s.CreateVoice() };
            sink = s;
            return true;
        }
        catch
        {
            failed = true;      // CI, a server, a container: permanent silent no-op
            return false;
        }
    }

    // ---- the five behaviours ----------------------------------------------

    static void PoolPlay(double freq, double ms)
    {
        CacheEntry e = Synth(freq, ms, 0);           // the pool speaks square only
        if (e.Pcm.Length == 0) return;
        int pick = -1; long oldest = long.MaxValue; int oldestI = 0;
        for (int i = 0; i < PoolSize; i++)
        {
            if (!sink!.IsPlaying(poolVoice[i])) { pick = i; break; }
            if (poolSeq[i] < oldest) { oldest = poolSeq[i]; oldestI = i; }
        }
        if (pick < 0) pick = oldestI;                // steal, silently
        sink!.Play(poolVoice[pick], e.Pcm, SampleRate, loop: false, gain: 1, pitch: 1);
        poolSeq[pick] = ++seq;
        poolEndAt[pick] = Ticker.Now + ms;
    }

    static void NoteOnCh(int ch, double freq)
    {
        Channel c = chans[ch];
        c.HeldFreq = freq;
        if (c.Mode == Mode.Held && c.HeldWave == c.WaveSet)
        {
            // Retune in place — no re-attack. What a keyboard glide or
            // pitch-bend wants.
            sink!.SetPitch(c.Voice, freq / c.HeldBufFreq);
            return;
        }
        // A timbre change or a queue on the channel: Play below replaces
        // whatever the voice held or queued.
        CacheEntry e = Synth(freq, LoopKey, c.WaveSet);
        c.QueueEndAt = 0;
        sink!.Play(c.Voice, e.Pcm, SampleRate, loop: true,
                   gain: c.GainSet, pitch: freq / e.BufFreq);
        c.Mode = Mode.Held;
        c.HeldBufFreq = e.BufFreq;
        c.HeldWave = c.WaveSet;
    }

    static void NoteOffCh(int ch)
    {
        Channel c = chans[ch];
        if (c.Mode == Mode.Held) ReleaseHeld(c);     // nothing held: no-op
    }

    static void QueueCh(int ch, double freq, double ms)
    {
        Channel c = chans[ch];
        CacheEntry e = Synth(freq, ms, c.WaveSet);
        if (e.Pcm.Length == 0) return;               // 0 ms: nothing queued, a held note goes on
        if (c.Mode == Mode.Held) ReleaseHeld(c);     // queueing releases a held note first
        // The gain is the voice's, so a SoundGain after this reaches
        // every note still waiting in the queue.
        if (c.Mode != Mode.Queue) sink!.SetGain(c.Voice, c.GainSet);
        // The sink reclaims finished entries and restarts a queue that
        // ran dry — the classic streaming bug lives behind the seam.
        sink!.Queue(c.Voice, e.Pcm, SampleRate);
        c.QueueEndAt = Math.Max(c.QueueEndAt, Ticker.Now) + ms;
        c.Mode = Mode.Queue;
    }

    static void StopCh(int ch)
    {
        Channel c = chans[ch];
        switch (c.Mode)
        {
            case Mode.Held:
                ReleaseHeld(c);
                break;
            case Mode.Queue:
                RampGainDown(c);
                Flush(c);
                sink!.SetGain(c.Voice, c.GainSet);
                break;
        }
    }

    static void GainCh(int ch, double vol)
    {
        Channel c = chans[ch];
        c.GainSet = vol;
        sink!.SetGain(c.Voice, vol);
    }

    /// <summary>SOUNDWAVE: sticky per channel, like gain. A held note
    /// re-voices in place at its current frequency — the timbre changes
    /// mid-note, which is what a live instrument wants.</summary>
    static void WaveCh(int ch, int wave)
    {
        Channel c = chans[ch];
        if (c.WaveSet == wave) return;
        c.WaveSet = wave;
        if (c.Mode == Mode.Held) NoteOnCh(ch, c.HeldFreq);
    }

    // ---- channel plumbing --------------------------------------------------

    /// <summary>SoundStop on a queue: step the gain down over ~5 ms on
    /// the calling thread, so the cut does not click. Engine-side on
    /// purpose: every platform stops identically.</summary>
    static void RampGainDown(Channel c)
    {
        if (!sink!.IsPlaying(c.Voice)) return;
        double t0 = Ticker.Now;
        while (true)
        {
            double k = (Ticker.Now - t0) / RampMs;
            if (k >= 1) break;
            sink.SetGain(c.Voice, c.GainSet * (1 - k));
            Thread.SpinWait(200);
        }
    }

    /// <summary>Release a held note without waiting: the voice plays a
    /// ~5 ms fade of the same note in place of the loop, and the word
    /// that released it returns at once. Every platform fades the same,
    /// because the fade is PCM like any other.</summary>
    static void ReleaseHeld(Channel c)
    {
        CacheEntry fade = Synth(c.HeldFreq, TailKey, c.HeldWave);
        sink!.Play(c.Voice, fade.Pcm, SampleRate, loop: false, gain: c.GainSet, pitch: 1);
        c.Mode = Mode.Idle;
    }

    static void Flush(Channel c)
    {
        sink!.Stop(c.Voice);
        c.QueueEndAt = 0;
        c.Mode = Mode.Idle;
    }

    // ---- synthesis ---------------------------------------------------------
    // 16-bit mono waves at 0.2 of full scale: square (wave 0, the
    // default and the only voice the anonymous pool speaks), triangle
    // (1), and sine (2). Below ~60 Hz a square is perceptually a click
    // train — its edges are all a small speaker can voice — which is
    // what SOUNDWAVE exists to escape. Pure math over the cache;
    // nothing below here touches a voice.

    /// <summary>One sample of the waveform at phase frac in [0, 1).
    /// The gentler waves get more peak — perceptual compensation: at
    /// equal peak a triangle reads much quieter than a square and a
    /// sine quieter still, low sines doubly so, living where the ear
    /// is least sensitive. The factors keep any sane pair of channels
    /// inside full scale.</summary>
    static double Sample(double frac, int wave) => wave switch
    {
        1 => 1.5 * Amplitude * (1 - 4 * Math.Abs(frac - 0.5)),  // triangle
        2 => 1.9 * Amplitude * Math.Sin(frac * 2 * Math.PI),    // sine
        _ => frac < 0.5 ? Amplitude : -Amplitude,               // square
    };

    static CacheEntry Synth(double freq, double ms, int wave)
    {
        (double, double, int) key = (freq, ms, wave);
        if (cache.TryGetValue(key, out LinkedListNode<CacheEntry>? node))
        {
            lru.Remove(node);
            lru.AddFirst(node);
            return node.Value;
        }
        CacheEntry e = ms == LoopKey ? SynthLoop(freq, wave)
                     : ms == TailKey ? SynthFade(freq, wave)
                     : SynthFixed(freq, ms, wave);
        e.Key = key;
        cache[key] = lru.AddFirst(e);
        cacheSamples += e.Pcm.Length;
        // Bounded by count and by samples, so a few long notes cannot
        // hold memory the way 256 of them would. The newest stays.
        while (cache.Count > 1 && (cache.Count > CacheCap || cacheSamples > CacheSampleCap))
        {
            CacheEntry old = lru.Last!.Value;
            cache.Remove(old.Key);                  // PCM only — no live object dies here
            cacheSamples -= old.Pcm.Length;
            lru.RemoveLast();
        }
        return e;
    }

    /// <summary>A fixed-duration note (or, at freq 0, a rest) with the
    /// ~5 ms linear attack and release baked in — without the ramps every
    /// note edge clicks; with them, queued melodies articulate.</summary>
    static CacheEntry SynthFixed(double freq, double ms, int wave)
    {
        int n = (int)Math.Round(SampleRate * ms / 1000.0);
        if (n < 0) n = 0;                           // absurd durations: silence, not a crash
        var pcm = new short[n];
        if (freq > 0)
        {
            int ramp = Math.Min(n / 2, (int)(SampleRate * RampMs / 1000.0));
            double step = freq / SampleRate, phase = 0;
            for (int i = 0; i < n; i++)
            {
                double v = Sample(phase - Math.Floor(phase), wave);
                if (ramp > 0)
                {
                    if (i < ramp) v *= i / (double)ramp;
                    int tail = n - 1 - i;
                    if (tail < ramp) v *= tail / (double)ramp;
                }
                pcm[i] = (short)v;
                phase += step;
            }
        }
        return new CacheEntry { Pcm = pcm, BufFreq = freq };
    }

    /// <summary>A held note's release: ~5 ms of the same wave, from full
    /// level down to silence.</summary>
    static CacheEntry SynthFade(double freq, int wave)
    {
        int n = (int)(SampleRate * RampMs / 1000.0);
        var pcm = new short[n];
        double step = freq / SampleRate, phase = 0;
        for (int i = 0; i < n; i++)
        {
            pcm[i] = (short)(Sample(phase - Math.Floor(phase), wave) * (1 - i / (double)n));
            phase += step;
        }
        return new CacheEntry { Pcm = pcm, BufFreq = freq };
    }

    /// <summary>A held note's loop: an integer number of complete cycles
    /// spanning at least ~50 ms, so the loop seam is phase-continuous — a
    /// fractional period at the seam buzzes. Rounding n to whole samples
    /// shifts the pitch by well under a cent; BufFreq reports the
    /// effective value so retunes pitch against the truth.</summary>
    static CacheEntry SynthLoop(double freq, int wave)
    {
        int periods = Math.Max(1, (int)Math.Ceiling(MinLoopMs / 1000.0 * freq));
        int n = Math.Max(2, (int)Math.Round(periods * SampleRate / freq));
        var pcm = new short[n];
        for (int i = 0; i < n; i++)
        {
            double cyc = i * (double)periods / n;   // exactly `periods` cycles over n samples
            pcm[i] = (short)Sample(cyc - Math.Floor(cyc), wave);
        }
        return new CacheEntry { Pcm = pcm, BufFreq = periods * (double)SampleRate / n };
    }
}
