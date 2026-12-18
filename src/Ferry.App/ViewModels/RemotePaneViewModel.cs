using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;

namespace Ferry.App.ViewModels;

/// <summary>The server's files, browsed over the connection's single browse session. Paths are "/"-separated.</summary>
public sealed partial class RemotePaneViewModel(ConnectionViewModel connection, IDialogService dialogs) : FilePaneViewModel(dialogs)
{
    public ConnectionViewModel Connection { get; } = connection;

    [ObservableProperty] public partial bool IsDisconnected { get; set; }

    public override void Clear()
    {
        base.Clear();
        IsDisconnected = false;
    }

    protected override bool IsExpected(Exception e) => RemoteErrors.IsExpected(e);

    protected override void OnFailure(Exception e)
    {
        if (Connection.IsConnected && !Connection.IsBrowserAlive)
        {
            IsDisconnected = true;
            Error = "Disconnected — " + RemoteErrors.Describe(e);
        }
        else
        {
            Error = RemoteErrors.Describe(e);
        }
    }

    [RelayCommand]
    private async Task ReconnectAsync()
    {
        if (!await Connection.ReconnectBrowserAsync(CancellationToken.None))
        {
            Error = "Disconnected — " + Connection.Error;
            return;
        }
        IsDisconnected = false;
        await NavigateAsync(Path.Length == 0 ? "/" : Path);
    }

    protected override async Task<IReadOnlyList<FileEntryViewModel>> ListAsync(string path, CancellationToken ct)
    {
        var list = await Connection.UseBrowserAsync(r => r.ListAsync(path, ct));
        IsDisconnected = false;
        return list.Select(e => new FileEntryViewModel(e.Name, e.FullPath, e.IsDirectory, e.Size, e.Modified)).ToList();
    }

    protected override string? ParentOf(string path)
    {
        var trimmed = path.TrimEnd('/');
        if (trimmed.Length == 0) return null;
        var i = trimmed.LastIndexOf('/');
        return i <= 0 ? "/" : trimmed[..i];
    }

    protected override string Combine(string dir, string name) => dir.TrimEnd('/') + "/" + name;

    public override string TransferVerb => "Get";

    protected override IReadOnlyList<Breadcrumb> SplitPath(string path) => Breadcrumb.Unix(path);

    protected override Task CreateDirectoryCoreAsync(string path) => Connection.UseBrowserAsync(r => r.CreateDirectoryAsync(path, CancellationToken.None));

    protected override Task RenameCoreAsync(string from, string to) => Connection.UseBrowserAsync(r => r.RenameAsync(from, to, CancellationToken.None));

    protected override Task DeleteCoreAsync(FileEntryViewModel entry) => Connection.UseBrowserAsync(r => entry.IsDirectory
        ? r.DeleteDirectoryAsync(entry.FullPath, recursive: true, CancellationToken.None)
        : r.DeleteFileAsync(entry.FullPath, CancellationToken.None));
}
