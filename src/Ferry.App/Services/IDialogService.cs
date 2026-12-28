using Ferry.Core.Transfer;

namespace Ferry.App.Services;

/// <summary>Everything a view model may ask the user. The UI implements it with dialogs; tests script it.</summary>
public interface IDialogService
{
    Task<bool> ConfirmAsync(string title, string message);
    /// <summary>Trust a server's certificate / host key. <paramref name="changed"/> = it differs from the saved one (possible attack).</summary>
    Task<bool> TrustAsync(string host, string fingerprint, bool changed);
    /// <summary>Target already exists. Null = user closed the dialog without choosing.</summary>
    Task<(ConflictAction Action, bool ForAll)?> AskConflictAsync(string name, string direction);
    Task<string?> PromptAsync(string title, string initial);
    Task ShowErrorAsync(string title, string message);
    /// <summary>Add or edit a server user. Null = cancelled. Password empty when editing = keep the old one.</summary>
    Task<UserEdit?> EditUserAsync(UserEdit? existing);
    Task<string?> PickFolderAsync(string title);
    /// <summary>Lets the owner pick a PNG, JPG or WebP. Null = cancelled. The caller closes the stream.</summary>
    Task<Stream?> PickPictureAsync(string title);
    /// <summary>Shows the site editor. True = user pressed Save (the editor holds the values).</summary>
    Task<bool> EditSiteAsync(ViewModels.SiteEditorViewModel editor);
    /// <summary>Someone asks to view this PC's screen. Shows the window first; Deny on timeout (30 s) or when
    /// <paramref name="ct"/> is cancelled (the host stopped waiting). The request carries the host's saved name for a
    /// paired device and the sign-in method, never only what the viewer says about itself.</summary>
    Task<Ferry.Screen.Host.Approval> ApproveScreenAsync(Ferry.Screen.Host.ScreenApprovalRequest request, CancellationToken ct);
    /// <summary>The host doesn't know this device: sign in with a Ferry user there, or a share code. Null = cancelled.
    /// <paramref name="user"/>/<paramref name="password"/> prefill from the site.</summary>
    Task<Ferry.Screen.Viewer.ScreenCredentials?> AskScreenCredentialsAsync(string host, string? user, string? password);
    /// <summary>An AI program not remembered yet wants to connect. Allow, Deny, or TimedOut after 60 s on screen; Deny when
    /// <paramref name="ct"/> is cancelled (it disconnected) — while waiting in line it is then never shown.</summary>
    Task<Ferry.Core.Ai.AiDecision> ApproveAiClientAsync(Ferry.Core.Ai.AiClientIdentity client, CancellationToken ct);
    /// <summary>One AI write: Allow, Deny, DenyAndDisconnect, or TimedOut (same rules as <see cref="ApproveAiClientAsync"/>).</summary>
    Task<Ferry.Core.Ai.AiDecision> ApproveAiWriteAsync(Ferry.Core.Ai.AiWriteRequest request, CancellationToken ct);
}

public sealed record UserEdit(string Name, string Password, string Folder, bool ReadOnly);
