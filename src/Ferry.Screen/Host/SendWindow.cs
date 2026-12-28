namespace Ferry.Screen.Host;

/// <summary>
/// How many frames may be on their way un-acked. A quarter second of video is enough nearby, but over mobile data the
/// round trip alone can use that up and hold the frame rate down. So on a far line the window grows by the round trip.
/// When answers take much longer than the line itself, frames may be waiting at a slow viewer, each making the picture
/// older (a Mate 20 on 10 frames a second saw everything 1.5 s late): then fewer are tried, down to 2. But a viewer can also
/// just answer late while it keeps up: if fewer on the way means fewer shown, the step is taken back (earlier test builds did
/// not look, and fell from 32 to 14 frames a second there). It grows again as soon as answers are quick.
/// </summary>
public sealed class SendWindow
{
    /// <summary>Answers this much slower than the line mean frames are waiting somewhere.</summary>
    public const int WaitingMs = 150;
    /// <summary>Room on top of the round trip on a far line.</summary>
    public const int SpareMs = 120;
    /// <summary>A longer round trip is a stall, not a distance.</summary>
    public const int MaxLineMs = 400;
    private const int KeptSamples = 10;
    /// <summary>How long a step that cost pictures is not tried again.</summary>
    public const int HoldMs = 10_000;
    private const int TrialAcks = 10, TrialMs = 500;

    private readonly Queue<int> _line = new();
    private int _fps = 1, _min = 2;
    private long _countFrom, _firstAck, _holdUntil; // answers before _countFrom still belong to the size before
    private int _acks, _before;                     // _before: the size to go back to, 0 = no step on trial
    private double _rateBefore;

    public int Size { get; private set; } = 2;

    /// <summary>The line's round trip: the lowest of the last samples, so a queue on the line is not taken for distance.</summary>
    public int? LineMs => _line.Count == 0 ? null : _line.Min();

    public void SetFps(int fps)
    {
        _fps = Math.Max(1, fps);
        _min = Math.Max(2, (int)Math.Ceiling(_fps / 4.0));
        Size = _min;
        (_countFrom, _holdUntil) = (0, 0);
        (_acks, _before) = (0, 0);
    }

    public void OnLine(int roundTripMs)
    {
        if (_line.Count >= KeptSamples) _line.Dequeue();
        _line.Enqueue(Math.Clamp(roundTripMs, 0, MaxLineMs));
    }

    /// <summary>One answer came back after <paramref name="ackMs"/>; <paramref name="wasFull"/> = the window held frames back;
    /// <paramref name="nowMs"/> = any running clock.</summary>
    public void OnAck(int ackMs, bool wasFull, long nowMs)
    {
        if (LineMs is not { } line) return;
        var most = Math.Max(_min, (int)Math.Ceiling(_fps * (line + SpareMs) / 1000.0));
        if (ackMs - line > WaitingMs) Slow(ackMs, wasFull, nowMs);
        else
        {
            (_acks, _before) = (0, 0);
            if (Size > most) Size--;
            else if (wasFull && Size < most) Size++;
        }
    }

    private void Slow(int ackMs, bool wasFull, long now)
    {
        if (!wasFull || now < _countFrom || now < _holdUntil) return;
        if (_acks++ == 0) { _firstAck = now; return; }
        if (_acks <= TrialAcks || now - _firstAck < TrialMs) return;
        var rate = (_acks - 1) * 1000.0 / (now - _firstAck);
        _acks = 0;
        if (_before > 0 && rate < _rateBefore * 0.85)
        {
            (Size, _before, _holdUntil) = (_before, 0, now + HoldMs); // that cost pictures: nothing was waiting
            return;
        }
        if (Size <= 2) return;
        (_before, _rateBefore) = (Size, rate);
        Size = Math.Max(2, Size * 2 / 3);
        _countFrom = now + ackMs;
    }
}
