using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.ViewModels;
using Ferry.Mobile.Services;

namespace Ferry.Mobile.ViewModels;

public enum MobileTab { Sites, Files, Queue, Settings }

/// <summary>A page that handles Back itself first (Files: up one folder). False = it has nowhere to go back to.</summary>
public interface IBackTarget
{
    bool GoBack();
}

/// <summary>
/// The phone shell: four tabs, the full-screen viewer overlay and the Back rules — an open sheet is cancelled; the viewer
/// closes (its session says Bye); Files goes up one folder; any other tab goes to Sites; on Sites Android finishes the app.
/// Back never waits on the network.
/// </summary>
public sealed partial class ShellViewModel(MobileDialogService dialogs, IPlatform platform) : ObservableObject
{
    public MobileDialogService Dialogs { get; } = dialogs;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CurrentPage), nameof(IsSites), nameof(IsFiles), nameof(IsQueue), nameof(IsSettings))]
    public partial MobileTab Tab { get; set; } = MobileTab.Sites;

    /// <summary>The screen viewer while it is open (covers the tabs); null otherwise.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasOverlay))] public partial object? Overlay { get; private set; }
    public bool HasOverlay => Overlay != null;

    /// <summary>The Files page's own Back handling (set by the composition).</summary>
    public IBackTarget? FilesBack { get; set; }

    public object? SitesPage { get; set; }
    public object? FilesPage { get; set; }
    public object? QueuePage { get; set; }
    public object? SettingsPage { get; set; }

    public object? CurrentPage => Tab switch
    {
        MobileTab.Files => FilesPage,
        MobileTab.Queue => QueuePage,
        MobileTab.Settings => SettingsPage,
        _ => SitesPage,
    };

    public bool IsSites => Tab == MobileTab.Sites;
    public bool IsFiles => Tab == MobileTab.Files;
    public bool IsQueue => Tab == MobileTab.Queue;
    public bool IsSettings => Tab == MobileTab.Settings;

    [RelayCommand]
    private void ShowTab(MobileTab tab) => Tab = tab;

    /// <summary>True = handled here; false = let Android finish the activity.</summary>
    public bool HandleBack()
    {
        if (Dialogs.CancelTop()) return true;
        if (Overlay is ScreenViewerViewModel)
        {
            _ = CloseViewerAsync();
            return true;
        }
        if (Tab == MobileTab.Files && FilesBack?.GoBack() == true) return true;
        if (Tab != MobileTab.Sites)
        {
            Tab = MobileTab.Sites;
            return true;
        }
        return false;
    }

    /// <summary>Ferry went to the background: a remote screen isn't kept open unseen, nor a sign-in sheet it waits on.</summary>
    public void OnBackgrounded()
    {
        if (Overlay is not ScreenViewerViewModel) return;
        Dialogs.CancelAll();
        _ = CloseViewerAsync();
    }

    /// <summary>Shows the viewer full screen (following the sensor) and connects; returns once it streams or failed.</summary>
    public async Task OpenViewerAsync(ScreenViewerViewModel viewer)
    {
        await CloseViewerAsync();
        Overlay = viewer;
        viewer.CloseRequested += () => { if (ReferenceEquals(Overlay, viewer)) _ = CloseViewerAsync(); };
        platform.SetOrientation(Orientation.Sensor);
        platform.SetFullScreen(true);
        await viewer.StartAsync();
    }

    /// <summary>Closes the viewer: the page goes at once, the session says goodbye in the background.</summary>
    public async Task CloseViewerAsync()
    {
        if (Overlay is not ScreenViewerViewModel viewer) return;
        Overlay = null;
        platform.SetFullScreen(false);
        platform.SetOrientation(Orientation.Portrait);
        await viewer.DisposeAsync();
    }
}
