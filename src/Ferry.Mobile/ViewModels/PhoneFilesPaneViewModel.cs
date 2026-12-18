using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Core.Storage;

namespace Ferry.Mobile.ViewModels;

/// <summary>
/// The phone side of Files: "" lists the granted folders (and Phone storage with All-files access); below that everything
/// goes through the composite, which refuses paths outside the roots. Storage calls run off the UI thread.
/// </summary>
public sealed class PhoneFilesPaneViewModel(IDialogService dialogs, Func<CompositeFileSystem> fs) : FilePaneViewModel(dialogs)
{
    public const string RootLabel = "Phone";

    public override string TransferVerb => "Upload";

    public bool IsAtRoot => Path.Length == 0;

    /// <summary>Back: up one folder (a granted folder's top goes to the root list). False at the root list.</summary>
    public bool GoUp()
    {
        if (IsAtRoot) return false;
        _ = NavigateAsync(ParentOf(Path) ?? "");
        return true;
    }

    protected override async Task<IReadOnlyList<FileEntryViewModel>> ListAsync(string path, CancellationToken ct)
    {
        var current = fs();
        if (path.Length == 0)
            return [.. current.Roots.Select(r => new FileEntryViewModel(r.Name, r.Path, true, 0, null))];
        var entries = await Task.Run(() => current.List(path), ct);
        return [.. entries.Select(e => new FileEntryViewModel(e.Name, e.Path, e.IsFolder, e.Size,
            e.ModifiedUtc is { } m ? new DateTimeOffset(DateTime.SpecifyKind(m, DateTimeKind.Utc)) : null))];
    }

    protected override string? ParentOf(string path)
    {
        if (path.Length == 0) return null;
        return fs().Parent(path) ?? ""; // a root's parent is the root list
    }

    protected override string Combine(string dir, string name) => fs().Combine(dir, name);

    protected override IReadOnlyList<Breadcrumb> SplitPath(string path)
    {
        var crumbs = new List<Breadcrumb> { new(RootLabel, "") };
        if (path.Length == 0) return crumbs;
        var current = fs();
        if (current.Roots.FirstOrDefault(r => path == r.Path || path.StartsWith(r.Path + "/", StringComparison.Ordinal)) is not { } root)
            return crumbs;
        crumbs.Add(new Breadcrumb(root.Name, root.Path));
        var walked = root.Path;
        foreach (var part in path[root.Path.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            walked += "/" + part;
            crumbs.Add(new Breadcrumb(part, walked));
        }
        return crumbs;
    }

    protected override Task CreateDirectoryCoreAsync(string path) => Task.Run(() => fs().CreateFolder(path));
    protected override Task RenameCoreAsync(string from, string to) => Task.Run(() => fs().Move(from, to, overwrite: false));
    protected override Task DeleteCoreAsync(FileEntryViewModel entry) => Task.Run(() =>
    {
        if (entry.IsDirectory) fs().DeleteFolder(entry.FullPath, recursive: true);
        else fs().DeleteFile(entry.FullPath);
    });
}
