using System.Security.Cryptography;
using System.Text.Json;
using Ferry.Core.Sites;

namespace Ferry.Desktop;

/// <summary>Secrets encrypted with Windows DPAPI (current user): only this Windows account can read them.</summary>
public sealed class DpapiSecretStore : ISecretStore
{
    private static readonly byte[] Entropy = "Ferry.Secrets.v1"u8.ToArray();
    private readonly string _path;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, string> _secrets;

    public DpapiSecretStore(string path)
    {
        _path = path;
        _secrets = Load();
    }

    public void Set(string key, string secret) { lock (_lock) { _secrets[key] = secret; Save(); } }

    public string? Get(string key) { lock (_lock) return _secrets.GetValueOrDefault(key); }

    public void Remove(string key) { lock (_lock) { if (_secrets.Remove(key)) Save(); } }

    private Dictionary<string, string> Load()
    {
        if (!File.Exists(_path)) return [];
        try
        {
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(_path), Entropy, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(plain) ?? [];
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            // Unreadable (other Windows user, damaged): keep a copy, start empty — the user re-enters passwords.
            File.Copy(_path, _path + ".bad", overwrite: true);
            return [];
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var blob = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(_secrets), Entropy, DataProtectionScope.CurrentUser);
        var tmp = _path + ".tmp";
        File.WriteAllBytes(tmp, blob);
        File.Move(tmp, _path, overwrite: true);
    }
}
