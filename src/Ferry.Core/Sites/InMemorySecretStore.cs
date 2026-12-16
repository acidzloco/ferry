using System.Collections.Concurrent;

namespace Ferry.Core.Sites;

/// <summary>Non-persistent secret store, for tests and as a fallback.</summary>
public sealed class InMemorySecretStore : ISecretStore
{
    private readonly ConcurrentDictionary<string, string> _secrets = new();
    public void Set(string key, string secret) => _secrets[key] = secret;
    public string? Get(string key) => _secrets.GetValueOrDefault(key);
    public void Remove(string key) => _secrets.TryRemove(key, out _);
}
