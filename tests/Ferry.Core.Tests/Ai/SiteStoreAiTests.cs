using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests.Ai;

public class SiteStoreAiTests
{
    private static readonly ConnectionProfile Profile = new("10.0.0.5", 21, Protocol.Ftp, "u", "pw");

    [Fact]
    public void Turning_ai_on_needs_a_remote_folder()
    {
        using var dir = new TempDir();
        var store = new SiteStore(dir.Combine("s.json"), new InMemorySecretStore());
        var site = store.Save("PS5", Profile);
        Assert.Throws<ArgumentException>(() => store.UpdateAi(site.Id, true, " "));
        Assert.Throws<ArgumentException>(() => store.UpdateAi(site.Id, true, null));
        store.UpdateAi(site.Id, false, null); // off without a folder is fine
    }

    [Fact]
    public void Ai_fields_survive_save_load_and_an_edit()
    {
        using var dir = new TempDir();
        var path = dir.Combine("s.json");
        var store = new SiteStore(path, new InMemorySecretStore());
        var site = store.Save("PS5", Profile);
        store.UpdateAi(site.Id, true, "/data/ferry");
        store.Save("PS5 renamed", Profile, id: site.Id);
        var loaded = Assert.Single(new SiteStore(path, new InMemorySecretStore()).Sites);
        Assert.True(loaded.AiEnabled);
        Assert.Equal("/data/ferry", loaded.AiRemoteFolder);
    }

    [Fact]
    public void An_older_sites_file_loads_with_ai_off()
    {
        using var dir = new TempDir();
        var path = dir.Combine("s.json");
        File.WriteAllText(path, """
            [{"Id":"3f2504e0-4f89-11d3-9a0c-0305e82c3301","Name":"Old","ProfileWithoutSecret":{"Protocol":"Ftp","Host":"h","Port":21,"User":"u"},"Folder":null,"LastRemotePath":null,"LastLocalPath":null}]
            """);
        var s = Assert.Single(new SiteStore(path, new InMemorySecretStore()).Sites);
        Assert.False(s.AiEnabled);
        Assert.Null(s.AiRemoteFolder);
    }
}
