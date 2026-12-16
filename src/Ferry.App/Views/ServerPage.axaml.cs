using System.ComponentModel;
using Avalonia.Controls;
using Ferry.App.ViewModels;

namespace Ferry.App.Views;

public partial class ServerPage : UserControl
{
    private bool _syncing;

    public ServerPage()
    {
        InitializeComponent();
        ServerToggle.IsCheckedChanged += async (_, _) =>
        {
            if (_syncing || DataContext is not ServerViewModel vm) return;
            if (ServerToggle.IsChecked == true) await vm.StartCommand.ExecuteAsync(null);
            else await vm.StopCommand.ExecuteAsync(null);
            Sync(vm);
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not ServerViewModel vm) return;
        vm.PropertyChanged += (_, a) => { if (a.PropertyName == nameof(ServerViewModel.IsRunning)) Sync(vm); };
        Sync(vm);
    }

    private void Sync(ServerViewModel vm)
    {
        _syncing = true;
        ServerToggle.IsChecked = vm.IsRunning;
        _syncing = false;
    }
}
