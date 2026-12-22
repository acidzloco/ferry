using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Ferry.Core.Server;

/// <summary>
/// Which folders may be a server user's shared folder. A mistake in the Users dialog (or a hand-edited users.json)
/// must not expose the whole PC, and a shared user who can write must not be able to drop a script where Windows runs
/// it (Startup), where programs live, or into Ferry's own folder or settings. Paths are compared by where they really
/// lead: links, junctions and 8.3 short names are resolved first.
/// </summary>
public static class ShareRoot
{
    public const string Advice = @"Make a folder just for sharing (for example C:\FerryShare) and share that.";

    private enum Rule
    {
        /// <summary>The place itself, or any folder that contains it.</summary>
        NotThisOrAbove,
        /// <summary>The place itself, any folder that contains it, or anything inside it.</summary>
        NotThisAboveOrInside,
    }

    /// <summary>Null when <paramref name="root"/> may be shared, otherwise why not (one sentence, with advice).</summary>
    public static string? Problem(string root) => Problem(root, PathDirs());

    /// <param name="pathDirs">Directories searched for commands by bare name (the real PATH; a test supplies its own).</param>
    internal static string? Problem(string root, IEnumerable<string> pathDirs)
    {
        if (string.IsNullOrWhiteSpace(root)) return "No folder chosen.";
        string real;
        try { real = RealPath(root); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return "That folder path isn't valid.";
        }
        if (IsDriveRoot(real)) return $"{root} is a whole drive. {Advice}";
        foreach (var (place, what, rule) in Places(pathDirs))
        {
            string p;
            try { p = RealPath(place); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException) { continue; }
            if (IsSameOrInside(p, real) || (rule == Rule.NotThisAboveOrInside && IsSameOrInside(real, p)))
                return $"{root} can't be shared: it is or holds {what}. {Advice}";
        }
        return null;
    }

    /// <summary>The directories this process's PATH searches for a command by bare name (machine and user merged), quotes
    /// stripped, relative entries skipped.</summary>
    internal static IReadOnlyList<string> PathDirs()
    {
        var raw = Environment.GetEnvironmentVariable("PATH") ?? "";
        var list = new List<string>();
        foreach (var part in raw.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var d = part.Trim('"').TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (d.Length == 0 || !Path.IsPathFullyQualified(d)) continue;
            list.Add(d);
        }
        return list;
    }

    private static IEnumerable<(string Path, string What, Rule Rule)> Places(IEnumerable<string> pathDirs)
    {
        string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f, Environment.SpecialFolderOption.DoNotVerify);
        var profile = F(Environment.SpecialFolder.UserProfile);
        var local = F(Environment.SpecialFolder.LocalApplicationData);
        var list = new List<(string, string, Rule)>
        {
            (F(Environment.SpecialFolder.Windows), "the Windows folder", Rule.NotThisAboveOrInside),
            (F(Environment.SpecialFolder.ProgramFiles), "installed programs", Rule.NotThisAboveOrInside),
            (F(Environment.SpecialFolder.ProgramFilesX86), "installed programs", Rule.NotThisAboveOrInside),
            (F(Environment.SpecialFolder.CommonApplicationData), "settings shared by every user (ProgramData)", Rule.NotThisAboveOrInside),
            (F(Environment.SpecialFolder.CommonStartup), "the Startup folder (programs that run at sign-in)", Rule.NotThisAboveOrInside),
            (F(Environment.SpecialFolder.Startup), "the Startup folder (programs that run at sign-in)", Rule.NotThisAboveOrInside),
            (F(Environment.SpecialFolder.ApplicationData), "app settings (AppData)", Rule.NotThisAboveOrInside),
            (F(Environment.SpecialFolder.DesktopDirectory), "the Desktop", Rule.NotThisOrAbove),
            (F(Environment.SpecialFolder.CommonDesktopDirectory), "the Desktop", Rule.NotThisOrAbove),
            (local, "app data (AppData\\Local)", Rule.NotThisOrAbove),
            (profile, "your whole user folder", Rule.NotThisOrAbove),
            (AppContext.BaseDirectory, "Ferry itself", Rule.NotThisAboveOrInside),
        };
        var documents = F(Environment.SpecialFolder.MyDocuments);
        if (documents.Length > 0)
        {
            // Documents holds the PowerShell profiles (run at every pwsh start; files from FTP carry no
            // Mark-of-the-Web): Documents itself can't be shared, and nothing in the PowerShell folders.
            list.Add((documents, "your Documents folder (it holds PowerShell start-up scripts)", Rule.NotThisOrAbove));
            list.Add((Path.Combine(documents, "PowerShell"), "PowerShell start-up scripts and modules", Rule.NotThisAboveOrInside));
            list.Add((Path.Combine(documents, "WindowsPowerShell"), "PowerShell start-up scripts and modules", Rule.NotThisAboveOrInside));
        }
        if (profile.Length > 0)
            list.Add((Path.Combine(profile, ".ssh"), "SSH keys and settings (ssh config can run commands)", Rule.NotThisAboveOrInside));
        if (local.Length > 0)
        {
            // Per-user installed programs, and WindowsApps, which is on PATH (a planted python.exe would run).
            list.Add((Path.Combine(local, "Programs"), "installed programs", Rule.NotThisAboveOrInside));
            list.Add((Path.Combine(local, "Microsoft"), "Windows app files", Rule.NotThisAboveOrInside));
        }
        if (Path.GetDirectoryName(profile) is { Length: > 0 } users)
            list.Add((users, "every user's files", Rule.NotThisOrAbove));
        // Directories on PATH: a file dropped there is found by bare name from Win+R, a shell or a script
        // (git.bat, python.exe) — and a folder that *holds* a PATH directory lets the writer plant one there.
        foreach (var dir in pathDirs)
            if (dir.Length > 0) list.Add((dir, "a folder on PATH (a file dropped there runs by name from Win+R)", Rule.NotThisAboveOrInside));
        return list.Where(p => p.Item1.Length > 0);
    }

    private static readonly StringComparison Cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary><paramref name="path"/> is <paramref name="folder"/> or somewhere inside it.</summary>
    private static bool IsSameOrInside(string path, string folder) =>
        string.Equals(path, folder, Cmp)
        || path.StartsWith(folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar, Cmp);

    private static bool IsDriveRoot(string path) =>
        Path.GetPathRoot(path) is { Length: > 0 } r && string.Equals(Trim(r), path, Cmp);

    private static string Trim(string p)
    {
        var root = Path.GetPathRoot(p) ?? "";
        return p.Length > root.Length ? p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : p;
    }

    /// <summary>The full path the folder really leads to: the deepest existing part is resolved through links,
    /// junctions and short names; the part that doesn't exist yet is appended as written.</summary>
    internal static string RealPath(string path)
    {
        var full = Trim(Path.GetFullPath(path));
        var rest = new Stack<string>();
        var existing = full;
        while (!Directory.Exists(existing) && Path.GetDirectoryName(existing) is { } parent)
        {
            rest.Push(Path.GetFileName(existing));
            existing = parent;
        }
        var resolved = Directory.Exists(existing) ? Final(existing) : existing;
        while (rest.Count > 0) resolved = Path.Combine(resolved, rest.Pop());
        return Trim(resolved);
    }

    private static string Final(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            using var h = CreateFileW(folder, 0, 7 /* share read|write|delete */, 0, 3 /* OPEN_EXISTING */, 0x02000000 /* BACKUP_SEMANTICS */, 0);
            if (!h.IsInvalid)
            {
                var buffer = new StringBuilder(1024);
                var n = GetFinalPathNameByHandleW(h, buffer, buffer.Capacity, 0);
                if (n > 0 && n < buffer.Capacity)
                {
                    var s = buffer.ToString();
                    if (s.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + s[8..];
                    if (s.StartsWith(@"\\?\", StringComparison.Ordinal)) return s[4..];
                    return s;
                }
            }
            return folder;
        }
        var info = new DirectoryInfo(folder);
        return info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? info.FullName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, int length, uint flags);
}
