using System.IO.Pipelines;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;

namespace Ferry.App.Tests;

public class AiOverviewTests
{
    private static OverviewViewModel Overview(AiWorld w) =>
        new MainViewModel(ai: w.Ai, overview: m => new OverviewViewModel(m, NoAppLauncher.Instance, ScreenshotTests.DemoMachine,
            new ImmediateDispatcher())).Overview!;

    /// <summary>An AI program connected through the host (allowed by the scripted dialog); its input stays open.</summary>
    private static (Task Serve, Pipe Input) Connect(AiWorld w)
    {
        var input = new Pipe();
        var serve = w.Ai.Host.ServeAsync(input.Reader.AsStream(), new MemoryStream(), 4242, CancellationToken.None);
        return (serve, input);
    }

    private static async Task UntilAsync(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!done())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException();
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task Card_shows_on_and_connected_count()
    {
        using var w = new AiWorld();
        var o = Overview(w);
        Assert.False(o.IsAiOn);
        Assert.Equal("AI helpers are off", o.AiTitle);

        await w.Ai.SetEnabledAsync(true);
        Assert.True(o.IsAiOn);
        Assert.Equal("AI helpers on — 0 connected", o.AiTitle);

        var (serve, input) = Connect(w);
        await UntilAsync(() => o.AiTitle == "AI helpers on — 1 connected");
        await input.Writer.CompleteAsync(); // the program closed its end
        await serve.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await UntilAsync(() => o.AiTitle == "AI helpers on — 0 connected");
    }

    [Fact]
    public async Task Stop_ai_helpers_runs_the_kill_switch()
    {
        using var w = new AiWorld();
        var o = Overview(w);
        await w.Ai.SetEnabledAsync(true);
        var (serve, _) = Connect(w);
        await UntilAsync(() => w.Ai.ConnectedCount == 1);

        await o.StopAiHelpersCommand.ExecuteAsync(null);
        await serve.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(w.Ai.Enabled);
        Assert.False(w.Settings.Ai.Enabled); // stays off after a restart
        Assert.Equal((1, 1), (w.PipesOpened, w.PipesClosed));
        Assert.False(o.IsAiOn);
        Assert.Equal("AI helpers are off", o.AiTitle);
    }

    [Fact]
    public async Task Tray_item_visible_only_while_on()
    {
        using var w = new AiWorld();
        var item = App.CreateStopAiItem(w.Ai);
        Assert.Equal("Stop AI helpers", item.Header);
        Assert.False(item.IsVisible);
        await w.Ai.SetEnabledAsync(true);
        Assert.True(item.IsVisible);
        await w.Ai.StopAllAsync();
        Assert.False(item.IsVisible);
    }
}
