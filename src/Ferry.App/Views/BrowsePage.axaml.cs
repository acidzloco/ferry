using Avalonia.Controls;
using Ferry.App.ViewModels;

namespace Ferry.App.Views;

public partial class BrowsePage : UserControl
{
    public BrowsePage()
    {
        InitializeComponent();
        RemotePane.FilesDropped += HandleRemoteDropAsync;
        RemotePane.EntriesDropped += drag => HandleRemoteDropAsync(drag.Entries.Select(e => e.FullPath).ToList());
        LocalPane.EntriesDropped += HandleLocalDropAsync;
    }

    private BrowseViewModel? Vm => DataContext as BrowseViewModel;

    /// <summary>Local files/folders (from the left pane or Explorer) dropped on the server pane: upload them.</summary>
    internal Task HandleRemoteDropAsync(IReadOnlyList<string> localPaths) =>
        Vm is { } vm ? vm.UploadPathsAsync(localPaths, vm.Remote.Path) : Task.CompletedTask;

    /// <summary>Server entries dropped on the local pane: download them into the open folder.</summary>
    internal Task HandleLocalDropAsync(FileDrag drag) =>
        Vm is { } vm ? vm.DownloadEntriesAsync(drag.Entries, vm.Local.Path) : Task.CompletedTask;
}
