using System.Text.RegularExpressions;
using Ferry.Core.Server;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

public class CertificateProviderTests
{
    [Fact]
    public async Task Many_callers_at_first_start_get_the_same_certificate()
    {
        using var dir = new TempDir();
        var pfx = dir.Combine("first.pfx");
        using var start = new Barrier(8);
        var prints = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Factory.StartNew(() =>
        {
            start.SignalAndWait();
            using var c = CertificateProvider.LoadOrCreate(pfx);
            return CertificateProvider.Fingerprint(c);
        }, TaskCreationOptions.LongRunning)));
        Assert.Single(prints.Distinct());
    }

    [Fact]
    public void Creates_once_then_reloads_same_cert()
    {
        using var dir = new TempDir();
        var pfx = dir.Combine("server.pfx");
        using var a = CertificateProvider.LoadOrCreate(pfx);
        Assert.True(File.Exists(pfx));
        Assert.True(a.HasPrivateKey);
        using var b = CertificateProvider.LoadOrCreate(pfx);
        Assert.Equal(a.Thumbprint, b.Thumbprint);
    }

    [Fact]
    public void Fingerprint_is_colon_separated_sha256()
    {
        using var dir = new TempDir();
        using var c = CertificateProvider.LoadOrCreate(dir.Combine("s.pfx"));
        Assert.Matches(new Regex("^([0-9A-F]{2}:){31}[0-9A-F]{2}$"), CertificateProvider.Fingerprint(c));
    }

    [Fact]
    public void Format_fingerprint_of_raw_bytes()
    {
        var bytes = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        Assert.StartsWith("00:01:02:", CertificateProvider.FormatFingerprint(bytes));
        Assert.EndsWith(":1F", CertificateProvider.FormatFingerprint(bytes));
    }
}
