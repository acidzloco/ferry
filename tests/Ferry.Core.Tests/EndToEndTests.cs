using System.Collections.Concurrent;
using System.Security.Cryptography;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Transfer;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

public class EndToEndTests
{
    [Fact]
    public async Task Client_and_server_in_one_process()
    {
        // Server that treats everyone as "outside", so TLS is mandatory.
        await using var s = await TestServer.StartAsync(isLan: _ => false);
        var tlsSeen = new ConcurrentBag<bool>();
        s.Server.SessionChanged += info => { if (info.User != null) tlsSeen.Add(info.Tls); };

        // Save a site, connect once (trust-on-first-use), store the pin.
        var secrets = new InMemorySecretStore();
        var sites = new SiteStore(s.Data.Combine("sites.json"), secrets);
        var site = sites.Save("Rig 4090", new ConnectionProfile("127.0.0.1", s.Port, Protocol.FtpsExplicit, TestServer.User, TestServer.Pass));
        var firstTrust = new FakeTrust(true);
        await using (var first = RemoteFactory.Create(sites.Resolve(site), firstTrust))
        {
            await first.ConnectAsync(CancellationToken.None);
            sites.UpdatePin(site.Id, first.Fingerprint!);
        }
        Assert.Single(firstTrust.Asked);

        // A source tree with a 20 MB file and a unicode name.
        var src = s.Data.Combine("src");
        Directory.CreateDirectory(Path.Combine(src, "sub", "dalam"));
        File.WriteAllBytes(Path.Combine(src, "game.pkg"), RandomNumberGenerator.GetBytes(20 * 1024 * 1024));
        File.WriteAllBytes(Path.Combine(src, "sub", "nota.txt"), RandomNumberGenerator.GetBytes(1234));
        File.WriteAllBytes(Path.Combine(src, "sub", "dalam", "lagu raya.mp3"), RandomNumberGenerator.GetBytes(77_777));

        var pinned = sites.Resolve(sites.Sites.Single());
        var laterTrust = new FakeTrust(false); // must never be asked again: the pin is saved
        await using var q = new TransferQueue(() => RemoteFactory.Create(pinned, laterTrust), pinned.MaxConnections);
        await q.EnqueueFolderUploadAsync(src, "/backup", CancellationToken.None);
        await q.WhenIdleAsync(CancellationToken.None);
        var dst = s.Data.Combine("dst");
        await q.EnqueueFolderDownloadAsync("/backup", dst, CancellationToken.None);
        await q.WhenIdleAsync(CancellationToken.None);

        Assert.All(q.Items, i => Assert.Equal(TransferState.Completed, i.State));
        foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, f);
            Assert.Equal(File.ReadAllBytes(f), File.ReadAllBytes(Path.Combine(dst, rel)));
            Assert.Equal(File.ReadAllBytes(f), File.ReadAllBytes(Path.Combine(s.Root.Path, "backup", rel)));
        }
        Assert.Empty(laterTrust.Asked);
        Assert.NotEmpty(tlsSeen);
        Assert.All(tlsSeen, Assert.True);
    }
}
