using CommunityToolkit.Mvvm.ComponentModel;
using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Core.Ai;
using Ferry.Core.Transfer;
using Ferry.Mobile.ViewModels;
using Ferry.Screen.Host;
using Ferry.Screen.Viewer;

namespace Ferry.Mobile.Services;

/// <summary>
/// <see cref="IDialogService"/> as sheets in the main view's overlay layer, newest on top. Back (and leaving the app while
/// the viewer waits on one) resolves the top sheet as cancelled. Host and AI prompts don't exist on the phone: the phone
/// is never a screen host or an AI helper server, so those answer Deny without showing anything.
/// </summary>
public sealed partial class MobileDialogService(IUiDispatcher ui) : ObservableObject, IDialogService
{
    private readonly Lock _gate = new();
    private readonly List<SheetViewModel> _stack = [];

    /// <summary>The sheet on screen, or null.</summary>
    public SheetViewModel? Top { get { lock (_gate) return _stack.Count > 0 ? _stack[^1] : null; } }
    public bool HasSheet => Top != null;
    /// <summary><see cref="Top"/>, split by who scrolls it: the main view, or the sheet itself.</summary>
    public SheetViewModel? ShortTop => Top is { ScrollsItself: false } s ? s : null;
    public SheetViewModel? LongTop => Top is { ScrollsItself: true } s ? s : null;
    public bool TopScrollsItself => LongTop != null;

    /// <summary>Resolves the top sheet as cancelled. False when no sheet is open.</summary>
    public bool CancelTop()
    {
        var top = Top;
        if (top == null) return false;
        top.Cancel();
        return true;
    }

    /// <summary>Cancels every open sheet, newest first.</summary>
    public void CancelAll()
    {
        while (CancelTop()) { }
    }

    /// <summary>Shows a sheet of the phone's own (e.g. Device check); the task ends when it closes.</summary>
    public Task<T> ShowSheetAsync<T>(SheetViewModel<T> sheet) => Show(sheet);

    private Task<T> Show<T>(SheetViewModel<T> sheet)
    {
        sheet.Closed += OnClosed;
        lock (_gate) _stack.Add(sheet);
        ui.Post(Notify);
        return sheet.Answer;
    }

    private void OnClosed(SheetViewModel sheet)
    {
        lock (_gate) _stack.Remove(sheet);
        ui.Post(Notify);
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(Top));
        OnPropertyChanged(nameof(HasSheet));
        OnPropertyChanged(nameof(ShortTop));
        OnPropertyChanged(nameof(LongTop));
        OnPropertyChanged(nameof(TopScrollsItself));
    }

    public Task<bool> ConfirmAsync(string title, string message) => Show(new ConfirmSheet(title, message));
    public Task<bool> TrustAsync(string host, string fingerprint, bool changed) => Show(new TrustSheet(host, fingerprint, changed));
    public Task<(ConflictAction Action, bool ForAll)?> AskConflictAsync(string name, string direction) => Show(new ConflictSheet(name, direction));
    public Task<string?> PromptAsync(string title, string initial) => Show(new PromptSheet(title, initial));
    public Task ShowErrorAsync(string title, string message) => Show(new ErrorSheet(title, message));
    public Task<bool> EditSiteAsync(SiteEditorViewModel editor) => Show(new SiteEditorSheet(editor));
    public Task<ScreenCredentials?> AskScreenCredentialsAsync(string host, string? user, string? password) =>
        Show(new ScreenCredentialsSheet(host, user, password));

    /// <summary>The phone has no folder picker for desktop paths; phone folders are added under Files (Add folder…).</summary>
    public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);

    public Task<Stream?> PickPictureAsync(string title) => DialogService.PickPictureAsync(
        Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.ISingleViewApplicationLifetime { MainView: { } view }
            ? Avalonia.Controls.TopLevel.GetTopLevel(view) : null, title);

    // Not on the phone: it hosts no screen, no FTP users and no AI helpers.
    public Task<UserEdit?> EditUserAsync(UserEdit? existing) => Task.FromResult<UserEdit?>(null);
    public Task<Approval> ApproveScreenAsync(ScreenApprovalRequest request, CancellationToken ct) => Task.FromResult(Approval.Deny);
    public Task<AiDecision> ApproveAiClientAsync(AiClientIdentity client, CancellationToken ct) => Task.FromResult(AiDecision.Deny);
    public Task<AiDecision> ApproveAiWriteAsync(AiWriteRequest request, CancellationToken ct) => Task.FromResult(AiDecision.Deny);
}
