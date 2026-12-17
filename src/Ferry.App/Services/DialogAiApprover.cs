using Ferry.Core.Ai;

namespace Ferry.App.Services;

/// <summary>The AI helpers' questions, asked through the app's dialogs (real ones, or scripted ones in tests).</summary>
public sealed class DialogAiApprover(IDialogService dialogs) : IAiApprover
{
    public Task<AiDecision> ApproveClientAsync(AiClientIdentity client, CancellationToken ct) => dialogs.ApproveAiClientAsync(client, ct);
    public Task<AiDecision> ApproveWriteAsync(AiWriteRequest request, CancellationToken ct) => dialogs.ApproveAiWriteAsync(request, ct);
}
