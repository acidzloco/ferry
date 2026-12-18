using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.App.Services;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Storage;
using Ferry.Core.Transfer;

namespace Ferry.App.Tests;

public class ConnectionLocalFileSystemTests
{
    /// <summary>The disk, but every write is recorded: proves the queue went through the IFileSystem it was given.</summary>
    private sealed class RecordingFileSystem : IFileSystem
    {
        private readonly LocalDiskFileSystem _disk = new();
        public readonly List<string> Written = [];
        public FsEntry? Stat(string path) => _disk.Stat(path);
        public IReadOnlyList<FsEntry> List(string folder) => _disk.List(folder);
        public void CreateFolder(string path) => _disk.CreateFolder(path);
        public Stream OpenRead(string path, long offset = 0) => _disk.OpenRead(path, offset);
        public Stream OpenWrite(string path, FsWriteMode mode) { lock (Written) Written.Add(path); return _disk.OpenWrite(path, mode); }
        public Stream OpenWriteAt(string path, long offset) { lock (Written) Written.Add(path); return _disk.OpenWriteAt(path, offset); }
        public void SetLength(string path, long length) => _disk.SetLength(path, length);
        public void DeleteFile(string path) => _disk.DeleteFile(path);
        public void DeleteFolder(string path, bool recursive) => _disk.DeleteFolder(path, recursive);
        public void Move(string from, string to, bool overwrite) => _disk.Move(from, to, overwrite);
        public string? ResolveLink(string path) => _disk.ResolveLink(path);
        public string Combine(string folder, string name) => _disk.Combine(folder, name);
        public string? Parent(string path) => _disk.Parent(path);
        public string FileName(string path) => _disk.FileName(path);
    }

    [Fact]
    public async Task Transfers_use_the_local_file_system_given_to_the_connection()
    {
        await using var server = await LocalServer.StartAsync();
        File.WriteAllBytes(server.Root.Combine("a.bin"), [1, 2, 3]);
        using var dir = new TempDir();
        var sites = new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore());
        var fs = new RecordingFileSystem();
        await using var conn = new ConnectionViewModel(sites, new FakeDialogs(), () => new AppSettings(), local: fs);
        Assert.True(await conn.ConnectAsync(server.Profile(), null, TestContext.Current.CancellationToken));
        var target = dir.Combine("a.bin");
        var item = conn.Queue!.EnqueueDownload("/a.bin", target);
        await conn.Queue.WhenIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(target));
        Assert.Contains(target + TransferQueue.PartSuffix, fs.Written);
    }
}
