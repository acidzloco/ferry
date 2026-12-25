using System.Diagnostics;
using Ferry.Core.Logs;
using Ferry.Core.Tests.TestUtil;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Core.Tests;

/// <summary>The Logbook file: what is kept, what it refuses, and that it can never hold anything up.</summary>
public class LogbookTests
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

    private static Task CountAsync(Logbook log, int count) => UntilAsync(() => log.Read().Count == count);

    [Fact]
    public async Task Entries_are_saved_with_their_fields_and_read_newest_first()
    {
        using var dir = new TempDir();
        var time = new FakeTimeProvider(Noon);
        using var log = new Logbook(dir.Combine("logbook.jsonl"), time: time);
        log.Add(new LogbookEntry(Noon, LogbookKind.Screen, "Pixel 9", "started viewing your screen from 192.168.1.20"));
        log.Add(new LogbookEntry(Noon.AddSeconds(5), LogbookKind.File, "ali", "upload a.bin · 1.5 KB · done", "a.bin", 1500, true, true));

        await CountAsync(log, 2);

        var entries = log.Read();
        Assert.Equal(2, entries.Count);
        var file = entries[0];
        Assert.Equal(LogbookKind.File, file.Kind);
        Assert.Equal("ali", file.Device);
        Assert.Equal("a.bin", file.Name);
        Assert.Equal(1500, file.Bytes);
        Assert.True(file.Upload);
        Assert.True(file.Ok);
        Assert.Equal(Noon.AddSeconds(5), file.TimeUtc);
        Assert.Equal(LogbookKind.Screen, entries[1].Kind);
        Assert.Equal("Pixel 9", entries[1].Device);
        var lines = File.ReadAllLines(log.Path);
        Assert.Equal(2, lines.Length); // one entry per line; the first line is the older one
        Assert.Contains("upload a.bin", lines[1]);
    }

    [Fact]
    public async Task Untrusted_text_cannot_hide_in_the_file()
    {
        using var dir = new TempDir();
        using var log = new Logbook(dir.Combine("logbook.jsonl"));
        log.Add(new LogbookEntry(Noon, LogbookKind.Screen, "Evil\u202Ename\nsecond line", "text\u202D with\u0007 hidden"));

        await CountAsync(log, 1);

        var e = Assert.Single(log.Read());
        Assert.DoesNotContain('\u202E', e.Device);
        Assert.DoesNotContain('\u202D', e.Text);
        Assert.DoesNotContain('\u0007', e.Text);
        Assert.Contains("\\u{202E}", e.Device);
        Assert.Contains("\\u{0007}", e.Text);
        Assert.Single(File.ReadAllLines(log.Path)); // a new line in a name can't forge a second entry
    }

    [Fact]
    public async Task Long_text_is_capped()
    {
        using var dir = new TempDir();
        using var log = new Logbook(dir.Combine("logbook.jsonl"));
        log.Add(new LogbookEntry(Noon, LogbookKind.File, new string('d', 500), new string('t', 900), new string('n', 400), 1, true, true));

        await CountAsync(log, 1);

        var e = Assert.Single(log.Read());
        Assert.Equal(80, e.Device!.Length);
        Assert.Equal(300, e.Text.Length);
        Assert.Equal(260, e.Name!.Length);
    }

    [Fact]
    public async Task The_size_limit_drops_the_oldest_lines_first()
    {
        using var dir = new TempDir();
        using var log = new Logbook(dir.Combine("logbook.jsonl"), maxBytes: 2000);
        for (var i = 0; i < 80; i++)
            log.Add(new LogbookEntry(Noon.AddSeconds(i), LogbookKind.Screen, "Pixel 9", $"entry number {i:0000} visiting"));

        await UntilAsync(() => log.Read() is { Count: > 0 } list && list[0].Text.Contains("entry number 0079"));

        var entries = log.Read();
        Assert.True(new FileInfo(log.Path).Length <= 2000, $"file is {new FileInfo(log.Path).Length} bytes");
        Assert.Contains(entries, e => e.Text.Contains("entry number 0079"));
        Assert.DoesNotContain(entries, e => e.Text.Contains("entry number 0000"));
        Assert.True(entries.Count < 80, $"kept {entries.Count} of 80");
        Assert.True(entries[0].TimeUtc > entries[^1].TimeUtc); // newest first
    }

    [Fact]
    public void A_damaged_file_is_skipped_line_by_line_and_never_throws()
    {
        using var dir = new TempDir();
        var path = dir.Combine("logbook.jsonl");
        var good = new LogbookEntry(Noon, LogbookKind.SignIn, "ali", "signed in to the server from 192.168.1.20");
        var line = System.Text.Json.JsonSerializer.Serialize(good, new System.Text.Json.JsonSerializerOptions
        {
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
        });
        // Half a line, a wrong type, an empty line, then one good line, then raw bytes.
        File.WriteAllBytes(path, [.. "{\"TimeUtc\":"u8, .. "\n"u8, .. "{\"Kind\":42}"u8, .. "\n\n"u8, .. System.Text.Encoding.UTF8.GetBytes(line + "\n"), 0xff, 0x00, 0xfe, (byte)'{']);

        using var log = new Logbook(path);
        var entry = Assert.Single(log.Read());
        Assert.Equal("ali", entry.Device);
    }

    [Fact]
    public void A_missing_file_reads_as_empty()
    {
        using var dir = new TempDir();
        using var log = new Logbook(dir.Combine("nope", "logbook.jsonl"));
        Assert.Empty(log.Read());
    }

    [Fact]
    public async Task Clear_empties_the_file()
    {
        using var dir = new TempDir();
        using var log = new Logbook(dir.Combine("logbook.jsonl"));
        log.Add(new LogbookEntry(Noon, LogbookKind.Screen, "Pixel 9", "started viewing"));
        log.Add(new LogbookEntry(Noon, LogbookKind.SignIn, "ali", "signed in"));
        await CountAsync(log, 2);

        await log.ClearAsync();

        Assert.Empty(log.Read());
        log.Add(new LogbookEntry(Noon, LogbookKind.Refused, "ali", "server sign-in refused · login incorrect"));
        await CountAsync(log, 1);
        Assert.Equal(LogbookKind.Refused, log.Read()[0].Kind);
    }

    [Fact]
    public void Add_never_throws_and_returns_at_once_when_the_disk_refuses()
    {
        using var dir = new TempDir();
        var path = dir.Combine("logbook.jsonl");
        Directory.CreateDirectory(path); // the path is a folder: every write fails
        using var log = new Logbook(path);
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 2000; i++)
            log.Add(new LogbookEntry(Noon.AddSeconds(i), LogbookKind.Screen, "Pixel 9", "started viewing"));
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"2000 adds took {sw.Elapsed}");
        Assert.Empty(log.Read());
    }

    [Fact]
    public void Dispose_writes_what_is_still_queued()
    {
        using var dir = new TempDir();
        var path = dir.Combine("logbook.jsonl");
        var log = new Logbook(path);
        log.Add(new LogbookEntry(Noon, LogbookKind.Control, "Pixel 9", "control stopped · stopped by host"));
        log.Dispose();
        Assert.Contains("control stopped", File.ReadAllText(path));
    }

    [Fact]
    public void Size_text_reads_like_the_rest_of_ferry()
    {
        Assert.Equal("0 B", LogbookText.Size(0));
        Assert.Equal("1023 B", LogbookText.Size(1023));
        Assert.Equal("1.0 KB", LogbookText.Size(1024));
        Assert.Equal("1.5 KB", LogbookText.Size(1536));
        Assert.Equal("2.0 MB", LogbookText.Size(2 * 1024 * 1024));
        Assert.Equal("notes.txt", LogbookText.NameOf("/games/notes.txt"));
        Assert.Equal("notes.txt", LogbookText.NameOf("notes.txt"));
        Assert.Equal("?", LogbookText.NameOf("/games/"));
    }
}
