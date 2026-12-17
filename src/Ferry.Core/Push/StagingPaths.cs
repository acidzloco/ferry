using System.Text;

namespace Ferry.Core.Push;

public static class StagingPaths
{
    public const string DefaultRoot = @"C:\FerryStaging";

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>A site name made safe as one Windows folder name.</summary>
    public static string Sanitize(string siteName)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat("<>:\"/\\|?*").ToHashSet();
        var sb = new StringBuilder(siteName.Length);
        foreach (var c in siteName) sb.Append(char.IsControl(c) || invalid.Contains(c) ? '_' : c);
        var name = sb.ToString().Trim().TrimEnd('.', ' ').Trim();
        if (name.Trim('.').Length == 0) return "PS5";
        var stem = name.Split('.')[0].TrimEnd(' ');
        return Reserved.Contains(stem) ? name + "_" : name;
    }

    public static string DefaultFor(string siteName) => Path.Combine(DefaultRoot, Sanitize(siteName));
}
