using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Ferry.Core.Ai;

namespace Ferry.Core.Logs;

/// <summary>
/// The owner's Logbook file (one JSON line per entry, newest last). Writing happens on a background loop through a
/// bounded queue: <see cref="Add"/> returns at once, never throws and never waits for the disk, so it can't hold up a
/// transfer or the screen stream. The file stays under <c>maxBytes</c>: the oldest lines go first. Reading skips a
/// damaged line, so a broken or hand-edited file never stops Ferry from starting. Every text is escaped with
/// <see cref="SafeText.Escape"/> on the way in — what is stored is what the page shows.
/// </summary>
public sealed class Logbook : IDisposable
{
    public const long DefaultMaxBytes = 512 * 1024;
    private const int MaxQueued = 2048;
    private const int DeviceChars = 80, NameChars = 260, TextChars = 300;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>The Clear button's ticket: the writer empties the file, then answers.</summary>
    private sealed record ClearMark(TaskCompletionSource<bool> Done);

    private readonly string _path;
    private readonly long _maxBytes;
    private readonly TimeProvider _time;
    private readonly Channel<object> _queue;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _writer;
    private int _disposed;

    public Logbook(string path, long maxBytes = DefaultMaxBytes, TimeProvider? time = null)
    {
        _path = path;
        _maxBytes = Math.Max(256, maxBytes);
        _time = time ?? TimeProvider.System;
        // Wait + TryWrite in Add: a full queue drops that line instead of blocking the caller.
        _queue = Channel.CreateBounded<object>(new BoundedChannelOptions(MaxQueued)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
        _writer = Task.Run(WriteLoopAsync);
    }

    public string Path => _path;

    public TimeProvider Time => _time;

    /// <summary>Gives a line to the writer: returns at once, never throws. The entry is saved a moment later.</summary>
    public void Add(LogbookEntry entry) => _queue.Writer.TryWrite(Prepare(entry));

    /// <summary>Empties the file (the Clear button, after it asked). Waits its turn behind entries already queued.
    /// False when the file could not be emptied.</summary>
    public async Task<bool> ClearAsync(CancellationToken ct = default)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await _queue.Writer.WriteAsync(new ClearMark(done), ct);
            return await done.Task.WaitAsync(ct);
        }
        catch (ChannelClosedException) { return false; /* closing */ }
        catch (OperationCanceledException) { return false; /* the caller gave up waiting; the clear still happens in its turn */ }
    }

    /// <summary>Every readable entry, newest first. A damaged line is skipped; an unreadable or missing file is empty.</summary>
    public IReadOnlyList<LogbookEntry> Read()
    {
        var list = new List<LogbookEntry>();
        try
        {
            if (!File.Exists(_path)) return list;
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
                if (Parse(line) is { } entry) list.Add(entry);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        list.Reverse();
        return list;
    }

    /// <summary>Makes untrusted text safe: hidden characters become visible escapes and the length is capped.
    /// Idempotent — already-safe text comes back unchanged. <see cref="Add"/> does this itself.</summary>
    public static LogbookEntry Prepare(LogbookEntry entry) => entry with
    {
        Device = Safe(entry.Device, DeviceChars),
        Text = Safe(entry.Text, TextChars),
        Name = entry.Name == null ? null : Safe(entry.Name, NameChars),
    };

    private static string Safe(string s, int max) => SafeText.Escape(s.Length > max ? s[..max] : s);

    private static LogbookEntry? Parse(string line)
    {
        if (line.Length == 0) return null;
        try
        {
            var entry = JsonSerializer.Deserialize<LogbookEntry>(line, Json);
            // A line that parses but says nothing sensible (a number for the kind, no device or text) is damage too.
            return entry is { Device: not null, Text: not null } && Enum.IsDefined(entry.Kind) && entry.TimeUtc != default ? entry : null;
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException) { return null; }
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            await foreach (var item in _queue.Reader.ReadAllAsync(_stop.Token))
            {
                if (item is ClearMark mark)
                {
                    var emptied = false;
                    try { Delete(); emptied = true; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                    finally { mark.Done.TrySetResult(emptied); }
                    continue;
                }
                try { Append((LogbookEntry)item); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
                {
                    // The Logbook must never stop a transfer or the app: a full, locked or bad disk only loses lines.
                }
            }
        }
        catch (OperationCanceledException) { /* closing */ }
    }

    private void Append(LogbookEntry entry)
    {
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(_path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var line = JsonSerializer.Serialize(entry, Json) + "\n";
        var size = Utf8.GetByteCount(line);
        if (File.Exists(_path) && new FileInfo(_path).Length + size > _maxBytes) Trim(room: _maxBytes * 3 / 4 - size); // a quarter free, so a full book isn't rewritten for every line
        File.AppendAllText(_path, line, Utf8);
    }

    /// <summary>Keeps the newest lines that fit in <paramref name="room"/> bytes (oldest go first). A damaged line
    /// is dropped too: it could never be read back.</summary>
    private void Trim(long room)
    {
        var lines = new List<string>();
        foreach (var raw in File.ReadLines(_path, Encoding.UTF8))
        {
            var line = raw.TrimStart('\uFEFF');
            if (Parse(line) != null) lines.Add(line);
        }
        long total = 0;
        var keep = new List<string>();
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            var len = Utf8.GetByteCount(lines[i]) + 1;
            if (total + len > Math.Max(0, room)) break;
            keep.Add(lines[i]);
            total += len;
        }
        keep.Reverse();
        File.WriteAllText(_path, keep.Count == 0 ? "" : string.Join("\n", keep) + "\n", Utf8);
    }

    private void Delete()
    {
        if (!File.Exists(_path)) return;
        try { File.Delete(_path); }
        catch (IOException) { File.WriteAllText(_path, "", Utf8); } // locked for delete: empty it instead
    }

    /// <summary>Finishes writing what is queued (bounded: a stuck disk can't hold up the app closing).</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _queue.Writer.TryComplete();
        try { _writer.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { }
        _stop.Cancel();
        _stop.Dispose();
    }
}
