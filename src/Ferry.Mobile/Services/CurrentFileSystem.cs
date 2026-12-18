using Ferry.Core.Storage;

namespace Ferry.Mobile.Services;

/// <summary>Forwards to whatever phone storage is current (granted folders change while Ferry runs), so a transfer queue
/// made at connect time always sees today's roots.</summary>
public sealed class CurrentFileSystem(Func<IFileSystem> current) : IFileSystem
{
    public FsEntry? Stat(string path) => current().Stat(path);
    public IReadOnlyList<FsEntry> List(string folder) => current().List(folder);
    public void CreateFolder(string path) => current().CreateFolder(path);
    public Stream OpenRead(string path, long offset = 0) => current().OpenRead(path, offset);
    public Stream OpenWrite(string path, FsWriteMode mode) => current().OpenWrite(path, mode);
    public Stream OpenWriteAt(string path, long offset) => current().OpenWriteAt(path, offset);
    public void SetLength(string path, long length) => current().SetLength(path, length);
    public void DeleteFile(string path) => current().DeleteFile(path);
    public void DeleteFolder(string path, bool recursive) => current().DeleteFolder(path, recursive);
    public void Move(string from, string to, bool overwrite) => current().Move(from, to, overwrite);
    public string? ResolveLink(string path) => current().ResolveLink(path);
    public string Combine(string folder, string name) => current().Combine(folder, name);
    public string? Parent(string path) => current().Parent(path);
    public string FileName(string path) => current().FileName(path);
}
