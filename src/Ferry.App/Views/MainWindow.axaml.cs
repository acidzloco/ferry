using Avalonia.Controls;
using Ferry.App.ViewModels;
using FluentAvalonia.UI.Controls;

namespace Ferry.App.Views;

public partial class MainWindow : Window
{
    private bool _syncing;

    public MainWindow()
    {
        InitializeComponent();
        Nav.SelectionChanged += (_, e) =>
        {
            if (_syncing || DataContext is not MainViewModel vm || e.SelectedItem is not FANavigationViewItem item) return;
            vm.SelectedPage = vm.Pages.First(p => p.Key == (string?)item.Tag);
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not MainViewModel vm) return;
        Nav.MenuItems.Clear();
        foreach (var p in vm.Pages)
            Nav.MenuItems.Add(new FANavigationViewItem
            {
                Content = p.Title,
                Tag = p.Key,
                IconSource = new FASymbolIconSource { Symbol = Enum.Parse<FASymbol>(p.Icon) },
            });
        vm.PropertyChanged += (_, a) => { if (a.PropertyName == nameof(MainViewModel.SelectedPage)) SyncSelection(vm); };
        SyncSelection(vm);
    }

    private void SyncSelection(MainViewModel vm)
    {
        _syncing = true;
        Nav.SelectedItem = Nav.MenuItems.OfType<FANavigationViewItem>().First(i => (string?)i.Tag == vm.SelectedPage.Key);
        PageHost.Content = PageFactory?.Invoke(vm.SelectedPage.Key);
        _syncing = false;
    }

    /// <summary>Creates the page control for a nav key (set by the composition root).</summary>
    public Func<string, Control?>? PageFactory { get; set; }
}
