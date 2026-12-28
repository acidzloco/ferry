using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.App.Views;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using Ferry.Screen.Sound;
using Ferry.Screen.Viewer;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.App.Tests;

/// <summary>Plays like a device: pulls 20 ms at a time; while muted, what reaches the speaker is silence.</summary>
public sealed class FakeAudioOutput : IAudioOutput
{
    private Func<Memory<short>, int>? _read;
    public bool NoDevice { get; init; }
    /// <summary>Start throws this (any failure other than "no device").</summary>
    public Exception? StartError { get; init; }
    public event Action<string>? Failed;
    public void RaiseFailed(string reason) => Failed?.Invoke(reason);
    public bool Muted { get; set; }
    public int LatencyMs => 0;
    public int Reads, Starts;
    public volatile bool Disposed;

    public void Start(Func<Memory<short>, int> read)
    {
        if (NoDevice) throw new AudioUnavailableException("no output device");
        if (StartError != null) throw StartError;
        Starts++;
        _read = read;
    }

    public short[] Pull()
    {
        var buffer = new short[AudioFormat.FrameSamples * AudioFormat.Channels];
        _read!(buffer);
        Reads++;
        if (Muted) Array.Clear(buffer);
        return buffer;
    }

    public void Dispose() => Disposed = true;
}

/// <summary>A decoder whose pictures come out <paramref name="lagMs"/> late (each output is the picture from that long ago).</summary>
public sealed class LaggingDecoder(int lagMs) : IScreenDecoder
{
    public DecodedFrame? Decode(EncodedFrame frame) => new(frame.PtsMs - lagMs, 4, 2, new byte[4 * 2 * 4]);
    public void Dispose() { }
}

/// <summary>The viewer's sound: mute, the readout, no device, cleanup. Synthetic tone and frames on a fake clock.</summary>
public class ScreenViewerSoundTests
{
    private sealed class Rig
    {
        public FakeTimeProvider Clock { get; } = new();
        public FakeConnection Connection { get; } = new();
        public FakeAudioOutput Output { get; }
        public List<bool> SavedMuted { get; } = [];
        public List<int> SavedVolume { get; } = [];
        public RecordingLog Log { get; } = new();
        public int Shown;
        public ScreenViewerViewModel Vm { get; }
        private readonly OpusFrameEncoder _encoder = new();
        private readonly SemaphoreSlim _shown = new(0);
        private long _pts;

        public Rig(bool muted = false, bool noDevice = false, IUiDispatcher? ui = null, int decoderLagMs = 0, Exception? startError = null,
            int volume = 100)
        {
            Output = new FakeAudioOutput { NoDevice = noDevice, StartError = startError };
            Vm = new ScreenViewerViewModel(new ScreenViewerTarget("Rig 4090", "10.0.0.5", 2122, null, "ali", "rahsia123", muted, volume),
                _ => Connection, () => decoderLagMs == 0 ? new FakeDecoder() : new LaggingDecoder(decoderLagMs), new FakeDialogs(), ui ?? new ImmediateDispatcher(), _ => { }, Clock,
                SavedMuted.Add, () => Output, Log, saveVolume: v => { lock (SavedVolume) SavedVolume.Add(v); });
            Vm.FrameReady += _ => { Interlocked.Increment(ref Shown); _shown.Release(); };
        }

        /// <summary>20 ms of time: one picture (shown before going on) and one packet of a 1 kHz tone, same pts.</summary>
        public async Task StepAsync(bool sound = true, double clockMs = 20)
        {
            Clock.Advance(TimeSpan.FromMilliseconds(clockMs));
            _pts += 20;
            var before = Volatile.Read(ref Shown);
            await Connection.Frames.Writer.WriteAsync(new EncodedFrame(_pts, _pts == 20, new byte[10]));
            if (!sound)
            {
                // Woken by the picture itself: a polling delay is ~16 ms on Windows, minutes over thousands of steps.
                while (Volatile.Read(ref Shown) <= before)
                    if (!await _shown.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)) throw new TimeoutException();
                return;
            }
            await UntilAsync(() => Volatile.Read(ref Shown) > before);
            var packet = new byte[AudioFormat.MaxPacket];
            var n = _encoder.Encode(Tone(), packet);
            Connection.RaiseAudio(new Audio(_pts, packet.AsMemory(0, n).ToArray()));
        }

        private static short[] Tone()
        {
            var pcm = new short[AudioFormat.FrameSamples * AudioFormat.Channels];
            for (var i = 0; i < AudioFormat.FrameSamples; i++)
                pcm[2 * i] = pcm[2 * i + 1] = (short)(8000 * Math.Sin(2 * Math.PI * 1000 * i / AudioFormat.SampleRate));
            return pcm;
        }
    }

    private static async Task UntilAsync(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!done())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException();
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Mute_silences_output_but_keeps_reading()
    {
        var rig = new Rig();
        await rig.Vm.StartAsync();
        rig.Connection.RaiseAudioState(new AudioState(true));
        Assert.Equal(1, rig.Output.Starts);
        for (var i = 0; i < 20; i++) await rig.StepAsync();
        Assert.Contains(rig.Output.Pull(), s => s != 0); // sound plays

        rig.Vm.ToggleMuteCommand.Execute(null);
        Assert.True(rig.Vm.IsMuted);
        var reads = rig.Output.Reads;
        for (var i = 0; i < 5; i++) { await rig.StepAsync(); Assert.All(rig.Output.Pull(), s => Assert.Equal(0, s)); }
        Assert.Equal(reads + 5, rig.Output.Reads); // still pulled: the stream keeps its pace

        rig.Vm.ToggleMuteCommand.Execute(null);
        Assert.False(rig.Vm.IsMuted);
        await rig.StepAsync();
        Assert.Contains(rig.Output.Pull(), s => s != 0);
        await rig.Vm.DisposeAsync();
    }

    private static async Task<int> PeakAsync(Rig rig, int steps = 20)
    {
        var peak = 0;
        for (var i = 0; i < steps; i++)
        {
            await rig.StepAsync();
            peak = Math.Max(peak, rig.Output.Pull().Max(s => Math.Abs((int)s)));
        }
        return peak;
    }

    private static int[] Saved(Rig rig) { lock (rig.SavedVolume) return [.. rig.SavedVolume]; }

    [Fact]
    public async Task Level_from_the_site_reaches_the_sound()
    {
        var full = new Rig();
        var half = new Rig(volume: 50);
        foreach (var r in new[] { full, half }) { await r.Vm.StartAsync(); r.Connection.RaiseAudioState(new AudioState(true)); }
        Assert.Equal(50, half.Vm.SoundLevel);
        var a = await PeakAsync(full);
        var b = await PeakAsync(half);
        Assert.True(a > 1000, $"full rig played ({a})");
        Assert.InRange(b, a * 0.45, a * 0.55);
        await full.Vm.DisposeAsync();
        await half.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Level_is_saved_once_after_the_debounce()
    {
        var rig = new Rig();
        await rig.Vm.StartAsync();
        rig.Vm.SoundLevel = 120;
        rig.Clock.Advance(TimeSpan.FromMilliseconds(100));
        rig.Vm.SoundLevel = 150;
        rig.Clock.Advance(TimeSpan.FromMilliseconds(100));
        rig.Vm.SoundLevel = 180;
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Empty(Saved(rig)); // a drag doesn't write the sites file every step
        rig.Clock.Advance(TimeSpan.FromMilliseconds(ScreenViewerViewModel.SaveVolumeDebounceMs));
        await UntilAsync(() => Saved(rig).Length > 0);
        Assert.Equal([180], Saved(rig));
        await rig.Vm.DisposeAsync();
        Assert.Equal([180], Saved(rig)); // nothing pending: closing saves nothing more
    }

    [Fact]
    public async Task Closing_inside_the_debounce_saves_once()
    {
        var rig = new Rig();
        await rig.Vm.StartAsync();
        rig.Vm.SoundLevel = 150;
        rig.Clock.Advance(TimeSpan.FromMilliseconds(300));
        await rig.Vm.DisposeAsync();
        Assert.Equal([150], Saved(rig));
        rig.Clock.Advance(TimeSpan.FromMilliseconds(2000));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal([150], Saved(rig)); // the cancelled timer doesn't save it again
    }

    [Fact]
    public async Task Unchanged_level_is_not_saved_on_close()
    {
        var rig = new Rig(volume: 130);
        await rig.Vm.StartAsync();
        await rig.Vm.DisposeAsync();
        Assert.Empty(Saved(rig));
    }

    [Fact]
    public async Task Level_and_mute_stay_independent()
    {
        var full = new Rig();
        var rig = new Rig();
        foreach (var r in new[] { full, rig }) { await r.Vm.StartAsync(); r.Connection.RaiseAudioState(new AudioState(true)); }
        var reference = await PeakAsync(full);
        rig.Vm.ToggleMuteCommand.Execute(null);
        rig.Vm.SoundLevel = 150;
        Assert.Equal(0, await PeakAsync(rig, 5)); // muted stays silent at any level
        Assert.Equal([true], rig.SavedMuted);
        rig.Vm.ToggleMuteCommand.Execute(null);
        Assert.True(await PeakAsync(rig) > reference, "unmuted plays at the new, louder level");
        Assert.Equal([true, false], rig.SavedMuted);
        Assert.Equal(150, rig.Vm.SoundLevel);
        await full.Vm.DisposeAsync();
        await rig.Vm.DisposeAsync();
    }

    [Fact]
    public void Level_text_and_reset()
    {
        var rig = new Rig(volume: 150);
        Assert.Equal("Sound level 150 %", rig.Vm.SoundLevelText);
        rig.Vm.ResetSoundLevelCommand.Execute(null);
        Assert.Equal(100, rig.Vm.SoundLevel);
        Assert.Equal("Sound level 100 %", rig.Vm.SoundLevelText);
        rig.Vm.SoundLevel = 999;
        Assert.Equal(200, rig.Vm.SoundLevel); // clamped
    }

    [Fact]
    public async Task Mute_is_remembered_per_site()
    {
        var rig = new Rig();
        Assert.False(rig.Vm.IsMuted); // a new site starts unmuted
        rig.Vm.ToggleMuteCommand.Execute(null);
        Assert.Equal([true], rig.SavedMuted);

        var muted = new Rig(muted: true);
        Assert.True(muted.Vm.IsMuted);
        await muted.Vm.StartAsync();
        muted.Connection.RaiseAudioState(new AudioState(true));
        Assert.True(muted.Output.Muted); // the output starts muted
        muted.Vm.ToggleMuteCommand.Execute(null);
        Assert.Equal([false], muted.SavedMuted);
        Assert.False(muted.Output.Muted);
        await rig.Vm.DisposeAsync();
        await muted.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Sound_readout_shows_offset_while_playing()
    {
        var rig = new Rig();
        await rig.Vm.StartAsync();
        for (var i = 0; i < 55; i++) await rig.StepAsync(); // over a second, no sound yet
        Assert.False(rig.Vm.HasSound);
        Assert.Equal("", rig.Vm.SoundText);
        Assert.DoesNotContain("sound", rig.Vm.StatusText);

        rig.Connection.RaiseAudioState(new AudioState(true));
        Assert.True(rig.Vm.HasSound);
        for (var i = 0; i < 55; i++) await rig.StepAsync();
        Assert.Equal("sound 60 ms behind", rig.Vm.SoundText);
        Assert.Contains("sound 60 ms behind", rig.Vm.StatusText);

        rig.Connection.RaiseAudioState(new AudioState(false)); // host turned sound off
        Assert.False(rig.Vm.HasSound);
        for (var i = 0; i < 55; i++) await rig.StepAsync();
        Assert.DoesNotContain("sound", rig.Vm.StatusText);
        await rig.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Readout_says_ahead_when_the_picture_is_later_than_the_cap()
    {
        var rig = new Rig(decoderLagMs: 500); // the picture on screen is 500 ms old: more than the 400 ms sound may wait
        await rig.Vm.StartAsync();
        rig.Connection.RaiseAudioState(new AudioState(true));
        for (var i = 0; i < 110; i++) await rig.StepAsync();
        Assert.Equal("sound 100 ms ahead", rig.Vm.SoundText); // waits the full 400 ms, still 100 ms before its picture
        var line = Assert.Single(rig.Log.Lines); // once per episode, not every second
        Assert.Equal("Remote screen: the picture is more than 400 ms late; sound runs 100 ms ahead of it", line);
        await rig.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Readout_says_when_no_sound_is_coming_in()
    {
        var rig = new Rig();
        await rig.Vm.StartAsync();
        rig.Connection.RaiseAudioState(new AudioState(true));
        for (var i = 0; i < 60; i++) await rig.StepAsync();
        Assert.Matches("^sound \\d+ ms behind$", rig.Vm.SoundText);
        for (var i = 0; i < 110; i++) await rig.StepAsync(sound: false); // pictures still come, sound packets don't
        Assert.Equal("no sound coming in", rig.Vm.SoundText);
        for (var i = 0; i < 60; i++) await rig.StepAsync();
        Assert.Matches("^sound \\d+ ms behind$", rig.Vm.SoundText);
        await rig.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Lag_readout_stays_truthful_when_the_two_clocks_drift_apart()
    {
        // The host's clock runs 1000 ppm slow: 5 minutes of this is the drift of ~100 ppm over most of an hour.
        var rig = new Rig();
        await rig.Vm.StartAsync();
        for (var i = 0; i < 15_000; i++) await rig.StepAsync(sound: false, clockMs: 20.02);
        var lag = int.Parse(System.Text.RegularExpressions.Regex.Match(rig.Vm.StatusText, @"lag (\d+) ms").Groups[1].Value);
        Assert.InRange(lag, 0, 50); // the link isn't slower, the clocks just drifted 300 ms apart
        await rig.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Normal_playback_logs_nothing()
    {
        var rig = new Rig();
        await rig.Vm.StartAsync();
        rig.Connection.RaiseAudioState(new AudioState(true));
        for (var i = 0; i < 110; i++) await rig.StepAsync();
        Assert.Empty(rig.Log.Lines);
        await rig.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Picture_back_after_a_pause_drops_the_queued_sound()
    {
        var rig = new Rig();
        await rig.Vm.StartAsync();
        rig.Connection.RaiseAudioState(new AudioState(true));
        for (var i = 0; i < 20; i++) await rig.StepAsync();
        rig.Connection.Pause(true);
        rig.Connection.Pause(false); // host unlocked: the timing is measured again from the next picture
        Assert.All(rig.Output.Pull(), s => Assert.Equal(0, s));
        await rig.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Viewer_without_a_sound_device_still_streams()
    {
        var rig = new Rig(noDevice: true);
        await rig.Vm.StartAsync();
        rig.Connection.RaiseAudioState(new AudioState(true));
        for (var i = 0; i < 55; i++) await rig.StepAsync(); // pictures keep coming
        Assert.Equal(ViewerState.Streaming, rig.Vm.State);
        Assert.False(rig.Vm.HasSound);
        Assert.Equal("no sound device", rig.Vm.SoundText);
        Assert.Contains("no sound device", rig.Vm.StatusText);
        await rig.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Any_sound_start_failure_keeps_the_picture()
    {
        var rig = new Rig(startError: new UnauthorizedAccessException("E_ACCESSDENIED"));
        await rig.Vm.StartAsync();
        rig.Connection.RaiseAudioState(new AudioState(true));
        for (var i = 0; i < 55; i++) await rig.StepAsync();
        Assert.Equal(ViewerState.Streaming, rig.Vm.State);
        Assert.False(rig.Vm.HasSound);
        Assert.Equal("sound unavailable", rig.Vm.SoundText);
        Assert.Single(rig.Log.Lines, l => l.Contains("sound unavailable"));
        await rig.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Sound_device_lost_mid_session_says_so_and_keeps_the_picture()
    {
        var rig = new Rig();
        await rig.Vm.StartAsync();
        rig.Connection.RaiseAudioState(new AudioState(true));
        for (var i = 0; i < 5; i++) await rig.StepAsync();
        Assert.True(rig.Vm.HasSound);
        rig.Output.RaiseFailed("device removed");
        rig.Output.RaiseFailed("device removed");
        for (var i = 0; i < 55; i++) await rig.StepAsync();
        Assert.Equal(ViewerState.Streaming, rig.Vm.State);
        Assert.False(rig.Vm.HasSound);
        Assert.Equal("sound stopped", rig.Vm.SoundText);
        Assert.Contains("sound stopped", rig.Vm.StatusText);
        Assert.Single(rig.Log.Lines, l => l.Contains("sound stopped"));
        for (var i = 0; i < 500 && !rig.Output.Disposed; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(rig.Output.Disposed);
        await rig.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Closing_the_viewer_disposes_the_output()
    {
        var rig = new Rig();
        await rig.Vm.StartAsync();
        rig.Connection.RaiseAudioState(new AudioState(true));
        await rig.StepAsync();
        await rig.Vm.DisposeAsync();
        Assert.True(rig.Output.Disposed);
        rig.Connection.RaiseAudio(new Audio(9999, new byte[] { 0xFC, 0xFF, 0xFE })); // a late packet after closing is ignored
        await rig.Vm.DisposeAsync(); // twice is fine
    }

    [AvaloniaFact]
    public async Task Mute_button_shows_only_while_the_host_sends_sound()
    {
        var rig = new Rig(ui: new AvaloniaUiDispatcher());
        await rig.Vm.StartAsync();
        var window = new ScreenViewerWindow { DataContext = rig.Vm, Width = 480, Height = 320 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.MuteButton.IsEffectivelyVisible);
        rig.Connection.RaiseAudioState(new AudioState(true));
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.MuteButton.IsEffectivelyVisible);
        Assert.Equal("Mute sound", Avalonia.Controls.ToolTip.GetTip(window.MuteButton));
        window.MuteButton.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Unmute sound", Avalonia.Controls.ToolTip.GetTip(window.MuteButton));
        var bar = window.StatusLine.Parent!;
        var muteLeft = window.MuteButton.TranslatePoint(new Point(0, 0), (Visual)bar)!.Value.X;
        var refreshLeft = window.RefreshButton.TranslatePoint(new Point(0, 0), (Visual)bar)!.Value.X;
        Assert.True(muteLeft < refreshLeft, "mute sits left of Refresh");
        Assert.True(window.StatusLine.Bounds.Right <= muteLeft + 0.5, "status text runs under the mute button");
        window.Close();
        await UntilAsync(() => rig.Output.Disposed);
    }

    [AvaloniaFact]
    public async Task Sound_level_slider_shows_with_sound_and_sits_right_of_mute()
    {
        var rig = new Rig(ui: new AvaloniaUiDispatcher());
        await rig.Vm.StartAsync();
        var window = new ScreenViewerWindow { DataContext = rig.Vm, Width = 480, Height = 320 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.SoundLevelSlider.IsEffectivelyVisible);
        rig.Connection.RaiseAudioState(new AudioState(true));
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.SoundLevelSlider.IsEffectivelyVisible);
        var bar = (Visual)window.StatusLine.Parent!;
        var muteRight = window.MuteButton.TranslatePoint(new Point(window.MuteButton.Bounds.Width, 0), bar)!.Value.X;
        var sliderLeft = window.SoundLevelSlider.TranslatePoint(new Point(0, 0), bar)!.Value.X;
        var refreshLeft = window.RefreshButton.TranslatePoint(new Point(0, 0), bar)!.Value.X;
        Assert.True(sliderLeft >= muteRight && sliderLeft < refreshLeft, "slider sits between Mute and Refresh");
        Assert.Equal((0, 200), (window.SoundLevelSlider.Minimum, window.SoundLevelSlider.Maximum));
        window.SoundLevelSlider.Value = 150;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(150, rig.Vm.SoundLevel);
        Assert.Equal("Sound level 150 %", Avalonia.Controls.ToolTip.GetTip(window.SoundLevelSlider));
        Assert.True(window.StatusLine.Bounds.Right <= window.MuteButton.TranslatePoint(new Point(0, 0), bar)!.Value.X + 0.5);
        window.Close();
        await UntilAsync(() => rig.Output.Disposed);
    }

    [AvaloniaFact]
    public async Task Double_click_resets_the_level_to_100()
    {
        var rig = new Rig(ui: new AvaloniaUiDispatcher(), volume: 150);
        await rig.Vm.StartAsync();
        var window = new ScreenViewerWindow { DataContext = rig.Vm, Width = 480, Height = 320 };
        window.Show();
        rig.Connection.RaiseAudioState(new AudioState(true));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(150, window.SoundLevelSlider.Value);
        window.SoundLevelSlider.RaiseEvent(new Avalonia.Input.TappedEventArgs(Avalonia.Input.InputElement.DoubleTappedEvent, null!));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(100, rig.Vm.SoundLevel);
        window.Close();
        await UntilAsync(() => rig.Output.Disposed);
    }
}
