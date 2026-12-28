using Avalonia.Controls;
using Ferry.App.ViewModels;

namespace Ferry.App.Views;

/// <summary>Its own window, not a dialog: a paired device may ask something in the main window while this is open.</summary>
public partial class AddDeviceWindow : Window
{
    public AddDeviceWindow() => InitializeComponent();

    private static AddDeviceWindow? _open;

    /// <summary>Shows the panel, or brings the open one forward. The pairing port closes with the window.</summary>
    public static void Open(Window owner, Func<AddDeviceViewModel> create)
    {
        if (_open is { } open) { open.Activate(); return; }
        var vm = create();
        var window = _open = new AddDeviceWindow { DataContext = vm, Icon = owner.Icon };
        window.Closed += (_, _) =>
        {
            _open = null;
            _ = vm.DisposeAsync().AsTask();
        };
        window.Show(owner);
        _ = vm.StartAsync(); // reports its own errors in the window
    }
}
