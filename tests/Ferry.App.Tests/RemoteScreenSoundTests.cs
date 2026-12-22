using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Screen.Host;
using Ferry.Screen.Viewer;

namespace Ferry.App.Tests;

/// <summary>The host's "Share sound" switch, and what the approval and the notice say about it.</summary>
public class RemoteScreenSoundTests
{
    private static readonly ScreenCredentials Ali = new("ali", "rahsia123", null);

    private static ApprovalPromptViewModel Prompt(string device, bool withSound) =>
        new(new ScreenApprovalRequest(device, null, "password", "ali", System.Net.IPAddress.Parse("10.0.0.2"), withSound));

    private static Task ReadAsync(ScreenClient client) => Task.Run(async () =>
    {
        try { await foreach (var _ in client.FramesAsync(CancellationToken.None).WithCancellation(new CancellationTokenSource(10_000).Token)) { } }
        catch (Exception) { /* ended by the test */ }
    });

    [Fact]
    public async Task Share_sound_is_off_by_default_and_saved()
    {
        await using (var world = new ScreenWorld())
        {
            Assert.False(world.Vm.ShareSound);
            Assert.False(new ScreenSettings().ShareSound);
            world.Vm.ShareSound = true;
            Assert.True(world.Settings.Screen.ShareSound);
            Assert.Contains("\"ShareSound\":true", world.SavedJson[^1]);
        }
        var settings = new AppSettings();
        settings.Screen.ShareSound = true;
        await using var again = new ScreenWorld(settings: settings);
        Assert.True(again.Vm.ShareSound);
        Assert.Empty(again.SavedJson); // loading is not a change
    }

    [Fact]
    public async Task Turning_share_sound_on_reaches_the_running_server()
    {
        await using var world = new ScreenWorld();
        var vm = world.Vm;
        vm.Mode = ScreenMode.AskEveryTime;
        await ScreenWorld.UntilAsync(() => vm.IsListening); // the server exists with sound off
        vm.ShareSound = true;
        var client = await world.ConnectAsync(Ali, wantAudio: true);
        _ = ReadAsync(client);
        await ScreenWorld.UntilAsync(() => vm.SessionText.EndsWith("· with sound"));
    }

    [Fact]
    public async Task Approval_says_with_sound_only_when_sound_would_be_sent()
    {
        await using var world = new ScreenWorld();
        var vm = world.Vm;
        vm.Mode = ScreenMode.AskEveryTime;
        await ScreenWorld.UntilAsync(() => vm.IsListening);
        world.Dialogs.ApprovalAnswer = Approval.Deny;

        await Assert.ThrowsAnyAsync<Exception>(() => world.ConnectAsync(Ali, "Switch off", wantAudio: true)); // switch off
        vm.ShareSound = true;
        await Assert.ThrowsAnyAsync<Exception>(() => world.ConnectAsync(Ali, "Old viewer", wantAudio: false)); // can't play it
        await Assert.ThrowsAnyAsync<Exception>(() => world.ConnectAsync(Ali, "New viewer", wantAudio: true));

        Assert.Equal([("Switch off", false), ("Old viewer", false), ("New viewer", true)], world.Dialogs.ApprovalSound);
        Assert.EndsWith("wants to view your screen with sound.", Prompt("LAPTOP", withSound: true).Question);
        Assert.EndsWith("wants to view your screen.", Prompt("LAPTOP", withSound: false).Question);
    }

    [Fact]
    public async Task Approval_never_says_with_sound_without_a_sound_device()
    {
        await using var world = new ScreenWorld(soundDevice: false);
        var vm = world.Vm;
        vm.Mode = ScreenMode.AskEveryTime;
        await ScreenWorld.UntilAsync(() => vm.IsListening);
        vm.ShareSound = true;
        world.Dialogs.ApprovalAnswer = Approval.Deny;
        await Assert.ThrowsAnyAsync<Exception>(() => world.ConnectAsync(Ali, wantAudio: true));
        Assert.Equal([("Test phone", false)], world.Dialogs.ApprovalSound);
    }

    [Fact]
    public async Task Notice_says_with_sound_while_sound_is_sent()
    {
        await using var world = new ScreenWorld();
        var vm = world.Vm;
        vm.ShareSound = true;
        vm.Mode = ScreenMode.AskEveryTime;
        await ScreenWorld.UntilAsync(() => vm.IsListening);
        var client = await world.ConnectAsync(Ali, wantAudio: true);
        _ = ReadAsync(client);
        await ScreenWorld.UntilAsync(() => vm.SessionText == "Test phone is viewing your screen · with sound");

        vm.ShareSound = false; // stops mid-session
        await ScreenWorld.UntilAsync(() => vm.SessionText == "Test phone is viewing your screen");
    }

    [Fact]
    public async Task Notice_for_an_old_viewer_never_says_with_sound()
    {
        await using var world = new ScreenWorld();
        var vm = world.Vm;
        vm.ShareSound = true;
        vm.Mode = ScreenMode.AskEveryTime;
        await ScreenWorld.UntilAsync(() => vm.IsListening);
        var client = await world.ConnectAsync(Ali, wantAudio: false);
        var frames = 0;
        _ = Task.Run(async () =>
        {
            try { await foreach (var _ in client.FramesAsync(CancellationToken.None)) Interlocked.Increment(ref frames); }
            catch (Exception) { }
        }, TestContext.Current.CancellationToken);
        await ScreenWorld.UntilAsync(() => Volatile.Read(ref frames) >= 10 && vm.IsSharing);
        world.Ticker.Fire();
        Assert.Equal("Test phone is viewing your screen", vm.SessionText);
    }
}
