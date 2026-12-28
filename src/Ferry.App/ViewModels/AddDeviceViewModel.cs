using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Screen.Host;
using Ferry.Screen.Pairing;

namespace Ferry.App.ViewModels;

public enum AddDeviceStep
{
    /// <summary>The code is shown; other PCs with this panel open are listed.</summary>
    Waiting,
    /// <summary>Another PC asked: its owner types this number there.</summary>
    Number,
    /// <summary>The other device agreed: Allow or Deny.</summary>
    Approve,
    /// <summary>This PC chose another one: type the number shown there.</summary>
    TypeNumber,
    Busy,
    Done,
    Ended,
}

/// <summary>A PC on this network that has "Add device" open.</summary>
public sealed record NearbyPc(string Name, System.Net.IPAddress Address, int Port, bool IsPaired)
{
    public string Text => IsPaired ? $"{Name} (paired already)" : Name;
}

/// <summary>One thing in the way of others reaching this PC, and its button.</summary>
public sealed class PcFindingRow(PcFinding finding, IAsyncRelayCommand<PcFix> fix)
{
    public string Text => finding.Text;
    public bool Ok => finding.Ok;
    public PcFix Fix => finding.Fix;
    public bool HasFix => finding.Fix != PcFix.None;
    public string FixText => finding.Fix == PcFix.AllowFirewall ? "Allow…" : "Turn on";
    public string FixTip => finding.Fix switch
    {
        PcFix.AllowFirewall => "Windows asks for admin rights once, then lets your home network and Tailscale reach this Ferry",
        PcFix.StartFiles => "Starts file sharing now and whenever Ferry starts",
        _ => "Paired devices can then view this screen; anyone else has to be allowed here",
    };
    public IAsyncRelayCommand<PcFix> FixCommand => fix;
}

/// <summary>"Add a device" on the PC. The pairing port is open exactly as long as this panel shows a code.</summary>
public sealed partial class AddDeviceViewModel : ObservableObject, IAsyncDisposable
{
    private static readonly TimeSpan CheckLimit = TimeSpan.FromSeconds(20);

    private readonly PairingContext _pairing;
    private readonly ServerViewModel _server;
    private readonly RemoteScreenViewModel _screen;
    private readonly IUiDispatcher _ui;
    private readonly IDialogService _dialogs;
    private readonly ITicker _ticker;
    private readonly Action _paired;
    private readonly Action? _byHand;
    private readonly PairingDesk _desk;
    private PairingHost? _host;
    private CancellationTokenSource? _join;
    private TaskCompletionSource<bool>? _answer;
    private TaskCompletionSource<string?>? _typed;
    private bool _closed;

    /// <param name="paired">A pairing went through: show its site.</param>
    /// <param name="byHand">Opens the editor for a PS5 or a server without Ferry.</param>
    public AddDeviceViewModel(PairingContext pairing, ServerViewModel server, RemoteScreenViewModel screen, IUiDispatcher ui, IDialogService dialogs,
        ITicker ticker, Action paired, Action? byHand = null)
    {
        _pairing = pairing;
        _server = server;
        _screen = screen;
        _ui = ui;
        _dialogs = dialogs;
        _ticker = ticker;
        _paired = paired;
        _byHand = byHand;
        GiveScreen = CanGiveScreen = screen.IsSupported;
        Folder = server.Users.FirstOrDefault(u => u.User.DeviceId == null)?.User.RootPath ?? server.Users.FirstOrDefault()?.User.RootPath ?? DefaultFolder;
        _desk = pairing.Desk(Offer, ApproveAsync);
        ticker.Tick += OnTick;
        if (pairing.Discovery is { } d) d.Changed += OnDiscovery;
        server.PropertyChanged += OnSharingChanged;
        screen.PropertyChanged += OnSharingChanged;
        RefreshNearby();
    }

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Ferry");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWaiting), nameof(IsNumber), nameof(IsApprove), nameof(IsTypeNumber), nameof(IsBusy), nameof(IsDone), nameof(IsEnded))]
    public partial AddDeviceStep Step { get; private set; } = AddDeviceStep.Busy;
    public bool IsWaiting => Step == AddDeviceStep.Waiting;
    public bool IsNumber => Step == AddDeviceStep.Number;
    public bool IsApprove => Step == AddDeviceStep.Approve;
    public bool IsTypeNumber => Step == AddDeviceStep.TypeNumber;
    public bool IsBusy => Step == AddDeviceStep.Busy;
    public bool IsDone => Step == AddDeviceStep.Done;
    public bool IsEnded => Step == AddDeviceStep.Ended;

    /// <summary>The QR code's squares; null while there is no code.</summary>
    [ObservableProperty] public partial bool[,]? Code { get; private set; }
    [ObservableProperty] public partial string ClosesText { get; private set; } = "";
    /// <summary>What this step says (who asks, what is happening, how it ended).</summary>
    [ObservableProperty] public partial string Message { get; private set; } = "Getting ready…";
    /// <summary>Why the last attempt did not work, while the panel stays open.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasNote))] public partial string? Note { get; private set; }
    public bool HasNote => Note != null;
    [ObservableProperty] public partial string Number { get; private set; } = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SubmitNumberCommand))] public partial string TypedNumber { get; set; } = "";

    public string MyName => _pairing.Name();
    public bool CanGiveScreen { get; }
    [ObservableProperty] public partial bool GiveFiles { get; set; } = true;
    [ObservableProperty] public partial bool GiveScreen { get; set; }
    [ObservableProperty] public partial string Folder { get; private set; }

    public ObservableCollection<NearbyPc> Nearby { get; } = [];
    public bool HasNearby => Nearby.Count > 0;
    public ObservableCollection<PcFindingRow> Check { get; } = [];

    /// <summary>The last background work (tests await it).</summary>
    internal Task Working { get; private set; } = Task.CompletedTask;
    internal PairingHost? Host => _host;

    partial void OnGiveFilesChanged(bool value) => _ = CheckPcAsync();
    partial void OnGiveScreenChanged(bool value) => _ = CheckPcAsync();

    // ---- what the other device gets ----

    private PairingOffer Offer()
    {
        if (GiveFiles) Directory.CreateDirectory(Folder);
        return new PairingOffer(GiveFiles ? Folder : null, _server.IsRunning ? _server.ActualPort : _server.Port,
            GiveScreen ? _screen.IsListening ? _screen.ActualPort : _screen.Port : null);
    }

    private string Gets()
    {
        List<string> gets = [];
        if (GiveFiles) gets.Add($"send, get and delete files in {Folder}");
        if (GiveScreen) gets.Add("see this screen" + (_screen.Mode == ScreenMode.AskEveryTime ? " (this PC still asks you each time)" : ""));
        if (GiveScreen && _screen.AutoAllowControl) gets.Add("use the mouse and keyboard, because \"Auto-allow control\" is on");
        return gets.Count == 0 ? "It gets no access to this PC." : $"It will be able to {string.Join(", and ", gets)}.";
    }

    [RelayCommand]
    private async Task ChangeFolderAsync()
    {
        if (await _dialogs.PickFolderAsync("Folder for the new device") is not { } picked) return;
        if (ShareRoot.Problem(picked) is { } problem) { await _dialogs.ShowErrorAsync("Folder", problem); return; }
        Folder = picked;
    }

    // ---- the code ----

    /// <summary>Opens the pairing port and shows a fresh code.</summary>
    [RelayCommand]
    public async Task StartAsync()
    {
        if (_closed || _host != null) return;
        Note = null;
        Step = AddDeviceStep.Busy;
        Message = "Getting ready…";
        try
        {
            var host = await Task.Run(() => _pairing.Host(_desk)); // the first start makes the certificate
            if (_closed || _host != null) return;
            host.NumberShown += (peer, number) => _ui.Post(() => ShowNumber(host, peer, number));
            host.AttemptEnded += (peer, end) => _ui.Post(() => AttemptEnded(host, peer, end));
            host.Closed += end => _ui.Post(() => HostClosed(host, end));
            await host.StartAsync();
            _host = host;
            Code = QrCode.Encode(host.Invite!.ToText());
            Step = AddDeviceStep.Waiting;
            OnTick();
            _pairing.Discovery?.AnnouncePairing(host.Port);
            _pairing.Discovery?.Query();
        }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or IOException or UnauthorizedAccessException
                                       or System.Security.Cryptography.CryptographicException or ZXing.WriterException)
        {
            End($"Could not get ready to pair: {e.Message}");
            return;
        }
        await CheckPcAsync();
    }

    private async Task StopHostAsync()
    {
        var host = _host;
        _host = null;
        Code = null;
        _pairing.Discovery?.AnnouncePairing(0);
        if (host != null) await host.StopAsync();
    }

    private void OnTick()
    {
        if (_host?.ExpiresAt is not { } at) return;
        var left = at - _pairing.Time.GetUtcNow();
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        ClosesText = $"Closes in {(int)left.TotalMinutes}:{left.Seconds:00}";
    }

    private void ShowNumber(PairingHost host, PairingPeer peer, string number)
    {
        if (host != _host) return;
        Note = null;
        Number = $"{number[..3]} {number[3..]}";
        Message = $"{peer.Name} wants to pair. Type this number on it:";
        Step = AddDeviceStep.Number;
    }

    /// <summary>Asked by the exchange, on its own thread.</summary>
    private async Task<bool> ApproveAsync(PairingPeer peer, CancellationToken ct)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = ct.Register(() => answer.TrySetResult(false));
        _ui.Post(() =>
        {
            if (_closed || ct.IsCancellationRequested) { answer.TrySetResult(false); return; }
            _answer = answer;
            Note = null;
            Message = (peer.ScannedCode ? $"{peer.Name} ({(peer.Kind == SiteKind.Phone ? "phone" : "PC")}) scanned this code and wants to pair with this PC."
                : $"Did you just type {Number} on {peer.Name}? Press Allow only then.") + " " + Gets();
            Step = AddDeviceStep.Approve;
        });
        return await answer.Task;
    }

    [RelayCommand]
    private void Allow()
    {
        Step = AddDeviceStep.Busy;
        Message = "Pairing…";
        _answer?.TrySetResult(true);
    }

    [RelayCommand]
    private void Deny() => _answer?.TrySetResult(false);

    /// <summary>"Not mine": the number was asked for by a device the owner does not know.</summary>
    [RelayCommand]
    private void Refuse() => _host?.DropCurrent();

    private void AttemptEnded(PairingHost host, PairingPeer? peer, PairingEnd end)
    {
        if (host != _host) return;
        if (end == PairingEnd.Paired) { Finish(peer!); return; }
        if (peer != null) Note = PairingContext.Describe(end, peer.Name);
        Step = AddDeviceStep.Waiting;
    }

    private void HostClosed(PairingHost host, PairingEnd end)
    {
        if (host != _host || end == PairingEnd.Paired) return;
        End(end == PairingEnd.Expired ? PairingContext.Describe(end, null) : "Three tries did not work, so the code was closed. Start again to get a new one.");
        _ = StopHostAsync();
    }

    private void End(string why)
    {
        Message = why;
        Step = AddDeviceStep.Ended;
    }

    private void Finish(PairingPeer peer)
    {
        _ = StopHostAsync();
        _paired();
        Note = null;
        Message = $"Paired with {peer.Name}.";
        Step = AddDeviceStep.Done;
        Working = TestAsync(peer);
    }

    private async Task TestAsync(PairingPeer peer)
    {
        Note = "Testing the connection…";
        using var limit = new CancellationTokenSource(CheckLimit);
        string? result;
        try { result = await Task.Run(() => _pairing.CheckAsync(peer.DeviceId, limit.Token)); }
        catch (OperationCanceledException) { result = $"{peer.Name} did not answer the test yet."; }
        Note = result ?? $"{peer.Name} can use this PC now. It shares nothing with this PC, so it does not appear on the map.";
    }

    // ---- another PC, by number ----

    private void OnDiscovery() => _ui.Post(RefreshNearby);

    private void RefreshNearby()
    {
        if (_closed) return;
        var now = (_pairing.Discovery?.Hosts ?? []).Where(h => h.PairPort > 0 && h.Addresses.Count > 0)
            .Select(h => new NearbyPc(h.Name, h.Addresses[0], h.PairPort, _pairing.Paired.Find(h.DeviceId) != null)).ToList();
        if (now.SequenceEqual(Nearby)) return;
        Nearby.Clear();
        foreach (var n in now) Nearby.Add(n);
        OnPropertyChanged(nameof(HasNearby));
    }

    [RelayCommand]
    private async Task JoinAsync(NearbyPc? pc)
    {
        if (pc == null || Step != AddDeviceStep.Waiting) return;
        Note = null;
        Step = AddDeviceStep.Busy;
        Message = $"Connecting to {pc.Name}…";
        using var join = _join = new CancellationTokenSource();
        try
        {
            await StopHostAsync(); // one pairing at a time, in one direction
            var asked = false;
            var peer = await Task.Run(() => _pairing.Joiner(_desk).JoinByNumberAsync(pc.Address, pc.Port, (p, ct) => { var again = asked; asked = true; return AskNumberAsync(p, again, ct); }, join.Token));
            Finish(peer);
        }
        catch (PairingException e) { if (!_closed) End(PairingContext.Describe(e.Reason, pc.Name)); }
        finally { _join = null; }
    }

    private async Task<string?> AskNumberAsync(PairingPeer peer, bool again, CancellationToken ct)
    {
        var typed = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = ct.Register(() => typed.TrySetResult(null));
        _ui.Post(() =>
        {
            _typed = typed;
            _peerName = peer.Name;
            TypedNumber = "";
            Note = again ? "That is not the number. Look again." : null;
            Message = $"Type the number that {peer.Name} shows now. {Gets()}";
            Step = AddDeviceStep.TypeNumber;
        });
        return await typed.Task;
    }

    private string _peerName = "";

    private bool CanSubmitNumber() => TypedNumber.Count(char.IsAsciiDigit) == 6;

    [RelayCommand(CanExecute = nameof(CanSubmitNumber))]
    private void SubmitNumber()
    {
        Note = null;
        Step = AddDeviceStep.Busy;
        Message = $"Now press Allow on {_peerName}.";
        _typed?.TrySetResult(TypedNumber);
    }

    [RelayCommand]
    private void CancelJoin() => _join?.Cancel();

    [RelayCommand]
    private void ByHand() => _byHand?.Invoke();
    public bool HasByHand => _byHand != null;

    // ---- can others reach this PC? ----

    private void OnSharingChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ServerViewModel.IsRunning) or nameof(RemoteScreenViewModel.IsListening)) _ui.Post(() => _ = CheckPcAsync());
    }

    private int _checks;

    [RelayCommand]
    public async Task CheckPcAsync()
    {
        if (_closed) return;
        var mine = ++_checks;
        var (filesOn, screenOn, wantsScreen) = (_server.IsRunning || !GiveFiles, _screen.IsListening, GiveScreen);
        var found = await Task.Run(() => ReachCheck.ThisPc(filesOn, screenOn, wantsScreen, _pairing.HomeNetwork(),
            _pairing.Addresses().Any(NetworkClassifier.IsTailscale), _pairing.Firewall?.Read() ?? FirewallState.Unknown));
        if (_closed || mine != _checks) return; // a newer check is on its way
        Check.Clear();
        foreach (var f in found) Check.Add(new PcFindingRow(f, FixCommand));
    }

    [RelayCommand]
    private async Task FixAsync(PcFix fix)
    {
        switch (fix)
        {
            case PcFix.AllowFirewall:
                if (_pairing.Firewall is { } firewall && !await firewall.AllowAsync()) Note = "Windows Firewall was not changed.";
                break;
            case PcFix.StartFiles:
                await _server.StartForPairingAsync();
                if (_server.Error is { } files) Note = files;
                break;
            case PcFix.StartScreen:
                await _screen.StartForPairingAsync();
                if (_screen.Error is { } screen) Note = screen;
                break;
        }
        await CheckPcAsync();
    }

    /// <summary>The panel was closed: the port with it, and an unfinished pairing is undone.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_closed) return;
        _closed = true;
        _ticker.Tick -= OnTick;
        if (_pairing.Discovery is { } d) d.Changed -= OnDiscovery;
        _server.PropertyChanged -= OnSharingChanged;
        _screen.PropertyChanged -= OnSharingChanged;
        _join?.Cancel();
        _answer?.TrySetResult(false);
        await StopHostAsync();
    }
}
