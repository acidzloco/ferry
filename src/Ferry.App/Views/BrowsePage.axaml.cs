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
        SizeChanged += (_, e) =>
        {
            ArrangeQuickConnect(e.NewSize.Width);
            if (Vm is { } vm) SizeQueue(vm.Queue.HasRows);
        };
        DataContextChanged += (_, _) =>
        {
            if (Vm is not { } vm) return;
            vm.Queue.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(QueueViewModel.HasRows)) SizeQueue(vm.Queue.HasRows);
            };
            SizeQueue(vm.Queue.HasRows);
        };
    }

    /// <summary>Below this width the quick-connect fields take two rows.</summary>
    public const double OneRowWidth = 1000;

    private void ArrangeQuickConnect(double width)
    {
        var narrow = width < OneRowWidth;
        QuickConnectGrid.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(2, GridUnitType.Star);
        QuickConnectGrid.ColumnSpacing = narrow ? 0 : 8;
        Grid.SetColumn(WhoGrid, narrow ? 0 : 1);
        Grid.SetRow(WhoGrid, narrow ? 1 : 0);
    }

    private GridLength _queueHeight = new(220);

    /// <summary>
    /// No transfers: the queue shrinks to a thin bar (and remembers the height the user dragged it to).
    /// With transfers it never takes more than <see cref="QueueShare"/> of the page, so files stay visible in a small window.
    /// </summary>
    private void SizeQueue(bool hasRows)
    {
        var row = Layout.RowDefinitions[4];
        if (row.Height.IsAbsolute && QueueSplitter.IsVisible) _queueHeight = row.Height;
        QueueSplitter.IsVisible = hasRows;
        if (!hasRows) { row.Height = GridLength.Auto; return; }
        var cap = Bounds.Height > 0 ? Math.Max(QueueMinHeight, Bounds.Height * QueueShare) : _queueHeight.Value;
        row.Height = new GridLength(Math.Min(_queueHeight.Value, cap));
    }

    public const double QueueShare = 0.28;
    private const double QueueMinHeight = 100;

    private BrowseViewModel? Vm => DataContext as BrowseViewModel;

    /// <summary>Local files/folders (from the left pane or Explorer) dropped on the server pane: upload them.</summary>
    internal Task HandleRemoteDropAsync(IReadOnlyList<string> localPaths) =>
        Vm is { } vm ? vm.UploadPathsAsync(localPaths, vm.Remote.Path) : Task.CompletedTask;

    /// <summary>Server entries dropped on the local pane: download them into the open folder.</summary>
    internal Task HandleLocalDropAsync(FileDrag drag) =>
        Vm is { } vm ? vm.DownloadEntriesAsync(drag.Entries, vm.Local.Path) : Task.CompletedTask;
}
