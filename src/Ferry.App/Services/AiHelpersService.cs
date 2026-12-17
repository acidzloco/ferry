using CommunityToolkit.Mvvm.ComponentModel;
using Ferry.Core.Ai;
using Ferry.Core.Push;
using Ferry.Core.Remote;
using Ferry.Core.Server;
using Ferry.Core.Sites;

namespace Ferry.App.Services;

/// <summary>
/// The app's AI helpers: the Core pieces put together, the on/off switch (saved in settings) and the pipe. The pipe
/// exists only while the switch is on; turning it off, the kill switch and closing Ferry all remove it.
/// <see cref="Enabled"/>, <see cref="ConnectedCount"/> and <see cref="Changed"/> are for the UI thread.
/// </summary>
public sealed partial class AiHelpersService : ObservableObject, IAsyncDisposable
{
    /// <summary>ferry-mcp.exe, published next to Ferry.exe.</summary>
    public static string DefaultShimPath { get; } = Path.Combine(AppContext.BaseDirectory, "ferry-mcp.exe");

    /// <summary>The shim AI programs start (shown in Settings; how the caller behind it is found).</summary>
    public string ShimPath { get; }

    private readonly Func<AppSettings> _settings;
    private readonly Action<AppSettings> _save;
    private readonly Func<Func<Stream, int, CancellationToken, Task>, IAsyncDisposable>? _createPipe;
    private readonly IUiDispatcher _ui;
    private readonly SemaphoreSlim _switching = new(1, 1);
    private readonly FileLog _auditFile;
    private IAsyncDisposable? _pipe;

    public AiHelpersService(AppPaths paths, Func<AppSettings> settings, Action<AppSettings> save, SiteStore sites,
        SiteLeaseRegistry leases, DestinationLocks locks, IAiApprover approver, IProcessInfo? processes,
        Func<Func<Stream, int, CancellationToken, Task>, IAsyncDisposable>? createPipe, Func<AiServerStatus> server,
        Func<int> ownerTransfers, IUiDispatcher ui, TimeProvider? time = null, WriteLog? writeLog = null, string? shimPath = null)
    {
        ShimPath = shimPath ?? DefaultShimPath;
        time ??= TimeProvider.System;
        _settings = settings;
        _save = save;
        _createPipe = processes == null ? null : createPipe;
        _ui = ui;
        Locks = locks;
        _auditFile = new FileLog(paths.Logs, fileName: "ai-helpers.log");
        AuditPath = Path.Combine(paths.Logs, "ai-helpers.log");
        var audit = new AiAudit(line => _auditFile.Info(line), time);
        IReadOnlyList<AiFolder> Folders() => [.. settings().Ai.Folders];
        var jail = new JailedFileSystem(Folders);
        Reach = new AiReach(Folders, () => sites.Sites);
        Connections = new AiSiteConnections(id => sites.Sites.FirstOrDefault(s => s.Id == id), sites.Resolve,
            p => RemoteFactory.Create(p, new RefuseUnknown()), leases, locks, jail, time);
        Clients = new AiClientStore(Path.Combine(paths.Root, "ai-clients.json"), time);
        Helpers = new AiHelpers(Reach, Connections, jail, locks, approver, audit, server, ownerTransfers,
            () => [.. sites.Sites.Where(s => s.Kind == SiteKind.PS5 && s.StagingFolder != null)], writeLog, time);
        Host = new AiHelpersHost(Helpers, new AiClientResolver(processes ?? new NoProcessInfo(), ShimPath), Clients, approver, audit,
            Connections, time);
        Host.Changed += () => _ui.Post(() =>
        {
            Refresh();
            if (!Host.Enabled) _ = SyncPipeAsync(); // a kill switch from elsewhere also removes the pipe
        });
    }

    public DestinationLocks Locks { get; }
    public AiReach Reach { get; }
    public AiSiteConnections Connections { get; }
    public AiClientStore Clients { get; }
    public AiHelpers Helpers { get; }
    public AiHelpersHost Host { get; }
    /// <summary>The audit log: every connect, tool call and switch change.</summary>
    public string AuditPath { get; }

    /// <summary>This platform can run AI helpers (a pipe and a way to identify the caller).</summary>
    public bool IsAvailable => _createPipe != null;

    [ObservableProperty] public partial bool Enabled { get; private set; }
    [ObservableProperty] public partial int ConnectedCount { get; private set; }

    /// <summary>The switch, the connected list or the remembered programs changed (UI thread).</summary>
    public event Action? Changed;

    private void Refresh()
    {
        Enabled = Host.Enabled;
        ConnectedCount = Host.Connected.Count;
        Changed?.Invoke();
    }

    /// <summary>After launch: back on if it was on when Ferry closed.</summary>
    public Task StartAsync() => _settings().Ai.Enabled ? SetEnabledAsync(true) : Task.CompletedTask;

    /// <summary>The Settings switch (saved). On opens the pipe; off ends every session, cancels AI transfers and removes it.</summary>
    public async Task SetEnabledAsync(bool on)
    {
        if (on && !IsAvailable) on = false;
        var s = _settings();
        if (s.Ai.Enabled != on)
        {
            s.Ai.Enabled = on;
            _save(s);
        }
        await Host.SetEnabledAsync(on);
        await SyncPipeAsync();
        Refresh();
    }

    /// <summary>"Stop AI helpers" (Overview, tray): the kill switch — off, every session ended, every AI transfer cancelled.</summary>
    public async Task StopAllAsync()
    {
        var s = _settings();
        s.Ai.Enabled = false;
        _save(s);
        await Host.StopAllAsync();
        await SyncPipeAsync();
        Refresh();
    }

    /// <summary>Forgets a remembered program: its sessions end and its next connect asks again.</summary>
    public async Task ForgetAsync(string key)
    {
        await Host.ForgetAsync(key);
        Refresh();
    }

    private async Task SyncPipeAsync()
    {
        await _switching.WaitAsync();
        try
        {
            if (Host.Enabled && _pipe == null && _createPipe != null)
                _pipe = _createPipe((stream, pid, ct) => Host.ServeAsync(stream, stream, pid, ct));
            else if (!Host.Enabled && _pipe is { } open)
            {
                _pipe = null;
                await open.DisposeAsync();
            }
        }
        finally { _switching.Release(); }
    }

    /// <summary>Ferry is closing: sessions end and the pipe goes; the saved switch stays as it was.</summary>
    public async ValueTask DisposeAsync()
    {
        await Host.SetEnabledAsync(false);
        await SyncPipeAsync();
        await Connections.DisposeAsync();
    }

    /// <summary>AI connections run without the owner at the screen: a certificate not already trusted is refused.</summary>
    private sealed class RefuseUnknown : ICertificateTrust
    {
        public Task<bool> ConfirmUnknownAsync(string host, string fingerprintSha256) => Task.FromResult(false);
    }

    private sealed class NoProcessInfo : IProcessInfo
    {
        public string? ImagePath(int pid) => null;
        public int? ParentId(int pid) => null;
        public DateTime? StartTimeUtc(int pid) => null;
        public string? CommandLine(int pid) => null;
    }
}
