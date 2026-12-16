using CommunityToolkit.Mvvm.ComponentModel;
using Ferry.App.Services;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Transfer;

namespace Ferry.App.ViewModels;

/// <summary>
/// The current remote connection: one browse connection (serialized) plus a transfer queue whose workers open
/// their own connections. Certificate / host-key trust is asked once here and pinned for everything after.
/// </summary>
public sealed partial class ConnectionViewModel(SiteStore sites, IDialogService dialogs, Func<AppSettings> settings) : ObservableObject, IAsyncDisposable
{
    private readonly SemaphoreSlim _browseLock = new(1, 1);
    private IRemoteFileSystem? _browser;

    [ObservableProperty] public partial bool IsConnected { get; set; }
    [ObservableProperty] public partial bool IsConnecting { get; set; }
    [ObservableProperty] public partial string Title { get; set; } = "Not connected";
    [ObservableProperty] public partial string? Error { get; set; }

    public ConnectionProfile? Profile { get; private set; }
    public Guid? SiteId { get; private set; }
    public TransferQueue? Queue { get; private set; }
    public int Parallelism { get; private set; }

    public event Action? Connected;
    public event Action? Disconnected;

    /// <summary>A new, unconnected remote for a transfer worker (pinned, never prompts).</summary>
    public IRemoteFileSystem CreateRemote() =>
        RemoteFactory.Create(Profile ?? throw new InvalidOperationException("Not connected."), NeverTrust.Instance);

    /// <summary>True while the browse connection's socket is alive.</summary>
    public bool IsBrowserAlive => _browser?.IsConnected == true;

    public async Task<bool> ConnectAsync(ConnectionProfile profile, Guid? siteId, CancellationToken ct)
    {
        await DisconnectAsync();
        IsConnecting = true;
        Error = null;
        try
        {
            SiteId = siteId;
            var browser = await OpenAsync(profile, ct);
            if (browser == null) return false;
            _browser = browser;
            var s = settings();
            Parallelism = Math.Max(1, Math.Min(s.Parallelism, Profile!.MaxConnections));
            Queue = new TransferQueue(CreateRemote, Parallelism, s.DefaultConflict);
            Title = $"{profile.User}@{profile.Host}:{profile.Port}";
            IsConnected = true;
            Connected?.Invoke();
            return true;
        }
        finally
        {
            IsConnecting = false;
        }
    }

    /// <summary>Opens a fresh browse connection with the current (pinned) profile, e.g. after the server came back.</summary>
    public async Task<bool> ReconnectBrowserAsync(CancellationToken ct)
    {
        if (Profile == null) return false;
        await _browseLock.WaitAsync(ct);
        try
        {
            if (_browser != null) await _browser.DisposeAsync();
            _browser = null;
            Error = null;
            _browser = await OpenAsync(Profile, ct);
            return _browser != null;
        }
        finally
        {
            _browseLock.Release();
        }
    }

    /// <summary>Runs one browse operation; browse operations never overlap on the single connection.</summary>
    public async Task<T> UseBrowserAsync<T>(Func<IRemoteFileSystem, Task<T>> op)
    {
        await _browseLock.WaitAsync();
        try
        {
            return await op(_browser ?? throw new InvalidOperationException("Not connected."));
        }
        finally
        {
            _browseLock.Release();
        }
    }

    public async Task UseBrowserAsync(Func<IRemoteFileSystem, Task> op) => await UseBrowserAsync(async r => { await op(r); return true; });

    public async Task DisconnectAsync()
    {
        var wasConnected = IsConnected;
        if (Queue != null) await Queue.DisposeAsync();
        Queue = null;
        await _browseLock.WaitAsync();
        try
        {
            if (_browser != null) await _browser.DisposeAsync();
            _browser = null;
        }
        finally
        {
            _browseLock.Release();
        }
        IsConnected = false;
        Title = "Not connected";
        if (wasConnected) Disconnected?.Invoke();
    }

    public ValueTask DisposeAsync() => new(DisconnectAsync());

    /// <summary>Connects with trust handling; sets <see cref="Profile"/> to the pinned profile. Null = failed (see Error).</summary>
    private async Task<IRemoteFileSystem?> OpenAsync(ConnectionProfile profile, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var remote = RemoteFactory.Create(profile, new DialogCertificateTrust(dialogs));
            try
            {
                await remote.ConnectAsync(ct);
                if (profile.PinnedFingerprint == null && remote.Fingerprint != null)
                    profile = Pin(profile, remote.Fingerprint);
                Profile = profile;
                return remote;
            }
            catch (FingerprintMismatchException e) when (attempt == 0)
            {
                await remote.DisposeAsync();
                if (!await dialogs.TrustAsync(e.Host, e.Actual, changed: true))
                {
                    Error = e.Message;
                    return null;
                }
                profile = Pin(profile, e.Actual);
            }
            catch (Exception e) when (RemoteErrors.IsExpected(e) || e is FingerprintMismatchException)
            {
                await remote.DisposeAsync();
                Error = e.Message;
                return null;
            }
        }
        return null;
    }

    private ConnectionProfile Pin(ConnectionProfile profile, string fingerprint)
    {
        if (SiteId is { } id) sites.UpdatePin(id, fingerprint);
        return profile with { PinnedFingerprint = fingerprint };
    }
}
