namespace Ferry.Core.Sites;

/// <summary>Platform secret storage: DPAPI on Windows, Android Keystore on Android (implemented by the app heads).</summary>
public interface ISecretStore
{
    void Set(string key, string secret);
    string? Get(string key);
    void Remove(string key);
}
