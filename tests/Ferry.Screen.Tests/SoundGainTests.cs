using Ferry.Screen.Protocol;
using Ferry.Screen.Sound;
using Ferry.Screen.Viewer;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Screen.Tests;

/// <summary>The viewer's sound level: a pure sample multiply with a soft limiter above 100 %, applied in
/// <see cref="ScreenAudio.Read"/> after the jitter buffer.</summary>
public class SoundGainTests
{
    private const int Frame = AudioFormat.FrameSamples * AudioFormat.Channels;

    private static short[] Random(int seed)
    {
        var rng = new System.Random(seed);
        var buf = new short[Frame];
        for (var i = 0; i < buf.Length; i++) buf[i] = (short)rng.Next(short.MinValue, short.MaxValue + 1);
        buf[0] = short.MinValue;
        buf[1] = short.MaxValue;
        return buf;
    }

    [Fact]
    public void Clamp_keeps_0_to_200()
    {
        Assert.Equal(0, SoundGain.Clamp(-5));
        Assert.Equal(150, SoundGain.Clamp(150));
        Assert.Equal(200, SoundGain.Clamp(999));
        Assert.Equal((0, 200, 100), (SoundGain.Min, SoundGain.Max, SoundGain.Default));
    }

    [Fact]
    public void Hundred_is_bit_exact()
    {
        var buf = Random(1);
        var before = buf.ToArray();
        SoundGain.Apply(buf, 100, 100);
        Assert.Equal(before, buf);
    }

    [Fact]
    public void Fifty_halves()
    {
        var buf = Random(2);
        var before = buf.ToArray();
        SoundGain.Apply(buf, 50, 50);
        for (var i = 0; i < buf.Length; i++) Assert.InRange(buf[i], Math.Round(before[i] * 0.5) - 1, Math.Round(before[i] * 0.5) + 1);
    }

    [Fact]
    public void Zero_is_silence()
    {
        var buf = Random(3);
        SoundGain.Apply(buf, 0, 0);
        Assert.All(buf, s => Assert.Equal(0, s));
    }

    [Fact]
    public void Two_hundred_doubles_below_the_knee()
    {
        var limit = (int)(0.4 * short.MaxValue);
        var buf = new short[Frame];
        for (var i = 0; i < buf.Length; i++) buf[i] = (short)(i * 7 % (2 * limit) - limit);
        var before = buf.ToArray();
        SoundGain.Apply(buf, 200, 200);
        for (var i = 0; i < buf.Length; i++) Assert.InRange(buf[i], 2 * before[i] - 1, 2 * before[i] + 1);
    }

    [Fact]
    public void Two_hundred_full_scale_stays_in_range_and_monotonic()
    {
        var input = Enumerable.Range(0, Frame).Select(i => (short)(short.MinValue + (long)i * ushort.MaxValue / (Frame - 1))).ToArray();
        var buf = input.ToArray();
        SoundGain.Apply(buf, 200, 200);
        for (var i = 1; i < buf.Length; i++) Assert.True(buf[i] >= buf[i - 1], $"not monotonic at {i}: {buf[i - 1]} -> {buf[i]}");
        for (var i = 0; i < buf.Length; i++) Assert.Equal(Math.Sign(input[i]), Math.Sign(buf[i]));
        Assert.True(buf[^1] > 0.95 * short.MaxValue, $"full scale out {buf[^1]}");
    }

    [Fact]
    public void Ramp_has_no_step_at_the_buffer_start()
    {
        var buf = Enumerable.Repeat((short)10000, Frame).ToArray();
        SoundGain.Apply(buf, 100, 200);
        var step = 10000.0 / AudioFormat.FrameSamples; // one frame's share of the 100 → 200 ramp
        Assert.InRange(buf[0], 10000 - 1, 10000 + step + 1);
        Assert.InRange(buf[^1], 20000 - 1, 20000 + 1);
        for (var i = 0; i < buf.Length; i += 2) Assert.Equal(buf[i], buf[i + 1]); // both channels of a frame, same gain
    }

    // ScreenAudio: the level is applied after the jitter buffer. Two instances on one clock, fed the same packets.

    private sealed class Pair
    {
        public FakeTimeProvider Clock { get; } = new();
        public ScreenAudio Reference { get; }
        public ScreenAudio Leveled { get; }
        private readonly OpusFrameEncoder _encoder = new();
        private long _pts;

        public Pair(int level = 100, bool levelBeforeState = false)
        {
            Reference = new ScreenAudio(Clock);
            Leveled = new ScreenAudio(Clock);
            if (levelBeforeState) Leveled.LevelPercent = level;
            Reference.OnState(new AudioState(true));
            Leveled.OnState(new AudioState(true));
            if (!levelBeforeState) Leveled.LevelPercent = level;
        }

        /// <summary>One 20 ms packet arrives, the clock moves 20 ms, both are read once.</summary>
        public (short[] Reference, short[] Leveled) Step()
        {
            _pts += AudioFormat.FrameMs;
            var packet = new byte[AudioFormat.MaxPacket];
            var n = _encoder.Encode(Tone(), packet);
            var audio = new Audio(_pts, packet.AsMemory(0, n).ToArray());
            Reference.OnVideoArrived(_pts, Reference.Now);
            Leveled.OnVideoArrived(_pts, Leveled.Now);
            Reference.OnAudio(audio, Reference.Now);
            Leveled.OnAudio(audio, Leveled.Now);
            Reference.OnVideoShown(_pts, Reference.Now);
            Leveled.OnVideoShown(_pts, Leveled.Now);
            Clock.Advance(TimeSpan.FromMilliseconds(AudioFormat.FrameMs));
            var a = new short[Frame];
            var b = new short[Frame];
            Reference.Read(a);
            Leveled.Read(b);
            return (a, b);
        }

        private static short[] Tone()
        {
            var pcm = new short[Frame];
            for (var i = 0; i < AudioFormat.FrameSamples; i++)
                pcm[2 * i] = pcm[2 * i + 1] = (short)(8000 * Math.Sin(2 * Math.PI * 1000 * i / AudioFormat.SampleRate));
            return pcm;
        }
    }

    [Fact]
    public void ScreenAudio_at_100_matches_a_reference_exactly()
    {
        var pair = new Pair(100);
        var heard = false;
        for (var i = 0; i < 30; i++)
        {
            var (a, b) = pair.Step();
            Assert.Equal(a, b);
            heard |= a.Any(s => s != 0);
        }
        Assert.True(heard, "the reference played sound");
    }

    [Fact]
    public void ScreenAudio_at_50_halves_the_reference()
    {
        var pair = new Pair(50);
        var heard = false;
        for (var i = 0; i < 30; i++)
        {
            var (a, b) = pair.Step();
            if (i == 0) continue; // the first read ramps 100 → 50
            for (var j = 0; j < a.Length; j++) Assert.InRange(b[j], Math.Round(a[j] * 0.5) - 1, Math.Round(a[j] * 0.5) + 1);
            heard |= a.Any(s => s != 0);
        }
        Assert.True(heard, "the reference played sound");
    }

    [Fact]
    public void Level_set_before_sound_starts_applies_to_the_first_samples()
    {
        var pair = new Pair(50, levelBeforeState: true);
        var first = true;
        for (var i = 0; i < 30; i++)
        {
            var (a, b) = pair.Step();
            if (!a.Any(s => s != 0)) continue;
            for (var j = 0; j < a.Length; j++) Assert.InRange(b[j], Math.Round(a[j] * 0.5) - 1, Math.Round(a[j] * 0.5) + 1);
            first = false;
        }
        Assert.False(first, "the reference played sound");
    }

    [Fact]
    public void Level_changes_never_touch_sync()
    {
        var pair = new Pair(100);
        int[] levels = [200, 0, 150, 100, 50];
        for (var i = 0; i < 30; i++)
        {
            pair.Leveled.LevelPercent = levels[i % levels.Length];
            if (i == 15) { pair.Reference.Reset(); pair.Leveled.Reset(); }
            pair.Step();
            Assert.Equal(pair.Reference.OffsetMs, pair.Leveled.OffsetMs);
            Assert.Equal(pair.Reference.QueuedMs, pair.Leveled.QueuedMs);
            Assert.Equal(pair.Reference.Late, pair.Leveled.Late);
        }
    }
}
