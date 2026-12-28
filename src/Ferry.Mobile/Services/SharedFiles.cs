using System.Security;
using Ferry.Core.Remote;
using Ferry.Core.Storage;

namespace Ferry.Mobile.Services;

/// <summary>A file another app shared with Ferry. <paramref name="Size"/> null = the other app didn't say.</summary>
public sealed record SharedFile(string Name, long? Size, Func<Stream> Open);

/// <summary>
/// Files shared from other apps as read-only paths under "share:", for as long as Ferry runs; every other path goes to
/// phone storage. Only what was handed over can be read here: a path is made by <see cref="Add"/>, never by a name.
/// </summary>
public sealed class SharedFiles(IFileSystem phone) : IFileSystem
{
    public const string Scheme = "share:";
    /// <summary>Every content provider of Ferry itself has an authority that starts with this.</summary>
    public const string OwnAuthority = "io.github.acidzloco.ferry";

    private readonly Lock _gate = new();
    private readonly Dictionary<string, (string Name, long Size, Func<Stream> Open)> _files = new(StringComparer.Ordinal);
    private int _next;

    public static string GoneText(string name) => $"Android no longer lets Ferry read {name}. Share it again.";

    /// <summary>Only another app's content: stream. A file: address (or Ferry's own provider) would make Ferry read its
    /// private files for whoever sent the share.</summary>
    public static bool MayRead(string? scheme, string? authority)
    {
        if (!string.Equals(scheme, "content", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(authority)) return false;
        var host = authority[(authority.LastIndexOf('@') + 1)..]; // "10@authority" names a user profile
        return host.Length > 0 && !host.StartsWith(OwnAuthority, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The last part of a name the other app gave, with nothing in it that means something in a path.</summary>
    public static string CleanName(string? name)
    {
        var last = (name ?? "").Split('/', '\\')[^1];
        last = string.Concat(last.Select(c => char.IsControl(c) || c == ':' ? '_' : c)).Trim();
        return PhonePaths.IsValidName(last) ? last : "file";
    }

    /// <summary>Makes the files readable and returns their paths. Files without a size are read once to count it (the
    /// upload checks the size at the end), so call this off the UI thread.</summary>
    public IReadOnlyList<string> Add(IReadOnlyList<SharedFile> files)
    {
        var paths = new List<string>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            var clean = CleanName(f.Name);
            var name = clean;
            for (var n = 2; !taken.Add(name); n++) name = $"{Path.GetFileNameWithoutExtension(clean)} ({n}){Path.GetExtension(clean)}";
            var size = f.Size is >= 0 and var known ? known : Count(f.Open);
            lock (_gate)
            {
                var path = $"{Scheme}{++_next}/{name}";
                _files[path] = (name, size, f.Open);
                paths.Add(path);
            }
        }
        return paths;
    }

    /// <summary>0 when it can't be read: the upload then says why.</summary>
    private static long Count(Func<Stream> open)
    {
        try
        {
            using var s = open();
            var buffer = new byte[1 << 16];
            long total = 0;
            for (int n; (n = s.Read(buffer, 0, buffer.Length)) > 0;) total += n;
            return total;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException or NotSupportedException)
        {
            return 0;
        }
    }

    private static bool IsShared(string path) => path.StartsWith(Scheme, StringComparison.Ordinal);

    private (string Name, long Size, Func<Stream> Open)? Find(string path)
    {
        lock (_gate) return _files.TryGetValue(path, out var f) ? f : null;
    }

    public FsEntry? Stat(string path)
    {
        if (!IsShared(path)) return phone.Stat(path);
        return Find(path) is { } f ? new FsEntry(f.Name, path, false, f.Size, null, false) : null;
    }

    public Stream OpenRead(string path, long offset = 0)
    {
        if (!IsShared(path)) return phone.OpenRead(path, offset);
        if (Find(path) is not { } f) throw new FileNotFoundException("No such file.");
        Stream s;
        try { s = f.Open(); }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or FileNotFoundException)
        {
            throw new UnauthorizedAccessException(GoneText(f.Name), e);
        }
        if (offset == 0) return s;
        if (!s.CanSeek) { s.Dispose(); throw new ResumeNotSupportedException(path); }
        s.Seek(offset, SeekOrigin.Begin);
        return s;
    }

    public string FileName(string path) => IsShared(path) ? Find(path)?.Name ?? "" : phone.FileName(path);
    public string? Parent(string path) => IsShared(path) ? null : phone.Parent(path);
    public string? ResolveLink(string path) => IsShared(path) ? null : phone.ResolveLink(path);
    public string Combine(string folder, string name) => Phone(folder).Combine(folder, name);
    public IReadOnlyList<FsEntry> List(string folder) => Phone(folder).List(folder);
    public void CreateFolder(string path) => Phone(path).CreateFolder(path);
    public Stream OpenWrite(string path, FsWriteMode mode) => Phone(path).OpenWrite(path, mode);
    public Stream OpenWriteAt(string path, long offset) => Phone(path).OpenWriteAt(path, offset);
    public void SetLength(string path, long length) => Phone(path).SetLength(path, length);
    public void DeleteFile(string path) => Phone(path).DeleteFile(path);
    public void DeleteFolder(string path, bool recursive) => Phone(path).DeleteFolder(path, recursive);
    public void Move(string from, string to, bool overwrite)
    {
        Phone(to);
        Phone(from).Move(from, to, overwrite);
    }

    private IFileSystem Phone(string path) =>
        IsShared(path) ? throw new UnauthorizedAccessException("Shared files are read only.") : phone;
}
