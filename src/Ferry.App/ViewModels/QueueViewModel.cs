using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;
using Ferry.Core.Transfer;

namespace Ferry.App.ViewModels;

/// <summary>
/// The transfer list. Polls the queue on each UI tick (workers never touch bound collections) and asks the user
/// about existing targets one at a time; "do this for all" answers the rest of this queue's conflicts.
/// </summary>
public sealed partial class QueueViewModel : ObservableObject
{
    private readonly IDialogService _dialogs;
    private readonly Dictionary<Guid, TransferRowViewModel> _rows = [];
    private readonly HashSet<Guid> _declined = [];
    private ConflictAction? _forAll;
    private bool _asking;
    private TransferQueue? _queue;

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
    public int ActiveCount => _queue?.Snapshot().Count(i => i.State is TransferState.Queued or TransferState.Running or TransferState.NeedsDecision) ?? 0;

    public bool HasWork => ActiveCount > 0;

    /// <summary>Shows <paramref name="queue"/> (null = not connected).</summary>
    public void Attach(TransferQueue? queue)
    {
        _queue = queue;
        _rows.Clear();
        Rows.Clear();
        _declined.Clear();
        _forAll = null;
        Summary = "No transfers";
    }

    internal async Task TickAsync()
    {
        if (_queue is not { } q) return;
        Sync(q);
        if (!_asking) await AskConflictsAsync(q);
    }

    private void Sync(TransferQueue q)
    {
        var items = q.Snapshot();
        var ids = items.Select(i => i.Id).ToHashSet();
        foreach (var gone in _rows.Keys.Where(id => !ids.Contains(id)).ToList())
        {
            Rows.Remove(_rows[gone]);
            _rows.Remove(gone);
        }
        foreach (var item in items)
        {
            if (!_rows.TryGetValue(item.Id, out var row))
            {
                row = new TransferRowViewModel(item.Id);
                _rows[item.Id] = row;
                Rows.Add(row);
            }
            row.Refresh(item);
        }
        Summary = Summarize(items);
        // "Do this for all remaining files" covers the batch it was given in; once nothing is left to do, ask again next time.
        if (!items.Any(i => i.State is TransferState.Queued or TransferState.Running or TransferState.NeedsDecision)) _forAll = null;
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
        if (_forAll is { } all)
        {
            foreach (var w in waiting) q.Resolve(w.Id, all);
            return;
        }

        var first = waiting[0];
        _asking = true;
        try
        {
            var answer = await _dialogs.AskConflictAsync(first.Name, first.Direction == TransferDirection.Upload ? "upload" : "download");
            if (!ReferenceEquals(_queue, q)) return; // disconnected while the dialog was open
            if (answer is not { } a)
            {
                _declined.Add(first.Id);
                return;
            }
            if (a.ForAll)
            {
                _forAll = a.Action;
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
    private void Pause(TransferRowViewModel? row) { if (row != null) _queue?.Pause(row.Id); }

    [RelayCommand]
    private void Resume(TransferRowViewModel? row)
    {
        if (row == null || _queue == null) return;
        if (row.State == TransferState.Failed) _queue.RetryFailed();
        else _queue.Resume(row.Id);
    }

    [RelayCommand]
    private void Cancel(TransferRowViewModel? row) { if (row != null) _queue?.Cancel(row.Id); }

    /// <summary>Retries failed items and asks again about conflicts the user closed without answering.</summary>
    [RelayCommand]
    private void RetryFailed()
    {
        _queue?.RetryFailed();
        _declined.Clear();
    }

    [RelayCommand]
    private void ClearFinished()
    {
        if (_queue is not { } q) return;
        q.RemoveFinished();
        Sync(q);
    }
}
