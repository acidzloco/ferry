using Avalonia.Headless.XUnit;
using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Core.Ai;
using Ferry.Mobile.Services;
using Ferry.Mobile.Tests.TestUtil;
using Ferry.Mobile.ViewModels;
using Ferry.Screen.Host;
using Ferry.Screen.Viewer;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Mobile.Tests;

public class ShellTests
{
    /// <summary>The Files pane: Back goes up one folder; from a granted folder's top to the list of roots (""); at that
    /// list it says "not handled".</summary>
    private sealed class FakeFilesBack(string start) : IBackTarget
    {
        public string Current { get; private set; } = start;
        public bool GoBack()
        {
            if (Current.Length == 0) return false;
            var cut = Current.LastIndexOf('/');
            Current = cut < 0 ? "" : Current[..cut];
            return true;
        }
    }

    private static (ShellViewModel Shell, MobileDialogService Dialogs, FakePlatform Platform) Make()
    {
        var platform = new FakePlatform();
        var dialogs = new MobileDialogService(new ImmediateDispatcher());
        return (new ShellViewModel(dialogs, platform), dialogs, platform);
    }

    private static ScreenViewerViewModel Viewer(FakeConnection connection, IDialogService dialogs, FakeTimeProvider time) =>
        new(new ScreenViewerTarget("Gaming PC", "127.0.0.1", 2122, "AA", null, null), _ => connection, () => new FakeDecoder(),
            dialogs, new ImmediateDispatcher(), _ => { }, time);

    [AvaloniaFact]
    public void Back_cancels_an_open_sheet_first()
    {
        var (shell, dialogs, _) = Make();
        shell.Tab = MobileTab.Queue;
        var answer = dialogs.ConfirmAsync("Delete", "Delete 2 files?");
        Assert.False(answer.IsCompleted);
        Assert.True(shell.HandleBack());
        Assert.True(answer.IsCompletedSuccessfully);
        Assert.False(answer.Result);
        Assert.Equal(MobileTab.Queue, shell.Tab); // only the sheet closed
        Assert.Null(dialogs.Top);
    }

    [AvaloniaFact]
    public async Task Back_closes_the_viewer_and_its_session()
    {
        var (shell, dialogs, platform) = Make();
        var time = new FakeTimeProvider();
        var connection = new FakeConnection();
        await shell.OpenViewerAsync(Viewer(connection, dialogs, time));
        Assert.IsType<ScreenViewerViewModel>(shell.Overlay);
        Assert.Contains("orientation:Sensor", platform.Calls);
        Assert.True(shell.HandleBack());
        Assert.Null(shell.Overlay);
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!connection.Disposed && DateTime.UtcNow < until) await Task.Delay(5, TestContext.Current.CancellationToken);
        Assert.True(connection.Disposed); // the session ends (Bye) without any fake time passing
        Assert.Equal("orientation:User", platform.Calls.Last(c => c.StartsWith("orientation:"))); // Home turns too
        Assert.Equal("fullscreen:False", platform.Calls.Last(c => c.StartsWith("fullscreen:")));
    }

    [AvaloniaFact]
    public void Back_in_files_goes_up_then_to_home_then_exits()
    {
        var (shell, _, _) = Make();
        var files = new FakeFilesBack("saf:k/a/b");
        shell.FilesBack = files;
        shell.Tab = MobileTab.Files;
        var seen = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            Assert.True(shell.HandleBack());
            seen.Add(shell.Tab == MobileTab.Files ? files.Current : "Home");
        }
        Assert.Equal(["saf:k/a", "saf:k", "", "Home"], seen);
        Assert.False(shell.HandleBack()); // on Home: Android finishes the activity
    }

    [AvaloniaFact]
    public void Back_from_queue_or_settings_goes_to_home()
    {
        var (shell, _, _) = Make();
        foreach (var tab in new[] { MobileTab.Queue, MobileTab.Settings })
        {
            shell.Tab = tab;
            Assert.True(shell.HandleBack());
            Assert.Equal(MobileTab.Home, shell.Tab);
        }
        Assert.False(shell.HandleBack());
    }

    [AvaloniaFact]
    public async Task Background_closes_the_viewer_and_a_credentials_sheet_it_waits_on()
    {
        var (shell, dialogs, _) = Make();
        var time = new FakeTimeProvider();
        var connection = new FakeConnection { OnConnect = (_, _) => throw new ScreenCredentialsRequiredException() };
        var viewer = Viewer(connection, dialogs, time);
        var opening = shell.OpenViewerAsync(viewer);
        Assert.IsType<ScreenCredentialsSheet>(dialogs.Top);
        shell.OnBackgrounded();
        await opening.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Null(dialogs.Top);
        Assert.Null(shell.Overlay);
        Assert.Equal(ViewerState.Failed, viewer.State);
    }

    [AvaloniaFact]
    public async Task Host_and_ai_prompts_are_denied_on_the_phone()
    {
        var dialogs = new MobileDialogService(new ImmediateDispatcher());
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(Approval.Deny, await dialogs.ApproveScreenAsync(new Ferry.Screen.Host.ScreenApprovalRequest("tablet", null, "password", null, System.Net.IPAddress.Parse("10.0.0.2"), false), ct));
        var client = new AiClientIdentity("claude", "Claude", null, null, "claude", false);
        Assert.Equal(AiDecision.Deny, await dialogs.ApproveAiClientAsync(client, ct));
        Assert.Equal(AiDecision.Deny, await dialogs.ApproveAiWriteAsync(new AiWriteRequest(client, "upload", "a", "b", 1, null, 0, 0, null), ct));
        Assert.Null(await dialogs.EditUserAsync(null));
        Assert.Null(dialogs.Top);
    }
}
