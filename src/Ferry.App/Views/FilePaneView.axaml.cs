using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Ferry.App.ViewModels;

namespace Ferry.App.Views;

/// <summary>Entries dragged from one pane to the other (never leaves this process).</summary>
public sealed record FileDrag(FilePaneViewModel Source, IReadOnlyList<FileEntryViewModel> Entries);

public partial class FilePaneView : UserControl
{
    internal static readonly DataFormat<FileDrag> DragFormat = DataFormat.CreateInProcessFormat<FileDrag>("ferry-entries");

    private PointerPressedEventArgs? _pressed;
    private Point _pressedAt;

    public FilePaneView()
    {
        InitializeComponent();
        List.SelectionChanged += (_, _) => SyncSelection();
        List.DoubleTapped += async (_, _) =>
        {
            if (Pane is { } pane && List.SelectedItem is FileEntryViewModel { IsDirectory: true } entry)
                await pane.OpenCommand.ExecuteAsync(entry);
        };
        PathBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; ShowPathBox(false); return; }
            if (e.Key != Key.Enter || Pane is not { } pane) return;
            e.Handled = true;
            if (await pane.NavigateAsync(PathBox.Text?.Trim() ?? "")) ShowPathBox(false);
        };
        PathBox.LostFocus += (_, _) => ShowPathBox(false);
        EditPathButton.Click += (_, _) => ShowPathBox(!PathBox.IsVisible);
        // A narrow pane drops the MODIFIED column so names keep their room.
        SizeChanged += (_, e) => Classes.Set("narrow", e.NewSize.Width < NarrowWidth);
        // Keep the deepest folder in view: scroll the crumb bar to its end whenever it grows or shrinks.
        CrumbScroller.ScrollChanged += (_, e) =>
        {
            if (e.ExtentDelta.X != 0 || e.ViewportDelta.X != 0) ScrollCrumbsToEnd();
        };
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        // Keyboard shortcuts must work even in an empty folder (an empty list has nothing focusable).
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!IsKeyboardFocusWithin && e.Source is not TextBox) Focus();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        List.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(List).Properties.IsLeftButtonPressed)
            {
                _pressed = e;
                _pressedAt = e.GetPosition(List);
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        List.AddHandler(PointerReleasedEvent, (_, _) => _pressed = null, RoutingStrategies.Tunnel, handledEventsToo: true);
        List.AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        Root.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        Root.AddHandler(DragDrop.DropEvent, OnDrop);
    }

    public static readonly StyledProperty<string> TitleProperty = AvaloniaProperty.Register<FilePaneView, string>(nameof(Title), "");

    public string Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public static readonly StyledProperty<string> EmptyPathTextProperty = AvaloniaProperty.Register<FilePaneView, string>(nameof(EmptyPathText), "");

    /// <summary>Shown in the path box when the path is empty ("This PC" for the local pane).</summary>
    public string EmptyPathText
    {
        get => GetValue(EmptyPathTextProperty);
        set => SetValue(EmptyPathTextProperty, value);
    }

    /// <summary>Raised when entries from the other pane are dropped here.</summary>
    public event Func<FileDrag, Task>? EntriesDropped;

    /// <summary>Raised when files or folders from Windows Explorer are dropped here.</summary>
    public event Func<IReadOnlyList<string>, Task>? FilesDropped;

    private FilePaneViewModel? Pane => DataContext as FilePaneViewModel;

    /// <summary>Below this width the pane hides the MODIFIED column.</summary>
    public const double NarrowWidth = 470;

    private void ScrollCrumbsToEnd() =>
        CrumbScroller.Offset = new Vector(Math.Max(0, CrumbScroller.Extent.Width - CrumbScroller.Viewport.Width), 0);

    /// <summary>Swaps the crumb bar for a box to type a path into (Enter goes, Esc cancels).</summary>
    internal void ShowPathBox(bool show)
    {
        PathBox.IsVisible = show;
        CrumbScroller.IsVisible = !show;
        if (!show) return;
        PathBox.Text = Pane?.Path;
        PathBox.Focus();
        PathBox.SelectAll();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TitleProperty) TitleText.Text = Title;
        if (change.Property == EmptyPathTextProperty)
        {
            PathBox.PlaceholderText = EmptyPathText;
            EmptyCrumb.Text = EmptyPathText;
        }
    }

    private void SyncSelection()
    {
        if (Pane is not { } pane) return;
        pane.Selected.Clear();
        foreach (var item in List.SelectedItems?.OfType<FileEntryViewModel>() ?? []) pane.Selected.Add(item);
    }

    internal async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (Pane is not { } pane || e.Source is TextBox) return;
        switch (e.Key)
        {
            case Key.F5: e.Handled = true; await pane.RefreshCommand.ExecuteAsync(null); break;
            case Key.Delete: e.Handled = true; await pane.DeleteSelectedCommand.ExecuteAsync(null); break;
            case Key.F2: e.Handled = true; await pane.RenameSelectedCommand.ExecuteAsync(null); break;
            case Key.Back: e.Handled = true; await pane.UpCommand.ExecuteAsync(null); break;
            case Key.Enter when List.SelectedItem is FileEntryViewModel entry:
                e.Handled = true;
                await pane.OpenCommand.ExecuteAsync(entry);
                break;
        }
    }

    private async void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pressed is not { } pressed || Pane is not { } pane || pane.Selected.Count == 0) return;
        var d = e.GetPosition(List) - _pressedAt;
        if (Math.Abs(d.X) < 6 && Math.Abs(d.Y) < 6) return;
        _pressed = null;
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(DragFormat, new FileDrag(pane, pane.Selected.ToList())));
        await DragDrop.DoDragDropAsync(pressed, data, DragDropEffects.Copy);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var fromOtherPane = e.DataTransfer.TryGetValue(DragFormat) is { } drag && drag.Source != Pane;
        e.DragEffects = fromOtherPane || e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(DragFormat) is { } drag)
        {
            if (drag.Source != Pane && EntriesDropped != null) await EntriesDropped(drag);
            return;
        }
        var paths = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList() ?? [];
        if (paths.Count > 0 && FilesDropped != null) await FilesDropped(paths);
    }
}
