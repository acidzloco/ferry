using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;

namespace Ferry.App.Tests;

public class LocalPaneTests
{
    private static (TempDir Dir, LocalPaneViewModel Pane, FakeDialogs Dialogs) Setup()
    {
        var dir = new TempDir();
        File.WriteAllText(dir.Combine("b.txt"), "hello");
        File.WriteAllText(dir.Combine("A.bin"), "x");
        Directory.CreateDirectory(dir.Combine("zeta"));
        Directory.CreateDirectory(dir.Combine("Alpha"));
        var dialogs = new FakeDialogs();
        return (dir, new LocalPaneViewModel(dialogs), dialogs);
    }

    [Fact]
    public async Task Lists_folders_first_then_files_by_name()
    {
        var (dir, pane, _) = Setup();
        using var _d = dir;
        Assert.True(await pane.NavigateAsync(dir.Path));
        Assert.Equal(["Alpha", "zeta", "A.bin", "b.txt"], pane.Entries.Select(e => e.Name));
        var b = pane.Entries.Single(e => e.Name == "b.txt");
        Assert.Equal("5 B", b.SizeText);
        Assert.Equal("", pane.Entries.Single(e => e.Name == "Alpha").SizeText);
        Assert.Equal(dir.Path, pane.Path);
        Assert.Null(pane.Error);
    }

    [Fact]
    public async Task Open_folder_and_up()
    {
        var (dir, pane, _) = Setup();
        using var _d = dir;
        await pane.NavigateAsync(dir.Path);
        await pane.OpenCommand.ExecuteAsync(pane.Entries.Single(e => e.Name == "Alpha"));
        Assert.Equal(dir.Combine("Alpha"), pane.Path);
        await pane.UpCommand.ExecuteAsync(null);
        Assert.Equal(dir.Path, pane.Path);
    }

    [Fact]
    public async Task Up_from_drive_root_lists_drives()
    {
        var pane = new LocalPaneViewModel(new FakeDialogs());
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        await pane.NavigateAsync(root);
        await pane.UpCommand.ExecuteAsync(null);
        Assert.Equal("", pane.Path);
        Assert.Contains(pane.Entries, e => e.IsDirectory && string.Equals(e.FullPath, root, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Access_denied_keeps_previous_folder()
    {
        var (dir, pane, _) = Setup();
        using var _d = dir;
        await pane.NavigateAsync(dir.Path);
        Assert.False(await pane.NavigateAsync(dir.Combine("does-not-exist")));
        Assert.Equal(dir.Path, pane.Path);
        Assert.Equal(4, pane.Entries.Count);
        Assert.NotNull(pane.Error);
        Assert.True(await pane.NavigateAsync(dir.Path));
        Assert.Null(pane.Error);
    }

    [Fact]
    public async Task Create_rename_delete()
    {
        var (dir, pane, dialogs) = Setup();
        using var _d = dir;
        await pane.NavigateAsync(dir.Path);
        await pane.CreateFolderAsync("New");
        Assert.True(Directory.Exists(dir.Combine("New")));
        Assert.Contains(pane.Entries, e => e.Name == "New");

        await pane.RenameAsync(pane.Entries.Single(e => e.Name == "b.txt"), "c.txt");
        Assert.True(File.Exists(dir.Combine("c.txt")));

        dialogs.ConfirmAnswer = false;
        await pane.DeleteAsync([pane.Entries.Single(e => e.Name == "c.txt")]);
        Assert.True(File.Exists(dir.Combine("c.txt")));
        Assert.Single(dialogs.Confirms);

        dialogs.ConfirmAnswer = true;
        await pane.DeleteAsync([pane.Entries.Single(e => e.Name == "c.txt"), pane.Entries.Single(e => e.Name == "zeta")]);
        Assert.False(File.Exists(dir.Combine("c.txt")));
        Assert.False(Directory.Exists(dir.Combine("zeta")));
        Assert.DoesNotContain(pane.Entries, e => e.Name == "c.txt");
    }

    [Fact]
    public async Task Rename_failure_sets_error_not_throw()
    {
        var (dir, pane, _) = Setup();
        using var _d = dir;
        await pane.NavigateAsync(dir.Path);
        await pane.RenameAsync(pane.Entries.Single(e => e.Name == "b.txt"), "A.bin");
        Assert.NotNull(pane.Error);
        Assert.True(File.Exists(dir.Combine("b.txt")));
    }

    [Fact]
    public async Task Folder_without_access_is_an_error_not_empty()
    {
        var (dir, pane, _) = Setup();
        using var _d = dir;
        var locked = dir.Combine("locked");
        Directory.CreateDirectory(locked);
        File.WriteAllText(Path.Combine(locked, "x.txt"), "x");
        static void Icacls(params string[] args)
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("icacls", args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
            p.WaitForExit();
        }
        Icacls(locked, "/deny", $"{Environment.UserName}:(RD)");
        try
        {
            await pane.NavigateAsync(dir.Path);
            Assert.False(await pane.NavigateAsync(locked));
            Assert.NotNull(pane.Error);
            Assert.Equal(dir.Path, pane.Path);
        }
        finally
        {
            Icacls(locked, "/remove:d", Environment.UserName);
        }
    }
}
