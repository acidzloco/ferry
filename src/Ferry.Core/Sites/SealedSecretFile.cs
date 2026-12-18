using System.Security.Cryptography;
using System.Text.Json;

namespace Ferry.Core.Sites;

/// <summary>
/// <see cref="ISecretStore"/> in one file ("FSS1" + sealed UTF-8 JSON), sealed by a platform key (<see cref="ISealer"/>).
/// Writes go to a temp file and replace the old one. A file that can't be opened (damaged, other key) is kept as
/// "&lt;file&gt;.bad" and the store starts empty, with one log line that names no key or secret.
/// </summary>
public sealed class SealedSecretFile : ISecretStore
{
    private static readonly byte[] Magic = "FSS1"u8.ToArray();
    private readonly string _path;
    private readonly ISealer _sealer;
    private readonly Action<string>? _log;
    private readonly Lock _gate = new();
    private Dictionary<string, string>? _secrets;

    public SealedSecretFile(string path, ISealer sealer, Action<string>? log = null) => (_path, _sealer, _log) = (path, sealer, log);

    public void Set(string key, string secret) { lock (_gate) { Load()[key] = secret; Save(); } }
    public string? Get(string key) { lock (_gate) return Load().GetValueOrDefault(key); }
    public void Remove(string key) { lock (_gate) { if (Load().Remove(key)) Save(); } }

    private Dictionary<string, string> Load()
    {
        if (_secrets != null) return _secrets;
        if (!File.Exists(_path)) return _secrets = [];
        var raw = File.ReadAllBytes(_path);
        try
        {
            if (raw.Length < Magic.Length || !raw.AsSpan(0, Magic.Length).SequenceEqual(Magic)) throw new CryptographicException("Not a Ferry secrets file.");
            var json = _sealer.Open(raw[Magic.Length..]);
            return _secrets = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            var bad = _path + ".bad";
            if (!File.Exists(bad)) File.Copy(_path, bad);
            _log?.Invoke($"{Path.GetFileName(_path)} could not be read; starting empty");
            return _secrets = [];
        }
    }

    private void Save()
    {
        var sealedBytes = _sealer.Seal(JsonSerializer.SerializeToUtf8Bytes(_secrets));
        var tmp = _path + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            f.Write(Magic);
            f.Write(sealedBytes);
            f.Flush(flushToDisk: true);
        }
        File.Move(tmp, _path, overwrite: true);
    }
}
