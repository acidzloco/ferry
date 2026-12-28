using System.Net;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.Core.Logs;
using Ferry.Screen.Host;

namespace Ferry.App.Tests;

/// <summary>What keeps the Logbook useful and honest: a stranger can't flood it, and Clear says when it failed.</summary>
public class LogbookLimitsTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 25, 8, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void Refusals_from_one_address_or_from_many_are_listed_only_so_often()
    {
        using var dir = new TempDir();
        using var book = new Logbook(dir.Combine("logbook.jsonl"));
        var clock = new Clock();
        var recorder = new LogbookRecorder(book, clock);
        var seen = new List<LogbookEntry>();
        recorder.EntryAdded += seen.Add;
        void Knock(string ip, string name = "x") => recorder.OnScreen(new ScreenEvent(ScreenEventKind.Refused, name, IPAddress.Parse(ip), "login failed"));

        for (var i = 0; i < 500; i++) Knock("192.168.1.66", "name" + i);
        Assert.Equal(LogbookRecorder.RefusalsPerAddress + 1, seen.Count);
        Assert.StartsWith("more refusals from this address", seen[^1].Text);

        Knock("192.168.1.67"); // another address is still heard
        Assert.Equal("screen refused · login failed", seen[^1].Text);
        recorder.OnScreen(new ScreenEvent(ScreenEventKind.ViewerJoined, "Phone", IPAddress.Parse("192.168.1.66"))); // and so is a real viewer
        Assert.Equal(LogbookKind.Screen, seen[^1].Kind);

        for (var i = 0; i < 500; i++) Knock($"10.0.{i / 250}.{i % 250 + 1}");
        Assert.Equal(LogbookRecorder.RefusalsInAll + 1, seen.Count(e => e.Kind == LogbookKind.Refused));

        clock.Now += TimeSpan.FromMinutes(11);
        Knock("192.168.1.66", "again");
        Assert.Equal("again", seen[^1].Device);
    }

    [Fact]
    public async Task A_clear_that_fails_says_so_and_keeps_the_list()
    {
        using var dir = new TempDir();
        var path = dir.Combine("logbook.jsonl");
        using (var first = new Logbook(path)) first.Add(new LogbookEntry(DateTimeOffset.UtcNow, LogbookKind.Screen, "Phone", "started viewing"));
        using var book = new Logbook(path);
        var dialogs = new FakeDialogs { ConfirmAnswer = true };
        using var vm = new LogbookViewModel(book, new ImmediateDispatcher(), dialogs);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) await vm.ClearCommand.ExecuteAsync(null);
        Assert.Single(vm.Rows);
        await vm.ClearCommand.ExecuteAsync(null);
        Assert.Empty(vm.Rows);
        Assert.Empty(book.Read());
    }
}
