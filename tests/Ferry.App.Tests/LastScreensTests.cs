using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ferry.App.Map;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.App.Views;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Tests;
using Ferry.Screen.Host;
using Ferry.Screen.Viewer;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.App.Tests;

public class LastScreensTests
{
    internal static DecodedFrame Frame(int w, int h, byte value = 90)
    {
        var bgra = new byte[w * h * 4];
        Array.Fill(bgra, value);
        return new DecodedFrame(0, w, h, bgra);
    }

    [AvaloniaTheory]
    [InlineData(1920, 1080, 480, 270)]
    [InlineData(1080, 1920, 270, 480)]
    [InlineData(320, 200, 320, 200)] // small: not enlarged
    [InlineData(480, 480, 480, 480)]
    [InlineData(4000, 2, 480, 1)] // never zero high
    public void A_picture_is_kept_small(int w, int h, int keptW, int keptH)
    {
        var screens = new LastScreens(new FakeTimeProvider());
        var id = Guid.NewGuid();
        screens.Put(id, Frame(w, h));
        Assert.Equal(new PixelSize(keptW, keptH), screens.Get(id)!.Value.Picture.PixelSize);
    }

    [AvaloniaFact]
    public void The_newest_picture_replaces_the_old_and_bad_frames_are_ignored()
    {
        var clock = new FakeTimeProvider();
        var screens = new LastScreens(clock);
        var id = Guid.NewGuid();
        var changes = 0;
        screens.Changed += _ => changes++;
        screens.Put(id, new DecodedFrame(0, 100, 100, new byte[12]));
        screens.Put(id, new DecodedFrame(0, 0, 0, []));
        Assert.Null(screens.Get(id));
        screens.Put(id, Frame(100, 50));
        clock.Advance(TimeSpan.FromMinutes(5));
        screens.Put(id, Frame(50, 100));
        Assert.Equal(new PixelSize(50, 100), screens.Get(id)!.Value.Picture.PixelSize);
        Assert.Equal(clock.GetUtcNow(), screens.Get(id)!.Value.At);
        screens.Remove(id);
        screens.Remove(id);
        Assert.Null(screens.Get(id));
        Assert.Equal(3, changes);
    }

    [AvaloniaFact]
    public void It_goes_with_the_site_and_nothing_is_written()
    {
        using var dir = new TempDir();
        var store = new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore());
        var site = store.Save("Rig", new ConnectionProfile("192.168.1.31", 2121, Protocol.Ftp, "u"));
        var before = Directory.EnumerateFileSystemEntries(dir.Path, "*", SearchOption.AllDirectories).Order().ToArray();
        var screens = new LastScreens(new FakeTimeProvider(), store);
        screens.Put(site.Id, Frame(64, 64));
        Assert.NotNull(screens.Get(site.Id));
        Assert.Equal(before, Directory.EnumerateFileSystemEntries(dir.Path, "*", SearchOption.AllDirectories).Order().ToArray());
        store.Delete(site.Id);
        Assert.Null(screens.Get(site.Id));
        screens.Put(site.Id, Frame(64, 64)); // its viewer was still open
        Assert.Null(screens.Get(site.Id));
    }

    [Theory]
    [InlineData(0, "just now")]
    [InlineData(59, "just now")]
    [InlineData(-30, "just now")] // the clock was set back
    [InlineData(60, "1 min ago")]
    [InlineData(12 * 60 + 40, "12 min ago")]
    [InlineData(3 * 3600 + 59 * 60, "3 h ago")]
    [InlineData(49 * 3600, "2 d ago")]
    public void Age_in_words(int seconds, string text) => Assert.Equal(text, LastScreens.Age(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public async Task Closing_a_viewer_hands_over_its_last_picture_once_and_nothing_without_a_picture()
    {
        foreach (var pictures in new[] { 0, 3 })
        {
            var connection = new FakeConnection();
            var kept = new List<DecodedFrame>();
            var shown = 0;
            var vm = new ScreenViewerViewModel(new ScreenViewerTarget("Rig", "10.0.0.5", 2122, "AA", null, null), _ => connection,
                () => new FakeDecoder(), new FakeDialogs(), new ImmediateDispatcher(), _ => { }, keepLast: kept.Add);
            vm.FrameReady += _ => Interlocked.Increment(ref shown);
            await vm.StartAsync();
            for (var i = 1; i <= pictures; i++)
            {
                await connection.Frames.Writer.WriteAsync(new EncodedFrame(i * 20, i == 1, new byte[10]), TestContext.Current.CancellationToken);
                for (var n = 0; n < 500 && Volatile.Read(ref shown) < i; n++) await Task.Delay(5, TestContext.Current.CancellationToken);
            }
            Assert.Empty(kept);
            await vm.DisposeAsync();
            await vm.DisposeAsync();
            if (pictures == 0) Assert.Empty(kept);
            else Assert.Equal(60, Assert.Single(kept).PtsMs);
        }
    }

    [AvaloniaFact]
    public async Task The_overview_shows_the_newest_four_with_their_age()
    {
        using var w = new OverviewViewModelTests.World(s =>
        {
            OverviewViewModelTests.SeedThree(s);
            for (var i = 0; i < 4; i++)
                s.Save($"PC {i}", new ConnectionProfile($"192.168.1.{50 + i}", 2121, Protocol.Ftp, "u"), kind: SiteKind.PC);
        });
        var window = new MainWindow { DataContext = w.Main, Width = 1500, Height = 950 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Canvas Overlay() => window.GetVisualDescendants().OfType<Canvas>().Single(c => c.Name == "Overlay");
        string[] Pictures() => [.. Overlay().Children.OfType<Button>().Where(b => b.Classes.Contains("chip")
            && b.GetVisualDescendants().OfType<Image>().Any(i => i.Source != null)).Select(b => ((DeviceCardViewModel)b.Tag!).Name).Order()];
        Assert.Empty(Pictures());

        foreach (var name in new[] { "PS5", "Rig", "PC 0", "PC 1", "PC 2", "PC 3" })
        {
            w.Screens.Put(w.Card(name).Site.Id, Frame(192, 108));
            w.Clock.Advance(TimeSpan.FromMinutes(1));
        }
        Dispatcher.UIThread.RunJobs();
        Assert.Null(w.Card("PS5").Picture); // always its drawing
        Assert.Equal(["PC 3", "PC 2", "PC 1", "PC 0", "Rig"], w.Overview.WithPicture.Select(d => d.Name));
        var chips = Overlay().Children.OfType<Button>().Where(b => b.Classes.Contains("chip") && b.Tag != null).Select(b => ((DeviceCardViewModel)b.Tag!).Name).Order();
        Assert.Equal(["PC 0", "PC 1", "PC 2", "PC 3"], chips);
        Assert.Contains("PC 3", Pictures());

        w.Clock.Advance(TimeSpan.FromMinutes(11));
        w.Ticker.Fire();
        Assert.Equal("Seen 12 min ago", w.Card("PC 3").SeenText);
        w.Store.Delete(w.Card("PC 3").Site.Id);
        w.Main.Sites!.Reload();
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain("PC 3", Pictures());
        window.Close();
        await Task.CompletedTask;
    }
}
