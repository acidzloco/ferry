using CommunityToolkit.Mvvm.ComponentModel;

namespace Ferry.App.ViewModels;

/// <summary>The "someone wants to view your screen" question: who, from where, and a 30 s countdown to Deny.</summary>
public sealed partial class ApprovalPromptViewModel(string device, string ip, int seconds = 30) : ObservableObject
{
    public string Device { get; } = device;
    public string Ip { get; } = ip;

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
