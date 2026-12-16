namespace Ferry.App.ViewModels;

/// <summary>One clickable part of a pane's path.</summary>
public sealed record Breadcrumb(string Label, string Path)
{
    /// <summary><c>C:\Users\x</c> → <c>C:</c>, <c>Users</c>, <c>x</c>; empty (the drive list) → none.</summary>
    public static IReadOnlyList<Breadcrumb> Windows(string path)
    {
        var parts = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return [];
        var crumbs = new List<Breadcrumb> { new(parts[0], parts[0] + "\\") };
        var acc = parts[0] + "\\";
        foreach (var part in parts.Skip(1))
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
