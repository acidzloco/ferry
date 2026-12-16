using System.Text;
using Ferry.Desktop;

namespace Ferry.App.Tests;

public class DpapiSecretStoreTests
{
    [Fact]
    public void Roundtrip_across_instances()
    {
        using var dir = new TempDir();
        var path = dir.Combine("secrets.dat");
        var a = new DpapiSecretStore(path);
        a.Set("site:1", "rahsia123");
        a.Set("site:2", "lain");
        a.Remove("site:2");
        var b = new DpapiSecretStore(path);
        Assert.Equal("rahsia123", b.Get("site:1"));
        Assert.Null(b.Get("site:2"));
    }

    [Fact]
    public void File_does_not_contain_the_secret()
    {
        using var dir = new TempDir();
        var path = dir.Combine("secrets.dat");
        new DpapiSecretStore(path).Set("k", "SuperSecretPassword99");
        var bytes = File.ReadAllBytes(path);
        Assert.DoesNotContain("SuperSecretPassword99", Encoding.UTF8.GetString(bytes));
        Assert.DoesNotContain("SuperSecretPassword99", Encoding.Unicode.GetString(bytes));
    }

    [Fact]
    public void Corrupt_file_starts_empty_and_keeps_a_bad_copy()
    {
        using var dir = new TempDir();
        var path = dir.Combine("secrets.dat");
        File.WriteAllBytes(path, [1, 2, 3, 4, 5]);
        var s = new DpapiSecretStore(path);
        Assert.Null(s.Get("anything"));
        Assert.True(File.Exists(path + ".bad"));
        s.Set("x", "y");
        Assert.Equal("y", new DpapiSecretStore(path).Get("x"));
    }
}
