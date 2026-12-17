namespace Ferry.Core.Ai;

public enum AiDecision { Allow, Deny, DenyAndDisconnect, TimedOut }

/// <summary>What a write popup shows. Every string is already made safe to read (<see cref="SafeText.Escape"/>).</summary>
public sealed record AiWriteRequest(AiClientIdentity Client, string Action, string Source, string? Destination, long? Bytes,
    int? Files, int LeftOut, int AlreadyExist, string? StagingNote);

/// <summary>
/// The owner's answer to an AI. The approver owns the 60 s countdown: it starts when its dialog is actually shown (not
/// while it waits behind another client's popup) and ends in <see cref="AiDecision.TimedOut"/>. The token is the
/// session's only: a disconnect or the kill switch cancels it, which closes the dialog or takes the request out of
/// the wait line — that counts as a deny. Core adds no timer of its own.
/// </summary>
public interface IAiApprover
{
    /// <summary>First connect of a program not remembered yet: Allow, Deny or TimedOut.</summary>
    Task<AiDecision> ApproveClientAsync(AiClientIdentity client, CancellationToken ct);

    Task<AiDecision> ApproveWriteAsync(AiWriteRequest request, CancellationToken ct);
}

/// <summary>One MCP session's program. <see cref="OpenPopups"/> enforces one open popup per client.</summary>
public sealed class AiCaller(AiClientIdentity identity)
{
    public AiClientIdentity Identity { get; } = identity;
    internal int OpenPopups;
}
