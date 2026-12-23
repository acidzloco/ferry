using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Ferry.Mobile.ViewModels;

namespace Ferry.Mobile.Views;

/// <summary>The live map on top, the devices below. A tap on a device opens its files.</summary>
public partial class HomeView : UserControl
{
    public HomeView() => InitializeComponent();

    private HomeViewModel? Vm => DataContext as HomeViewModel;

    private void OnDeviceTapped(object? sender, TappedEventArgs e)
    {
        // Its own buttons are not a tap on the row.
        for (var v = e.Source as Visual; v != null && v != sender; v = v.GetVisualParent())
            if (v is Button) return;
        if ((sender as Control)?.DataContext is HomeDeviceViewModel d) Vm?.Sites.ConnectCommand.Execute(d.Row);
    }

    private void OnScreenClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is HomeDeviceViewModel d) Vm?.Sites.ViewScreenCommand.Execute(d.Row);
    }

    private void OnMenuOpening(object? sender, EventArgs e)
    {
        if (sender is not MenuFlyout menu || Vm?.Sites is not { } sites) return;
        foreach (var item in menu.Items.OfType<MenuItem>())
            item.Command = (item.Tag as string) switch
            {
                "edit" => sites.EditCommand,
                "check" => sites.CheckCommand,
                "delete" => sites.DeleteCommand,
                "play" => sites.LaunchPlayCommand,
                "rustdesk" => sites.LaunchRustDeskCommand,
                _ => item.Command,
            };
    }
}
