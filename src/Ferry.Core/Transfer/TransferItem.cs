using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Ferry.Core.Transfer;

public enum TransferDirection { Upload, Download }

public enum TransferState { Queued, Running, Paused, Completed, Failed, Cancelled, Skipped, /// <summary>Target exists; waiting for the user (see TransferQueue.Resolve).</summary>
    NeedsDecision }

/// <summary>One file in the queue. Properties change on worker threads; UIs must marshal to their UI thread.</summary>
public sealed class TransferItem : INotifyPropertyChanged
{
    private string _localPath;
    private string _remotePath;
    private long _totalBytes;
    private long _transferredBytes;
    private double _bytesPerSecond;
    private TimeSpan? _eta;
    private TransferState _state = TransferState.Queued;
    private string? _error;
    private int _attempts;

    internal TransferItem(TransferDirection direction, string localPath, string remotePath, ConflictAction conflict)
    {
        Direction = direction;
        _localPath = localPath;
        _remotePath = remotePath;
        Conflict = conflict;
    }

    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>Ferry has opened the target for writing, so any partial data there is Ferry's own and may be resumed.</summary>
    internal bool TargetStarted { get; set; }

    /// <summary>A worker has taken this item and is running it (guarded by locking the item): a Pause→Resume leaves
    /// the old channel entry behind, and that stale copy must not start the same file a second time.</summary>
    internal bool Claimed { get; set; }
    /// <summary>The server cannot resume: next attempt writes from 0.</summary>
    internal bool ForceRestart { get; set; }
    public TransferDirection Direction { get; }
    /// <summary>What to do if the target already exists before Ferry starts. Resume is treated as Ask:
    /// Ferry only ever resumes data it wrote itself.</summary>
    public ConflictAction Conflict { get; set; }

    public string LocalPath { get => _localPath; internal set => Set(ref _localPath, value); }
    public string RemotePath { get => _remotePath; internal set => Set(ref _remotePath, value); }
    public long TotalBytes { get => _totalBytes; internal set => Set(ref _totalBytes, value); }
    public long TransferredBytes { get => _transferredBytes; internal set => Set(ref _transferredBytes, value); }
    public double BytesPerSecond { get => _bytesPerSecond; internal set => Set(ref _bytesPerSecond, value); }
    public TimeSpan? Eta { get => _eta; internal set => Set(ref _eta, value); }
    public TransferState State
    {
        get => _state;
        internal set
        {
            Set(ref _state, value);
            // A settled item frees its destination (a waiting Overwrite/Skip question or a pause keeps it).
            if (value is TransferState.Completed or TransferState.Failed or TransferState.Skipped or TransferState.Cancelled)
                ReleaseDestination();
        }
    }

    /// <summary>Frees the destination this item holds (settled, forgotten, or its queue closed).</summary>
    internal void ReleaseDestination()
    {
        Lock?.Dispose();
        Lock = null;
        WaitingFor = null;
    }

    /// <summary>The AI that asked for this transfer (its label), or null for the owner's own.</summary>
    public string? AskedBy { get; set; }
    /// <summary>For AI transfers: the source's size and last-write as the owner approved them. Checked before every
    /// attempt; a change fails the item with "changed since approval" and sends nothing.</summary>
    public ApprovedSnapshot? Approved { get; set; }
    /// <summary>The destination this item holds (taken before its target is opened; released when it settles).</summary>
    public Ai.DestinationLock? Lock { get; set; }

    private string? _waitingFor;
    /// <summary>"waiting: &lt;AI&gt; is writing this" while another writer holds the destination.</summary>
    public string? WaitingFor { get => _waitingFor; internal set => Set(ref _waitingFor, value); }
    public string? Error { get => _error; internal set => Set(ref _error, value); }
    public int Attempts { get => _attempts; internal set => Set(ref _attempts, value); }
    /// <summary>Why the item failed (the last exception), set with <see cref="TransferState.Failed"/>.</summary>
    public Exception? Failure { get; internal set; }
    /// <summary>An existing target of exactly the same size that Ferry didn't write counts as already there
    /// (<see cref="TransferState.Skipped"/> with <see cref="AlreadyThere"/>) instead of asking.</summary>
    public bool SameSizeIsDone { get; set; }
    /// <summary>Skipped because an equal-size file was already there.</summary>
    public bool AlreadyThere { get; internal set; }
    /// <summary>After an upload, read the file back and compare SHA-256 (slow on big files).</summary>
    public bool VerifyReadBack { get; set; }

    public string Name => Path.GetFileName(Direction == TransferDirection.Upload ? LocalPath : RemotePath.Replace('/', Path.DirectorySeparatorChar));

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

/// <summary>A source file as the owner saw it in an approval popup.</summary>
public sealed record ApprovedSnapshot(long Size, DateTimeOffset? LastWriteUtc);

/// <summary>The source changed after the owner approved it: never retried, nothing of it is sent.</summary>
public sealed class ChangedSinceApprovalException() : IOException(Ai.AiText.Changed);
