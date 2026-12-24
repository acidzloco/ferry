using System.Text.Json;
using System.Text.Json.Serialization;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Screen.Auth;

namespace Ferry.App.Services;

/// <summary>A device that was paired with this one. What it may do lives with the accounts and allowed devices.</summary>
public sealed record PairedDevice(string DeviceId, string Name, SiteKind Kind, DateTime PairedUtc);

/// <summary>The devices this one was paired with (paired.json), and the one place that takes their access back.</summary>
public sealed class PairedDevices
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly string _path;
    private readonly UserStore _users;
    private readonly AllowedDevices _allowed;
    private readonly Lock _gate = new();
    private List<PairedDevice> _devices;

    public PairedDevices(string jsonPath, UserStore users, AllowedDevices allowed)
    {
        _path = jsonPath;
        _users = users;
        _allowed = allowed;
        try { _devices = File.Exists(jsonPath) ? JsonSerializer.Deserialize<List<PairedDevice>>(File.ReadAllText(jsonPath), Json) ?? [] : []; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { _devices = []; }
    }

    /// <summary>Any thread.</summary>
    public event Action? Changed;

    public IReadOnlyList<PairedDevice> Devices { get { lock (_gate) return [.. _devices]; } }
    public PairedDevice? Find(string deviceId) => Devices.FirstOrDefault(d => d.DeviceId == deviceId);

    /// <summary>It may send and get files here.</summary>
    public bool HasFiles(string deviceId) => _users.OfDevice(deviceId) != null;
    /// <summary>It may see this screen (without asking, when the mode is "Only my allowed devices").</summary>
    public bool HasScreen(string deviceId) => Allowed(deviceId) != null;

    internal AllowedDevice? Allowed(string deviceId) =>
        _allowed.Devices.FirstOrDefault(d => DeviceId.Of(Convert.FromBase64String(d.PublicKeySpki)) == deviceId);

    /// <summary>Adds or replaces the record of a device; null takes it out.</summary>
    internal void Put(string deviceId, PairedDevice? device)
    {
        lock (_gate)
        {
            _devices = [.. _devices.Where(d => d.DeviceId != deviceId), .. device != null ? [device] : Array.Empty<PairedDevice>()];
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_devices, Json));
            File.Move(tmp, _path, overwrite: true);
        }
        Changed?.Invoke();
    }

    /// <summary>Renames a paired device in paired.json.</summary>
    public void Rename(string deviceId, string newName)
    {
        var clean = newName.Trim();
        if (clean.Length == 0) return;
        if (Find(deviceId) is not { } existing || existing.Name == clean) return;
        Put(deviceId, existing with { Name = clean });
    }

    /// <summary>Takes back everything it was given here; its running file and screen sessions end now.</summary>
    public void Remove(string deviceId)
    {
        _users.PutForDevice(deviceId, null);
        if (Allowed(deviceId) is { } allowed) _allowed.Revoke(allowed.Id);
        Put(deviceId, null);
    }
}
