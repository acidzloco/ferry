using Ferry.Core.Sites;

namespace Ferry.App.Services;

/// <summary>Which PS5s a server account feeds: its folder is, or contains, their staging folder.</summary>
public static class PushHints
{
    public static string? For(string rootPath, IEnumerable<Site> sites)
    {
        var root = Normalize(rootPath);
        if (root == null) return null;
        var names = sites
            .Where(s => s.Kind == SiteKind.PS5 && Normalize(s.StagingFolder) is { } staging
                && (staging + Path.DirectorySeparatorChar).StartsWith(root + Path.DirectorySeparatorChar, PathComparison))
            .Select(s => s.Name.StartsWith("PS5", StringComparison.OrdinalIgnoreCase) ? s.Name : "PS5 " + s.Name)
            .ToList();
        return names.Count == 0 ? null : "→ " + string.Join(", ", names);
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim())); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }
}
