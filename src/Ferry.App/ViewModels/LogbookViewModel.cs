using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;
using Ferry.Core.Logs;

namespace Ferry.App.ViewModels;

/// <summary>One line of the Logbook page: local time, kind, device (or user) and the short text.</summary>
public sealed record LogbookRowViewModel(string Time, string Kind, string Device, string Text);

/// <summary>
/// The Logbook page: who connected, when, which files moved and who had control, newest first, filtered by kind
/// and device. Reads its file once at start (a damaged line is skipped there), then follows new entries as the
/// recorder saves them. Clear asks first.
/// </summary>
public sealed partial class LogbookViewModel : ObservableObject, IDisposable
{
    public const string AllKinds = "All kinds";
    public const string AllDevices = "All devices";
    private const int MaxInMemory = 5000;
    /// <summary>A refused stranger picks its own name: the device filter must not grow without end.</summary>
    private const int MaxDevices = 200;

    private readonly Logbook _logbook;
    private readonly IUiDispatcher _ui;
    private readonly IDialogService _dialogs;
    private readonly TimeProvider _time;
    private readonly List<LogbookEntry> _all = []; // newest first
    private bool _disposed;

    public LogbookViewModel(Logbook logbook, IUiDispatcher ui, IDialogService dialogs, TimeProvider? time = null)
    {
        _logbook = logbook;
        _ui = ui;
        _dialogs = dialogs;
        _time = time ?? TimeProvider.System;
        Kinds = [AllKinds, "Screen", "Control", "Files", "Server sign-in", "Refused"];
        Devices.Add(AllDevices);
        // Read() gives newest first; Remember puts each at the top, so walk the file from the oldest.
        foreach (var entry in ReadSafely().Reverse()) Remember(entry);
        Apply();
    }

    public ObservableCollection<LogbookRowViewModel> Rows { get; } = [];
    public IReadOnlyList<string> Kinds { get; }
    public ObservableCollection<string> Devices { get; } = [];

    [ObservableProperty] public partial string SelectedKind { get; set; } = AllKinds;
    [ObservableProperty] public partial string SelectedDevice { get; set; } = AllDevices;
    [ObservableProperty] public partial string CountText { get; private set; } = "";
    [ObservableProperty] public partial bool IsEmpty { get; private set; } = true;

    partial void OnSelectedKindChanged(string value) => Apply();
    partial void OnSelectedDeviceChanged(string value) => Apply();

    /// <summary>A new entry was saved (any thread): shown at once when it passes the filters.</summary>
    public void EntryAdded(LogbookEntry entry)
    {
        if (_disposed) return;
        _ui.Post(() =>
        {
            if (_disposed) return;
            Remember(entry);
            if (Matches(entry))
            {
                Rows.Insert(0, Row(entry));
                while (Rows.Count > MaxInMemory) Rows.RemoveAt(Rows.Count - 1);
            }
            Counts();
        });
    }

    [RelayCommand]
    private async Task ClearAsync()
    {
        if (!await _dialogs.ConfirmAsync("Clear Logbook", "Remove every Logbook entry from this PC? This can't be undone.")) return;
        if (!await _logbook.ClearAsync())
        {
            await _dialogs.ShowErrorAsync("Clear Logbook", "The Logbook file could not be emptied. Another program may be using it; try again.");
            return;
        }
        _all.Clear();
        Rows.Clear();
        while (Devices.Count > 1) Devices.RemoveAt(Devices.Count - 1);
        if (SelectedDevice != AllDevices) SelectedDevice = AllDevices;
        if (SelectedKind != AllKinds) SelectedKind = AllKinds;
        Apply();
    }

    private IReadOnlyList<LogbookEntry> ReadSafely()
    {
        try { return _logbook.Read(); }
        catch (Exception) { return []; } // a damaged file must never stop Ferry from starting
    }

    private void Remember(LogbookEntry entry)
    {
        _all.Insert(0, entry);
        if (_all.Count > MaxInMemory) _all.RemoveAt(_all.Count - 1);
        if (entry.Device.Length == 0 || Devices.Count > MaxDevices || Devices.Contains(entry.Device)) return;
        var at = 1;
        while (at < Devices.Count && string.Compare(Devices[at], entry.Device, StringComparison.OrdinalIgnoreCase) < 0) at++;
        Devices.Insert(at, entry.Device);
    }

    private bool Matches(LogbookEntry entry) =>
        (SelectedKind == AllKinds || SelectedKind == KindText(entry.Kind))
        && (SelectedDevice == AllDevices || SelectedDevice == entry.Device);

    private void Apply()
    {
        Rows.Clear();
        foreach (var entry in _all)
            if (Matches(entry)) Rows.Add(Row(entry));
        Counts();
    }

    private void Counts()
    {
        var total = _all.Count;
        var shown = Rows.Count;
        CountText = shown == total ? $"{total} {(total == 1 ? "entry" : "entries")}" : $"{shown} of {total} entries";
        IsEmpty = shown == 0;
    }

    private LogbookRowViewModel Row(LogbookEntry e)
    {
        var local = e.TimeUtc.ToLocalTime();
        var time = local.Date == _time.GetLocalNow().Date
            ? local.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
            : local.ToString("dd MMM HH:mm", CultureInfo.InvariantCulture);
        return new(time, KindText(e.Kind), e.Device.Length == 0 ? "?" : e.Device, e.Text);
    }

    private static string KindText(LogbookKind kind) => kind switch
    {
        LogbookKind.Screen => "Screen",
        LogbookKind.Control => "Control",
        LogbookKind.File => "Files",
        LogbookKind.SignIn => "Server sign-in",
        LogbookKind.Refused => "Refused",
        _ => "?",
    };

    /// <summary>Closing Ferry: writes what is queued (bounded, so a stuck disk can't hold up the exit).</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _logbook.Dispose();
    }
}
