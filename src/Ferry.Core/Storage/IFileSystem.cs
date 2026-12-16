namespace Ferry.Core.Storage;

/// <summary>One file or folder as seen through an <see cref="IFileSystem"/>.</summary>
/// <param name="IsProtected">A protected operating-system item (Windows: Hidden + System), not shown in listings.</param>
public sealed record FsEntry(string Name, string Path, bool IsFolder, long Size, DateTime? ModifiedUtc, bool IsLink, bool IsProtected = false);

public enum FsWriteMode
{
    /// <summary>Fail with IOException if the file exists.</summary>
    CreateNew,
    /// <summary>Create, or empty an existing file.</summary>
    Truncate,
    /// <summary>Create, or write after the existing bytes.</summary>
    Append,
}

/// <summary>
/// Where Ferry reads and writes local files: the disk on Windows, Android's storage framework later, the PS5
/// inbox. Paths are the file system's own strings; use <see cref="Combine"/>/<see cref="Parent"/> to build them.
/// Errors follow System.IO: FileNotFoundException, DirectoryNotFoundException, UnauthorizedAccessException, IOException.
/// </summary>
public interface IFileSystem
{
    /// <summary>The entry, or null if nothing is there (including when a parent is missing).</summary>
    FsEntry? Stat(string path);

    IReadOnlyList<FsEntry> List(string folder);
    void CreateFolder(string path);
    Stream OpenRead(string path, long offset = 0);
    Stream OpenWrite(string path, FsWriteMode mode);

    /// <summary>Opens or creates the file, keeps its first <paramref name="offset"/> bytes and writes from there (resume).</summary>
    Stream OpenWriteAt(string path, long offset);

    void SetLength(string path, long length);
    void DeleteFile(string path);
    void DeleteFolder(string path, bool recursive);
    void Move(string from, string to, bool overwrite);

    /// <summary>Final target of a link (junction/symlink), or null when <paramref name="path"/> is not a link.</summary>
    string? ResolveLink(string path);

    string Combine(string folder, string name);
    string? Parent(string path);
    string FileName(string path);
}
