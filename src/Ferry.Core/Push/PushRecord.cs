using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ferry.Core.Push;

public enum PushMark { InProgress, Sent, Incomplete, Skipped, Cancelled, Failed, Asked }

/// <summary>What Ferry knows about one staged file version (relative path + size + last write).</summary>
/// <param name="Target">Where it was pushed: "host:port/folder" (null in entries written before targets were kept).</param>
public sealed record PushEntry(string RelativePath, long Size, DateTime LastWriteUtc, PushMark Mark, DateTimeOffset At, string? Note,
    string? Target = null);

/// <summary>
/// Per-site memory of pushes (%AppData%\Ferry\push\&lt;site id&gt;.json): which versions were sent, skipped, failed,
/// are being pushed, or are held as incomplete server uploads. Thread-safe; <see cref="Save"/> writes a temp file and
/// moves it over the old one, so a crash never leaves half a record.
/// </summary>
public sealed class PushRecord
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
    private readonly Dictionary<string, PushEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();
    private readonly Lock _saveLock = new();

    private PushRecord(string path) => _path = path;

    /// <summary>Loads the record; a missing or damaged file gives an empty record (the worst case is a question
    /// about an existing PS5 file, never an overwrite).</summary>
    public static PushRecord Load(string path)
    {
        var r = new PushRecord(path);
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<List<PushEntry>>(File.ReadAllText(path), Json) is { } list)
                foreach (var e in list.Where(e => !string.IsNullOrEmpty(e.RelativePath)))
                    r._entries[Norm(e.RelativePath)] = e with { RelativePath = Norm(e.RelativePath) };
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { }
        return r;
    }

    public static string Norm(string rel) => rel.Replace('\\', '/').Trim('/');

    public PushEntry? Get(string rel) { lock (_lock) return _entries.GetValueOrDefault(Norm(rel)); }

    /// <summary>A snapshot of every entry.</summary>
    public IReadOnlyList<PushEntry> Entries { get { lock (_lock) return _entries.Values.ToList(); } }

    /// <summary>The entry only if it is about this exact version.</summary>
    public PushEntry? GetVersion(string rel, long size, DateTime lastWriteUtc) =>
        Get(rel) is { } e && e.Size == size && e.LastWriteUtc == lastWriteUtc ? e : null;

    public void Set(PushEntry e) { lock (_lock) _entries[Norm(e.RelativePath)] = e with { RelativePath = Norm(e.RelativePath) }; }

    public void Remove(string rel) { lock (_lock) _entries.Remove(Norm(rel)); }

    public void Save()
    {
        string text;
        lock (_lock) text = JsonSerializer.Serialize(_entries.Values.OrderBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase).ToList(), Json);
        lock (_saveLock) // one writer at a time (the tmp name is shared)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, text);
            // Antivirus or the indexer may hold the old file open for a moment: retry the replace briefly
            // (≈0.8 s in all), then let the caller log it; the marks stay in memory for the next save.
            for (var wait = 25; ; wait *= 2)
            {
                try
                {
                    File.Move(tmp, _path, overwrite: true);
                    return;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && wait <= 400)
                {
                    Thread.Sleep(wait);
                }
            }
        }
    }
}
