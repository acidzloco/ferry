using System.Text.Json;

namespace Ferry.Screen.Auth;

/// <param name="PublicKeySpki">Base64 SPKI. Public keys only — this file holds no secrets.</param>
public sealed record AllowedDevice(string Id, string Name, string PublicKeySpki, DateTime AddedUtc);

/// <summary>Devices the host user chose to "Always allow" (screen-devices.json). Ids are the key; names may repeat.</summary>
public sealed class AllowedDevices
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path;
    private readonly Lock _gate = new();
    private List<AllowedDevice> _devices;

    public AllowedDevices(string jsonPath)
    {
        _path = jsonPath;
        try
        {
            _devices = File.Exists(jsonPath) ? JsonSerializer.Deserialize<List<AllowedDevice>>(File.ReadAllText(jsonPath)) ?? [] : [];
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            _devices = [];
        }
    }

    public event Action<AllowedDevice>? Revoked;
    public event Action? Changed;

    public IReadOnlyList<AllowedDevice> Devices { get { lock (_gate) return _devices.ToList(); } }

    public AllowedDevice? Find(byte[] spki)
    {
        var key = Convert.ToBase64String(spki);
        lock (_gate) return _devices.FirstOrDefault(d => d.PublicKeySpki == key);
    }

    /// <summary>Adds the key (name cleaned); a key already present keeps its entry.</summary>
    public AllowedDevice Add(string name, byte[] spki)
    {
        var key = Convert.ToBase64String(spki);
        AllowedDevice device;
        lock (_gate)
        {
            if (_devices.FirstOrDefault(d => d.PublicKeySpki == key) is { } existing) return existing;
            device = new AllowedDevice(Guid.NewGuid().ToString("N"), DeviceName.Clean(name), key, DateTime.UtcNow);
            _devices.Add(device);
            Save();
        }
        Changed?.Invoke();
        return device;
    }

    public void Rename(string id, string name)
    {
        lock (_gate)
        {
            var i = _devices.FindIndex(d => d.Id == id);
            if (i < 0) return;
            _devices[i] = _devices[i] with { Name = DeviceName.Clean(name) };
            Save();
        }
        Changed?.Invoke();
    }

    public void Revoke(string id)
    {
        AllowedDevice? removed;
        lock (_gate)
        {
            removed = _devices.FirstOrDefault(d => d.Id == id);
            if (removed == null) return;
            _devices.Remove(removed);
            Save();
        }
        Revoked?.Invoke(removed);
        Changed?.Invoke();
    }

    private void Save()
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(_path));
        if (dir != null) Directory.CreateDirectory(dir);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_devices, Json));
        File.Move(tmp, _path, overwrite: true);
    }
}
