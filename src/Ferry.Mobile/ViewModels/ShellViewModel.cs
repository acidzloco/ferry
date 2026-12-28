using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.ViewModels;
using Ferry.Mobile.Services;

namespace Ferry.Mobile.ViewModels;

public enum MobileTab { Home, Files, Queue, Settings }

/// <summary>A page that handles Back itself first (Files: up one folder). False = it has nowhere to go back to.</summary>
public interface IBackTarget
{
    bool GoBack();
}

/// <summary>
/// The phone shell: four tabs, the full-screen viewer overlay and the Back rules — an open sheet is cancelled; the viewer
/// closes (its session says Bye); Files goes up one folder; the full-screen map closes;
/// any other tab goes to Home; on Home Android finishes the app.
/// Back never waits on the network.
/// </summary>
public sealed partial class ShellViewModel(MobileDialogService dialogs, IPlatform platform) : ObservableObject
{
    public MobileDialogService Dialogs { get; } = dialogs;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CurrentPage), nameof(IsHome), nameof(IsFiles), nameof(IsQueue), nameof(IsSettings))]
    public partial MobileTab Tab { get; set; } = MobileTab.Home;

    /// <summary>The screen viewer or the pairing scanner while it is open (covers the tabs); null otherwise.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasOverlay))] public partial object? Overlay { get; private set; }
    /// <summary>The map over the whole screen while it is open; null otherwise.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasOverlay))] public partial object? FullMap { get; set; }
    /// <summary>The tabs are covered.</summary>
    public bool HasOverlay => Overlay != null || FullMap != null;

    partial void OnFullMapChanged(object? value) => FitWindow();
    partial void OnTabChanged(MobileTab value) => FitWindow();

    private (Orientation Turns, bool Full)? _window;

    /// <summary>A remote screen and the full map turn with the phone, use the whole display and keep it on (a phone can
    /// stand there as a monitor). Home turns too, unless rotation is locked; everything else is portrait.</summary>
    private void FitWindow()
    {
        var full = FullMap != null || Overlay is ScreenViewerViewModel;
        var turns = full ? Orientation.Sensor : Tab == MobileTab.Home && Overlay == null ? Orientation.User : Orientation.Portrait;
        var old = _window;
        _window = (turns, full);
        if (old?.Turns != turns) platform.SetOrientation(turns);
        if ((old?.Full ?? false) != full) platform.SetFullScreen(full);
    }

    /// <summary>Home's answer to a turn of the phone (set by the composition): sideways it is the full map.</summary>
    public Action<bool>? HomeTurned { get; set; }

    /// <summary>The window is now wider than high (<paramref name="wide"/>), or upright again. Also called when it first shows.</summary>
    public void OnTurned(bool wide)
    {
        FitWindow();
        if (!wide || (IsHome && Overlay == null && !Dialogs.HasSheet)) HomeTurned?.Invoke(wide);
    }

    /// <summary>Ferry is on screen (not in the background).</summary>
    [ObservableProperty] public partial bool IsForeground { get; private set; } = true;
    public void OnForegrounded()
    {
        IsForeground = true;
        if (_window is { } w) platform.SetOrientation(w.Turns); // Android may have made a new activity
        (Overlay as ScanViewModel)?.OnBack();
    }

    /// <summary>Home's own Back handling: the full-screen map (set by the composition).</summary>
    public IBackTarget? HomeBack { get; set; }

    /// <summary>Files are still on their way (set by the composition): Back then leaves Ferry open behind the other apps.</summary>
    public Func<bool>? IsWorking { get; set; }

    /// <summary>The Files page's own Back handling (set by the composition).</summary>
    public IBackTarget? FilesBack { get; set; }

    public object? HomePage { get; set; }
    public object? FilesPage { get; set; }
    public object? QueuePage { get; set; }
    public object? SettingsPage { get; set; }

    public object? CurrentPage => Tab switch
    {
        MobileTab.Files => FilesPage,
        MobileTab.Queue => QueuePage,
        MobileTab.Settings => SettingsPage,
        _ => HomePage,
    };

    public bool IsHome => Tab == MobileTab.Home;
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
        if (Overlay is ScanViewModel)
        {
            _ = CloseScanAsync();
            return true;
        }
        if (HomeBack?.GoBack() == true) return true;
        if (Tab == MobileTab.Files && FilesBack?.GoBack() == true) return true;
        if (Tab != MobileTab.Home)
        {
            Tab = MobileTab.Home;
            return true;
        }
        if (IsWorking?.Invoke() == true)
        {
            // Finishing would end the permission to read shared files that still wait in Queue.
            platform.MoveToBack();
            return true;
        }
        return false;
    }

    /// <summary>Ferry went to the background: a remote screen isn't kept open unseen, nor a sign-in sheet it waits on.</summary>
    public void OnBackgrounded()
    {
        IsForeground = false;
        (Overlay as ScanViewModel)?.OnAway();
        if (Overlay is not ScreenViewerViewModel) return;
        Dialogs.CancelAll();
        _ = CloseViewerAsync();
    }

    /// <summary>Shows the pairing scanner and starts its camera.</summary>
    public async Task OpenScanAsync(ScanViewModel scan)
    {
        await CloseViewerAsync();
        await CloseScanAsync();
        Overlay = scan;
        FitWindow();
        scan.CloseRequested += () => { if (ReferenceEquals(Overlay, scan)) _ = CloseScanAsync(); };
        await scan.StartAsync();
    }

    /// <summary>Closes the scanner: the camera stops and an unfinished pairing is undone.</summary>
    public async Task CloseScanAsync()
    {
        if (Overlay is not ScanViewModel scan) return;
        Overlay = null;
        FitWindow();
        await scan.DisposeAsync();
    }

    /// <summary>Shows the viewer full screen (following the sensor) and connects; returns once it streams or failed.</summary>
    public async Task OpenViewerAsync(ScreenViewerViewModel viewer)
    {
        await CloseViewerAsync();
        await CloseScanAsync();
        Overlay = viewer;
        viewer.CloseRequested += () => { if (ReferenceEquals(Overlay, viewer)) _ = CloseViewerAsync(); };
        FitWindow();
        await viewer.StartAsync();
    }

    /// <summary>Closes the viewer: the page goes at once, the session says goodbye in the background.</summary>
    public async Task CloseViewerAsync()
    {
        if (Overlay is not ScreenViewerViewModel viewer) return;
        Overlay = null;
        FitWindow();
        await viewer.DisposeAsync();
    }
}
