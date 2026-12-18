using Avalonia.Controls;
using Avalonia.Input;
using Ferry.Mobile.ViewModels;

namespace Ferry.Mobile.Views;

/// <summary>Phone | Remote files. Tap = open / select; long-press (or a mouse right-click) = multi-select.</summary>
public partial class FilesView : UserControl
{
    public FilesView() => InitializeComponent();

    private FilesViewModel? Vm => DataContext as FilesViewModel;

    private void OnRowTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is EntryRow row) Vm?.Tap(row.Entry);
    }

    private void OnRowHolding(object? sender, HoldingRoutedEventArgs e)
    {
        if (e.HoldingState == HoldingState.Started && (sender as Control)?.DataContext is EntryRow row) Vm?.LongPress(row.Entry);
    }

    private void OnRowContext(object? sender, ContextRequestedEventArgs e)
    {
        if ((sender as Control)?.DataContext is EntryRow row) Vm?.LongPress(row.Entry);
        e.Handled = true;
    }
}
