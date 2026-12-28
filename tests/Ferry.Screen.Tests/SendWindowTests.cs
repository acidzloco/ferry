using System.Net;
using System.Net.Sockets;
using Ferry.Screen.Host;

namespace Ferry.Screen.Tests;

public class SendWindowTests
{
    [Fact]
    public void Nearby_or_without_a_measured_line_it_stays_a_quarter_second()
    {
        var w = new SendWindow();
        w.SetFps(60);
        for (var i = 0; i < 100; i++) w.OnAck(300, wasFull: true, i * 16);
        Assert.Equal(15, w.Size);
        w.OnLine(5);
        for (var i = 0; i < 100; i++) w.OnAck(20, wasFull: true, i * 16);
        Assert.Equal(15, w.Size);
    }

    [Fact]
    public void A_far_line_gets_room_for_its_round_trip_only_when_it_was_needed()
    {
        var w = new SendWindow();
        w.SetFps(60);
        w.OnLine(280);
        for (var i = 0; i < 100; i++) w.OnAck(300, wasFull: false, i * 16);
        Assert.Equal(15, w.Size);
        for (var i = 0; i < 100; i++) w.OnAck(300, wasFull: true, i * 16);
        Assert.Equal(24, w.Size); // 60 fps × (280 + 120) ms
    }

    [Fact]
    public void A_slow_viewer_never_gets_more_frames_on_the_way()
    {
        var w = new SendWindow();
        w.SetFps(60);
        w.OnLine(280);
        for (var i = 0; i < 100; i++) w.OnAck(300, wasFull: true, i * 16);
        for (var i = 0; i < 100; i++) w.OnAck(470, wasFull: true, 5000 + i * 100); // ten a second, however many are on the way
        Assert.Equal(2, w.Size);
    }

    /// <summary>What a Mate 20 did on 26 Dec: 100 ms for each picture, a line of 26 ms, and the screen 1.5 s behind.</summary>
    [Fact]
    public void A_phone_that_shows_ten_pictures_a_second_is_not_shown_an_old_screen()
    {
        var w = new SendWindow();
        w.SetFps(60);
        w.OnLine(26);
        var sent = new Queue<int>();
        int now = 0, done = 0, worst = 0;
        for (var shown = 0; shown < 200; shown++)
        {
            while (sent.Count < w.Size) sent.Enqueue(now);
            done = Math.Max(now, done) + 100; // the phone finishes one picture
            var ack = done + 26 - sent.Dequeue();
            now = done;
            w.OnAck(ack, wasFull: true, now);
            if (shown > 80) worst = Math.Max(worst, ack);
        }
        Assert.InRange(worst, 100, 350);
        for (var i = 0; i < 20; i++) w.OnAck(40, wasFull: true, now + i * 16); // the phone keeps up again
        Assert.Equal(15, w.Size);
    }

    /// <summary>A viewer that answers 250 ms late but keeps up: fewer on the way would only cost pictures.</summary>
    [Fact]
    public void A_viewer_that_answers_late_but_keeps_up_loses_no_pictures()
    {
        var w = new SendWindow();
        w.SetFps(60);
        w.OnLine(20);
        var sent = new Queue<int>();
        var (shown, next) = (0, 0.0);
        for (var now = 0; now < 20_000; now++)
        {
            while (sent.Count > 0 && now - sent.Peek() >= 250)
            {
                var full = sent.Count >= w.Size;
                w.OnAck(now - sent.Dequeue(), full, now);
                shown++;
            }
            if (now >= next && sent.Count < w.Size) { sent.Enqueue(now); next = Math.Max(next + 1000 / 60.0, now); }
        }
        Assert.InRange(shown, 20 * 52, 20 * 60);
    }

    [Fact]
    public async Task Windows_tells_the_round_trip_of_a_real_connection()
    {
        var ct = CancellationToken.None;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var a = new TcpClient();
        await a.ConnectAsync((IPEndPoint)listener.LocalEndpoint, ct);
        using var b = await listener.AcceptTcpClientAsync(ct);
        await a.GetStream().WriteAsync(new byte[1000], ct);
        await b.GetStream().ReadExactlyAsync(new byte[1000], ct);
        Assert.InRange(LineProbe.RoundTripMs(a.Client) ?? -1, 0, 50);
        a.Close();
        Assert.Null(LineProbe.RoundTripMs(a.Client));
    }
}
