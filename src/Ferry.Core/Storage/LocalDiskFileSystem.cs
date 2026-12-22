namespace Ferry.Core.Storage;

/// <summary>The PC's own disks, through System.IO.</summary>
public sealed class LocalDiskFileSystem : IFileSystem
{
    private const int BufferSize = 1 << 20;
    private static readonly EnumerationOptions ListOptions = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    public static LocalDiskFileSystem Instance { get; } = new();

    public FsEntry? Stat(string path)
    {
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        return info.Exists ? ToEntry(info) : null;
    }

    public IReadOnlyList<FsEntry> List(string folder)
    {
        var dir = new DirectoryInfo(folder);
        if (!dir.Exists) throw new DirectoryNotFoundException($"Folder not found: {folder}");
        return dir.EnumerateFileSystemInfos("*", ListOptions).Select(ToEntry).ToList();
    }

    public void CreateFolder(string path) => Directory.CreateDirectory(path);

    public Stream OpenRead(string path, long offset = 0)
    {
        // FileShare.Read: other readers are fine, but nobody may truncate, overwrite or delete a file while it is being read.
        var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
        if (offset > 0) s.Seek(offset, SeekOrigin.Begin);
        return s;
    }

    public Stream OpenWrite(string path, FsWriteMode mode) => mode switch
    {
        FsWriteMode.CreateNew => Open(path, FileMode.CreateNew),
        FsWriteMode.Append => Open(path, FileMode.Append),
        _ => Open(path, FileMode.Create),
    };

    public Stream OpenWriteAt(string path, long offset)
    {
        var s = Open(path, FileMode.OpenOrCreate);
        s.SetLength(offset);
        s.Seek(offset, SeekOrigin.Begin);
        return s;
    }

    private static FileStream Open(string path, FileMode mode) =>
        new(path, mode, FileAccess.Write, FileShare.Read, BufferSize, useAsync: true);

    public void SetLength(string path, long length)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);
        s.SetLength(length);
    }

    public void DeleteFile(string path) => File.Delete(path);

    public void DeleteFolder(string path, bool recursive) => Directory.Delete(path, recursive);

    public void Move(string from, string to, bool overwrite)
    {
        if (Directory.Exists(from))
        {
            if (overwrite && Directory.Exists(to)) throw new IOException($"Cannot replace a folder: {to}");
            Directory.Move(from, to);
        }
        else
        {
            File.Move(from, to, overwrite);
        }
    }

    public string? ResolveLink(string path)
    {
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        if (!info.Exists || info.LinkTarget == null) return null;
        var target = info.ResolveLinkTarget(returnFinalTarget: true);
        return target == null ? null : Path.GetFullPath(target.FullName);
    }

    public string Combine(string folder, string name) => Path.Combine(folder, name);
    public string? Parent(string path) => Path.GetDirectoryName(path);
    public string FileName(string path) => Path.GetFileName(path);

    /// <summary>The entry for a System.IO item (also used by tests and formatters).</summary>
    public static FsEntry ToEntry(FileSystemInfo i) => new(
        i.Name, i.FullName, i is DirectoryInfo, i is FileInfo f ? f.Length : 0, i.LastWriteTimeUtc, IsTip(i),
        i.Attributes.HasFlag(FileAttributes.Hidden) && i.Attributes.HasFlag(FileAttributes.System));

    /// <summary>Any reparse point counts as a link: symlinks and junctions, and the ones with no link target at all
    /// (OneDrive/cloud placeholders, app-execution aliases). None of them is followed, read or written by name.</summary>
    private static bool IsTip(FileSystemInfo i) => i.LinkTarget != null || (i.Attributes & FileAttributes.ReparsePoint) != 0;
}
