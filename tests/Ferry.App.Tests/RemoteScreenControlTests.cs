using Avalonia.Headless;
using Ferry.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Ferry.App.Views;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using Ferry.Screen.Viewer;

namespace Ferry.App.Tests;

/// <summary>Remote screen v2, host side: "Viewer may choose monitor" and "Allow control for this session".</summary>
public class RemoteScreenControlTests
{
    private static readonly ScreenCredentials Login = new("ali", "rahsia123", null);

    private static async Task<ScreenWorld> ListeningAsync()
    {
        var world = new ScreenWorld();
        world.Vm.Mode = ScreenMode.AskEveryTime;
        await ScreenWorld.UntilAsync(() => world.Vm.IsListening);
        return world;
    }

    /// <summary>Reads frames in the background, as a real viewer window does.</summary>
    private static void Watch(ScreenClient c) => _ = Task.Run(async () =>
    {
        try { await foreach (var _ in c.FramesAsync(CancellationToken.None)) { } } catch { /* ended */ }
    });

    [Fact]
    public async Task Viewer_may_choose_is_saved_and_only_offered_while_sharing_all_monitors()
    {
        await using var world = new ScreenWorld();
        var vm = world.Vm;
        Assert.False(vm.ViewerMayChooseMonitor);
        Assert.True(vm.CanViewerChooseMonitor);
        vm.ViewerMayChooseMonitor = true;
        Assert.True(world.Settings.Screen.ViewerMayChooseMonitor);
        Assert.Contains("\"ViewerMayChooseMonitor\":true", world.SavedJson[^1]);
        vm.SelectedMonitor = 2; // the host shares one monitor: that is the limit
        Assert.False(vm.CanViewerChooseMonitor);
        vm.SelectedMonitor = 0;
        Assert.True(vm.CanViewerChooseMonitor);
    }

    [Fact]
    public async Task The_viewer_gets_the_picker_when_the_host_allows_it_live()
    {
        await using var world = await ListeningAsync();
        var c = await world.ConnectAsync(Login, wantMonitors: true);
        Watch(c);
        await ScreenWorld.UntilAsync(() => c.Monitors != null);
        Assert.False(c.Monitors!.CanChoose);
        world.Vm.ViewerMayChooseMonitor = true;
        await ScreenWorld.UntilAsync(() => c.Monitors is { CanChoose: true });
        Assert.Equal(2, c.Monitors!.Monitors.Length);
    }

    [Fact]
    public async Task Control_is_offered_only_for_a_viewer_that_can_take_it()
    {
        await using var world = await ListeningAsync();
        var c = await world.ConnectAsync(Login); // a viewer without the feature (Ferry 0.11, or the phone)
        Watch(c);
        await ScreenWorld.UntilAsync(() => world.Vm.IsSharing);
        Assert.False(world.Vm.CanAllowControl);
        world.Vm.AllowControl = true; // even if forced: nothing happens and the switch goes back off
        Assert.False(world.Vm.AllowControl);
        Assert.False(world.Vm.IsControlled);
        Assert.Equal(0, world.Guard.Starts);
    }

    [Fact]
    public async Task Allowing_control_for_the_session_shows_it_everywhere_and_stops_cleanly()
    {
        await using var world = await ListeningAsync();
        var c = await world.ConnectAsync(Login, "Laptop", wantControl: true);
        Watch(c);
        await ScreenWorld.UntilAsync(() => world.Vm.CanAllowControl);
        Assert.False(world.Vm.AllowControl); // off at the start of every session

        world.Vm.AllowControl = true;
        await ScreenWorld.UntilAsync(() => world.Vm.IsControlled && c.ControlAllowed);
        Assert.Equal("Laptop is controlling your mouse and keyboard — Ctrl+Alt+F12 stops", world.Vm.SessionText);
        Assert.Equal(1, world.Guard.Starts);

        await c.SendInputAsync(new Key(0xA2, 0, true, false), CancellationToken.None);
        await ScreenWorld.UntilAsync(() => world.Input.Calls.Contains("key A2 down"));
        world.Vm.StopControlCommand.Execute(null);
        await ScreenWorld.UntilAsync(() => !world.Vm.IsControlled && !c.ControlAllowed);
        Assert.False(world.Vm.AllowControl);
        Assert.Contains("key A2 up", world.Input.Calls);
        Assert.Equal("Laptop is viewing your screen", world.Vm.SessionText);
        Assert.DoesNotContain(world.Log.Lines, l => System.Text.RegularExpressions.Regex.IsMatch(l, @"\b(0x)?A2\b|\bkey\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    }

    [Fact]
    public async Task The_hotkey_turns_the_switch_off_and_the_next_session_starts_off()
    {
        await using var world = await ListeningAsync();
        var c = await world.ConnectAsync(Login, "Laptop", wantControl: true);
        Watch(c);
        await ScreenWorld.UntilAsync(() => world.Vm.CanAllowControl);
        world.Vm.AllowControl = true;
        await ScreenWorld.UntilAsync(() => world.Vm.IsControlled);
        world.Guard.PressHotkey();
        await ScreenWorld.UntilAsync(() => !world.Vm.IsControlled && !world.Vm.AllowControl);

        world.Vm.AllowControl = true;
        await ScreenWorld.UntilAsync(() => world.Vm.IsControlled);
        await c.DisposeAsync();
        await ScreenWorld.UntilAsync(() => !world.Vm.IsSharing);
        Assert.False(world.Vm.AllowControl);
        Assert.False(world.Vm.CanAllowControl);

        var again = await world.ConnectAsync(Login, "Laptop", wantControl: true);
        Watch(again);
        await ScreenWorld.UntilAsync(() => world.Vm.CanAllowControl);
        Assert.False(world.Vm.AllowControl);
        Assert.False(again.ControlAllowed);
    }

    [Fact]
    public void Control_is_never_saved()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new Ferry.App.Services.AppSettings());
        Assert.DoesNotContain("Control", json);
    }

    [AvaloniaFact]
    public async Task The_banner_offers_stop_control_only_while_controlled()
    {
        await using var world = await ListeningAsync();
        var tips = new List<string?>();
        using var indicator = App.CreateSharingIndicator(world.Vm, tips.Add);
        var c = await world.ConnectAsync(Login, "Laptop", wantControl: true);
        Watch(c);
        await UntilUiAsync(() => indicator.Banner is { IsVisible: true } && world.Vm.CanAllowControl);
        var banner = indicator.Banner!;
        var stopControl = banner.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "BannerStopControlButton");
        Assert.False(stopControl.IsVisible);

        world.Vm.AllowControl = true;
        await UntilUiAsync(() => stopControl.IsVisible && tips[^1]?.Contains("controlling") == true);
        Assert.Equal("Ferry — Laptop is controlling your mouse and keyboard — Ctrl+Alt+F12 stops", tips[^1]);
        stopControl.Command!.Execute(null);
        await UntilUiAsync(() => !stopControl.IsVisible && !world.Vm.IsControlled);
        Assert.NotNull(indicator.Banner); // still sharing the picture
    }

    [AvaloniaFact]
    public async Task The_banner_can_be_small_but_opens_again_for_a_new_viewer_or_control()
    {
        await using var world = await ListeningAsync();
        using var indicator = App.CreateSharingIndicator(world.Vm, _ => { });
        var c = await world.ConnectAsync(Login, "Laptop", wantControl: true);
        Watch(c);
        await UntilUiAsync(() => indicator.Banner is { IsVisible: true } && world.Vm.CanAllowControl);
        var banner = indicator.Banner!;
        Button Named(string name) => banner.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);
        void Click(string name) => Named(name).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

        Click("BannerShrinkButton");
        Assert.True(banner.IsSmall);
        Assert.True(banner.IsVisible && banner.Topmost); // small, never hidden
        Assert.Contains(banner.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "1 watching");
        Assert.False(Named("BannerStopButton").IsEffectivelyVisible);
        Click("BannerExpandButton");
        Assert.False(banner.IsSmall);
        Assert.True(Named("BannerStopButton").IsEffectivelyVisible);

        Click("BannerShrinkButton");
        Shot(banner, "small");
        world.Vm.AllowControl = true; // somebody gets control: say so in full
        await UntilUiAsync(() => world.Vm.IsControlled && !banner.IsSmall);

        Click("BannerShrinkButton");
        world.Vm.AllowControl = false; // less access is no reason to pop up
        await UntilUiAsync(() => !world.Vm.IsControlled);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(banner.IsSmall);

        Watch(await world.ConnectAsync(Login, "Second laptop")); // somebody new watches
        await UntilUiAsync(() => !banner.IsSmall && world.Vm.Viewers.Count == 2);
        Shot(banner, "full");
        Click("BannerShrinkButton");
        Assert.Contains(banner.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "2 watching");
    }

    /// <summary>Saves a picture of the notice when FERRY_SHOTS names a folder, to look at by eye.</summary>
    private static void Shot(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("FERRY_SHOTS") is not { Length: > 0 } dir) return;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Save(Path.Combine(dir, $"banner-{name}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    [AvaloniaFact]
    public async Task The_banner_can_be_dragged_and_stays_where_it_was_put()
    {
        await using var world = await ListeningAsync();
        using var indicator = App.CreateSharingIndicator(world.Vm, _ => { });
        Watch(await world.ConnectAsync(Login, "Laptop", wantControl: true));
        await UntilUiAsync(() => indicator.Banner is { IsVisible: true });
        var banner = indicator.Banner!;
        var before = banner.Position;
        banner.MouseDown(new Avalonia.Point(4, 4), Avalonia.Input.MouseButton.Left);
        banner.MouseMove(new Avalonia.Point(-196, -96)); // 200 left, 100 up
        banner.MouseUp(new Avalonia.Point(4, 4), Avalonia.Input.MouseButton.Left);
        Assert.Equal(new Avalonia.PixelPoint(before.X - 200, before.Y - 100), banner.Position);
    }

    [AvaloniaFact]
    public async Task The_page_shows_the_picker_setting_and_the_session_switch()
    {
        await using var world = await ListeningAsync();
        var page = new RemoteScreenPage { DataContext = world.Vm };
        var window = new Window { Content = page };
        window.Show();
        var choose = page.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Name == "ViewerChooseBox");
        Assert.True(choose.IsEnabled);
        world.Vm.SelectedMonitor = 1;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.False(choose.IsEnabled);

        var c = await world.ConnectAsync(Login, "Laptop", wantControl: true);
        Watch(c);
        await UntilUiAsync(() => world.Vm.CanAllowControl);
        var allow = page.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Name == "AllowControlBox");
        Assert.True(allow.IsVisible);
        allow.IsChecked = true;
        await UntilUiAsync(() => world.Vm.IsControlled);
        window.Close();
    }

    [AvaloniaFact]
    public async Task With_two_viewers_each_has_its_own_control_switch()
    {
        await using var world = await ListeningAsync();
        var laptop = await world.ConnectAsync(Login, "Laptop", wantControl: true);
        Watch(laptop);
        await UntilUiAsync(() => world.Vm.CanAllowControl);
        var phone = await world.ConnectAsync(Login, "Phone", wantControl: true);
        Watch(phone);
        await UntilUiAsync(() => world.Vm.HasSeveralViewers);
        Assert.False(world.Vm.CanAllowControl); // the one switch for "the" viewer is gone
        var page = new RemoteScreenPage { DataContext = world.Vm }; // now: here the list changes on the server's threads
        var window = new Window { Content = page };
        window.Show();
        var list = page.GetVisualDescendants().OfType<ItemsControl>().Single(i => i.Name == "ViewerControls");
        await UntilUiAsync(() => list.GetVisualDescendants().OfType<CheckBox>().Count() == 2);
        var box = list.GetVisualDescendants().OfType<CheckBox>().Single(b => ((ViewerControlViewModel)b.DataContext!).Device == "Phone");
        box.IsChecked = true;
        await UntilUiAsync(() => phone.ControlAllowed);
        Assert.False(laptop.ControlAllowed);
        Assert.StartsWith("Phone is controlling", world.Vm.SessionText);
        world.Vm.StopControlCommand.Execute(null);
        await UntilUiAsync(() => !phone.ControlAllowed && box.IsChecked == false);
        window.Close();
    }

    private static async Task UntilUiAsync(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!done())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }
}
