using Ferry.App.Services;

namespace Ferry.App.ViewModels;

/// <summary>This computer's files. Empty path = "This PC" (drive list).</summary>
public sealed class LocalPaneViewModel(IDialogService dialogs) : FilePaneViewModel(dialogs)
{
    protected override Task<IReadOnlyList<FileEntryViewModel>> ListAsync(string path, CancellationToken ct) =>
        Task.Run(() => (IReadOnlyList<FileEntryViewModel>)(path.Length == 0 ? LocalFileSystem.Drives() : LocalFileSystem.List(path))
            .Select(e => new FileEntryViewModel(e.Name, e.FullPath, e.IsDirectory, e.Size, e.Modified)).ToList(), ct);

    protected override string? ParentOf(string path)
    {
        if (path.Length == 0) return null;
        var root = System.IO.Path.GetPathRoot(path);
        if (string.Equals(root?.TrimEnd('\\', '/'), path.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) return "";
        return Directory.GetParent(path.TrimEnd('\\', '/'))?.FullName ?? "";
    }

    protected override string Combine(string dir, string name) => System.IO.Path.Combine(dir, name);

    public override string TransferVerb => "Send";

    protected override IReadOnlyList<Breadcrumb> SplitPath(string path) => Breadcrumb.Windows(path);

    protected override Task CreateDirectoryCoreAsync(string path) => Task.Run(() => Directory.CreateDirectory(path));

    protected override Task RenameCoreAsync(string from, string to) => Task.Run(() =>
    {
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to, overwrite: false);
    });

    protected override Task DeleteCoreAsync(FileEntryViewModel entry) => Task.Run(() =>
    {
        if (entry.IsDirectory) Directory.Delete(entry.FullPath, recursive: true);
        else File.Delete(entry.FullPath);
    });
}
