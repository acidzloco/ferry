using Ferry.Core.Server;
using Ferry.Core.Sites;

namespace Ferry.Core.Ai;

/// <summary>A local folder the owner opened to AI helpers (read-only unless the owner says otherwise).</summary>
public sealed record AiFolder(string Name, string Path, bool ReadOnly = true);

/// <summary>A place an AI may name: "local:&lt;folder name&gt;" or "site:&lt;site name&gt;".</summary>
public abstract record AiLocation(string Token, bool ReadOnly);

public sealed record AiLocalLocation(AiFolder Folder, string RealRoot) : AiLocation("local:" + Folder.Name, Folder.ReadOnly);

/// <summary>A saved site marked for AI helpers, confined to <paramref name="RemoteRoot"/> on that site.</summary>
public sealed record AiSiteLocation(Site Site, string RemoteRoot) : AiLocation("site:" + Site.Name, false);

/// <summary>What the AI can reach at all: the owner's AI folders and the saved sites marked for AI (with their AI folder
/// on the site). Both lists start empty. Read live, so a change in Settings applies to the next call.</summary>
public sealed class AiReach(Func<IReadOnlyList<AiFolder>> folders, Func<IReadOnlyList<Site>> sites)
{
    public AiLocation Resolve(string location)
    {
        ArgumentNullException.ThrowIfNull(location);
        if (location.StartsWith("local:", StringComparison.Ordinal))
        {
            var name = location["local:".Length..];
            if (folders().FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal)) is { } f)
                return new AiLocalLocation(f, ShareRoot.RealPath(f.Path));
        }
        else if (location.StartsWith("site:", StringComparison.Ordinal))
        {
            var name = location["site:".Length..];
            if (sites().FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal)) is { } s && IsAiSite(s))
                return new AiSiteLocation(s, s.AiRemoteFolder!.Trim());
        }
        throw new AiRefusedException(AiText.OutsideReach);
    }

    public IReadOnlyList<AiLocation> All() =>
    [
        .. folders().Select(f => (AiLocation)new AiLocalLocation(f, ShareRoot.RealPath(f.Path))),
        .. sites().Where(IsAiSite).Select(s => (AiLocation)new AiSiteLocation(s, s.AiRemoteFolder!.Trim())),
    ];

    private static bool IsAiSite(Site s) => s.AiEnabled && !string.IsNullOrWhiteSpace(s.AiRemoteFolder);

    private const string OneDriveProblem = "OneDrive folders can't be AI folders yet";

    /// <summary>Null when <paramref name="path"/> may become an AI folder; otherwise why not. Same refusals as the FTP
    /// share, plus OneDrive and cloud placeholders (their reparse points aren't trusted by the jail yet — AUDIT.md).</summary>
    public static string? FolderProblem(string path)
    {
        if (ShareRoot.Problem(path) is { } problem) return problem;
        var real = ShareRoot.RealPath(path);
        foreach (var name in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
        {
            if (Environment.GetEnvironmentVariable(name) is not { Length: > 0 } od) continue;
            string odReal;
            try { odReal = ShareRoot.RealPath(od); } catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { continue; }
            if (IsSameOrInside(real, odReal)) return OneDriveProblem;
        }
        for (var d = real; d != null; d = System.IO.Path.GetDirectoryName(d))
        {
            try
            {
                if (!Directory.Exists(d)) continue;
                var info = new DirectoryInfo(d);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.LinkTarget == null) return OneDriveProblem;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return OneDriveProblem; }
        }
        return null;
    }

    private static bool IsSameOrInside(string path, string folder)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var f = folder.TrimEnd(System.IO.Path.DirectorySeparatorChar);
        return string.Equals(path, f, cmp) || path.StartsWith(f + System.IO.Path.DirectorySeparatorChar, cmp);
    }
}
