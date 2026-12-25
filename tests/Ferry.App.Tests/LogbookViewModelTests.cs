using System.Diagnostics;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.Core.Logs;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.App.Tests;

/// <summary>The Logbook page's view model: loaded once, newest first, filtered by kind and device, Clear asks first.</summary>
public class LogbookViewModelTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 25, 9, 30, 0, TimeSpan.Zero);

    private static async Task UntilAsync(Func<bool> done, int ms = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!done())
        {
            if (sw.ElapsedMilliseconds > ms) throw new TimeoutException();
            await Task.Delay(10);
        }
    }

    private sealed class World : IDisposable
    {
        public TempDir Dir { get; } = new();
        public RecordingDispatcher Ui { get; } = new();
        public FakeDialogs Dialogs { get; } = new();
        public FakeTimeProvider Time { get; } = new(Noon);
        public Logbook Logbook { get; }

        public World()
        {
            Logbook = new Logbook(Dir.Combine("logbook.jsonl"), time: Time);
        }

        public LogbookViewModel Open() => new(Logbook, Ui, Dialogs, Time);

        public void Dispose()
        {
            Logbook.Dispose();
            Dir.Dispose();
        }
    }

    private static LogbookEntry Entry(LogbookKind kind, string device, string text, int seconds = 0) =>
        new(Noon.AddSeconds(seconds), kind, device, text);

    private static void Seed(string path, params LogbookEntry[] entries)
    {
        using var book = new Logbook(path);
        foreach (var e in entries) book.Add(e);
    }

    [Fact]
    public void Saved_entries_load_newest_first_with_their_fields()
    {
        using var dir = new TempDir();
        var path = dir.Combine("logbook.jsonl");
        Seed(path,
            Entry(LogbookKind.Screen, "Pixel 9", "started viewing your screen from 192.168.1.20", 0),
            Entry(LogbookKind.File, "ali", "upload notes.txt · 1.2 KB · done", 5),
            Entry(LogbookKind.Refused, "ali", "server sign-in refused · login incorrect", 9));
        using var logbook = new Logbook(path);
        var dialogs = new FakeDialogs();
        var vm = new LogbookViewModel(logbook, new RecordingDispatcher(), dialogs, new FakeTimeProvider(Noon));

        Assert.Equal(3, vm.Rows.Count);
        Assert.Equal("server sign-in refused · login incorrect", vm.Rows[0].Text);
        Assert.Equal("Refused", vm.Rows[0].Kind);
        Assert.Equal("upload notes.txt · 1.2 KB · done", vm.Rows[1].Text);
        Assert.Equal("Files", vm.Rows[1].Kind);
        Assert.Equal("Pixel 9", vm.Rows[2].Device);
        Assert.Equal("Screen", vm.Rows[2].Kind);
        Assert.Equal("3 entries", vm.CountText);
        Assert.False(vm.IsEmpty);
        Assert.Equal(["All devices", "ali", "Pixel 9"], vm.Devices);
        Assert.Equal(["All kinds", "Screen", "Control", "Files", "Server sign-in", "Refused"], vm.Kinds);
    }

    [Fact]
    public void Filters_narrow_by_kind_and_device_and_count_what_is_shown()
    {
        using var dir = new TempDir();
        Seed(dir.Combine("logbook.jsonl"),
            Entry(LogbookKind.Screen, "Pixel 9", "started viewing", 0),
            Entry(LogbookKind.File, "Pixel 9", "upload a.bin · 10 B · done", 1),
            Entry(LogbookKind.File, "ali", "upload b.bin · 20 B · failed", 2),
            Entry(LogbookKind.SignIn, "ali", "signed in to the server from 192.168.1.20", 3));
        using var logbook = new Logbook(dir.Combine("logbook.jsonl"));
        var vm = new LogbookViewModel(logbook, new RecordingDispatcher(), new FakeDialogs(), new FakeTimeProvider(Noon));

        vm.SelectedKind = "Files";
        Assert.Equal(2, vm.Rows.Count);
        Assert.Equal("2 of 4 entries", vm.CountText);

        vm.SelectedDevice = "ali";
        Assert.Equal("upload b.bin · 20 B · failed", Assert.Single(vm.Rows).Text);
        Assert.Equal("1 of 4 entries", vm.CountText);

        vm.SelectedKind = "Refused";
        Assert.Empty(vm.Rows);
        Assert.True(vm.IsEmpty);
        Assert.Equal("0 of 4 entries", vm.CountText);

        vm.SelectedKind = LogbookViewModel.AllKinds;
        vm.SelectedDevice = LogbookViewModel.AllDevices;
        Assert.Equal(4, vm.Rows.Count);
        Assert.Equal("4 entries", vm.CountText);
    }

    [Fact]
    public void A_new_entry_hidden_by_the_filter_still_reaches_the_device_list_and_count()
    {
        using var w = new World();
        var vm = w.Open();
        vm.SelectedKind = "Files";

        vm.EntryAdded(Entry(LogbookKind.Screen, "New phone", "started viewing your screen from 10.0.0.5", 1));
        w.Ui.RunAll();
        Assert.Empty(vm.Rows); // hidden by the kind filter
        Assert.True(vm.IsEmpty);
        Assert.Contains("New phone", vm.Devices); // but its device is now in the list
        Assert.Equal("0 of 1 entries", vm.CountText);

        vm.EntryAdded(Entry(LogbookKind.File, "New phone", "upload c.bin · 30 B · done", 2));
        w.Ui.RunAll();
        Assert.Equal("upload c.bin · 30 B · done", Assert.Single(vm.Rows).Text);
        Assert.Equal("1 of 2 entries", vm.CountText);
    }

    [Fact]
    public void Entries_from_another_day_show_the_date_and_today_shows_the_clock()
    {
        using var w = new World();
        w.Logbook.Add(Entry(LogbookKind.Screen, "Pixel 9", "started viewing", 0)); // today, 09:30 UTC
        w.Logbook.Add(new LogbookEntry(Noon.AddDays(-2), LogbookKind.SignIn, "ali", "signed in to the server from 192.168.1.20"));
        w.Logbook.Dispose();
        using var logbook = new Logbook(w.Dir.Combine("logbook.jsonl"));
        var vm = new LogbookViewModel(logbook, w.Ui, w.Dialogs, w.Time);

        var today = vm.Rows.Single(r => r.Device == "Pixel 9");
        var local = Noon.ToLocalTime();
        Assert.Equal(local.ToString("HH:mm:ss"), today.Time);
        var older = vm.Rows.Single(r => r.Device == "ali");
        Assert.Equal(Noon.AddDays(-2).ToLocalTime().ToString("dd MMM HH:mm"), older.Time);
    }

    [Fact]
    public void A_new_entry_from_the_recorder_reaches_the_page()
    {
        using var w = new World();
        var vm = w.Open();

        vm.EntryAdded(Entry(LogbookKind.Control, "Pixel 9", "control given · from 192.168.1.20", 1));
        w.Ui.RunAll();
        Assert.Equal("control given · from 192.168.1.20", Assert.Single(vm.Rows).Text);
        Assert.Equal("1 entry", vm.CountText);
    }

    [Fact]
    public async Task Clear_asks_first_and_keeps_everything_when_told_no()
    {
        using var w = new World();
        w.Logbook.Add(Entry(LogbookKind.Screen, "Pixel 9", "started viewing"));
        w.Logbook.Add(Entry(LogbookKind.SignIn, "ali", "signed in to the server from 192.168.1.20"));
        w.Logbook.Dispose();
        var path = w.Dir.Combine("logbook.jsonl");
        using var logbook = new Logbook(path);
        var dialogs = w.Dialogs;
        var vm = new LogbookViewModel(logbook, w.Ui, dialogs, w.Time);
        Assert.Equal(2, vm.Rows.Count);

        dialogs.ConfirmAnswer = false;
        await vm.ClearCommand.ExecuteAsync(null);
        Assert.Single(dialogs.Confirms);
        Assert.Equal(2, vm.Rows.Count);
        Assert.Equal(2, logbook.Read().Count);

        dialogs.ConfirmAnswer = true;
        await vm.ClearCommand.ExecuteAsync(null);
        Assert.Equal(2, dialogs.Confirms.Count);
        Assert.Empty(vm.Rows);
        Assert.True(vm.IsEmpty);
        Assert.Equal("0 entries", vm.CountText);
        Assert.Equal([LogbookViewModel.AllDevices], vm.Devices);
        Assert.Equal(LogbookViewModel.AllKinds, vm.SelectedKind);
        await UntilAsync(() => logbook.Read().Count == 0);
    }

    [Fact]
    public void A_damaged_file_does_not_stop_the_page()
    {
        using var w = new World();
        File.WriteAllText(w.Dir.Combine("logbook.jsonl"), "not json\n{\"half\":\n\u0000\u0001garbage");
        var vm = w.Open();
        Assert.Empty(vm.Rows);
        Assert.True(vm.IsEmpty);
        Assert.Equal("0 entries", vm.CountText);
        Assert.Equal([LogbookViewModel.AllDevices], vm.Devices);
    }
}
