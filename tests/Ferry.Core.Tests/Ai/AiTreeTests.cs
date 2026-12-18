using Ferry.Core.Ai;
using Ferry.Core.Remote;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests.Ai;

public class AiTreeTests
{
    [Fact]
    public void ListLocal_lists_files_with_sizes_and_relative_paths()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.Combine("a", "b"));
        File.WriteAllBytes(dir.Combine("top.bin"), new byte[3]);
        File.WriteAllBytes(dir.Combine("a", "b", "deep.bin"), new byte[5]);
        var fs = new JailedFileSystem(() => [new AiFolder("AI", dir.Path)]);
        var tree = AiTree.ListLocal(fs, dir.Path);
        Assert.Equal(["a/b/deep.bin", "top.bin"], tree.Files.Select(f => f.Relative).Order().ToArray());
        Assert.Equal(8, tree.TotalBytes);
        Assert.Equal(0, tree.LeftOut);
        Assert.All(tree.Files, f => Assert.NotNull(f.LastWriteUtc));
    }

    [Fact]
    public void ListLocal_does_not_walk_a_junction_and_counts_it_left_out()
    {
        using var dir = new TempDir();
        var root = dir.Combine("ai"); var outside = dir.Combine("out");
        Directory.CreateDirectory(root); Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "s");
        File.WriteAllText(Path.Combine(root, "ok.txt"), "o");
        Assert.True(TestLinks.CreateDirectoryLink(Path.Combine(root, "link"), outside));
        var fs = new JailedFileSystem(() => [new AiFolder("AI", root)]);
        var tree = AiTree.ListLocal(fs, root);
        Assert.Equal(["ok.txt"], tree.Files.Select(f => f.Relative).ToArray());
        Assert.Equal(1, tree.LeftOut);
    }

    [Fact]
    public void Hidden_system_files_are_left_out_of_trees()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.Combine("desktop.ini"), "x");
        File.SetAttributes(dir.Combine("desktop.ini"), FileAttributes.Hidden | FileAttributes.System);
        File.WriteAllText(dir.Combine("ok.txt"), "o");
        var tree = AiTree.ListLocal(new JailedFileSystem(() => [new AiFolder("AI", dir.Path)]), dir.Path);
        Assert.Equal(["ok.txt"], tree.Files.Select(f => f.Relative).ToArray());
        Assert.Equal(1, tree.LeftOut);
    }

    [Fact]
    public void ListLocal_refuses_more_than_the_cap()
    {
        using var dir = new TempDir();
        for (var i = 0; i < 4; i++) File.WriteAllText(dir.Combine($"f{i}"), "x");
        var fs = new JailedFileSystem(() => [new AiFolder("AI", dir.Path)]);
        Assert.Equal(AiText.TooMany, Assert.Throws<AiRefusedException>(() => AiTree.ListLocal(fs, dir.Path, cap: 3)).Message);
        Assert.Equal(4, AiTree.ListLocal(fs, dir.Path, cap: 4).Files.Count);
    }

    [Fact]
    public async Task ListRemote_leaves_out_names_with_dot_dot_or_bidi()
    {
        var remote = new FakeRemote(new()
        {
            ["/data"] = [new("..", "/", true, 0, null), new("a\u202Eb", "/data/a\u202Eb", false, 1, null),
                         new("ok.bin", "/etc/passwd", false, 7, DateTimeOffset.UnixEpoch), new("sub", "/x", true, 0, null)],
            ["/data/sub"] = [new("deep.bin", "/whatever", false, 2, null)],
        });
        var tree = await AiTree.ListRemoteAsync(remote, "/data", 10_000, CancellationToken.None);
        Assert.Equal(["ok.bin", "sub/deep.bin"], tree.Files.Select(f => f.Relative).Order().ToArray());
        Assert.Equal(2, tree.LeftOut);
        Assert.Equal(["/data", "/data/sub"], remote.Listed); // listed by our own path, never the server's FullPath
    }

    [Fact]
    public async Task ListRemote_refuses_more_than_the_cap()
    {
        var remote = new FakeRemote(new() { ["/d"] = [new("a", "/d/a", false, 1, null), new("b", "/d/b", false, 1, null)] });
        await Assert.ThrowsAsync<AiRefusedException>(() => AiTree.ListRemoteAsync(remote, "/d", 1, CancellationToken.None));
    }

    private sealed class FakeRemote(Dictionary<string, List<RemoteEntry>> dirs) : IRemoteFileSystem
    {
        public List<string> Listed { get; } = [];
        public bool IsConnected => true;
        public string? Fingerprint => null;
        public Task ConnectAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<RemoteEntry>> ListAsync(string path, CancellationToken ct)
        {
            Listed.Add(path);
            return Task.FromResult<IReadOnlyList<RemoteEntry>>(dirs.TryGetValue(path, out var l) ? l : []);
        }
        public Task<RemoteEntry?> StatAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task<Stream> OpenReadAsync(string path, long offset, CancellationToken ct) => throw new NotSupportedException();
        public Task<Stream> OpenWriteAsync(string path, long offset, CancellationToken ct) => throw new NotSupportedException();
        public Task CreateDirectoryAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task RenameAsync(string from, string to, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteFileAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteDirectoryAsync(string path, bool recursive, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
