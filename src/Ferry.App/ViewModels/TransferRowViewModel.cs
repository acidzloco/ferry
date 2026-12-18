using CommunityToolkit.Mvvm.ComponentModel;
using Ferry.App.Services;
using Ferry.Core.Transfer;

namespace Ferry.App.ViewModels;

/// <summary>One line of the transfer list. Updated from the queue on each UI tick, never from worker threads.</summary>
public sealed partial class TransferRowViewModel(Guid id) : ObservableObject
{
    public Guid Id { get; } = id;

    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string DirectionIcon { get; set; } = "Upload";
    [ObservableProperty] public partial bool IsUpload { get; set; } = true;
    [ObservableProperty] public partial double Percent { get; set; }
    [ObservableProperty] public partial string ProgressText { get; set; } = "";
    [ObservableProperty] public partial string SpeedText { get; set; } = "";
    [ObservableProperty] public partial string EtaText { get; set; } = "";
    [ObservableProperty] public partial TransferState State { get; set; }
    [ObservableProperty] public partial string StateText { get; set; } = "";
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial bool CanPause { get; set; }
    [ObservableProperty] public partial bool CanResume { get; set; }
    [ObservableProperty] public partial bool CanCancel { get; set; }
    /// <summary>"Push → PS5 Ruang Tamu" for Push's files; null for Browse transfers.</summary>
    [ObservableProperty] public partial string? Source { get; set; }
    /// <summary>Answered right in the row with Overwrite / Skip (never the pop-up): a pushed file the PS5 already has, or an
    /// AI helper's file that already exists.</summary>
    [ObservableProperty] public partial bool IsPushDecision { get; set; }
    /// <summary>"waiting: Claude is writing this" while an AI helper holds this row's target.</summary>
    [ObservableProperty] public partial string? WaitingFor { get; set; }
    /// <summary>The owner may cancel the AI's transfer that this row waits for.</summary>
    [ObservableProperty] public partial bool CanCancelAi { get; set; }

    public void Refresh(TransferItem item)
    {
        Apply(item.Direction, item.Name, item.TotalBytes, item.TransferredBytes, item.BytesPerSecond, item.Eta, item.State,
            item.Failure is { } failure ? RemoteErrors.Describe(failure) : item.Error);
        WaitingFor = item.WaitingFor;
        CanCancelAi = WaitingFor != null;
        if (WaitingFor is { } waiting) StateText = waiting;
    }

    internal void Apply(TransferDirection direction, string name, long total, long done, double bytesPerSecond,
        TimeSpan? eta, TransferState state, string? error)
    {
        Name = name;
        IsUpload = direction == TransferDirection.Upload;
        DirectionIcon = IsUpload ? "Upload" : "Download";
        Percent = total > 0 ? Math.Min(100, done * 100.0 / total) : state == TransferState.Completed ? 100 : 0;
        ProgressText = $"{Format.Bytes(done)} / {Format.Bytes(total)}";
        var running = state == TransferState.Running;
        SpeedText = running ? Format.Speed(bytesPerSecond) : "";
        EtaText = running ? Format.Eta(eta) : "";
        State = state;
        Error = error;
        StateText = state switch
        {
            TransferState.Queued => "Queued",
            TransferState.Running => "Transferring",
            TransferState.Paused => "Paused",
            TransferState.Completed => "Done",
            TransferState.Failed => "Failed: " + error,
            TransferState.Cancelled => "Cancelled",
            TransferState.Skipped => "Skipped",
            TransferState.NeedsDecision => "Already exists — waiting for you",
            _ => state.ToString(),
        };
        CanPause = state is TransferState.Queued or TransferState.Running;
        CanResume = state is TransferState.Paused or TransferState.Failed;
        CanCancel = state is TransferState.Queued or TransferState.Running or TransferState.Paused or TransferState.NeedsDecision or TransferState.Failed;
    }
}
