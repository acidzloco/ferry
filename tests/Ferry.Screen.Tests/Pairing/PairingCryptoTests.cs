using Ferry.Screen.Pairing;

namespace Ferry.Screen.Tests.Pairing;

public class PairingCryptoTests
{
    private static byte[] B(byte v, int n = 32) => [.. Enumerable.Repeat(v, n)];

    [Fact]
    public void The_number_has_six_digits_and_depends_on_every_input()
    {
        var baseline = PairingCrypto.Number("AA:BB", B(1, 91), B(2, 91), B(3), B(4));
        Assert.Matches("^[0-9]{6}$", baseline);
        Assert.Equal(baseline, PairingCrypto.Number("AA:BB", B(1, 91), B(2, 91), B(3), B(4)));
        string[] others =
        [
            PairingCrypto.Number("AA:BC", B(1, 91), B(2, 91), B(3), B(4)),
            PairingCrypto.Number("AA:BB", B(9, 91), B(2, 91), B(3), B(4)),
            PairingCrypto.Number("AA:BB", B(1, 91), B(9, 91), B(3), B(4)),
            PairingCrypto.Number("AA:BB", B(1, 91), B(2, 91), B(9), B(4)),
            PairingCrypto.Number("AA:BB", B(1, 91), B(2, 91), B(3), B(9)),
        ];
        Assert.DoesNotContain(baseline, others);
    }

    [Fact]
    public void Small_numbers_keep_their_leading_zeros() =>
        Assert.Contains(Enumerable.Range(0, 200), i => PairingCrypto.Number("AA", B(1), B(2), B(3), BitConverter.GetBytes(i)).StartsWith('0'));

    [Fact]
    public void Fields_cannot_slide_into_each_other() => Assert.NotEqual(
        PairingCrypto.Transcript(PairingCrypto.JoinerRole, [1, 2], [3], [4], [5]),
        PairingCrypto.Transcript(PairingCrypto.JoinerRole, [1], [2, 3], [4], [5]));

    [Fact]
    public void Each_role_signs_something_else()
    {
        var joiner = PairingCrypto.Transcript(PairingCrypto.JoinerRole, B(1), B(2), B(3), B(4));
        Assert.Equal(32, joiner.Length);
        Assert.NotEqual(joiner, PairingCrypto.Transcript(PairingCrypto.HostRole, B(1), B(2), B(3), B(4)));
    }

    [Fact]
    public void A_commitment_opens_only_with_its_key_and_nonce()
    {
        var c = PairingCrypto.Commit(B(1, 91), B(2));
        Assert.True(PairingCrypto.Opens(c, B(1, 91), B(2)));
        Assert.False(PairingCrypto.Opens(c, B(1, 91), B(3)));
        Assert.False(PairingCrypto.Opens(c, B(2, 91), B(2)));
        Assert.False(PairingCrypto.Opens(null, B(1, 91), B(2)));
    }
}
