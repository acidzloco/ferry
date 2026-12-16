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
}
