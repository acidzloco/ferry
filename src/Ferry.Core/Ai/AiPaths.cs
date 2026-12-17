using Ferry.Core.Server;

namespace Ferry.Core.Ai;

/// <summary>The path rules for anything an AI names. Paths are relative to a location's root and use '/'. Anything
/// that could climb out, alias something else or hide in a popup is refused — never "cleaned up".</summary>
public static class AiPaths
{
    private static readonly System.Buffers.SearchValues<char> InvalidLocal = System.Buffers.SearchValues.Create("<>\"|?*");

    /// <summary>The path's segments ("" and "/" = the root). One leading and one trailing '/' are ignored.</summary>
    /// <exception cref="AiRefusedException">Any rule broken: '..', '.', an empty segment, '\', ':', a control or
    /// format character; locally also device names, a trailing dot or space and characters Windows forbids.</exception>
    public static IReadOnlyList<string> Segments(string relative, bool local)
    {
        ArgumentNullException.ThrowIfNull(relative);
        var p = relative;
        if (p.StartsWith('/')) p = p[1..];
        if (p.EndsWith('/')) p = p[..^1];
        if (p.Length == 0) return [];
        var parts = p.Split('/');
        foreach (var seg in parts)
            if (!Allowed(seg, local)) throw new AiRefusedException(AiText.OutsideReach);
        return parts;
    }

    private static bool Allowed(string seg, bool local)
    {
        if (seg.Length == 0 || seg is "." or "..") return false;
        foreach (var c in seg)
            if (c is '\\' or ':' || SafeText.IsHidden(c)) return false;
        if (!local) return true;
        if (seg.EndsWith('.') || seg.EndsWith(' ')) return false;
        if (seg.AsSpan().IndexOfAny(InvalidLocal) >= 0) return false;
        return !VirtualFileSystem.IsDeviceName(seg);
    }

    /// <summary>A remote path: <paramref name="remoteRoot"/> with the (already checked) segments below it.</summary>
    public static string RemoteJoin(string remoteRoot, IReadOnlyList<string> segments)
    {
        var root = remoteRoot.TrimEnd('/');
        if (segments.Count == 0) return root.Length == 0 ? "/" : root;
        return root + "/" + string.Join('/', segments);
    }
}
