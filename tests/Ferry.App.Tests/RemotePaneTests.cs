using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.Core.Sites;

namespace Ferry.App.Tests;

public class RemotePaneTests
{
    [Fact]
    public async Task Browse_create_rename_delete()
    {
        await using var server = await LocalServer.StartAsync();
        Directory.CreateDirectory(Path.Combine(server.Root.Path, "games"));
        File.WriteAllText(Path.Combine(server.Root.Path, "games", "a.pkg"), "data");
        using var dir = new TempDir();
        var dialogs = new FakeDialogs();
        await using var conn = new ConnectionViewModel(new SiteStore(dir.Combine("s.json"), new InMemorySecretStore()), dialogs, () => new AppSettings());
        var pane = new RemotePaneViewModel(conn, dialogs);
        await conn.ConnectAsync(server.Profile(), null, CancellationToken.None);

        await pane.NavigateAsync("/");
        await pane.OpenCommand.ExecuteAsync(pane.Entries.Single(e => e.Name == "games"));
        Assert.Equal("/games", pane.Path);
        Assert.Equal(["a.pkg"], pane.Entries.Select(e => e.Name));

        await pane.CreateFolderAsync("new");
        Assert.True(Directory.Exists(Path.Combine(server.Root.Path, "games", "new")));
        await pane.RenameAsync(pane.Entries.Single(e => e.Name == "a.pkg"), "b.pkg");
        Assert.True(File.Exists(Path.Combine(server.Root.Path, "games", "b.pkg")));
        await pane.DeleteAsync(pane.Entries.ToList());
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(server.Root.Path, "games")));

        await pane.UpCommand.ExecuteAsync(null);
        Assert.Equal("/", pane.Path);
        await pane.UpCommand.ExecuteAsync(null);
        Assert.Equal("/", pane.Path);
    }

    [Fact]
    public async Task Missing_folder_is_an_error_not_a_disconnect()
    {
        await using var server = await LocalServer.StartAsync();
        using var dir = new TempDir();
        var dialogs = new FakeDialogs();
        await using var conn = new ConnectionViewModel(new SiteStore(dir.Combine("s.json"), new InMemorySecretStore()), dialogs, () => new AppSettings());
        var pane = new RemotePaneViewModel(conn, dialogs);
        await conn.ConnectAsync(server.Profile(), null, CancellationToken.None);
        await pane.NavigateAsync("/");

        Assert.False(await pane.NavigateAsync("/nope"));
        Assert.NotNull(pane.Error);
        Assert.False(pane.IsDisconnected);
        Assert.Equal("/", pane.Path);
    }

    [Fact]
    public async Task Lost_connection_sets_disconnected_state()
    {
        var server = await LocalServer.StartAsync();
        var root = server.Root;
        var port = server.Port;
        using var dir = new TempDir();
        var dialogs = new FakeDialogs();
        await using var conn = new ConnectionViewModel(new SiteStore(dir.Combine("s.json"), new InMemorySecretStore()), dialogs, () => new AppSettings());
        var pane = new RemotePaneViewModel(conn, dialogs);
        await conn.ConnectAsync(server.Profile(), null, CancellationToken.None);
        await pane.NavigateAsync("/");

        await server.DisposeAsync(); // PS5 switched off
        await pane.RefreshCommand.ExecuteAsync(null);
        Assert.True(pane.IsDisconnected);
        Assert.StartsWith("Disconnected", pane.Error);
        Assert.Equal("/", pane.Path);

        await using var again = await LocalServer.StartAsync(port, root);
        File.WriteAllText(Path.Combine(root.Path, "back.txt"), "x");
        await pane.ReconnectCommand.ExecuteAsync(null);
        Assert.False(pane.IsDisconnected);
        Assert.Null(pane.Error);
        Assert.Contains(pane.Entries, e => e.Name == "back.txt");
        root.Dispose();
    }

    [Fact]
    public async Task Not_connected_shows_error()
    {
        using var dir = new TempDir();
        var dialogs = new FakeDialogs();
        await using var conn = new ConnectionViewModel(new SiteStore(dir.Combine("s.json"), new InMemorySecretStore()), dialogs, () => new AppSettings());
        var pane = new RemotePaneViewModel(conn, dialogs);
        Assert.False(await pane.NavigateAsync("/"));
        Assert.NotNull(pane.Error);
    }
}
