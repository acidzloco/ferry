// Ferry ScreenHarness — a manual bench for the Windows capture path.
//
//   --pattern [seconds]            Synthetic test pattern through NV12 → H.264 → decode, hardware and software encoders,
//                                  with timings. Never touches the screen.
//   --monitors                     Lists monitors (names, positions, adapters). Reads no pixels.
//   --lockprobe <seconds>          Prints the lock signals every 0.5 s (input desktop, session lock, LogonUI). Reads no pixels.
//   --sound <seconds>              LISTENS TO WHAT THIS PC PLAYS (WASAPI loopback of the default output device, never a
//                                  microphone). For the owner only. Prints per second: callbacks, silent buffers, packets,
//                                  peak level (dBFS) and mean Opus encode time. Nothing is saved.
//   --speaker-check                Opens the default output device and plays 1 s of silence (checks the playback path).
//   --play-check [seconds]         A synthetic tone through the viewer's sound path (Opus, A/V sync, jitter buffer, the
//                                  real output device, MUTED) with a fake 30 fps picture; prints per second how many ms
//                                  would be heard. Never listens to or shows anything real.
//   --capture <seconds> <out.bmp>  CAPTURES THE REAL SCREEN. For the owner to run on their own machine only;
//                                  never run by tests, CI or automation. Saves the last frame as a BMP.
using System.Diagnostics;
using Ferry.Screen.Host;
using Ferry.Screen.Windows.Capture;
using Ferry.Screen.Windows.Codec;
using Ferry.Screen.Windows.Sound;

if (args.Length == 0) return Usage();
switch (args[0])
{
    case "--pattern":
        return Pattern(args.Length > 1 ? double.Parse(args[1]) : 3);
    case "--lockprobe" when args.Length >= 2 && int.TryParse(args[1], out var probeSeconds):
    {
        var check = new SecureScreenCheck();
        var until = DateTime.Now.AddSeconds(probeSeconds);
        while (DateTime.Now < until)
        {
            Console.WriteLine($"{DateTime.Now:HH:mm:ss.f} desktop={(InputDesktop.IsUserDesktop() ? "Default" : "secure")} " +
                $"locked={SessionLock.IsLocked()?.ToString() ?? "unknown"} logonui={SecureScreenCheck.LogonUiRunning()} " +
                $"=> showing={check.UserDesktopShowing()}");
            Thread.Sleep(500);
        }
        return 0;
    }
    case "--sound" when args.Length >= 2 && int.TryParse(args[1], out var soundSeconds):
        return Sound(soundSeconds);
    case "--speaker-check":
    {
        using var output = new WasapiAudioOutput { Muted = true };
        output.Start(buffer => buffer.Length);
        Console.WriteLine($"Output opened (latency {output.LatencyMs} ms, follows the default device: " +
            $"{(output.FollowsDefaultDevice ? "yes" : "no")}); playing 1 s of silence.");
        Thread.Sleep(1000);
        return 0;
    }
    case "--play-check":
        return PlayCheck(args.Length > 1 ? double.Parse(args[1]) : 10);
    case "--monitors":
        foreach (var m in DxgiDuplicationSet.ListMonitors())
            Console.WriteLine($"Monitor {m.Index + 1}: {m.Rect.Width}x{m.Rect.Height} at ({m.Rect.X},{m.Rect.Y}) {m.Rotation} on {m.Adapter}");
        Console.WriteLine($"User desktop showing: {(InputDesktop.IsUserDesktop() ? "yes" : "no (locked or a secure screen)")}");
        return 0;
    case "--capture" when args.Length >= 3:
        return Capture(double.Parse(args[1].TrimEnd('s')), args[2], args.Length > 3 ? int.Parse(args[3]) - 1 : null);
    default:
        return Usage();
}

static int Sound(int seconds)
{
    var source = new WasapiLoopbackSource();
    source.Unavailable += r => Console.WriteLine($"sound unavailable: {r}");
    source.DeviceChanged += d => Console.WriteLine($"sound device changed: {d}");
    using var stop = new CancellationTokenSource();
    source.Start();
    var drain = Task.Run(async () => { try { while (true) await source.NextAsync(stop.Token); } catch { } });
    var last = source.Stats;
    for (var s = 1; s <= seconds; s++)
    {
        Thread.Sleep(1000);
        var now = source.Stats;
        Console.WriteLine($"{s,3}s callbacks {now.Callbacks - last.Callbacks,4}  silent {now.SilentBuffers - last.SilentBuffers,4}  " +
            $"packets {now.Packets - last.Packets,3}  peak so far {now.PeakDbfs,6:F1} dBFS  encode {now.EncodeMsMean:F2} ms/frame");
        last = now;
    }
    stop.Cancel();
    source.Stop();
    drain.Wait(1000);
    Console.WriteLine("Silence on this PC shows as: " + (last.Callbacks == 0 ? "no callbacks" : "callbacks with silent/zero buffers") +
        " (both send nothing). Target encode < 2 ms/frame.");
    return 0;
}

static int PlayCheck(double seconds)
{
    var audio = new Ferry.Screen.Viewer.ScreenAudio(TimeProvider.System);
    audio.OnState(new Ferry.Screen.Protocol.AudioState(true));
    long heardSamples = 0, reads = 0, pulledSamples = 0;
    using var output = new WasapiAudioOutput { Muted = true };
    output.Start(buffer =>
    {
        var n = audio.Read(buffer.Span);
        var loud = 0;
        foreach (var v in buffer.Span) if (Math.Abs((int)v) > 200) loud++;
        Interlocked.Add(ref heardSamples, loud);
        Interlocked.Add(ref pulledSamples, buffer.Length);
        Interlocked.Increment(ref reads);
        return n;
    });
    audio.OutputLatencyMs = output.LatencyMs;
    Console.WriteLine($"Output latency {output.LatencyMs} ms, follows default: {(output.FollowsDefaultDevice ? "yes" : "no")}");
    var enc = new Ferry.Screen.Sound.OpusFrameEncoder();
    var packet = new byte[Ferry.Screen.Sound.AudioFormat.MaxPacket];
    var pcm = new short[Ferry.Screen.Sound.AudioFormat.FrameSamples * 2];
    var hostStart = Stopwatch.StartNew();
    long nextVideo = 0, nextSound = 0, frame = 0;
    var lastPrint = 0L;
    double encodeMs = 0;
    long encoded = 0;
    while (hostStart.Elapsed.TotalSeconds < seconds)
    {
        var host = (long)hostStart.Elapsed.TotalMilliseconds;
        for (; nextVideo <= host; nextVideo += 33)
        {
            audio.OnVideoArrived(nextVideo, audio.Now);
            audio.OnVideoShown(nextVideo, audio.Now + 5);
        }
        for (; nextSound + 20 <= host; nextSound += 20, frame++)
        {
            for (var i = 0; i < 960; i++) pcm[2 * i] = pcm[2 * i + 1] = (short)(8000 * Math.Sin(2 * Math.PI * 440 * (frame * 960 + i) / 48000.0));
            var t0 = Stopwatch.GetTimestamp();
            var len = enc.Encode(pcm, packet);
            encodeMs += Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            encoded++;
            audio.OnAudio(new Ferry.Screen.Protocol.Audio(nextSound, packet.AsSpan(0, len).ToArray()), audio.Now);
        }
        if (host - lastPrint >= 1000)
        {
            lastPrint = host;
            var heard = Interlocked.Exchange(ref heardSamples, 0);
            var pulled = Interlocked.Exchange(ref pulledSamples, 0);
            Console.WriteLine($"{host / 1000,3}s  reads {Interlocked.Exchange(ref reads, 0),4}  pulled {pulled / 96,5} ms  heard {heard / 96,5} ms  " +
                $"late {audio.Late,5}  queued {audio.QueuedMs,4} ms  offset {audio.OffsetMs,4} ms  " +
                $"encode {encodeMs / Math.Max(1, encoded):F2} ms/frame over {encoded}");
        }
        Thread.Sleep(2);
    }
    return 0;
}

static int Usage()
{
    Console.Error.WriteLine("Usage: ScreenHarness --pattern [seconds] | --monitors | --sound <seconds> | --speaker-check | --play-check [seconds] | --capture <seconds> <out.bmp> [monitor]");
    return 2;
}

static int Pattern(double seconds)
{
    const int w = 1920, h = 1080, fps = 30;
    var count = (int)(seconds * fps);
    var pictures = Enumerable.Range(0, 30).Select(i => PatternFrame(w, h, i)).ToArray();
    foreach (var choice in new[] { EncoderChoice.Auto, EncoderChoice.SoftwareOnly })
    {
        using var enc = new MfH264Encoder(w, h, fps, 4_000_000, choice);
        using var dec = new MfH264Decoder();
        var nv12 = new byte[Nv12.Size(w, h)];
        TimeSpan convert = default, encode = default, decode = default, slowest = default;
        long bytes = 0, lagFrames = 0;
        int outputs = 0, decoded = 0;
        for (var i = 0; i < count; i++)
        {
            var t = Stopwatch.StartNew();
            Nv12.FromBgra(pictures[i % pictures.Length], w, h, w * 4, nv12);
            convert += t.Elapsed;
            t.Restart();
            var f = enc.Encode(nv12, i * 1000L / fps);
            encode += t.Elapsed;
            if (t.Elapsed > slowest) slowest = t.Elapsed;
            if (f == null) continue;
            outputs++;
            bytes += f.Data.Length;
            lagFrames += i - (long)Math.Round(f.PtsMs * fps / 1000.0);
            t.Restart();
            if (dec.Decode(f) != null) decoded++;
            decode += t.Elapsed;
        }
        Console.WriteLine($"{enc.Description}");
        Console.WriteLine($"  {count} frames {w}x{h}@{fps}: NV12 {convert.TotalMilliseconds / count:F1} ms, encode {encode.TotalMilliseconds / count:F1} ms " +
            $"(slowest {slowest.TotalMilliseconds:F0}), decode+BGRA {decode.TotalMilliseconds / Math.Max(1, outputs):F1} ms");
        Console.WriteLine($"  outputs {outputs}, decoded {decoded}, avg output lag {(double)lagFrames / Math.Max(1, outputs):F2} frames, " +
            $"{bytes * 8 / seconds / 1e6:F2} Mbit/s");
    }
    return 0;
}

static byte[] PatternFrame(int w, int h, int frame)
{
    var bgra = new byte[w * h * 4];
    var shift = frame * 8;
    for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var i = (y * w + x) * 4;
            var bar = ((x + shift) / 240) % 8;
            bgra[i] = (byte)((bar & 1) * 255);
            bgra[i + 1] = (byte)((bar >> 1 & 1) * 255);
            bgra[i + 2] = (byte)((bar >> 2 & 1) * 255);
            bgra[i + 3] = 255;
        }
    return bgra;
}

static int Capture(double seconds, string outPath, int? monitor)
{
    Console.WriteLine("WARNING: this captures your REAL screen (everything visible on it) for " + seconds + "s");
    Console.WriteLine("         and saves the last frame to " + Path.GetFullPath(outPath) + ". Close anything private now.");
    Console.WriteLine("         Starting in 5 seconds — press Ctrl+C to cancel.");
    Thread.Sleep(5000);

    using var capture = new DesktopDuplicationCapture(monitor is { } m ? new ScreenScope(m) : ScreenScope.AllMonitors);
    var unavailable = 0;
    capture.Unavailable += reason => { unavailable++; Console.WriteLine($"unavailable: {reason}"); };
    var sw = Stopwatch.StartNew();
    int frames = 0, empty = 0;
    var slowest = TimeSpan.Zero;
    CapturedFrame? last = null;
    while (sw.Elapsed.TotalSeconds < seconds)
    {
        var t = Stopwatch.StartNew();
        var f = capture.Next(TimeSpan.FromMilliseconds(33));
        if (t.Elapsed > slowest) slowest = t.Elapsed;
        if (f == null) { empty++; Thread.Sleep(50); continue; }
        frames++;
        last = f;
    }
    Console.WriteLine($"capture: {capture.Width}x{capture.Height}, {frames} frames ({frames / sw.Elapsed.TotalSeconds:F1}/s), " +
        $"{empty} unavailable polls, {unavailable} loss events, slowest Next {slowest.TotalMilliseconds:F0} ms");
    if (last != null) WriteBmp(outPath, last);
    return 0;
}

static void WriteBmp(string path, CapturedFrame f)
{
    using var s = File.Create(path);
    using var b = new BinaryWriter(s);
    var size = f.Width * f.Height * 4;
    b.Write((ushort)0x4D42); b.Write(54 + size); b.Write(0); b.Write(54);
    b.Write(40); b.Write(f.Width); b.Write(-f.Height); b.Write((ushort)1); b.Write((ushort)32);
    b.Write(0); b.Write(size); b.Write(2835); b.Write(2835); b.Write(0); b.Write(0);
    b.Write(f.Bgra.Span[..size]);
}
