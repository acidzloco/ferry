using System.Security.Cryptography;
using System.Text;
using Ferry.Core.Sites;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests.Sites;

public class SealedSecretFileTests
{
    /// <summary>XOR with a key byte plus a SHA-256 tag: wrong key or damage → CryptographicException.</summary>
    private sealed class FakeSealer(byte key) : ISealer
    {
        public byte[] Seal(byte[] plain)
        {
            var body = plain.Select(b => (byte)(b ^ key)).ToArray();
            return [.. SHA256.HashData([.. body, key]), .. body];
        }

        public byte[] Open(byte[] sealedBytes)
        {
            if (sealedBytes.Length < 32) throw new CryptographicException("short");
            var body = sealedBytes[32..];
            if (!SHA256.HashData([.. body, key]).SequenceEqual(sealedBytes[..32])) throw new CryptographicException("tag");
            return body.Select(b => (byte)(b ^ key)).ToArray();
        }
    }

    private const string Secret = "hunter2-very-secret";

    [Fact]
    public void Set_get_remove_survive_a_new_instance()
    {
        using var dir = new TempDir();
        var path = dir.Combine("secrets.dat");
        var a = new SealedSecretFile(path, new FakeSealer(7));
        a.Set("site:1", Secret);
        a.Set("screen-device-key", "k");
        var b = new SealedSecretFile(path, new FakeSealer(7));
        Assert.Equal(Secret, b.Get("site:1"));
        b.Remove("site:1");
        Assert.Null(new SealedSecretFile(path, new FakeSealer(7)).Get("site:1"));
        Assert.Equal("k", new SealedSecretFile(path, new FakeSealer(7)).Get("screen-device-key"));
        Assert.Null(b.Get("missing"));
    }

    [Fact]
    public void A_damaged_file_starts_empty_keeps_a_copy_and_logs_no_secret()
    {
        using var dir = new TempDir();
        var path = dir.Combine("secrets.dat");
        new SealedSecretFile(path, new FakeSealer(7)).Set("site:1", Secret);
        var bytes = File.ReadAllBytes(path);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(path, bytes);
        var log = new List<string>();
        var store = new SealedSecretFile(path, new FakeSealer(7), log.Add);
        Assert.Null(store.Get("site:1"));
        Assert.Equal(["secrets.dat could not be read; starting empty"], log);
        Assert.True(File.Exists(path + ".bad"));
        Assert.Equal(bytes, File.ReadAllBytes(path + ".bad"));
        store.Set("site:2", "x"); // the damaged copy is kept, never silently overwritten
        Assert.Equal(bytes, File.ReadAllBytes(path + ".bad"));
        Assert.DoesNotContain(log, l => l.Contains(Secret) || l.Contains("site:1"));
    }

    [Fact]
    public void A_file_sealed_by_another_key_starts_empty()
    {
        using var dir = new TempDir();
        var path = dir.Combine("secrets.dat");
        new SealedSecretFile(path, new FakeSealer(7)).Set("site:1", Secret);
        Assert.Null(new SealedSecretFile(path, new FakeSealer(9)).Get("site:1"));
    }

    [Fact]
    public void The_file_never_holds_the_secret_in_clear()
    {
        using var dir = new TempDir();
        var path = dir.Combine("secrets.dat");
        new SealedSecretFile(path, new FakeSealer(7)).Set("site:1", Secret);
        var raw = File.ReadAllBytes(path);
        Assert.Equal("FSS1"u8.ToArray(), raw[..4]);
        Assert.Equal(-1, raw.AsSpan().IndexOf(Encoding.UTF8.GetBytes(Secret)));
    }

    [Fact]
    public void A_crash_between_temp_write_and_replace_keeps_the_old_secrets()
    {
        using var dir = new TempDir();
        var path = dir.Combine("secrets.dat");
        new SealedSecretFile(path, new FakeSealer(7)).Set("site:1", Secret);
        File.WriteAllBytes(path + ".tmp", [1, 2, 3]); // a half-written temp from a crash
        var store = new SealedSecretFile(path, new FakeSealer(7));
        Assert.Equal(Secret, store.Get("site:1"));
        store.Set("site:2", "y");
        Assert.Equal("y", new SealedSecretFile(path, new FakeSealer(7)).Get("site:2"));
        Assert.False(File.Exists(path + ".tmp"));
    }
}
