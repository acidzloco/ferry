using System.Security.Cryptography;
using Ferry.Core.Sites;
using Ferry.Core.Storage;
using Ferry.Core.Remote;
using Ferry.Screen.Auth;
using Ferry.Screen.Host;
using Ferry.Screen.Viewer;

namespace Ferry.Mobile.Services;

public sealed record CheckResult(string Name, bool Passed, string Detail);

/// <summary>
/// The on-phone checks of the Android parts the Windows tests can't reach (Settings → Device check). Details say what
/// happened in words: never a signature, a secret or file bytes.
/// </summary>
public static class DeviceChecks
{
    public const string SecretKey = "device-check";

    /// <summary>The factory runs inside the check: a key store that fails to open is a failed check, not a crash.</summary>
    public static CheckResult Signer(Func<IDeviceSigner> open)
    {
        const string name = "Device key";
        try
        {
            var signer = open();
            var nonce = RandomNumberGenerator.GetBytes(32);
            const string host = "SHA256:device-check";
            var ok = DeviceIdentity.Verify(signer.PublicKey, nonce, host, signer.Sign(nonce, host));
            return new(name, ok, ok ? "Signed a test challenge and verified it with this phone's public key (P-256)."
                : "The signature did not verify with this phone's public key.");
        }
        catch (Exception e) when (e is CryptographicException or InvalidOperationException or NotSupportedException)
        {
            return new(name, false, "The key store refused: " + e.GetType().Name + ".");
        }
    }

    public static CheckResult Sealer(Func<ISecretStore> open)
    {
        const string name = "Secret store";
        try
        {
            var store = open();
            var value = Guid.NewGuid().ToString("N");
            store.Set(SecretKey, value);
            var back = store.Get(SecretKey);
            store.Remove(SecretKey);
            var ok = back == value && store.Get(SecretKey) == null;
            return new(name, ok, ok ? "Saved, read back and removed a test secret." : "A test secret did not read back as saved.");
        }
        catch (Exception e) when (e is CryptographicException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return new(name, false, "The sealed store failed: " + e.GetType().Name + ".");
        }
    }

    public static CheckResult Storage(IFileSystem fs, string folder)
    {
        const string name = "Storage";
        string? path = null, moved = null;
        try
        {
            path = fs.Combine(folder, "ferry-device-check.bin");
            moved = fs.Combine(folder, "ferry-device-check.moved");
            var data = RandomNumberGenerator.GetBytes(1024 * 1024);
            using (var w = fs.OpenWrite(path, FsWriteMode.Truncate)) w.Write(data);
            using (var r = fs.OpenRead(path))
            using (var copy = new MemoryStream())
            {
                r.CopyTo(copy);
                if (!copy.GetBuffer().AsSpan(0, (int)copy.Length).SequenceEqual(data))
                    return new(name, false, "1 MiB written but read back differently.");
            }
            string resume;
            try
            {
                using (var w = fs.OpenWriteAt(path, 512 * 1024)) w.Write(data.AsSpan(0, 16));
                resume = fs.Stat(path)?.Size == 512 * 1024 + 16 ? "resume works" : "resume wrote the wrong size";
                if (resume != "resume works") return new(name, false, "Resuming a write left the wrong size.");
            }
            catch (ResumeNotSupportedException)
            {
                resume = "no resume here, restarts from 0";
            }
            fs.Move(path, moved, overwrite: false);
            fs.DeleteFile(moved);
            return new(name, true, $"Wrote and read back 1 MiB · {resume} · rename and delete work.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new(name, false, e.Message);
        }
        finally
        {
            foreach (var p in new[] { path, moved })
                if (p != null)
                    try { if (fs.Stat(p) != null) fs.DeleteFile(p); } catch (Exception) { /* best effort */ }
        }
    }

    /// <summary>Decodes the bundled 320×240 clip (Ferry mint, #5FE3C0) and checks the last picture.</summary>
    public static CheckResult Decoder(Func<IScreenDecoder> create, byte[] clip)
    {
        const string name = "Video decoder";
        try
        {
            using var decoder = create();
            DecodedFrame? last = null;
            var units = AnnexB.AccessUnits(clip);
            for (var i = 0; i < units.Count; i++)
                if (decoder.Decode(new EncodedFrame(i * 33L, AnnexB.HasIdr(units[i]), units[i])) is { } f) last = f;
            if (last == null) return new(name, false, "The decoder gave no picture for the test clip.");
            if (last.Width != 320 || last.Height != 240) return new(name, false, $"Picture is {last.Width}×{last.Height}, expected 320×240.");
            var at = ((last.Height / 2) * last.Width + last.Width / 2) * 4;
            var (b, g, r) = (last.Bgra[at], last.Bgra[at + 1], last.Bgra[at + 2]);
            var ok = Math.Abs(b - 0xC0) <= 12 && Math.Abs(g - 0xE3) <= 12 && Math.Abs(r - 0x5F) <= 12;
            return new(name, ok, ok ? "Decoded the test clip: 320×240, colours right."
                : $"Decoded 320×240 but the colour is off (R{r} G{g} B{b}).");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return new(name, false, "The decoder failed: " + e.GetType().Name + ".");
        }
    }

    /// <summary>Plays 1 s of 440 Hz at 20 % volume; passes when the device pulled samples.</summary>
    public static async Task<CheckResult> Tone(Func<IAudioOutput> create, TimeProvider time)
    {
        const string name = "Sound";
        IAudioOutput? output = null;
        var pulls = 0;
        var phase = 0.0;
        const double step = 2 * Math.PI * 440 / 48000;
        try
        {
            output = create();
            output.Start(buffer =>
            {
                var span = buffer.Span;
                for (var i = 0; i + 1 < span.Length; i += 2)
                {
                    var s = (short)(Math.Sin(phase) * 0.2 * short.MaxValue);
                    span[i] = s;
                    span[i + 1] = s;
                    phase += step;
                    if (phase > 2 * Math.PI) phase -= 2 * Math.PI;
                }
                Interlocked.Increment(ref pulls);
                return span.Length;
            });
            await Task.Delay(TimeSpan.FromSeconds(1), time);
            return Volatile.Read(ref pulls) > 0
                ? new(name, true, $"Played a 440 Hz tone ({output.LatencyMs} ms device buffer). You should have heard it.")
                : new(name, false, "The sound device never asked for samples.");
        }
        catch (AudioUnavailableException e)
        {
            return new(name, false, e.Message);
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException)
        {
            return new(name, false, "Sound failed: " + e.GetType().Name + ".");
        }
        finally
        {
            output?.Dispose();
        }
    }

    /// <summary>Permissions Ferry must never have: nothing that records the microphone, or runs the camera behind another app.
    /// CAMERA itself is for the pairing scanner; RECORD_AUDIO is what Android wants before it hands over what apps play.</summary>
    public static readonly IReadOnlyList<string> Forbidden =
    [
        "android.permission.FOREGROUND_SERVICE_CAMERA", "android.permission.FOREGROUND_SERVICE_MICROPHONE",
    ];

    public static CheckResult Permissions(IReadOnlyList<string> declared)
    {
        var bad = declared.Where(p => Forbidden.Contains(p, StringComparer.Ordinal)).ToList();
        return bad.Count == 0
            ? new("Permissions", true, $"{declared.Count} permissions declared. The camera runs only while the pairing scanner is open; its pictures are never saved or sent. "
                + "The microphone is never recorded. The screen is captured only while you share it.")
            : new("Permissions", false, "Must not be declared: " + string.Join(", ", bad));
    }
}
