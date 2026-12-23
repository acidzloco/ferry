using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.ViewModels;
using Ferry.Core.Transfer;
using Ferry.Screen.Host;
using Ferry.Screen.Viewer;

namespace Ferry.Mobile.ViewModels;

/// <summary>A sheet over the page (the phone's dialog). Back or leaving the app cancels it.</summary>
public abstract class SheetViewModel(string title) : ObservableObject
{
    public string Title { get; } = title;
    /// <summary>A long sheet that scrolls its own middle part, so its buttons stay in sight.</summary>
    public virtual bool ScrollsItself => false;
    /// <summary>Resolves the sheet with its "cancelled" answer (false, null, Deny).</summary>
    public abstract void Cancel();
    internal event Action<SheetViewModel>? Closed;
    protected void RaiseClosed() => Closed?.Invoke(this);
}

public abstract partial class SheetViewModel<T>(string title, T cancelled) : SheetViewModel(title)
{
    private readonly TaskCompletionSource<T> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<T> Answer => _answer.Task;

    protected void Complete(T value)
    {
        if (_answer.TrySetResult(value)) RaiseClosed();
    }

    public override void Cancel() => Complete(cancelled);

    /// <summary>The sheet's Cancel button.</summary>
    [RelayCommand]
    private void Dismiss() => Cancel();
}

public sealed partial class ConfirmSheet(string title, string message) : SheetViewModel<bool>(title, false)
{
    public string Message { get; } = message;
    [RelayCommand] private void Yes() => Complete(true);
}

/// <summary>A PC (or another viewer) wants to view this phone's screen: Allow once / Always allow / Deny.</summary>
public sealed partial class ScreenApprovalSheet(ScreenApprovalRequest request) : SheetViewModel<Approval>("View your screen?", Approval.Deny)
{
    public ScreenApprovalRequest Request { get; } = request;
    public string Device => Request.StoredName ?? Request.DeviceName;
    public string Detail => Request.StoredName is not null
        ? $"{Request.DeviceName} ({Request.Ip}) — a device you allowed before, signing in with its paired key"
        : $"{Request.DeviceName} ({Request.Ip}) — {SignIn}";
    private string SignIn => Request.SignIn switch
    {
        "key" => "signing in with its paired device key" + (Request.User is { Length: > 0 } u ? " as " + u : ""),
        "password" => "signing in as Ferry user " + Request.User,
        _ => "with a one-time share code",
    };
    [RelayCommand] private void AllowOnce() => Complete(Approval.AllowOnce);
    [RelayCommand] private void AlwaysAllow() => Complete(Approval.AlwaysAllow);
    [RelayCommand] private void DenyNow() => Complete(Approval.Deny);
}

/// <summary>Settings → Notices: the third-party licences shipped in the app, one line per row (the list virtualises).</summary>
public sealed partial class NoticesSheet(string text) : SheetViewModel<bool>("Notices", false)
{
    public string Text { get; } = text;
    public IReadOnlyList<string> Lines { get; } = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
    [RelayCommand] private void Close() => Complete(true);
}

public sealed partial class ErrorSheet(string title, string message) : SheetViewModel<bool>(title, false)
{
    public string Message { get; } = message;
    [RelayCommand] private void Ok() => Complete(true);
}

public sealed partial class PromptSheet(string title, string initial) : SheetViewModel<string?>(title, null)
{
    [ObservableProperty] public partial string Text { get; set; } = initial;
    [RelayCommand] private void Ok() => Complete(Text);
}

public sealed partial class TrustSheet(string host, string fingerprint, bool changed) : SheetViewModel<bool>(changed ? "Server identity changed" : "Trust this server?", false)
{
    public string Fingerprint { get; } = fingerprint;
    public bool Changed { get; } = changed;
    public string Message { get; } = changed
        ? $"The identity of {host} is DIFFERENT from last time. This can mean someone is intercepting the connection. Only trust it if you just reinstalled or changed that server."
        : $"First time connecting to {host}. Check that this fingerprint matches the one shown on the server, then trust it. Ferry will remember it.";
    [RelayCommand] private void Trust() => Complete(true);
}

public sealed partial class ConflictSheet(string name, string direction) : SheetViewModel<(ConflictAction Action, bool ForAll)?>("File already exists", null)
{
    public string Message { get; } = $"\"{name}\" already exists {(direction == "upload" ? "on the server" : "on the phone")}.";
    [ObservableProperty] public partial bool ForAll { get; set; }
    [RelayCommand] private void Choose(ConflictAction action) => Complete((action, ForAll));
}

public sealed partial class ScreenCredentialsSheet : SheetViewModel<ScreenCredentials?>
{
    public ScreenCredentialsSheet(string host, string? user, string? password) : base("Sign in to view the screen", null)
    {
        Message = $"{host} doesn't know this phone yet. The host still has to allow you after this.";
        User = user ?? "";
        Password = password ?? "";
        UseCode = string.IsNullOrEmpty(user);
    }

    public string Message { get; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(UseLogin))] public partial bool UseCode { get; set; }
    public bool UseLogin { get => !UseCode; set => UseCode = !value; }
    [ObservableProperty] public partial string Code { get; set; } = "";
    [ObservableProperty] public partial string User { get; set; }
    [ObservableProperty] public partial string Password { get; set; }

    [RelayCommand]
    private void Connect() => Complete(UseCode
        ? new ScreenCredentials(null, null, Code.Trim())
        : new ScreenCredentials(User.Trim(), Password, null));
}

/// <summary>The site editor as a full-screen sheet. Save only when the editor's values are valid.</summary>
public sealed partial class SiteEditorSheet(SiteEditorViewModel editor) : SheetViewModel<bool>(editor.IsNew ? "Add site" : "Edit site", false) // a new site says Add even when prefilled (PS5 template, found host)
{
    public SiteEditorViewModel Editor { get; } = editor;
    public override bool ScrollsItself => true;
    [RelayCommand] private void Save() { if (Editor.IsValid) Complete(true); }
}
