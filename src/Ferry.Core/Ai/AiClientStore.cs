using System.Text.Json;

namespace Ferry.Core.Ai;

/// <summary>An AI program the owner allowed once (remembered until Forget).</summary>
public sealed record AiClientRecord(string Key, string Label, string? ImagePath, string? ScriptPath, DateTimeOffset FirstSeenUtc,
    DateTimeOffset LastUsedUtc);

/// <summary>The remembered AI programs (%AppData%\Ferry\ai-clients.json): no secrets, only what identifies a program.
/// Written atomically; a damaged file is kept as *.bad and the list starts empty.</summary>
public sealed class AiClientStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private List<AiClientRecord> _list;

    public AiClientStore(string jsonPath, TimeProvider time)
    {
        _path = jsonPath;
        _time = time;
        _list = Load(jsonPath);
    }

    public event Action? Changed;

    public IReadOnlyList<AiClientRecord> All { get { lock (_gate) return _list.ToList(); } }

    public AiClientRecord? Find(string key) { lock (_gate) return _list.FirstOrDefault(c => c.Key == key); }

    public void Remember(AiClientIdentity id)
    {
        if (id.Unknown) return;
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            _list.RemoveAll(c => c.Key == id.Key);
            _list.Add(new AiClientRecord(id.Key, id.Label, id.ImagePath, id.ScriptPath, now, now));
            Save();
        }
        Changed?.Invoke();
    }

    public void Touch(string key)
    {
        lock (_gate)
        {
            var i = _list.FindIndex(c => c.Key == key);
            if (i < 0) return;
            _list[i] = _list[i] with { LastUsedUtc = _time.GetUtcNow() };
            Save();
        }
        Changed?.Invoke();
    }

    public bool Forget(string key)
    {
        lock (_gate)
        {
            if (_list.RemoveAll(c => c.Key == key) == 0) return false;
            Save();
        }
        Changed?.Invoke();
        return true;
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_list, Json));
        File.Move(tmp, _path, overwrite: true);
    }

    private static List<AiClientRecord> Load(string path)
    {
        if (!File.Exists(path)) return [];
        try { return JsonSerializer.Deserialize<List<AiClientRecord>>(File.ReadAllText(path), Json) ?? []; }
        catch (JsonException)
        {
            try { File.Move(path, path + ".bad", overwrite: true); } catch (IOException) { }
            return [];
        }
    }
}
