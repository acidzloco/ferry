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
        Assert.Equal(40000, o.PassiveFirst);
        Assert.Equal(40100, o.PassiveLast);
        Assert.True(o.RequireTlsForNonLan);
        Assert.False(o.LegacyMode);
    }

    [Fact]
    public void Rename_moves_the_account_to_the_new_name()
    {
        using var dir = new TempDir();
        var store = new UserStore(dir.Combine("u.json"));
        store.AddOrUpdate("ali", "lama123", dir.Path, false);
        store.Rename("ali", "abu", "baru123", dir.Path, true);
        Assert.Null(store.Authenticate("ali", "lama123"));
        Assert.True(store.Authenticate("abu", "baru123") is { ReadOnly: true });
        Assert.Single(new UserStore(dir.Combine("u.json")).Users); // saved, old one gone
    }

    [Fact]
    public void Rename_onto_another_existing_user_is_refused()
    {
        using var dir = new TempDir();
        var store = new UserStore(dir.Combine("u.json"));
        store.AddOrUpdate("ali", "a1", dir.Path, false);
        store.AddOrUpdate("abu", "b1", dir.Path, false);
        Assert.Throws<InvalidOperationException>(() => store.Rename("ali", "ABU", "x", dir.Path, false));
        Assert.NotNull(store.Authenticate("ali", "a1"));
        Assert.NotNull(store.Authenticate("abu", "b1"));
    }

    [Fact]
    public void Rename_changing_only_letter_case_keeps_one_account()
    {
        using var dir = new TempDir();
        var store = new UserStore(dir.Combine("u.json"));
        store.AddOrUpdate("ali", "a1", dir.Path, false);
        store.Rename("ali", "Ali", "a2", dir.Path, false);
        Assert.Equal("Ali", Assert.Single(store.Users).Name);
    }
}
