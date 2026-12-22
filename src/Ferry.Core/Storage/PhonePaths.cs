namespace Ferry.Core.Storage;

/// <summary>Path rules for phone storage roots (<see cref="CompositeFileSystem"/>): a path is a root itself or
/// root + "/" + segments, and no segment may climb out, name a drive, or hide control characters.</summary>
public static class PhonePaths
{
    public const string SafScheme = "saf:";

    /// <summary>True for a path inside a granted SAF tree ("saf:&lt;key&gt;/…" — see <see cref="SafFileSystem"/>).</summary>
    public static bool IsSaf(string? path) => path != null && path.StartsWith(SafScheme, StringComparison.Ordinal);

    /// <summary>One path segment: not empty, not "." or "..", no '/', '\', ':', NUL/control characters (C0, DEL, C1).</summary>
    public static bool IsValidName(string name)
    {
        if (string.IsNullOrEmpty(name) || name is "." or "..") return false;
        foreach (var c in name)
            if (char.IsControl(c) || c is '/' or '\\' or ':') return false;
        return true;
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="rootPath"/> or lies under it with valid segments;
    /// <paramref name="relative"/> is "" for the root itself.</summary>
    public static bool TryRelative(string rootPath, string path, out string relative)
    {
        relative = "";
        if (string.Equals(path, rootPath, StringComparison.Ordinal)) return true;
        if (path.Length <= rootPath.Length + 1 || !path.StartsWith(rootPath, StringComparison.Ordinal) || path[rootPath.Length] != '/') return false;
        var rest = path[(rootPath.Length + 1)..];
        foreach (var segment in rest.Split('/'))
            if (!IsValidName(segment)) return false;
        relative = rest;
        return true;
    }
}
