using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Core.Tests.TestUtil;
using Ferry.Screen.Auth;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Screen.Tests;

public class ShareCodeTests
{
    [Fact]
    public void Code_is_six_digits_and_works_once()
    {
        var codes = new ShareCodes(new FakeTimeProvider());
        var c = codes.Issue();
        Assert.Matches("^[0-9]{6}$", c);
        Assert.True(codes.TryUse(c));
        Assert.False(codes.TryUse(c));
    }

    [Fact]
    public void Code_expires_after_five_minutes()
    {
        var time = new FakeTimeProvider();
        var codes = new ShareCodes(time);
        var c = codes.Issue();
        Assert.Equal(time.GetUtcNow() + TimeSpan.FromMinutes(5), codes.ExpiresAt);
        time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        Assert.False(codes.TryUse(c));
        Assert.Null(codes.ExpiresAt);
    }

    [Fact]
    public void New_code_replaces_the_old_one()
    {
        var codes = new ShareCodes(new FakeTimeProvider());
        var old = codes.Issue();
        string fresh;
        do fresh = codes.Issue(); while (fresh == old);
        Assert.False(codes.TryUse(old));
        Assert.True(codes.TryUse(fresh));
    }

    [Fact]
    public void Code_is_burned_after_three_wrong_attempts()
    {
        var codes = new ShareCodes(new FakeTimeProvider());
        var c = codes.Issue();
        var wrong = c == "000000" ? "000001" : "000000";
        for (var i = 0; i < 3; i++) Assert.False(codes.TryUse(wrong));
        Assert.False(codes.TryUse(c));
        Assert.Null(codes.ExpiresAt);
    }

    [Fact]
    public void Wrong_attempts_with_no_code_issued_are_harmless()
    {
        var codes = new ShareCodes(new FakeTimeProvider());
        Assert.False(codes.TryUse("123456"));
        Assert.False(codes.TryUse(""));
    }
}

public class DeviceIdentityTests
{
    private static readonly byte[] Nonce = RandomNumberGenerator.GetBytes(32);
    private const string Fp = "AA:BB";

    [Fact]
    public void Signature_is_bound_to_nonce_and_host_fingerprint()
    {
        var id = DeviceIdentity.LoadOrCreate(new InMemorySecretStore());
        var sig = id.Sign(Nonce, Fp);
        Assert.True(DeviceIdentity.Verify(id.PublicKey, Nonce, Fp, sig));
        Assert.False(DeviceIdentity.Verify(id.PublicKey, RandomNumberGenerator.GetBytes(32), Fp, sig));
        Assert.False(DeviceIdentity.Verify(id.PublicKey, Nonce, "AA:BC", sig));
        var other = DeviceIdentity.LoadOrCreate(new InMemorySecretStore());
        Assert.False(DeviceIdentity.Verify(other.PublicKey, Nonce, Fp, sig));
    }

    [Fact]
    public void Identity_survives_a_reload()
    {
        var store = new InMemorySecretStore();
        var a = DeviceIdentity.LoadOrCreate(store);
        var b = DeviceIdentity.LoadOrCreate(store);
        Assert.Equal(a.PublicKey, b.PublicKey);
        Assert.True(DeviceIdentity.Verify(a.PublicKey, Nonce, Fp, b.Sign(Nonce, Fp)));
    }

    [Fact]
    public void Garbage_public_key_does_not_verify_or_throw()
    {
        Assert.False(DeviceIdentity.Verify([1, 2, 3], Nonce, Fp, [4, 5]));
    }

    [Fact]
    public void Host_fingerprint_is_the_same_string_the_ftp_client_pins()
    {
        using var dir = new TempDir();
        var cert = CertificateProvider.LoadOrCreate(dir.Combine("c.pfx"));
        var pinned = CertificateProvider.Fingerprint(cert); // what FtpRemote stores in Site.PinnedFingerprint
        Assert.Equal(pinned, ChannelBinding.HostFingerprint(cert));
        Assert.Equal(pinned, ChannelBinding.HostFingerprint(X509CertificateLoader.LoadCertificate(cert.RawData)));
        Assert.Matches("^([0-9A-F]{2}:){31}[0-9A-F]{2}$", pinned);
    }
}

public class DeviceNameTests
{
    [Theory]
    [InlineData("Laptop", "Laptop")]
    [InlineData("  Laptop \t", "Laptop")]
    [InlineData("Lap\u0000top\r\nAllow", "LaptopAllow")]
    [InlineData("A‮evil", "Aevil")] // right-to-left override
    [InlineData("", "Unknown device")]
    [InlineData("\u0007\u0008", "Unknown device")]
    public void Names_are_cleaned(string raw, string clean) => Assert.Equal(clean, DeviceName.Clean(raw));

    [Fact]
    public void Names_are_capped_at_64_characters() => Assert.Equal(64, DeviceName.Clean(new string('x', 500)).Length);

    [Fact]
    public void Null_is_unknown() => Assert.Equal("Unknown device", DeviceName.Clean(null));
}

public class AllowedDevicesTests
{
    [Fact]
    public void Add_find_rename_revoke_persist()
    {
        using var dir = new TempDir();
        var path = dir.Combine("screen-devices.json");
        var list = new AllowedDevices(path);
        var key = DeviceIdentity.LoadOrCreate(new InMemorySecretStore()).PublicKey;
        var d = list.Add("Laptop\r\n", key);
        Assert.Equal("Laptop", d.Name);
        Assert.Equal(d.Id, list.Find(key)!.Id);

        list.Rename(d.Id, "Work laptop");
        Assert.Equal("Work laptop", new AllowedDevices(path).Find(key)!.Name);

        AllowedDevice? revoked = null;
        list.Revoked += x => revoked = x;
        list.Revoke(d.Id);
        Assert.Equal(d.Id, revoked!.Id);
        Assert.Null(list.Find(key));
        Assert.Null(new AllowedDevices(path).Find(key));
    }

    [Fact]
    public void Duplicate_names_are_allowed_and_the_same_key_is_not_added_twice()
    {
        using var dir = new TempDir();
        var list = new AllowedDevices(dir.Combine("d.json"));
        var k1 = DeviceIdentity.LoadOrCreate(new InMemorySecretStore()).PublicKey;
        var k2 = DeviceIdentity.LoadOrCreate(new InMemorySecretStore()).PublicKey;
        var a = list.Add("Phone", k1);
        var b = list.Add("Phone", k2);
        Assert.NotEqual(a.Id, b.Id);
        var again = list.Add("Phone again", k1);
        Assert.Equal(a.Id, again.Id);
        Assert.Equal(2, list.Devices.Count);
    }

    [Fact]
    public void Damaged_file_starts_empty()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.Combine("d.json"), "{not json");
        Assert.Empty(new AllowedDevices(dir.Combine("d.json")).Devices);
    }
}
