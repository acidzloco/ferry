using CommunityToolkit.Mvvm.ComponentModel;
using Ferry.Core.Ai;
using Ferry.Screen.Host;

namespace Ferry.App.ViewModels;

/// <summary>The "someone wants to view your screen" question: who (the host's saved name when the device is paired,
/// and what it calls itself), from where, how it signed in, whether sound goes too, and a 30 s countdown to Deny.</summary>
public sealed partial class ApprovalPromptViewModel(ScreenApprovalRequest request, int seconds = 30) : ObservableObject
{
    /// <summary>The name to lead with: the host's own saved name for a paired device, else what the viewer says.</summary>
    public string Device { get; } = SafeText.Escape(request.StoredName ?? request.DeviceName);
    public string Ip { get; } = request.Ip.ToString();
    public bool WithSound { get; } = request.WithSound;

    /// <summary>How it proved who it is: its paired key, a Ferry user and password, or a one-time share code.</summary>
    public string SignInText { get; } = request.SignIn switch
    {
        "key" => "Signed in with its paired device key.",
        "code" => "Signed in with a one-time share code.",
        _ => string.IsNullOrEmpty(request.User)
            ? "Signed in with a Ferry user name and password."
            : $"Signed in with the Ferry user \u201c{SafeText.Escape(request.User)}\u201d and its password.",
    };

    /// <summary>Shown when the device is not paired, or calls itself something else than the name it is saved under.</summary>
    public string? Note { get; } = request.StoredName is { Length: > 0 } stored
        ? string.Equals(stored, request.DeviceName, StringComparison.Ordinal) ? null : $"It calls itself \u201c{SafeText.Escape(request.DeviceName)}\u201d."
        : $"Not a paired device \u2014 the name is what it says about itself: \u201c{SafeText.Escape(request.DeviceName)}\u201d.";

    public bool HasNote => Note != null;

    /// <summary>The whole question, e.g. "LAPTOP (10.0.0.2) wants to view your screen with sound."</summary>
    public string Question => $"{Device} ({Ip}){QuestionEnd}";

    /// <summary>What follows "Device (ip)" in the dialog, where the name and address are styled apart.</summary>
    public string QuestionEnd => WithSound ? ") wants to view your screen with sound." : ") wants to view your screen.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountdownText))]
    public partial int SecondsLeft { get; private set; } = seconds;

    public string CountdownText => $"Denied automatically in {SecondsLeft} s if you do nothing.";

    /// <summary>The countdown reached zero (raised once).</summary>
    public event Action? Expired;

    /// <summary>Called once a second while the question is on screen.</summary>
    public void Tick()
    {
        if (SecondsLeft == 0) return;
        SecondsLeft--;
        if (SecondsLeft == 0) Expired?.Invoke();
    }
}
