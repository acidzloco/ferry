using CommunityToolkit.Mvvm.ComponentModel;
using Ferry.App.Services;
using Ferry.Core.Ai;

namespace Ferry.App.ViewModels;

/// <summary>
/// An AI helper's question to the owner: a first connect (<c>request</c> null) or one write. Every text is made safe to
/// read (<see cref="SafeText.Escape"/>). The 60 s countdown and the 1.5 s before Allow works both start at
/// <see cref="Shown"/> — when the dialog is really on screen, not while it waits behind another one.
/// </summary>
public sealed partial class AiApprovalViewModel : ObservableObject
{
    public static readonly TimeSpan AllowDelay = TimeSpan.FromMilliseconds(1500);
    public const int CountdownSeconds = 60;

    private readonly TimeProvider _time;
    private long? _shownAt;
    private bool _expired;

    public AiApprovalViewModel(AiClientIdentity client, AiWriteRequest? request, TimeProvider time)
    {
        _time = time;
        var label = SafeText.Escape(client.Label);
        IsWrite = request != null;
        Title = request == null ? $"{label} wants to use Ferry's AI helpers" : $"{label} wants to {SafeText.Escape(request.Action)}";
        var program = SafeText.Escape(client.ImagePath ?? "an unknown program");
        if (client.ScriptPath is { } script) program += $" running {SafeText.Escape(script)}";
        if (client.SelfName is { Length: > 0 } self) program += $" — calls itself '{SafeText.Escape(self)}'";
        Program = program;
        if (request == null) return;
        FromTo = request.Destination is { } to
            ? $"{SafeText.Escape(request.Source)} → {SafeText.Escape(to)}"
            : SafeText.Escape(request.Source);
        if (request.Bytes is { } bytes)
            SizeText = request.Files is { } n ? $"{Format.Bytes(bytes)} in {n} {(n == 1 ? "file" : "files")}" : Format.Bytes(bytes);
        var notes = new List<string>();
        if (request.LeftOut > 0) notes.Add($"{request.LeftOut} left out (links or unreadable)");
        if (request.AlreadyExist > 0)
            notes.Add($"{request.AlreadyExist} already {(request.AlreadyExist == 1 ? "exists" : "exist")} — you'll be asked per file");
        if (request.StagingNote is { } staging) notes.Add(SafeText.Escape(staging));
        Notes = notes;
    }

    public bool IsWrite { get; }
    /// <summary>"claude.exe wants to upload".</summary>
    public string Title { get; }
    /// <summary>The program's full path (what Ferry saw), plus its script and what it calls itself.</summary>
    public string Program { get; }
    /// <summary>"local:Work/a.pdf → site:Box/in" (or just the place, for create folder / delete).</summary>
    public string? FromTo { get; }
    public string? SizeText { get; }
    public IReadOnlyList<string> Notes { get; } = [];
    public bool HasNotes => Notes.Count > 0;

    [ObservableProperty] public partial bool CanAllow { get; private set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CountdownText))]
    public partial int SecondsLeft { get; private set; } = CountdownSeconds;

    public string CountdownText => $"Denied automatically in {SecondsLeft} s if you do nothing.";

    /// <summary>The countdown reached zero (raised once).</summary>
    public event Action? Expired;

    /// <summary>The dialog is on screen now: both clocks start.</summary>
    public void Shown()
    {
        _shownAt ??= _time.GetTimestamp();
        Update();
    }

    /// <summary>Re-reads the clock (UI thread, a few times a second while shown).</summary>
    public void Update()
    {
        if (_shownAt is not { } shownAt || _expired) return;
        var elapsed = _time.GetElapsedTime(shownAt);
        SecondsLeft = Math.Max(0, CountdownSeconds - (int)Math.Floor(elapsed.TotalSeconds));
        CanAllow = SecondsLeft > 0 && elapsed >= AllowDelay;
        if (SecondsLeft > 0) return;
        _expired = true;
        Expired?.Invoke();
    }
}
