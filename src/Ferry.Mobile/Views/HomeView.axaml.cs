using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Ferry.Mobile.ViewModels;

namespace Ferry.Mobile.Views;

/// <summary>The live map on top, the devices below (beside it when the phone is sideways). A tap on a device opens its files.</summary>
public partial class HomeView : UserControl
{
    public HomeView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            var wide = e.NewSize.Width > e.NewSize.Height;
            Root.RowDefinitions = new RowDefinitions(wide ? "*" : "43*,57*");
            Root.ColumnDefinitions = new ColumnDefinitions(wide ? "55*,45*" : "*");
            Grid.SetRow(DeviceList, wide ? 0 : 1);
            Grid.SetColumn(DeviceList, wide ? 1 : 0);
        };
    }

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
        if (sender is not MenuFlyout menu || Vm is not { } vm) return;
        var sites = vm.Sites;
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (item.Tag is "ship" && item.CommandParameter is Ferry.App.ViewModels.SiteRowViewModel row)
            {
                var current = vm.Map.ResolveShip(row.Site.Id, row.Site.Kind);
                item.Header = $"Fleet ship · {current.Label}";
                item.Items.Clear();
                foreach (var ship in vm.Map.Theme.Manifest.Ships)
                {
                    var shipId = ship.Id;
                    var isCurrent = string.Equals(shipId, current.Id, StringComparison.OrdinalIgnoreCase);
                    var sub = new MenuItem { Header = (isCurrent ? "✓ " : "") + ship.Label };
                    sub.Click += (_, _) => vm.ChooseDeviceShip(row.Site.Id, shipId);
                    item.Items.Add(sub);
                }
                continue;
            }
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
}
