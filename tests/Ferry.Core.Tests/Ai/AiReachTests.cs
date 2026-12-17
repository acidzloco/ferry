using Ferry.Core.Ai;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests.Ai;

public class AiReachTests
{
    private static Site MakeSite(string name, bool ai, string? folder) =>
        new(Guid.NewGuid(), name, new ConnectionProfile("10.9.8.7", 21, Protocol.Ftp, "bob"), null, null, null)
        { AiEnabled = ai, AiRemoteFolder = folder };

    [Fact]
    public void Unknown_tokens_and_sites_not_marked_for_ai_are_outside()
    {
        using var dir = new TempDir();
        var sites = new[] { MakeSite("Laptop", false, "/x"), MakeSite("Blank", true, " "), MakeSite("PS5", true, "/data/ferry") };
        var reach = new AiReach(() => [new AiFolder("Drop", dir.Path)], () => sites);
        foreach (var bad in new[] { "site:Laptop", "site:Blank", "site:Nope", "local:Nope", "Drop", "", "local:", "c:\\" })
            Assert.Equal(AiText.OutsideReach, Assert.Throws<AiRefusedException>(() => reach.Resolve(bad)).Message);
        var ps5 = Assert.IsType<AiSiteLocation>(reach.Resolve("site:PS5"));
        Assert.Equal("/data/ferry", ps5.RemoteRoot);
        var local = Assert.IsType<AiLocalLocation>(reach.Resolve("local:Drop"));
        Assert.True(local.ReadOnly);
        Assert.Equal("local:Drop", local.Token);
    }

    [Fact]
    public void All_lists_only_ai_folders_and_ai_sites()
    {
        using var dir = new TempDir();
        var sites = new[] { MakeSite("Laptop", false, "/x"), MakeSite("PS5", true, "/data/ferry") };
        var reach = new AiReach(() => [new AiFolder("Drop", dir.Path, ReadOnly: false)], () => sites);
        Assert.Equal(["local:Drop", "site:PS5"], reach.All().Select(l => l.Token).ToArray());
    }

    [Fact]
    public void Folder_problem_refuses_profile_and_documents_and_accepts_a_plain_folder()
    {
        using var dir = new TempDir();
        Assert.NotNull(AiReach.FolderProblem(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Assert.NotNull(AiReach.FolderProblem(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)));
        Assert.Null(AiReach.FolderProblem(dir.Path));
    }

    [Fact]
    public void Folder_problem_refuses_anything_under_onedrive()
    {
        using var dir = new TempDir();
        var oneDrive = dir.Combine("OneDrive - Test");
        Directory.CreateDirectory(Path.Combine(oneDrive, "x"));
        var before = Environment.GetEnvironmentVariable("OneDriveCommercial");
        Environment.SetEnvironmentVariable("OneDriveCommercial", oneDrive);
        try
        {
            Assert.Equal("OneDrive folders can't be AI folders yet", AiReach.FolderProblem(Path.Combine(oneDrive, "x")));
            Assert.Null(AiReach.FolderProblem(dir.Path));
        }
        finally { Environment.SetEnvironmentVariable("OneDriveCommercial", before); }
    }
}
