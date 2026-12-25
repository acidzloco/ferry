namespace Ferry.Core.Transfer;

/// <summary>
/// One file at the end of its run in a <see cref="TransferQueue"/> (Completed, Failed, Skipped, Cancelled or Paused),
/// for the Logbook. <paramref name="Bytes"/> is what actually moved; <paramref name="Name"/> the file's name only
/// (never a folder on this PC). Reporting only: the queue does exactly what it did before.
/// </summary>
public sealed record TransferReport(TransferDirection Direction, string Name, long Bytes, TransferState State);
