namespace Ferry.Core.Server;

public enum FileWriteStage { Started, Completed, Incomplete }

/// <summary>A client wrote a file on this server: <see cref="FileWriteStage.Started"/> once the file is open, then
/// <see cref="FileWriteStage.Completed"/> or <see cref="FileWriteStage.Incomplete"/> after it is closed. A rename
/// (RNTO) raises Completed for the new name. In-process only; the path is the physical (full) path.</summary>
public sealed record FileWriteEvent(string PhysicalPath, FileWriteStage Stage);
