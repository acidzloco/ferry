using System.Threading.Channels;
using Ferry.Screen.Protocol;
using Ferry.Screen.Viewer;

namespace Ferry.Screen.Tests;

public class FrameInboxTests
{
    private static Frame F(long pts, bool key = false, int size = 1000) => new(pts, key, new byte[size]);

    private static List<object> Drain(FrameInbox inbox)
    {
        var all = new List<object>();
        while (inbox.TryRead(out var item)) all.Add(item);
        return all;
    }

    [Fact]
    public void A_host_flooding_frames_cannot_grow_the_queue_past_its_caps()
    {
        var inbox = new FrameInbox(maxFrames: 64, maxBytes: 48L << 20);
        for (var i = 0; i < 10_000; i++)
        {
            inbox.Write(F(i * 33, key: i % 300 == 0, size: 1 << 20)); // 1 MB each, nobody reading: ~10 GB offered
            Assert.True(inbox.QueuedBytes <= 48L << 20, $"{inbox.QueuedBytes} bytes at {i}");
            Assert.True(inbox.QueuedFrames <= 64, $"{inbox.QueuedFrames} frames at {i}");
        }
        Assert.True(inbox.DroppedFrames > 9000);
    }

    [Fact]
    public void Within_the_caps_everything_arrives_in_order()
    {
        var inbox = new FrameInbox(maxFrames: 64, maxBytes: 48L << 20);
        inbox.Write(new VideoConfig("h264", 1920, 1080, 30, 8_000_000));
        for (var i = 0; i < 10; i++) inbox.Write(F(i * 33, key: i == 0));
        inbox.Write(new Paused(true));
        var got = Drain(inbox);
        Assert.Equal(12, got.Count);
        Assert.IsType<VideoConfig>(got[0]);
        Assert.Equal(Enumerable.Range(0, 10).Select(i => i * 33L), got.Skip(1).Take(10).Cast<Frame>().Select(f => f.PtsMs));
        Assert.IsType<Paused>(got[11]);
        Assert.Equal(0, inbox.DroppedFrames);
    }

    [Fact]
    public void After_an_overflow_frames_are_skipped_until_a_keyframe_and_control_messages_survive()
    {
        var inbox = new FrameInbox(maxFrames: 4, maxBytes: 1L << 30);
        inbox.Write(F(0, key: true));
        inbox.Write(new VideoConfig("h264", 1280, 720, 30, 4_000_000));
        for (var i = 1; i <= 5; i++) inbox.Write(F(i * 33)); // the 5th frame overflows: queued frames are dropped
        inbox.Write(F(200));                                  // still no keyframe: skipped
        inbox.Write(new Paused(true));
        inbox.Write(F(233, key: true));                       // decodable again
        inbox.Write(F(266));
        var got = Drain(inbox);
        Assert.IsType<VideoConfig>(got[0]);
        var skipped = Assert.IsType<FrameInbox.Skipped>(got[1]); // one marker: ack through 200, ask for a keyframe
        Assert.Equal(200, skipped.ThroughPts);
        Assert.IsType<Paused>(got[2]);
        Assert.Equal([233L, 266L], got.Skip(3).Cast<Frame>().Select(f => f.PtsMs));
        Assert.Equal(7, inbox.DroppedFrames);
    }

    [Fact]
    public async Task A_reader_waiting_wakes_for_new_items_and_completion()
    {
        var inbox = new FrameInbox(maxFrames: 64, maxBytes: 1L << 30);
        var read = inbox.ReadAsync(CancellationToken.None).AsTask();
        Assert.False(read.IsCompleted);
        inbox.Write(F(0, key: true));
        Assert.Equal(0, Assert.IsType<Frame>(await read.WaitAsync(TimeSpan.FromSeconds(5))).PtsMs);
        inbox.Complete(new IOException("gone"));
        await Assert.ThrowsAsync<ChannelClosedException>(() => inbox.ReadAsync(CancellationToken.None).AsTask());
    }

    [Fact]
    public void A_flood_of_tiny_keyframes_keeps_at_most_one_skip_marker()
    {
        var inbox = new FrameInbox(maxFrames: 4, maxBytes: 1L << 30);
        for (var i = 0; i < 100_000; i++) inbox.Write(F(i, key: true, size: 1));
        var got = Drain(inbox);
        Assert.Single(got.OfType<FrameInbox.Skipped>());
        Assert.True(got.Count <= 5, $"{got.Count} items");
    }

    [Fact]
    public async Task A_flood_of_control_messages_ends_the_stream()
    {
        var inbox = new FrameInbox(maxFrames: 64, maxBytes: 1L << 30);
        for (var i = 0; i < 100_000; i++) inbox.Write(new Paused(i % 2 == 0));
        Assert.True(inbox.QueuedControl <= FrameInbox.MaxControl);
        while (inbox.TryRead(out _)) { }
        var e = await Assert.ThrowsAsync<ChannelClosedException>(() => inbox.ReadAsync(CancellationToken.None).AsTask());
        Assert.IsType<ScreenProtocolException>(e.InnerException);
    }
}
