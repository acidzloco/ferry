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
            if (e.Key != Key.Enter || Pane is not { } pane) return;
            e.Handled = true;
            await pane.NavigateAsync(PathBox.Text?.Trim() ?? "");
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

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TitleProperty) TitleText.Text = Title;
        if (change.Property == EmptyPathTextProperty) PathBox.PlaceholderText = EmptyPathText;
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
