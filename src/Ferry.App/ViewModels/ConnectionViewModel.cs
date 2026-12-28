using CommunityToolkit.Mvvm.ComponentModel;
using Ferry.App.Services;
using Ferry.Core.Push;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Transfer;

namespace Ferry.App.ViewModels;

/// <summary>
/// The current remote connection: one browse connection (serialized) plus a transfer queue whose workers open
/// their own connections. Certificate / host-key trust is asked once here and pinned for everything after.
/// A PS5 site has one connection in all (ftpsrv): Browse and its queue take the site's <see cref="SiteLease"/>
/// (shared with Push) per operation, show <see cref="BusyStatus"/> while someone else has it, and Browse lets the
/// connection go after <see cref="IdleRelease"/> without use.
/// </summary>
public sealed partial class ConnectionViewModel(SiteStore sites, IDialogService dialogs, Func<AppSettings> settings,
    SiteLeaseRegistry? leases = null, TimeProvider? time = null, IUiDispatcher? ui = null,
    Ferry.Core.Ai.DestinationLocks? locks = null, Ferry.Core.Storage.IFileSystem? local = null) : ObservableObject, IAsyncDisposable
{
    // Quick Connect has no site id: its remote targets get a key of their own (no AI can reach them anyway).
    private readonly Guid _quickKey = Guid.NewGuid();
    public static readonly TimeSpan IdleRelease = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _browseLock = new(1, 1);
    private readonly SiteLeaseRegistry _leases = leases ?? new SiteLeaseRegistry();
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private IRemoteFileSystem? _browser;
    private SiteLease? _lease;      // PS5 sites only
    private LeaseHandle? _held;     // Browse holds the PS5 now
    private ITimer? _idle;
    private int _idleGeneration;
    // Cancelled by Disconnect, so a listing waiting for a busy PS5 gives up at once instead of holding the browse lock.
    private CancellationTokenSource _life = new();

    /// <summary>"PS5 busy: pushing x.pkg (34%)" while Browse waits for the PS5's one connection (a status, not an error).</summary>
    [ObservableProperty] public partial string? BusyStatus { get; set; }

    [ObservableProperty] public partial bool IsConnected { get; set; }
    [ObservableProperty] public partial bool IsConnecting { get; set; }
    [ObservableProperty] public partial string Title { get; set; } = "Not connected";
    [ObservableProperty] public partial string? Error { get; set; }

    /// <summary>What the last failed connect threw (null = none, or the owner refused the certificate).</summary>
    public Exception? Failure { get; private set; }

    public ConnectionProfile? Profile { get; private set; }
    public Guid? SiteId { get; private set; }
    public TransferQueue? Queue { get; private set; }
    public int Parallelism { get; private set; }

    public event Action? Connected;
    public event Action? Disconnected;

    /// <summary>A new, unconnected remote for a transfer worker (pinned, never prompts).</summary>
    /// <summary>Where an item writes, for the destination locks shared with Push and AI helpers.</summary>
    public Ferry.Core.Ai.DestinationKey KeyOf(TransferItem item) => item.Direction == TransferDirection.Upload
        ? Ferry.Core.Ai.DestinationKey.Remote(SiteId ?? _quickKey, item.RemotePath)
        : Ferry.Core.Ai.DestinationKey.Local(item.LocalPath);

    public IRemoteFileSystem CreateRemote() =>
        RemoteFactory.Create(Profile ?? throw new InvalidOperationException("Not connected."), NeverTrust.Instance);

    /// <summary>True while the browse connection's socket is alive.</summary>
    public bool IsBrowserAlive => _browser?.IsConnected == true;

    public async Task<bool> ConnectAsync(ConnectionProfile profile, Guid? siteId, CancellationToken ct)
    {
        await DisconnectAsync();
        IsConnecting = true;
        Error = null;
        Failure = null;
        // Disconnect (or connecting elsewhere) abandons a connect that is still waiting for a busy PS5.
        var life = _life.Token;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, life);
        ct = linked.Token;
        try
        {
            SiteId = siteId;
            _lease = siteId is { } id && sites.Sites.FirstOrDefault(x => x.Id == id) is { Kind: SiteKind.PS5 } ? _leases.Get(id) : null;
            if (_lease != null) _lease.Waiting += OnSomeoneWaiting;
            await _browseLock.WaitAsync(ct);
            try
            {
                if (_lease != null) _held = await AcquireAsync("browsing", ct);
                var browser = await OpenAsync(profile, ct);
                if (browser == null)
                {
                    await LetGoAsync();
                    ForgetLease();
                    return false;
                }
                _browser = browser;
                ArmIdle();
            }
            catch (OperationCanceledException) when (life.IsCancellationRequested)
            {
                await LetGoAsync();
                ForgetLease();
                return false;
            }
            catch
            {
                await LetGoAsync();
                ForgetLease();
                throw;
            }
            finally
            {
                _browseLock.Release();
            }
            var s = settings();
            Parallelism = _lease != null ? 1 : Math.Max(1, Math.Min(s.Parallelism, Profile!.MaxConnections));
            Queue = _lease != null
                ? new TransferQueue(CreateRemote, 1, s.DefaultConflict, local: local, gate: QueueGateAsync, locks: locks, keyOf: locks == null ? null : KeyOf)
                : new TransferQueue(CreateRemote, Parallelism, s.DefaultConflict, local: local, locks: locks, keyOf: locks == null ? null : KeyOf);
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
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _life.Token);
        ct = linked.Token;
        await _browseLock.WaitAsync(ct);
        try
        {
            DisarmIdle();
            if (_browser != null) await _browser.DisposeAsync();
            _browser = null;
            Error = null;
            if (_lease != null) _held ??= await AcquireAsync("browsing", ct);
            _browser = await OpenAsync(Profile, ct);
            if (_browser == null) await LetGoAsync();
            return _browser != null;
        }
        finally
        {
            ArmIdle();
            _browseLock.Release();
        }
    }

    /// <summary>Runs one browse operation; browse operations never overlap on the single connection.</summary>
    public async Task<T> UseBrowserAsync<T>(Func<IRemoteFileSystem, Task<T>> op)
    {
        await _browseLock.WaitAsync();
        try
        {
            if (_lease != null && Profile != null)
            {
                DisarmIdle();
                var life = _life.Token;
                _held ??= await AcquireAsync("browsing", life);
                if (_browser is not { IsConnected: true })
                {
                    if (_browser != null) await _browser.DisposeAsync();
                    _browser = await OpenAsync(Profile, life)
                        ?? throw new IOException(Error ?? "Could not connect to the PS5.");
                }
            }
            return await op(_browser ?? throw new InvalidOperationException("Not connected."));
        }
        finally
        {
            // Per operation: if Push or a transfer is waiting for the PS5, hand it over now; otherwise keep the
            // connection for the next listing until it has been idle for IdleRelease.
            if (_lease is { HasWaiters: true }) await LetGoAsync();
            else ArmIdle();
            _browseLock.Release();
        }
    }

    /// <summary>Closes the browse connection now and keeps the queue (whoever only sends files does not browse).</summary>
    public async Task ReleaseBrowserAsync()
    {
        await _browseLock.WaitAsync();
        try { await LetGoAsync(); }
        finally { _browseLock.Release(); }
    }

    private void OnSomeoneWaiting() => _ = LetGoIfIdleAsync();

    /// <summary>Someone wants the PS5 while Browse sits on it unused: give it up at once (a running browse
    /// operation hands it over when it ends).</summary>
    private async Task LetGoIfIdleAsync()
    {
        if (!await _browseLock.WaitAsync(0)) return;
        try { if (_held != null) await LetGoAsync(); }
        catch (Exception) { /* closing must never crash the caller */ }
        finally { _browseLock.Release(); }
    }

    private void ForgetLease()
    {
        if (_lease != null) _lease.Waiting -= OnSomeoneWaiting;
        _lease = null;
    }

    /// <summary>
    /// Runs a folder walk (listing / creating folders before files are queued). A PS5 has one connection in all, so the
    /// walk uses Browse's own (under the lease); other sites get a connection of their own, as before.
    /// </summary>
    public async Task WalkAsync(Func<IRemoteFileSystem, Task> walk)
    {
        if (_lease != null)
        {
            await UseBrowserAsync(async r => { await walk(r); return true; });
            return;
        }
        await using var remote = CreateRemote();
        await remote.ConnectAsync(CancellationToken.None);
        await walk(remote);
    }

    /// <summary>Waits for the PS5's one connection, showing who has it meanwhile.</summary>
    private async Task<LeaseHandle> AcquireAsync(string what, CancellationToken ct)
    {
        var lease = _lease!;
        void Show()
        {
            var text = lease.Holder is { } h && h.What != what
                ? (h.Percent is { } p ? $"PS5 busy: {h.What} ({p}%)" : $"PS5 busy: {h.What}")
                : null;
            SetBusy(text);
        }
        lease.Changed += Show;
        try
        {
            var acquiring = lease.AcquireAsync(what, ct);
            if (!acquiring.IsCompleted) Show();
            return await acquiring;
        }
        finally
        {
            lease.Changed -= Show;
            SetBusy(null);
        }
    }

    private void SetBusy(string? text)
    {
        if (ui == null) BusyStatus = text;
        else ui.Post(() => BusyStatus = text);
    }

    /// <summary>(Re)starts the idle countdown after a browse operation (PS5 only).</summary>
    private void ArmIdle()
    {
        if (_lease == null || _held == null) return;
        _idle?.Dispose();
        var generation = Interlocked.Increment(ref _idleGeneration);
        _idle = _time.CreateTimer(_ => _ = IdleCloseAsync(generation), null, IdleRelease, Timeout.InfiniteTimeSpan);
    }

    private void DisarmIdle()
    {
        Interlocked.Increment(ref _idleGeneration);
        _idle?.Dispose();
        _idle = null;
    }

    private async Task IdleCloseAsync(int generation)
    {
        await _browseLock.WaitAsync();
        try
        {
            if (generation != Volatile.Read(ref _idleGeneration)) return; // used again since
            await LetGoAsync();
        }
        catch (Exception) { /* closing a connection must never crash the timer */ }
        finally
        {
            _browseLock.Release();
        }
    }

    /// <summary>Closes the browse connection and hands the PS5 back. Call holding the browse lock.</summary>
    private async Task LetGoAsync()
    {
        DisarmIdle();
        var browser = _browser;
        _browser = null;
        if (browser != null) try { await browser.DisposeAsync(); } catch (Exception) { /* already gone */ }
        var held = _held;
        _held = null;
        if (held != null) await held.DisposeAsync();
    }

    /// <summary>The Browse queue's way to the PS5: an idle Browse lets go at once, otherwise wait like everyone.</summary>
    private async ValueTask<IItemLease> QueueGateAsync(TransferItem item, CancellationToken ct)
    {
        if (await _browseLock.WaitAsync(0, ct))
        {
            try { await LetGoAsync(); }
            finally { _browseLock.Release(); }
        }
        return new QueueLease(item, await _lease!.AcquireAsync($"transferring {item.Name}", ct));
    }

    private sealed class QueueLease : IItemLease
    {
        private readonly TransferItem _item;
        private readonly LeaseHandle _handle;

        public QueueLease(TransferItem item, LeaseHandle handle)
        {
            _item = item;
            _handle = handle;
            item.PropertyChanged += OnProgress;
        }

        private void OnProgress(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(TransferItem.TransferredBytes) && _item.TotalBytes > 0)
                _handle.Report((int)Math.Clamp(_item.TransferredBytes * 100 / _item.TotalBytes, 0, 100));
        }

        public Task<string?> UnavailableReasonAsync(CancellationToken ct) => Task.FromResult<string?>(null);

        public ValueTask DisposeAsync()
        {
            _item.PropertyChanged -= OnProgress;
            return _handle.DisposeAsync();
        }
    }

    public async Task UseBrowserAsync(Func<IRemoteFileSystem, Task> op) => await UseBrowserAsync(async r => { await op(r); return true; });

    public async Task DisconnectAsync()
    {
        var wasConnected = IsConnected;
        var life = _life;
        _life = new CancellationTokenSource();
        await life.CancelAsync(); // a browse waiting for the PS5 lets go of the browse lock
        if (Queue != null) await Queue.DisposeAsync();
        Queue = null;
        await _browseLock.WaitAsync();
        try
        {
            await LetGoAsync();
            ForgetLease();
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
                    Error = RemoteErrors.Describe(e);
                    return null;
                }
                profile = Pin(profile, e.Actual);
            }
            catch (Exception e) when (RemoteErrors.IsExpected(e) || e is FingerprintMismatchException)
            {
                await remote.DisposeAsync();
                Error = profile.OtherHosts != null && e is FluentFTP.Exceptions.FtpAuthenticationException
                    ? "That device no longer lets this one in. Pair the two again." : RemoteErrors.Describe(e);
                Failure = e;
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
