using Ferry.Core.Ai;

namespace Ferry.App.Services;

/// <summary>
/// The AI helpers' questions, asked through the app's dialogs (real ones, or scripted ones in tests). The questions come
/// from pipe threads; dialogs live on the UI thread, so each is posted there (like the screen approval). A dialog that
/// fails, or a session that ends before its question is shown, counts as Deny.
/// </summary>
public sealed class DialogAiApprover(IDialogService dialogs, IUiDispatcher ui) : IAiApprover
{
    public Task<AiDecision> ApproveClientAsync(AiClientIdentity client, CancellationToken ct) =>
        OnUi(() => dialogs.ApproveAiClientAsync(client, ct), ct);

    public Task<AiDecision> ApproveWriteAsync(AiWriteRequest request, CancellationToken ct) =>
        OnUi(() => dialogs.ApproveAiWriteAsync(request, ct), ct);

    private Task<AiDecision> OnUi(Func<Task<AiDecision>> ask, CancellationToken ct)
    {
        var answer = new TaskCompletionSource<AiDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = ct.Register(() => answer.TrySetResult(AiDecision.Deny));
        ui.Post(async () =>
        {
            try { answer.TrySetResult(await ask()); }
            catch (Exception) { answer.TrySetResult(AiDecision.Deny); }
            finally { registration.Dispose(); }
        });
        return answer.Task;
    }
}
