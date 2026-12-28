using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;
using Ferry.Mobile.Services;
using Ferry.Screen.Auth;
using Ferry.Screen.Pairing;

namespace Ferry.Mobile.ViewModels;

public enum ScanStep { Starting, Scanning, Confirm, Busy, Done, Ended }

/// <summary>What this phone can give the PC it pairs with.</summary>
/// <param name="Folder">The folder shared under Settings, as an account root; null = none chosen yet.</param>
/// <param name="FolderName">Its name for people.</param>
/// <param name="CanShareScreen">This phone can share its screen at all.</param>
/// <param name="ScreenOn">Its screen is being shared right now.</param>
public sealed record PhoneOffer(string? Folder, string? FolderName, int FilesPort, bool CanShareScreen, bool ScreenOn, int ScreenPort, bool FilesOn);

/// <summary>"Scan to pair a PC": reads the code a PC shows, asks once here, then waits for Allow on the PC. The camera runs
/// only while <see cref="IsScanning"/> and Ferry is in front; its pictures stay in memory.</summary>
public sealed partial class ScanViewModel : ObservableObject, IAsyncDisposable
{
    private static readonly TimeSpan CheckLimit = TimeSpan.FromSeconds(20);

    private readonly PairingContext _pairing;
    private readonly IQrCamera _camera;
    private readonly PhoneOffer _offer;
    private readonly IUiDispatcher _ui;
    private readonly Action _paired;
    private readonly Action _byHand;
    /// <summary>Starts sharing this screen; null = it runs, else what went wrong.</summary>
    private readonly Func<Task<string?>> _startScreen;
    private readonly CancellationTokenSource _closed = new();
    private readonly Lock _gate = new();
    private IDisposable? _running;
    private int _run;
    private int _showing;
    private bool _away;
    private PairingInvite? _invite;

    public ScanViewModel(PairingContext pairing, IQrCamera camera, PhoneOffer offer, IUiDispatcher ui, Action paired, Action byHand,
        Func<Task<string?>> startScreen)
    {
        _pairing = pairing;
        _camera = camera;
        _offer = offer;
        _ui = ui;
        _paired = paired;
        _byHand = byHand;
        _startScreen = startScreen;
        GiveFiles = offer.Folder != null; // on only when the owner already set this phone up to share
        GiveScreen = offer is { CanShareScreen: true, ScreenOn: true };
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsScanning), nameof(IsConfirm), nameof(IsBusy), nameof(IsDone), nameof(IsEnded), nameof(IsMessage))]
    public partial ScanStep Step { get; private set; } = ScanStep.Starting;
    public bool IsScanning => Step == ScanStep.Scanning;
    public bool IsConfirm => Step == ScanStep.Confirm;
    public bool IsBusy => Step is ScanStep.Busy or ScanStep.Starting;
    public bool IsDone => Step == ScanStep.Done;
    public bool IsEnded => Step == ScanStep.Ended;
    public bool IsMessage => Step != ScanStep.Scanning;

    [ObservableProperty] public partial string Message { get; private set; } = "Starting the camera…";
    /// <summary>Under the picture while scanning; the test result once paired.</summary>
    [ObservableProperty] public partial string Hint { get; private set; } = HintText;
    [ObservableProperty] public partial ScanPicture? Picture { get; private set; }

    public const string HintText = "On the PC, open Ferry and press Add device. Point the phone at the code.";

    public bool CanGiveFiles => _offer.Folder != null;
    public string FilesText => _offer.Folder != null
        ? $"send, get and delete files in \"{_offer.FolderName}\""
        : "use files on this phone (first choose a folder: Settings, Share from this phone)";
    public bool CanGiveScreen => _offer.CanShareScreen;
    [ObservableProperty] public partial bool GiveFiles { get; set; }
    [ObservableProperty] public partial bool GiveScreen { get; set; }

    /// <summary>The page should close (Done, or set up by hand).</summary>
    public event Action? CloseRequested;

    /// <summary>The last background work (tests await it).</summary>
    internal Task Working { get; private set; } = Task.CompletedTask;
    /// <summary>Test aid: sends the exchange to loopback.</summary>
    internal Func<PairingInvite, PairingInvite> Reach { get; set; } = i => i;

    // ---- the camera ----

    /// <summary>Asks for the camera if needed and starts to look for a code.</summary>
    [RelayCommand]
    public async Task StartAsync()
    {
        if (_closed.IsCancellationRequested || IsScanning) return;
        _invite = null;
        Picture = null;
        Step = ScanStep.Starting;
        Message = "Starting the camera…";
        if (!_camera.Exists) { End("This phone has no camera Ferry can use. You can set the PC up by hand."); return; }
        if (!await _camera.AllowAsync())
        {
            End("Ferry may not use the camera, so it cannot read the code. Allow it in the phone's settings for Ferry, or set the PC up by hand.");
            return;
        }
        if (_closed.IsCancellationRequested) return;
        Hint = HintText;
        Step = ScanStep.Scanning;
        if (!_away) Run();
    }

    private void Run()
    {
        int run;
        lock (_gate)
        {
            if (_running != null) return;
            run = ++_run;
        }
        try
        {
            var running = _camera.Start(f => OnFrame(run, f), why => _ui.Post(() => { if (run == _run) CameraFailed(why); }));
            lock (_gate)
            {
                if (run == _run) { _running = running; return; }
            }
            running.Dispose(); // stopped while it was starting
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or IOException or UnauthorizedAccessException) { CameraFailed(e.Message); }
    }

    private void Stop()
    {
        IDisposable? running;
        lock (_gate)
        {
            _run++;
            running = _running;
            _running = null;
        }
        running?.Dispose();
    }

    private void CameraFailed(string why)
    {
        Stop();
        End($"The camera could not start: {why}");
    }

    /// <summary>Ferry went behind another app: the camera goes off at once.</summary>
    public void OnAway()
    {
        _away = true;
        Stop();
        Picture = null;
    }

    public void OnBack()
    {
        _away = false;
        if (IsScanning) Run();
    }

    /// <summary>On the camera's thread. Frames that come while one is read are dropped by the camera.</summary>
    private void OnFrame(int run, CameraFrame frame)
    {
        if (run != Volatile.Read(ref _run)) return;
        if (Interlocked.Exchange(ref _showing, 1) == 0)
        {
            var picture = ScanPicture.From(frame);
            _ui.Post(() =>
            {
                Volatile.Write(ref _showing, 0);
                if (run == _run && IsScanning) Picture = picture;
            });
        }
        if (QrCode.Decode(frame.Grey, frame.Width, frame.Height) is not { } text) return;
        var parse = PairingInvite.Parse(text, out var invite);
        _ui.Post(() => { if (run == _run && IsScanning) Found(parse, invite); });
    }

    private void Found(InviteParse parse, PairingInvite? invite)
    {
        if (invite == null)
        {
            Hint = parse switch
            {
                InviteParse.NotFerry => "That code is not from Ferry. " + HintText,
                InviteParse.NewerVersion => "That PC has a newer Ferry. Update Ferry on this phone, then scan again.",
                _ => "That code is damaged. Press Start again on the PC and scan the new one.",
            };
            return;
        }
        Stop();
        Picture = null;
        _invite = invite;
        Message = $"Pair with {DeviceName.Clean(invite.Name)}?";
        Step = ScanStep.Confirm;
    }

    // ---- the pairing ----

    private PairingOffer Offer() => new(GiveFiles ? _offer.Folder : null, _offer.FilesPort, GiveScreen && _offer.CanShareScreen ? _offer.ScreenPort : null);

    [RelayCommand]
    private Task PairAsync() => _invite is { } invite && IsConfirm ? Working = PairAsync(invite) : Task.CompletedTask;

    private async Task PairAsync(PairingInvite invite)
    {
        var name = DeviceName.Clean(invite.Name);
        Step = ScanStep.Busy;
        Message = $"Connecting to {name}…";
        var desk = _pairing.Desk(Offer, (peer, _) =>
        {
            _ui.Post(() => { if (IsBusy) Message = $"Now press Allow on {peer.Name}."; });
            return Task.FromResult(true); // the owner agreed on the page before
        });
        PairingPeer peer;
        try { peer = await Task.Run(() => _pairing.Joiner(desk).JoinByInviteAsync(Reach(invite), _closed.Token)); }
        catch (PairingException e)
        {
            if (!_closed.IsCancellationRequested) End(PairingContext.Describe(e.Reason, name));
            return;
        }
        _paired();
        Message = $"Paired with {peer.Name}.";
        Hint = "Testing the connection…";
        Step = ScanStep.Done;
        string? result;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        limit.CancelAfter(CheckLimit);
        try { result = await Task.Run(() => _pairing.CheckAsync(peer.DeviceId, limit.Token)); }
        catch (OperationCanceledException) { result = $"{peer.Name} did not answer the test yet."; }
        List<string> notes = [result ?? $"{peer.Name} shares nothing with this phone, so it is not in the list."];
        if (GiveFiles && !_offer.FilesOn) notes.Add($"{peer.Name} can use this phone's folder while sharing is on: Settings, Share from this phone.");
        if (GiveScreen && !_offer.ScreenOn)
        {
            notes.Insert(0, $"{peer.Name} cannot see this screen yet: sharing is off.");
            CanStartScreen = true;
        }
        Hint = string.Join("\n\n", notes);
    }

    /// <summary>Paired, the PC may see this screen, and sharing is off.</summary>
    [ObservableProperty] public partial bool CanStartScreen { get; private set; }

    [RelayCommand]
    private async Task StartScreenAsync()
    {
        if (await _startScreen() is { } problem) { Hint = problem; return; }
        CanStartScreen = false;
        Hint = "This screen is being shared. The phone asks you before anyone sees it. Stop it under Settings, Share this phone's screen.";
    }

    private void End(string why)
    {
        Message = why;
        Step = ScanStep.Ended;
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();

    [RelayCommand]
    private void ByHand()
    {
        CloseRequested?.Invoke();
        _byHand();
    }

    /// <summary>Leaving the page: the camera stops, and a pairing that is not finished is undone.</summary>
    public async ValueTask DisposeAsync()
    {
        if (!_closed.IsCancellationRequested) await _closed.CancelAsync();
        Stop();
    }
}
