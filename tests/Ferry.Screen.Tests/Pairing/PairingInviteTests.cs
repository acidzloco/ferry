using System.Net;
using Ferry.Core.Server;
using Ferry.Screen.Pairing;

namespace Ferry.Screen.Tests.Pairing;

public class PairingInviteTests
{
    private static readonly string Fingerprint = CertificateProvider.FormatFingerprint(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray());
    private static readonly byte[] Token = [.. Enumerable.Range(100, 16).Select(i => (byte)i)];

    private static PairingInvite Invite(string name = "Desk PC", params string[] addresses) =>
        new(name, [.. (addresses.Length == 0 ? ["192.168.1.20", "100.64.0.7"] : addresses).Select(IPAddress.Parse)], 2123, Fingerprint, Token);

    [Theory]
    [InlineData("Desk PC")]
    [InlineData("Bilik & dapur = 100%?")]
    [InlineData("电脑")]
    public void Round_trips(string name)
    {
        Assert.Equal(InviteParse.Ok, PairingInvite.Parse(Invite(name).ToText(), out var back));
        Assert.Equal(name, back!.Name);
        Assert.Equal(["192.168.1.20", "100.64.0.7"], back.Addresses.Select(a => a.ToString()));
        Assert.Equal(2123, back.Port);
        Assert.Equal(Fingerprint, back.Fingerprint);
        Assert.Equal(Token, back.Token);
    }

    [Fact]
    public void Carries_at_most_four_ipv4_addresses()
    {
        var text = Invite("x", "fd7a:115c:a1e0::1", "10.0.0.1", "10.0.0.2", "10.0.0.3", "10.0.0.4", "10.0.0.5").ToText();
        Assert.Equal(InviteParse.Ok, PairingInvite.Parse(text, out var back));
        Assert.Equal(["10.0.0.1", "10.0.0.2", "10.0.0.3", "10.0.0.4"], back!.Addresses.Select(a => a.ToString()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://example.com/?v=1")]
    [InlineData("WIFI:S:home;T:WPA;P:x;;")]
    public void Other_codes_are_not_ferrys(string? text)
    {
        Assert.Equal(InviteParse.NotFerry, PairingInvite.Parse(text, out var invite));
        Assert.Null(invite);
    }

    [Fact]
    public void A_newer_version_is_told_apart_from_damage()
    {
        Assert.Equal(InviteParse.NewerVersion, PairingInvite.Parse(Invite().ToText().Replace("v=1", "v=2"), out _));
        Assert.Equal(InviteParse.NewerVersion, PairingInvite.Parse("ferry:pair?v=7&whatever", out _));
    }

    [Theory]
    [InlineData("p=2123", "p=0")]
    [InlineData("p=2123", "p=70000")]
    [InlineData("p=2123", "q=1")]
    [InlineData("a=192.168.1.20", "a=8.8.8.8")]
    [InlineData("a=192.168.1.20", "a=127.0.0.1")]
    [InlineData("a=192.168.1.20", "a=nonsense")]
    [InlineData("&t=", "&t=AAAA")]
    [InlineData("&f=", "&f=!!")]
    [InlineData("v=1", "v=one")]
    public void Damaged_codes_are_refused(string part, string replacement)
    {
        var text = Invite().ToText();
        Assert.Contains(part, text);
        Assert.Equal(InviteParse.Damaged, PairingInvite.Parse(text.Replace(part, replacement), out var invite));
        Assert.Null(invite);
    }

    [Fact]
    public void Its_string_form_hides_the_token() =>
        Assert.DoesNotContain(Convert.ToBase64String(Token)[..8], Invite().ToString());
}
