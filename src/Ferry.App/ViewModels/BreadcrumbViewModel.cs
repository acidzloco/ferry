namespace Ferry.App.ViewModels;

/// <summary>One clickable part of a pane's path.</summary>
public sealed record Breadcrumb(string Label, string Path)
{
    /// <summary>
    /// <c>C:\Users\x</c> → <c>C:</c>, <c>Users</c>, <c>x</c>; <c>\\nas\share\games</c> → <c>\\nas\share</c>, <c>games</c>;
    /// empty (the drive list) → none. Every crumb's path is a full path.
    /// </summary>
    public static IReadOnlyList<Breadcrumb> Windows(string path)
    {
        var parts = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return [];
        var root = parts[0];
        var rest = parts.Skip(1);
        if ((path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)) && parts.Length >= 2)
        {
            root = $@"\\{parts[0]}\{parts[1]}"; // a network share: server and share go together
            rest = parts.Skip(2);
        }
        var crumbs = new List<Breadcrumb> { new(root, root + "\\") };
        var acc = root + "\\";
        foreach (var part in rest)
        {
            acc = System.IO.Path.Join(acc, part);
            crumbs.Add(new(part, acc));
        }
        return crumbs;
    }

    /// <summary><c>/data/games</c> → <c>/</c>, <c>data</c>, <c>games</c>; empty (not connected) → none.</summary>
    public static IReadOnlyList<Breadcrumb> Unix(string path)
    {
        if (path.Length == 0) return [];
        var crumbs = new List<Breadcrumb> { new("/", "/") };
        var acc = "";
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            acc += "/" + part;
            crumbs.Add(new(part, acc));
        }
        return crumbs;
    }
}
