using Ferry.Core.Server;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

public class UserStoreTests
{
    [Fact]
    public void Json_holds_hash_not_password_and_reload_authenticates()
    {
        using var dir = new TempDir();
        var json = dir.Combine("users.json");
        var store = new UserStore(json);
        store.AddOrUpdate("ali", "rahsia123", dir.Path, readOnly: false);
        var text = File.ReadAllText(json);
        Assert.Contains("pbkdf2-sha256$", text);
        Assert.DoesNotContain("rahsia123", text);

        var reloaded = new UserStore(json);
        var user = reloaded.Authenticate("ali", "rahsia123");
        Assert.NotNull(user);
        Assert.Equal(dir.Path, user!.RootPath);
    }

    [Fact]
    public void Wrong_password_and_unknown_user_give_null()
    {
        using var dir = new TempDir();
        var store = new UserStore(dir.Combine("u.json"));
        store.AddOrUpdate("ali", "rahsia123", dir.Path, false);
        Assert.Null(store.Authenticate("ali", "salah"));
        Assert.Null(store.Authenticate("abu", "rahsia123"));
    }

    [Fact]
    public void Names_are_case_insensitive()
    {
        using var dir = new TempDir();
        var store = new UserStore(dir.Combine("u.json"));
        store.AddOrUpdate("ali", "rahsia123", dir.Path, false);
        Assert.NotNull(store.Authenticate("ALI", "rahsia123"));
        store.AddOrUpdate("Ali", "baru", dir.Path, true);
        Assert.Single(store.Users);
        Assert.True(store.Users[0].ReadOnly);
    }

    [Fact]
    public void Remove_disables_login()
    {
        using var dir = new TempDir();
        var store = new UserStore(dir.Combine("u.json"));
        store.AddOrUpdate("ali", "rahsia123", dir.Path, false);
        Assert.True(store.Remove("ali"));
        Assert.Null(store.Authenticate("ali", "rahsia123"));
        Assert.Empty(new UserStore(dir.Combine("u.json")).Users);
    }

    [Fact]
    public void Server_option_defaults_match_spec()
    {
        var o = new FtpServerOptions();
        Assert.Equal(2121, o.Port);
        Assert.Equal(50000, o.PassiveFirst);
        Assert.Equal(50100, o.PassiveLast);
        Assert.True(o.RequireTlsForNonLan);
        Assert.False(o.LegacyMode);
    }
}
