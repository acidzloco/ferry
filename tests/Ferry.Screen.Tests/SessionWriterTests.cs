using Ferry.Screen.Host;
using Ferry.Screen.Protocol;

namespace Ferry.Screen.Tests;

public class SessionWriterTests
{
    /// <summary>Records everything written; the first write waits until <see cref="Release"/>.</summary>
    private sealed class GatedStream : MemoryStream
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _writes;
        public void Release() => _gate.TrySetResult();
        /// <summary>Completes once the first write has started (and is held).</summary>
        public Task Entered => _entered.Task;

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            if (Interlocked.Increment(ref _writes) == 1) { _entered.TrySetResult(); await _gate.Task; }
            lock (this) base.Write(buffer.Span);
        }

        public override Task FlushAsync(CancellationToken ct) => Task.CompletedTask;

        public async Task<List<ScreenMessage>> Messages()
        {
            var copy = new MemoryStream(ToArray());
            var list = new List<ScreenMessage>();
            while (copy.Position < copy.Length) list.Add(await ScreenCodec.ReadAsync(copy, CancellationToken.None));
            return list;
        }
    }

    private static Frame Big(long pts) => new(pts, true, new byte[300_000]);

    [Fact]
    public async Task Dispose_with_a_stuck_write_closes_the_connection_instead_of_hanging()
    {
        var stream = new GatedStream(); // like a full TCP send buffer to a viewer that's gone
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var aborted = false;
        var w = new SessionWriter(stream, abort: () => { aborted = true; stream.Release(); }, time: time);
        _ = w.SendAsync(Big(0));
        await stream.Entered.WaitAsync(Wait);
        var dispose = w.DisposeAsync().AsTask();
        await Task.Delay(50);
        Assert.False(dispose.IsCompleted);
        time.Advance(SessionWriter.DisposeTimeout);
        await dispose.WaitAsync(Wait);
        Assert.True(aborted);
    }
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Audio_queued_behind_a_big_frame_goes_out_before_the_next_frame()
    {
        var stream = new GatedStream();
        await using var w = new SessionWriter(stream);
        var a = w.SendAsync(Big(1));            // being written, stuck
        await stream.Entered.WaitAsync(Wait);
        var b = w.SendAsync(new Frame(2, false, new byte[10])); // waiting in the video lane
        w.QueueAudio(new Audio(5, new byte[100]));               // queued after B, must still go first
        stream.Release();
        await Task.WhenAll(a, b).WaitAsync(Wait);
        var types = (await stream.Messages()).Select(m => m.Type).ToList();
        Assert.Equal([MessageType.Frame, MessageType.Audio, MessageType.Frame], types);
    }

    [Fact]
    public async Task Audio_state_and_packets_keep_their_order()
    {
        var stream = new GatedStream();
        await using var w = new SessionWriter(stream);
        var a = w.SendAsync(Big(1));
        await stream.Entered.WaitAsync(Wait);
        w.QueueAudio(new AudioState(true));
        w.QueueAudio(new Audio(10, new byte[5]));
        w.QueueAudio(new Audio(30, new byte[5]));
        w.QueueAudio(new AudioState(false));
        stream.Release();
        await a.WaitAsync(Wait);
        await w.CompleteAsync(Wait);
        var m = await stream.Messages();
        Assert.Equal(5, m.Count);
        Assert.Equal(new AudioState(true), m[1]);
        Assert.Equal(10, Assert.IsType<Audio>(m[2]).PtsMs);
        Assert.Equal(30, Assert.IsType<Audio>(m[3]).PtsMs);
        Assert.Equal(new AudioState(false), m[4]);
    }

    [Fact]
    public async Task A_full_audio_lane_drops_the_oldest_packet_not_the_state()
    {
        var stream = new GatedStream();
        await using var w = new SessionWriter(stream);
        var a = w.SendAsync(Big(1));
        await stream.Entered.WaitAsync(Wait);
        for (var i = 0; i < 10; i++) w.QueueAudio(new Audio(i, new byte[5]));
        w.QueueAudio(new AudioState(true));
        for (var i = 10; i < 30; i++) w.QueueAudio(new Audio(i, new byte[5]));
        stream.Release();
        await a.WaitAsync(Wait);
        await w.CompleteAsync(Wait);
        var audio = (await stream.Messages()).Skip(1).ToList();
        Assert.Equal(SessionWriter.AudioLaneCapacity, audio.Count);
        Assert.Contains(new AudioState(true), audio);
        Assert.Equal(6, w.DroppedAudio);
        Assert.Equal(6, Assert.IsType<Audio>(audio[0]).PtsMs); // 0..5 dropped, oldest first
    }

    [Fact]
    public async Task DropAudio_throws_away_queued_packets_but_keeps_the_state()
    {
        var stream = new GatedStream();
        await using var w = new SessionWriter(stream);
        var a = w.SendAsync(Big(1)); // stuck in a write: the packets wait in the audio lane
        await stream.Entered.WaitAsync(Wait);
        w.QueueAudio(new Audio(0, new byte[5]));
        w.QueueAudio(new Audio(20, new byte[5]));
        w.QueueAudio(new AudioState(false));
        w.QueueAudio(new Audio(40, new byte[5]));
        w.DropAudio(); // sound is stopping: none of the stale packets may go out when the write clears
        stream.Release();
        await a.WaitAsync(Wait);
        await w.CompleteAsync(Wait);
        var m = await stream.Messages();
        Assert.DoesNotContain(m, x => x is Audio);
        Assert.Equal(new AudioState(false), Assert.Single(m, x => x is AudioState));
        Assert.Equal(3, w.DroppedAudio);
    }

    [Fact]
    public async Task A_failed_write_fails_every_later_send()
    {
        var stream = new GatedStream();
        await using var w = new SessionWriter(stream);
        stream.Dispose();
        stream.Release();
        await Assert.ThrowsAnyAsync<Exception>(() => w.SendAsync(new Bye("x")).WaitAsync(Wait));
        await Assert.ThrowsAnyAsync<Exception>(() => w.SendAsync(new Bye("y")).WaitAsync(Wait));
    }
}
