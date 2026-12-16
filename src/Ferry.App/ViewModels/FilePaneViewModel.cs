using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;

namespace Ferry.App.ViewModels;

/// <summary>One side of the browser (local or remote): current folder, entries, file operations.</summary>
public abstract partial class FilePaneViewModel(IDialogService dialogs) : ObservableObject
{
    protected IDialogService Dialogs { get; } = dialogs;

    [ObservableProperty] public partial string Path { get; set; } = "";
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }

    public ObservableCollection<FileEntryViewModel> Entries { get; } = [];
    public ObservableCollection<FileEntryViewModel> Selected { get; } = [];

    /// <summary>The path as clickable parts, rebuilt whenever <see cref="Path"/> changes.</summary>
    public ObservableCollection<Breadcrumb> Breadcrumbs { get; } = [];

    /// <summary>What a file row's quick button says: "Send" here, "Get" on the server.</summary>
    public abstract string TransferVerb { get; }

    /// <summary>Set by Browse: queues these entries for the other side.</summary>
    public Func<IReadOnlyList<FileEntryViewModel>, Task>? TransferRequested { get; set; }

    /// <summary>The label of a row's quick button.</summary>
    public string QuickActionText(FileEntryViewModel entry) => entry.IsDirectory ? "Open" : TransferVerb;

    protected abstract IReadOnlyList<Breadcrumb> SplitPath(string path);

    partial void OnPathChanged(string value)
    {
        Breadcrumbs.Clear();
        foreach (var crumb in SplitPath(value)) Breadcrumbs.Add(crumb);
    }

    [RelayCommand]
    private Task GoToAsync(Breadcrumb? crumb) => crumb == null ? Task.CompletedTask : NavigateAsync(crumb.Path);

    /// <summary>A row's quick button: open a folder, send/get a file.</summary>
    [RelayCommand]
    private Task QuickActionAsync(FileEntryViewModel? entry) => entry switch
    {
        null => Task.CompletedTask,
        { IsDirectory: true } => NavigateAsync(entry.FullPath),
        _ => TransferRequested?.Invoke([entry]) ?? Task.CompletedTask,
    };

    protected abstract Task<IReadOnlyList<FileEntryViewModel>> ListAsync(string path, CancellationToken ct);
    /// <summary>Parent folder, or null when already at the top.</summary>
    protected abstract string? ParentOf(string path);
    protected abstract string Combine(string dir, string name);
    protected abstract Task CreateDirectoryCoreAsync(string path);
    protected abstract Task RenameCoreAsync(string from, string to);
    protected abstract Task DeleteCoreAsync(FileEntryViewModel entry);

    /// <summary>Errors a pane shows instead of crashing (disk, permissions, network).</summary>
    protected virtual bool IsExpected(Exception e) => e is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    /// <summary>Shows <paramref name="path"/>. On failure keeps the previous folder, sets <see cref="Error"/>, returns false.</summary>
    public async Task<bool> NavigateAsync(string path)
    {
        IsBusy = true;
        try
        {
            var list = await ListAsync(path, CancellationToken.None);
            Entries.Clear();
            foreach (var e in list.OrderBy(e => !e.IsDirectory).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
                Entries.Add(e);
            Selected.Clear();
            Path = path;
            Error = null;
            return true;
        }
        catch (Exception e) when (IsExpected(e))
        {
            OnFailure(e);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Empties the pane (e.g. after disconnecting).</summary>
    public virtual void Clear()
    {
        Entries.Clear();
        Selected.Clear();
        Path = "";
        Error = null;
    }

    /// <summary>Called for an expected failure; remote panes also mark themselves disconnected.</summary>
    protected virtual void OnFailure(Exception e) => Error = e.Message;

    [RelayCommand]
    private Task OpenAsync(FileEntryViewModel? entry) =>
        entry is { IsDirectory: true } ? NavigateAsync(entry.FullPath) : Task.CompletedTask;

    [RelayCommand]
    private Task UpAsync() => ParentOf(Path) is { } parent ? NavigateAsync(parent) : Task.CompletedTask;

    [RelayCommand]
    private Task RefreshAsync() => NavigateAsync(Path);

    [RelayCommand]
    private async Task NewFolderAsync()
    {
        var name = await Dialogs.PromptAsync("New folder", "New folder");
        if (!string.IsNullOrWhiteSpace(name)) await CreateFolderAsync(name.Trim());
    }

    [RelayCommand]
    private async Task RenameSelectedAsync()
    {
        if (Selected.Count != 1) return;
        var entry = Selected[0];
        var name = await Dialogs.PromptAsync("Rename", entry.Name);
        if (!string.IsNullOrWhiteSpace(name) && name != entry.Name) await RenameAsync(entry, name.Trim());
    }

    [RelayCommand]
    private Task DeleteSelectedAsync() => Selected.Count > 0 ? DeleteAsync(Selected.ToList()) : Task.CompletedTask;

    public Task CreateFolderAsync(string name) => RunAndRefreshAsync(() => CreateDirectoryCoreAsync(Combine(Path, name)));

    public Task RenameAsync(FileEntryViewModel entry, string newName) =>
        RunAndRefreshAsync(() => RenameCoreAsync(entry.FullPath, Combine(Path, newName)));

    public async Task DeleteAsync(IReadOnlyList<FileEntryViewModel> entries)
    {
        if (entries.Count == 0) return;
        var what = entries.Count == 1 ? $"\"{entries[0].Name}\"" : $"{entries.Count} items";
        if (!await Dialogs.ConfirmAsync("Delete", $"Delete {what}? This cannot be undone.")) return;
        await RunAndRefreshAsync(async () => { foreach (var e in entries) await DeleteCoreAsync(e); });
    }

    private async Task RunAndRefreshAsync(Func<Task> action)
    {
        string? error = null;
        try { await action(); }
        catch (Exception e) when (IsExpected(e)) { error = e.Message; }
        await NavigateAsync(Path);
        if (error != null) Error = error;
    }
}
