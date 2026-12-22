using System.Text;
using Ferry.Core.Sites;
using Ferry.Screen.Auth;

namespace Ferry.Screen.Tests;

public class DeviceIdTests
{
    // ADR 0001 test vector: private key d = 1 (P-256 generator), fixed SPKI DER, so every platform can assert the same id.
    private const string VectorSpkiDerHex =
        "3059301306072a8648ce3d020106082a8648ce3d030107034200046b17d1f2e12c4247f8bce6e563a440f277037d812deb33a0f4a13945d898c2964fe342e2fe1a7f9b8ee7eb4a7c0f9e162bce33576b315ececbb6406837bf51f5";

    [Fact]
    public void The_adr_0001_test_vector_matches()
    {
        var der = Convert.FromHexString(VectorSpkiDerHex);
        Assert.Equal(91, der.Length);

        var id = DeviceId.Of(der);

        Assert.Equal("LTJFF6YM5CJSINX27DGNCBAJQG4J5ZFNNOP6TYVCW7TRVLFSPTJQ", id);
        Assert.Equal(52, id.Length);
        Assert.Matches("^[A-Z2-7]{52}$", id);
        Assert.Equal("LTJFF6YM", DeviceId.Short(id));
    }

    [Fact]
    public void Base32_matches_rfc_4648()
    {
        Assert.Equal("MZXW6YTBOI", DeviceId.Encode(Encoding.ASCII.GetBytes("foobar")));
        Assert.Equal("MY", DeviceId.Encode("f"u8.ToArray()));
        Assert.Equal("", DeviceId.Encode([]));
    }

    [Fact]
    public void The_device_identity_has_a_stable_id_and_a_different_key_gives_a_different_id()
    {
        var store = new InMemorySecretStore();

        var a = DeviceIdentity.LoadOrCreate(store);
        var again = DeviceIdentity.LoadOrCreate(store);
        var b = DeviceIdentity.LoadOrCreate(new InMemorySecretStore());

        Assert.Matches("^[A-Z2-7]{52}$", a.Id);
        Assert.Equal(a.Id, again.Id);
        Assert.Equal(a.Id, DeviceId.Of(a.PublicKey));
        Assert.NotEqual(a.Id, b.Id);
    }
}
