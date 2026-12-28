using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Threading;
using Ferry.App.ViewModels;

namespace Ferry.App.Views;

/// <summary>
/// Makes a running screen-sharing session impossible to miss: the always-on-top banner and the tray tooltip say who is
/// watching, for as long as they watch. Needed because "Only my allowed devices" lets a paired device in without a dialog.
/// </summary>
public sealed class SharingIndicator : IDisposable
{
    private readonly RemoteScreenViewModel _screen;
    private readonly Action<string?> _setTooltip;

    public SharingIndicator(RemoteScreenViewModel screen, Action<string?> setTooltip)
    {
        _screen = screen;
        _setTooltip = setTooltip;
        screen.PropertyChanged += OnChanged;
        screen.Viewers.CollectionChanged += OnViewers;
        Dispatcher.UIThread.Post(Update);
    }

    public SharingBannerWindow? Banner { get; private set; }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RemoteScreenViewModel.IsSharing) or nameof(RemoteScreenViewModel.SessionText))
            Dispatcher.UIThread.Post(Update);
    }

    private void OnViewers(object? sender, NotifyCollectionChangedEventArgs e) => Dispatcher.UIThread.Post(Update);

    private void Update()
    {
        if (_screen.IsSharing)
        {
            if (Banner == null)
            {
                Banner = new SharingBannerWindow { DataContext = _screen };
                Banner.Closed += (s, _) => { if (ReferenceEquals(Banner, s)) Banner = null; }; // the user may close it
                Banner.Show();
            }
            Banner.Refresh(_screen);
            _setTooltip($"Ferry — {_screen.SessionText}");
        }
        else
        {
            var banner = Banner;
            Banner = null;
            banner?.Close();
            _setTooltip(null);
        }
    }

    public void Dispose()
    {
        _screen.PropertyChanged -= OnChanged;
        _screen.Viewers.CollectionChanged -= OnViewers;
        Banner?.Close();
        Banner = null;
    }
}
