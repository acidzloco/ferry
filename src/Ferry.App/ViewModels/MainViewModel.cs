using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Ferry.App.ViewModels;

public sealed record NavItem(string Key, string Title, string Icon);

public sealed partial class MainViewModel : ObservableObject
{
    public ObservableCollection<NavItem> Pages { get; } =
    [
        new("browse", "Browse", "Folder"),
        new("server", "Server", "Globe"),
        new("sites", "Sites", "Library"),
        new("settings", "Settings", "Settings"),
    ];

    [ObservableProperty]
    public partial NavItem SelectedPage { get; set; }

    public MainViewModel() => SelectedPage = Pages[0];
}
