namespace Ferry.Screen.Viewer;

/// <summary>Plays 48 kHz stereo 16-bit sound by pulling it (the device's pace). Muted = silence out, but
/// <c>read</c> is still called so the stream keeps moving and unmuting is instant.</summary>
public interface IAudioOutput : IDisposable
{
    /// <summary>Starts pulling. Throws <see cref="AudioUnavailableException"/> when this PC has no sound device.</summary>
    void Start(Func<Memory<short>, int> read);
    bool Muted { get; set; }
    /// <summary>How long a sample takes from <c>read</c> to the speaker (device buffer).</summary>
    int LatencyMs { get; }
    /// <summary>Playback ended by itself (device removed, audio service restarted); any thread.</summary>
    event Action<string>? Failed;
}

/// <summary>No way to play sound here (no output device); the picture is unaffected.</summary>
public sealed class AudioUnavailableException(string reason) : Exception(reason);
