using System.Runtime.CompilerServices;
using Ferry.App.ViewModels;
using Ferry.Core.Logs;
using Ferry.Core.Server;
using Ferry.Core.Transfer;
using Ferry.Screen.Host;

namespace Ferry.App.Services;

/// <summary>
/// Turns the servers' and queues' reports into Logbook lines: who connected, when, which files moved, who had
/// control. Only names, kinds, sizes and outcomes are taken — never a password, share code, token, typed key,
/// clipboard, window title or file content. Every listener hook is kept weakly (<see cref="ConditionalWeakTable{TKey,TValue}"/>),
/// so a finished connection and its queue go away as they did before: a long-running Ferry doesn't grow.
/// </summary>
public sealed class LogbookRecorder
{
    private static readonly object Hooked = new();
    private readonly Ferry.Core.Logs.Logbook _logbook;
    private readonly TimeProvider _time;
    private readonly ConditionalWeakTable<object, object> _watched = new();

    public LogbookRecorder(Ferry.Core.Logs.Logbook logbook, TimeProvider? time = null)
    {
        _logbook = logbook;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>An entry was saved (on whatever thread made the report), already made safe for showing.</summary>
    public event Action<LogbookEntry>? EntryAdded;

    /// <summary>Follows the FTP server's sign-ins, refusals and file transfers. Calling it twice for one server does nothing more.</summary>
    public void Attach(FtpServer server)
    {
        if (!_watched.TryAdd(server, Hooked)) return;
        server.SignIn += OnSignIn;
        server.Transfer += OnFtpTransfer;
    }

    /// <summary>Follows the remote screen's viewers, control changes and refusals. Calling it twice does nothing more.</summary>
    public void Attach(ScreenServer server)
    {
        if (!_watched.TryAdd(server, Hooked)) return;
        server.ViewerEvent += OnScreen;
    }

    /// <summary>
    /// Follows the transfers of a connection's queue, now and after every reconnect (each connect makes a new queue,
    /// and a drop on a device makes its own connection). <paramref name="deviceName"/> says what to call the device.
    /// </summary>
    public void Watch(ConnectionViewModel connection, Func<ConnectionViewModel, string> deviceName)
    {
        if (!_watched.TryAdd(connection, Hooked)) return;
        void Hook() => HookQueue(connection.Queue, () => deviceName(connection));
        connection.Connected += Hook;
        if (connection.Queue != null) Hook();
    }

    private void HookQueue(TransferQueue? queue, Func<string> device)
    {
        if (queue == null || !_watched.TryAdd(queue, Hooked)) return;
        queue.TransferDone += report => OnTransfer(report, device);
    }

    // A stranger knocking all day must not push the real entries out of the book: only so many refusals are listed.
    internal const int RefusalsPerAddress = 10, RefusalsInAll = 60;
    private static readonly TimeSpan RefusalWindow = TimeSpan.FromMinutes(10);
    private readonly Lock _refusalGate = new();
    private readonly Dictionary<System.Net.IPAddress, int> _refusals = [];
    private DateTimeOffset _refusalsSince;
    private int _refusalsListed;

    /// <summary>Lists a refusal, unless this address (or everyone together) had too many in the last ten minutes; the
    /// first one left out says so.</summary>
    private void Refuse(System.Net.IPAddress ip, LogbookEntry entry)
    {
        lock (_refusalGate)
        {
            if (entry.TimeUtc - _refusalsSince > RefusalWindow || entry.TimeUtc < _refusalsSince)
            {
                (_refusalsSince, _refusalsListed) = (entry.TimeUtc, 0);
                _refusals.Clear();
            }
            if (_refusalsListed > RefusalsInAll) return;
            var n = _refusals[ip] = _refusals.GetValueOrDefault(ip) + 1;
            if (n > RefusalsPerAddress + 1) return;
            _refusalsListed++;
            if (_refusalsListed > RefusalsInAll) entry = entry with { Device = "many addresses", Text = "more refusals; not listed for up to 10 minutes" };
            else if (n > RefusalsPerAddress) entry = entry with { Device = ip.ToString(), Text = "more refusals from this address; not listed for up to 10 minutes" };
        }
        Report(entry);
    }

    private void OnSignIn(FtpSignInReport r)
    {
        var now = _time.GetUtcNow();
        string user = r.User is { Length: > 0 } u ? u : r.From.ToString();
        if (r.Result == FtpSignInResult.SignedIn)
            Report(new LogbookEntry(now, LogbookKind.SignIn, user, $"signed in to the server from {r.From}{(r.Detail == "TLS" ? " · TLS" : "")}"));
        else
            Refuse(r.From, new LogbookEntry(now, LogbookKind.Refused, user, $"server sign-in refused · {r.Detail ?? "refused"}"));
    }

    private void OnFtpTransfer(FtpTransferReport r)
    {
        var name = LogbookText.NameOf(r.Path);
        Report(new LogbookEntry(_time.GetUtcNow(), LogbookKind.File, r.User,
            LogbookText.File(r.Upload, name, r.Bytes, r.Ok ? "done" : "failed"), name, r.Bytes, r.Upload, r.Ok));
    }

    internal void OnScreen(ScreenEvent e)
    {
        var now = _time.GetUtcNow();
        LogbookEntry? entry = e.Kind switch
        {
            ScreenEventKind.ViewerJoined => new(now, LogbookKind.Screen, e.Device, $"started viewing your screen from {e.Ip}"),
            ScreenEventKind.ViewerLeft => new(now, LogbookKind.Screen, e.Device, $"stopped viewing · {e.Reason ?? "ended"}"),
            ScreenEventKind.ControlStarted => new(now, LogbookKind.Control, e.Device, $"control given · from {e.Ip}"),
            ScreenEventKind.ControlStopped => new(now, LogbookKind.Control, e.Device, $"control stopped · {e.Reason ?? "stopped"}"),
            ScreenEventKind.Refused => new(now, LogbookKind.Refused, e.Device, $"screen refused · {e.Reason ?? "refused"}"),
            _ => null,
        };
        if (entry == null) return;
        if (e.Kind == ScreenEventKind.Refused) Refuse(e.Ip, entry);
        else Report(entry);
    }

    private void OnTransfer(TransferReport r, Func<string> device)
    {
        var outcome = r.State switch
        {
            TransferState.Completed => "done",
            TransferState.Failed => "failed",
            TransferState.Cancelled => "cancelled",
            TransferState.Skipped => "skipped",
            _ => null, // paused: not finished; it is reported again when it runs and settles
        };
        if (outcome == null) return;
        string who;
        try { who = device(); } catch (Exception) { who = ""; }
        if (who.Length == 0) who = "?";
        var name = r.Name.Length == 0 ? "?" : r.Name;
        var upload = r.Direction == TransferDirection.Upload;
        Report(new LogbookEntry(_time.GetUtcNow(), LogbookKind.File, who, LogbookText.File(upload, name, r.Bytes, outcome),
            name, r.Bytes, upload, outcome is "done" or "skipped"));
    }

    private void Report(LogbookEntry entry)
    {
        var safe = Ferry.Core.Logs.Logbook.Prepare(entry); // untrusted names (device names, file names) are escaped here
        _logbook.Add(safe);
        EntryAdded?.Invoke(safe);
    }
}
