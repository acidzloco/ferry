using Ferry.App.Services;
using Ferry.Core.Transfer;

namespace Ferry.App.Tests.Fakes;

/// <summary>Scriptable dialogs: set the answers, read back what was asked.</summary>
public sealed class FakeDialogs : IDialogService
{
    public bool ConfirmAnswer { get; set; } = true;
    public bool TrustAnswer { get; set; } = true;
    public (ConflictAction Action, bool ForAll)? ConflictAnswer { get; set; } = (ConflictAction.Overwrite, false);
    public string? PromptAnswer { get; set; }
    public List<string> Confirms { get; } = [];
    public List<(string Host, string Fingerprint, bool Changed)> Trusts { get; } = [];
    public List<string> Conflicts { get; } = [];
    public List<string> Errors { get; } = [];

    public Task<bool> ConfirmAsync(string title, string message) { lock (this) Confirms.Add(message); return Task.FromResult(ConfirmAnswer); }
    public Task<bool> TrustAsync(string host, string fingerprint, bool changed) { lock (this) Trusts.Add((host, fingerprint, changed)); return Task.FromResult(TrustAnswer); }
    public Task<(ConflictAction Action, bool ForAll)?> AskConflictAsync(string name, string direction) { lock (this) Conflicts.Add(name); return Task.FromResult(ConflictAnswer); }
    public Task<string?> PromptAsync(string title, string initial) => Task.FromResult(PromptAnswer);
    public UserEdit? UserAnswer { get; set; }
    public string? FolderAnswer { get; set; }
    public Task<UserEdit?> EditUserAsync(UserEdit? existing) => Task.FromResult(UserAnswer);
    public Task<string?> PickFolderAsync(string title) => Task.FromResult(FolderAnswer);
    public Func<Stream?> PictureAnswer { get; set; } = () => null;
    public Task<Stream?> PickPictureAsync(string title) => Task.FromResult(PictureAnswer());
    /// <summary>Plays the user in the site editor: change fields, return true to Save.</summary>
    public Func<Ferry.App.ViewModels.SiteEditorViewModel, bool> SiteEditor { get; set; } = _ => false;
    public Ferry.App.ViewModels.SiteEditorViewModel? LastEditor { get; private set; }
    public Task<bool> EditSiteAsync(Ferry.App.ViewModels.SiteEditorViewModel editor) { LastEditor = editor; return Task.FromResult(SiteEditor(editor)); }
    public Ferry.Screen.Host.Approval ApprovalAnswer { get; set; } = Ferry.Screen.Host.Approval.AllowOnce;
    public List<(string Device, string Ip)> Approvals { get; } = [];
    /// <summary>Each question's device and whether it said "with sound".</summary>
    public List<(string Device, bool WithSound)> ApprovalSound { get; } = [];
    /// <summary>Every question in full (stored name, sign-in method, address, sound).</summary>
    public List<Ferry.Screen.Host.ScreenApprovalRequest> ApprovalRequests { get; } = [];
    public Task<Ferry.Screen.Host.Approval> ApproveScreenAsync(Ferry.Screen.Host.ScreenApprovalRequest request, CancellationToken ct)
    {
        var device = request.StoredName ?? request.DeviceName;
        lock (this) { Approvals.Add((device, request.Ip.ToString())); ApprovalSound.Add((device, request.WithSound)); ApprovalRequests.Add(request); }
        return Task.FromResult(ApprovalAnswer);
    }
    public Ferry.Screen.Viewer.ScreenCredentials? ScreenCredentialsAnswer { get; set; }
    public List<(string Host, string? User, string? Password)> ScreenCredentialPrompts { get; } = [];
    public Task<Ferry.Screen.Viewer.ScreenCredentials?> AskScreenCredentialsAsync(string host, string? user, string? password)
    {
        lock (this) ScreenCredentialPrompts.Add((host, user, password));
        return Task.FromResult(ScreenCredentialsAnswer);
    }
    public Ferry.Core.Ai.AiDecision AiClientAnswer { get; set; } = Ferry.Core.Ai.AiDecision.Allow;
    public Ferry.Core.Ai.AiDecision AiWriteAnswer { get; set; } = Ferry.Core.Ai.AiDecision.Allow;
    public List<Ferry.Core.Ai.AiClientIdentity> AiClients { get; } = [];
    public List<Ferry.Core.Ai.AiWriteRequest> AiWrites { get; } = [];
    public Task<Ferry.Core.Ai.AiDecision> ApproveAiClientAsync(Ferry.Core.Ai.AiClientIdentity client, CancellationToken ct)
    {
        lock (this) AiClients.Add(client);
        return Task.FromResult(AiClientAnswer);
    }
    public Task<Ferry.Core.Ai.AiDecision> ApproveAiWriteAsync(Ferry.Core.Ai.AiWriteRequest request, CancellationToken ct)
    {
        lock (this) AiWrites.Add(request);
        return Task.FromResult(AiWriteAnswer);
    }
    public Task ShowErrorAsync(string title, string message) { lock (this) Errors.Add(message); return Task.CompletedTask; }
}
