using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;
using Ferry.Core.Ai;
using Ferry.Core.Push;
using Ferry.Core.Transfer;

namespace Ferry.App.ViewModels;

/// <summary>One file of any of Ferry's queues, as it is now. <paramref name="Site"/> is null for Quick Connect.</summary>
public sealed record LiveTransfer(Guid? Site, Guid Id, string Name, bool Upload, TransferState State, long Total, long Done, double BytesPerSecond);

/// <summary>
/// The transfer list. Polls the queue on each UI tick (workers never touch bound collections) and asks the user
/// about existing targets one at a time; "do this for all" answers the rest of this queue's conflicts.
/// PS5 Push's files are listed too ("Push → PS5 name"); their existing-file questions are answered in the row
/// (Overwrite / Skip), never by the pop-up, because Push runs unattended.
/// </summary>
public sealed partial class QueueViewModel : ObservableObject
{
    private readonly IDialogService _dialogs;
    private readonly Dictionary<Guid, TransferRowViewModel> _rows = [];
    private readonly HashSet<Guid> _declined = [];
    private readonly Dictionary<TransferQueue, ConflictAction> _forAll = []; // "do this for all", per queue
    private bool _asking;
    private TransferQueue? _queue;
    private PushHub? _push;
    private readonly Dictionary<Guid, PushService> _pushRows = []; // row id → its push service (absent = Browse's queue)
    private readonly Dictionary<Guid, TransferQueue> _aiRows = []; // row id → the AI queue it is in
    private readonly Dictionary<Guid, DestinationKey> _keys = [];  // row id → where it writes (for "cancel the AI's transfer")
    private Func<TransferItem, DestinationKey>? _keyOf;
    private Guid? _siteId;
    private AiSiteConnections? _ai;
    private DeviceSender? _sender;
    private readonly Dictionary<Guid, TransferQueue> _sentRows = []; // row id → the queue of a drop on a device
    private DestinationLocks? _locks;

    public QueueViewModel(ITicker ticker, IDialogService dialogs)
    {
        _dialogs = dialogs;
        ticker.Tick += () => _ = TickAsync();
        Rows.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasRows));
    }

    /// <summary>Any transfer to show (otherwise the panel shrinks to a thin "No transfers" bar).</summary>
    public bool HasRows => Rows.Count > 0;

    public ObservableCollection<TransferRowViewModel> Rows { get; } = [];

    [ObservableProperty] public partial string Summary { get; set; } = "No transfers";

    /// <summary>Transfers are queued, running or waiting for the user's decision (closing would drop them).</summary>
    public int ActiveCount => Asked().Sum(q => q.Snapshot().Count(IsActive));

    private static bool IsActive(TransferItem i) => i.State is TransferState.Queued or TransferState.Running or TransferState.NeedsDecision;

    /// <summary>The queues the owner started by hand (Browse's and the drops'): the pop-up asks about their files.</summary>
    private IEnumerable<TransferQueue> Asked() => [.. _queue == null ? [] : new[] { _queue }, .. (_sender?.Queues ?? []).Select(s => s.Queue)];

    public bool HasWork => ActiveCount > 0;

    /// <summary>Also lists the files PS5 Push sends (read on each tick: the hub replaces a service when its site changes).</summary>
    public void AttachPush(PushHub? push) => _push = push;

    /// <summary>Also lists files dropped on a device ("→ Phone").</summary>
    public void AttachSender(DeviceSender? sender) => _sender = sender;

    /// <summary>Also lists AI helpers' transfers ("AI: claude.exe → Box"; existing files answered in the row) and lets
    /// a row waiting on an AI-held target cancel that AI transfer.</summary>
    public void AttachAi(AiSiteConnections? ai, DestinationLocks? locks)
    {
        _ai = ai;
        _locks = locks;
    }

    /// <summary>Shows <paramref name="queue"/> (null = not connected); <paramref name="keyOf"/> says where its items write.</summary>
    public void Attach(TransferQueue? queue, Func<TransferItem, DestinationKey>? keyOf = null, Guid? siteId = null)
    {
        _queue = queue;
        _siteId = siteId;
        _keyOf = keyOf;
        _rows.Clear();
        _pushRows.Clear();
        _aiRows.Clear();
        _sentRows.Clear();
        _keys.Clear();
        Rows.Clear();
        _declined.Clear();
        _forAll.Clear();
        Summary = "No transfers";
    }

    /// <summary>Every file of Browse's, Push's and the AI helpers' queues, with the site it goes to or comes from.</summary>
    public IReadOnlyList<LiveTransfer> LiveItems()
    {
        static LiveTransfer Of(Guid? site, TransferItem i) => new(site, i.Id, i.Name, i.Direction == TransferDirection.Upload, i.State,
            i.TotalBytes, i.TransferredBytes, i.State == TransferState.Running ? i.BytesPerSecond : 0);
        return
        [
            .. (_queue?.Snapshot() ?? []).Select(i => Of(_siteId, i)),
            .. (_push?.Services ?? []).SelectMany(s => s.Queue.Snapshot().Select(i => Of(s.Site.Id, i))),
            .. (_ai?.Queues ?? []).SelectMany(a => a.Queue.Snapshot().Select(i => Of(a.Site.Id, i))),
            .. (_sender?.Queues ?? []).SelectMany(s => s.Queue.Snapshot().Select(i => Of(s.Site.Id, i))),
        ];
    }

    internal async Task TickAsync()
    {
        Sync(_queue);
        foreach (var q in Asked()) if (!_asking) await AskConflictsAsync(q);
    }

    private void Sync(TransferQueue? q)
    {
        var items = q?.Snapshot() ?? [];
        var pushed = (_push?.Services ?? []).SelectMany(s => s.Queue.Snapshot().Select(i => (Item: i, Service: s))).ToList();
        var asked = (_ai?.Queues ?? []).SelectMany(a => a.Queue.Snapshot().Select(i => (Item: i, a.Site, a.Queue))).ToList();
        var sent = (_sender?.Queues ?? []).SelectMany(s => s.Queue.Snapshot().Select(i => (Item: i, s.Site, s.Queue))).ToList();
        var ids = items.Concat(sent.Select(s => s.Item)).Select(i => i.Id).Concat(pushed.Select(p => p.Item.Id)).Concat(asked.Select(a => a.Item.Id)).ToHashSet();
        foreach (var gone in _rows.Keys.Where(id => !ids.Contains(id)).ToList())
        {
            Rows.Remove(_rows[gone]);
            _rows.Remove(gone);
            _pushRows.Remove(gone);
            _aiRows.Remove(gone);
            _sentRows.Remove(gone);
            _keys.Remove(gone);
        }
        foreach (var item in items)
        {
            Row(item).Refresh(item);
            if (_keyOf != null) _keys[item.Id] = _keyOf(item);
        }
        foreach (var (item, service) in pushed)
        {
            var row = Row(item);
            _pushRows[item.Id] = service;
            row.Refresh(item);
            row.Source = $"Push → {service.Site.Name}";
            row.IsPushDecision = item.State == TransferState.NeedsDecision;
            if (item.State == TransferState.Paused && item.WaitingFor == null) row.StateText = "Waiting for the PS5"; // offline, busy or Push off
            _keys[item.Id] = DestinationKey.Remote(service.Site.Id, item.RemotePath);
        }
        foreach (var (item, site, queue) in asked)
        {
            var row = Row(item);
            _aiRows[item.Id] = queue;
            row.Refresh(item);
            row.Source = $"AI: {SafeText.Escape(item.AskedBy ?? "AI helper")} → {SafeText.Escape(site.Name)}";
            row.IsPushDecision = item.State == TransferState.NeedsDecision; // answered in the row, never the pop-up
            _keys[item.Id] = item.Direction == TransferDirection.Upload
                ? DestinationKey.Remote(site.Id, item.RemotePath)
                : DestinationKey.Local(item.LocalPath);
        }
        foreach (var (item, site, queue) in sent)
        {
            var row = Row(item);
            _sentRows[item.Id] = queue;
            row.Refresh(item);
            row.Source = $"→ {site.Name}";
            _keys[item.Id] = DestinationKey.Remote(site.Id, item.RemotePath);
        }
        Summary = Summarize([.. items, .. sent.Select(s => s.Item), .. pushed.Select(p => p.Item), .. asked.Select(a => a.Item)]);
        // "Do this for all remaining files" covers the batch it was given in; once nothing is left to do, ask again next time.
        var live = Asked().ToList();
        foreach (var done in _forAll.Keys.Where(k => !live.Contains(k) || !k.Snapshot().Any(IsActive)).ToList()) _forAll.Remove(done);
    }

    private TransferRowViewModel Row(TransferItem item)
    {
        if (!_rows.TryGetValue(item.Id, out var row))
        {
            row = new TransferRowViewModel(item.Id);
            _rows[item.Id] = row;
            Rows.Add(row);
        }
        return row;
    }

    /// <summary>The queue a row belongs to: a push service's, or Browse's.</summary>
    private TransferQueue? QueueOf(TransferRowViewModel row) =>
        _pushRows.TryGetValue(row.Id, out var service) ? service.Queue : _aiRows.TryGetValue(row.Id, out var ai) ? ai
        : _sentRows.TryGetValue(row.Id, out var sent) ? sent : _queue;

    [RelayCommand]
    private void Overwrite(TransferRowViewModel? row) => Decide(row, ConflictAction.Overwrite);

    [RelayCommand]
    private void Skip(TransferRowViewModel? row) => Decide(row, ConflictAction.Skip);

    private void Decide(TransferRowViewModel? row, ConflictAction action)
    {
        if (row == null) return;
        if (_pushRows.TryGetValue(row.Id, out var service)) service.Resolve(row.Id, action);
        else if (_aiRows.TryGetValue(row.Id, out var ai)) ai.Resolve(row.Id, action); // this row only: no "for all"
        else return;
        row.IsPushDecision = false;
    }

    /// <summary>A row waiting because an AI helper writes its target: cancel that AI transfer (this row then runs).</summary>
    [RelayCommand]
    private void CancelAiTransfer(TransferRowViewModel? row)
    {
        if (row == null || _locks == null || !_keys.TryGetValue(row.Id, out var key)) return;
        _locks.HolderOf(key)?.Cancel();
    }

    private static string Summarize(IReadOnlyList<TransferItem> items)
    {
        if (items.Count == 0) return "No transfers";
        int Count(params TransferState[] s) => items.Count(i => s.Contains(i.State));
        var parts = new List<string>();
        void Add(int n, string text) { if (n > 0) parts.Add($"{n} {text}"); }
        Add(Count(TransferState.Running), "running");
        Add(Count(TransferState.Queued), "queued");
        Add(Count(TransferState.Paused), "paused");
        Add(Count(TransferState.NeedsDecision), "waiting for you");
        Add(Count(TransferState.Failed), "failed");
        Add(Count(TransferState.Completed, TransferState.Skipped), "done");
        var speed = items.Where(i => i.State == TransferState.Running).Sum(i => i.BytesPerSecond);
        if (speed > 0) parts.Add(Format.Speed(speed));
        return parts.Count == 0 ? "No transfers" : string.Join(" · ", parts);
    }

    private async Task AskConflictsAsync(TransferQueue q)
    {
        var waiting = q.Snapshot().Where(i => i.State == TransferState.NeedsDecision && !_declined.Contains(i.Id)).ToList();
        if (waiting.Count == 0) return;
        if (_forAll.TryGetValue(q, out var all))
        {
            foreach (var w in waiting) q.Resolve(w.Id, all);
            return;
        }

        var first = waiting[0];
        _asking = true;
        try
        {
            var answer = await _dialogs.AskConflictAsync(first.Name, first.Direction == TransferDirection.Upload ? "upload" : "download");
            if (!Asked().Contains(q)) return; // disconnected while the dialog was open
            if (answer is not { } a)
            {
                _declined.Add(first.Id);
                return;
            }
            if (a.ForAll)
            {
                _forAll[q] = a.Action;
                foreach (var w in q.Snapshot().Where(i => i.State == TransferState.NeedsDecision && !_declined.Contains(i.Id)))
                    q.Resolve(w.Id, a.Action);
            }
            else
            {
                q.Resolve(first.Id, a.Action);
            }
        }
        finally
        {
            _asking = false;
        }
    }

    [RelayCommand]
    private void Pause(TransferRowViewModel? row) { if (row != null) QueueOf(row)?.Pause(row.Id); }

    [RelayCommand]
    private void Resume(TransferRowViewModel? row)
    {
        if (row == null || QueueOf(row) is not { } q) return;
        if (row.State != TransferState.Failed) q.Resume(row.Id);
        else if (_pushRows.ContainsKey(row.Id) || _aiRows.ContainsKey(row.Id) || _sentRows.ContainsKey(row.Id)) q.Retry(row.Id); // that file, not the whole Browse queue
        else q.RetryFailed();
    }

    [RelayCommand]
    private void Cancel(TransferRowViewModel? row)
    {
        if (row == null) return;
        if (_pushRows.TryGetValue(row.Id, out var service)) service.Cancel(row.Id); // remembered: not pushed again
        else if (_aiRows.TryGetValue(row.Id, out var ai)) ai.Cancel(row.Id);
        else QueueOf(row)?.Cancel(row.Id);
    }

    /// <summary>Retries failed items and asks again about conflicts the user closed without answering.</summary>
    [RelayCommand]
    private void RetryFailed()
    {
        foreach (var q in Asked()) q.RetryFailed();
        _declined.Clear();
    }

    [RelayCommand]
    private void ClearFinished()
    {
        foreach (var q in Asked()) q.RemoveFinished();
        foreach (var service in _push?.Services ?? []) service.Queue.RemoveFinished();
        foreach (var (_, queue) in _ai?.Queues ?? []) queue.RemoveFinished();
        Sync(_queue);
    }
}
