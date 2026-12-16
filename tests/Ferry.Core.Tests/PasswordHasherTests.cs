using Ferry.Core.Server;

namespace Ferry.Core.Tests;

public class PasswordHasherTests
{
    [Fact] public void Hash_then_verify_roundtrips()
    { var h = PasswordHasher.Hash("rahsia123"); Assert.True(PasswordHasher.Verify("rahsia123", h)); }

    [Fact] public void Wrong_password_fails()
    { Assert.False(PasswordHasher.Verify("x", PasswordHasher.Hash("rahsia123"))); }

    [Fact] public void Format_is_pinned()
    {
        var p = PasswordHasher.Hash("a").Split('$');
        Assert.Equal("pbkdf2-sha256", p[0]); Assert.Equal("100000", p[1]);
        Assert.Equal(16, Convert.FromBase64String(p[2]).Length);
        Assert.Equal(32, Convert.FromBase64String(p[3]).Length);
    }

    [Fact] public void Same_password_gives_different_hashes()
    { Assert.NotEqual(PasswordHasher.Hash("a"), PasswordHasher.Hash("a")); }

    [Fact] public void Malformed_stored_value_returns_false()
    { Assert.False(PasswordHasher.Verify("a", "garbage")); }
}
