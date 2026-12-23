using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Core.Ai;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.App.Tests;

public class AiApprovalDialogTests
{
    internal static readonly AiClientIdentity Claude =
        new(new string('a', 64), "claude.exe", @"C:\Tools\claude.exe", null, "Claude Code", false);

    internal static AiWriteRequest Upload(string source = "local:Work/report.pdf") =>
        new(Claude, "upload", source, "site:Box/in", 2048, 3, 2, 1, null);

    [Fact]
    public void Allow_is_disabled_for_1_5_s()
    {
        var time = new FakeTimeProvider();
        var vm = new AiApprovalViewModel(Claude, Upload(), time);
        vm.Shown();
        Assert.False(vm.CanAllow);
        time.Advance(TimeSpan.FromMilliseconds(1400));
        vm.Update();
        Assert.False(vm.CanAllow);
        time.Advance(TimeSpan.FromMilliseconds(100));
        vm.Update();
        Assert.True(vm.CanAllow);
    }

    [Fact]
    public void Countdown_reaches_zero_denies()
    {
        var time = new FakeTimeProvider();
        var vm = new AiApprovalViewModel(Claude, Upload(), time);
        var expired = 0;
        vm.Expired += () => expired++;
        vm.Shown();
        Assert.Equal(60, vm.SecondsLeft);
        time.Advance(TimeSpan.FromSeconds(59));
        vm.Update();
        Assert.Equal(1, vm.SecondsLeft);
        Assert.Equal(0, expired);
        time.Advance(TimeSpan.FromSeconds(1));
        vm.Update();
        vm.Update();
        Assert.Equal(0, vm.SecondsLeft);
        Assert.Equal(1, expired);
        Assert.False(vm.CanAllow);
    }

    [Fact]
    public void Texts_show_label_path_selfname_from_to_size_and_notes_escaped()
    {
        var vm = new AiApprovalViewModel(Claude with { SelfName = "Cla\u202Eude" },
            Upload("local:Work/evil\u202Etxt.exe") with { StagingNote = "staging note" }, new FakeTimeProvider());
        Assert.Equal("claude.exe wants to upload", vm.Title);
        Assert.Equal(@"C:\Tools\claude.exe — calls itself 'Cla\u{202E}ude'", vm.Program);
        Assert.Equal(@"local:Work/evil\u{202E}txt.exe → site:Box/in", vm.FromTo);
        Assert.Equal("2.0 KB in 3 files", vm.SizeText);
        Assert.Equal(["2 left out (links or unreadable)", "1 already exists — you'll be asked per file", "staging note"], vm.Notes);

        var client = new AiApprovalViewModel(Claude, null, new FakeTimeProvider());
        Assert.Equal("claude.exe wants to use Ferry's AI helpers", client.Title);
        Assert.Null(client.FromTo);
        Assert.Null(client.SizeText);
        Assert.Empty(client.Notes);
    }

    // ---- the real dialogs, headless ----

    private static (Window Window, DialogService Dialogs) Host(TimeProvider time)
    {
        var w = new Window { Width = 900, Height = 700 };
        w.Show();
        return (w, new DialogService(() => w, time));
    }

    /// <summary>Runs the UI for ~0.6 s of real time: the dialog's open/close transitions need render ticks and real time
    /// (the approval clocks themselves are fake).</summary>
    private static void Pump()
    {
        var until = DateTime.UtcNow.AddMilliseconds(600);
        while (DateTime.UtcNow < until)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
    }

    /// <summary>A real key stroke: down, then up (the dialog acts on Escape when it is released).</summary>
    private static void Key(Window w, PhysicalKey key)
    {
        w.KeyPressQwerty(key, RawInputModifiers.None);
        w.KeyReleaseQwerty(key, RawInputModifiers.None);
    }

    private static List<FAContentDialog> Open(Window w) => w.GetVisualDescendants().OfType<FAContentDialog>().ToList();

    private static AiApprovalViewModel Shown(Window w) =>
        Assert.IsType<AiApprovalViewModel>(Assert.IsAssignableFrom<Control>(Assert.Single(Open(w)).Content).DataContext);

    [AvaloniaFact]
    public void Enter_and_escape_deny()
    {
        var time = new FakeTimeProvider();
        var (w, dialogs) = Host(time);
        var ct = TestContext.Current.CancellationToken;

        var first = dialogs.ApproveAiWriteAsync(Upload(), ct);
        Pump();
        Assert.Single(Open(w));
        time.Advance(TimeSpan.FromSeconds(2)); // Allow is enabled by now: Enter still means Deny
        Pump();
        Key(w, PhysicalKey.Enter);
        Pump();
        Assert.True(first.IsCompleted);
        Assert.Equal(AiDecision.Deny, first.Result);

        var second = dialogs.ApproveAiClientAsync(Claude, ct);
        Pump();
        Assert.Single(Open(w));
        Key(w, PhysicalKey.Escape);
        Pump();
        Assert.True(second.IsCompleted);
        Assert.Equal(AiDecision.Deny, second.Result);
        w.Close();
    }

    [AvaloniaFact]
    public void Countdown_closes_the_dialog_as_timed_out()
    {
        var time = new FakeTimeProvider();
        var (w, dialogs) = Host(time);
        var t = dialogs.ApproveAiWriteAsync(Upload(), TestContext.Current.CancellationToken);
        Pump();
        time.Advance(TimeSpan.FromSeconds(60));
        Pump();
        Assert.True(t.IsCompleted);
        Assert.Equal(AiDecision.TimedOut, t.Result);
        Assert.Empty(Open(w));
        w.Close();
    }

    [AvaloniaFact]
    public void Two_requests_show_one_dialog_at_a_time()
    {
        var time = new FakeTimeProvider();
        var (w, dialogs) = Host(time);
        var ct = TestContext.Current.CancellationToken;
        var a = dialogs.ApproveAiWriteAsync(Upload(), ct);
        var b = dialogs.ApproveAiWriteAsync(Upload("local:Work/second.pdf"), ct);
        Pump();
        Assert.Single(Open(w));
        Assert.StartsWith("local:Work/report.pdf", Shown(w).FromTo);
        Key(w, PhysicalKey.Escape);
        Pump();
        Assert.True(a.IsCompleted);
        Assert.False(b.IsCompleted);
        Assert.StartsWith("local:Work/second.pdf", Shown(w).FromTo);
        Key(w, PhysicalKey.Escape);
        Pump();
        Assert.True(b.IsCompleted);
        w.Close();
    }

    [AvaloniaFact]
    public void Countdown_starts_when_shown_not_while_waiting()
    {
        var time = new FakeTimeProvider();
        var (w, dialogs) = Host(time);
        var ct = TestContext.Current.CancellationToken;
        var a = dialogs.ApproveAiWriteAsync(Upload(), ct);
        var b = dialogs.ApproveAiWriteAsync(Upload("local:Work/second.pdf"), ct);
        Pump();
        time.Advance(TimeSpan.FromSeconds(50));
        Pump();
        Assert.Equal(10, Shown(w).SecondsLeft);
        Key(w, PhysicalKey.Escape);
        Pump();
        Assert.True(a.IsCompleted);
        var second = Shown(w);
        Assert.StartsWith("local:Work/second.pdf", second.FromTo);
        Assert.Equal(60, second.SecondsLeft);
        Assert.False(second.CanAllow); // its own 1.5 s too
        time.Advance(TimeSpan.FromSeconds(30));
        Pump();
        Assert.False(b.IsCompleted); // 80 s after it asked, 30 s after it was shown
        Assert.Equal(30, Shown(w).SecondsLeft);
        Key(w, PhysicalKey.Escape);
        Pump();
        w.Close();
    }

    [AvaloniaFact]
    public void A_cancelled_waiting_request_never_shows()
    {
        var time = new FakeTimeProvider();
        var (w, dialogs) = Host(time);
        using var gone = new CancellationTokenSource();
        var a = dialogs.ApproveAiWriteAsync(Upload(), TestContext.Current.CancellationToken);
        var b = dialogs.ApproveAiWriteAsync(Upload("local:Work/second.pdf"), gone.Token);
        var c = dialogs.ApproveAiWriteAsync(Upload("local:Work/third.pdf"), TestContext.Current.CancellationToken);
        Pump();
        gone.Cancel(); // that AI disconnected while waiting in line
        Pump();
        Assert.True(b.IsCompleted);
        Assert.Equal(AiDecision.Deny, b.Result);
        Key(w, PhysicalKey.Escape);
        Pump();
        Assert.True(a.IsCompleted);
        Assert.StartsWith("local:Work/third.pdf", Shown(w).FromTo); // b was skipped, never shown
        Key(w, PhysicalKey.Escape);
        Pump();
        Assert.True(c.IsCompleted);
        w.Close();
    }

    [AvaloniaFact]
    public void The_real_approver_asks_on_the_ui_thread_when_called_from_a_pipe_thread()
    {
        var time = new FakeTimeProvider();
        var (w, dialogs) = Host(time);
        var approver = new DialogAiApprover(dialogs, new AvaloniaUiDispatcher());
        var ct = TestContext.Current.CancellationToken;
        // The pipe host serves each connection on a pool thread: that's where the questions come from.
        var client = Task.Run(() => approver.ApproveClientAsync(Claude, ct), ct);
        var write = Task.Run(() => approver.ApproveWriteAsync(Upload(), ct), ct);
        Pump();
        Assert.Single(Open(w));
        Key(w, PhysicalKey.Escape);
        Pump();
        Assert.Single(Open(w));
        Key(w, PhysicalKey.Escape);
        Pump();
        Assert.True(client.IsCompletedSuccessfully);
        Assert.True(write.IsCompletedSuccessfully);
        Assert.Equal(AiDecision.Deny, client.Result);
        Assert.Equal(AiDecision.Deny, write.Result);
        w.Close();
    }

    [Fact]
    public async Task A_dialog_failure_or_a_disconnect_counts_as_deny()
    {
        var ui = new Fakes.RecordingDispatcher();
        var broken = new DialogAiApprover(new BrokenDialogs(), ui);
        var ask = broken.ApproveWriteAsync(Upload(), CancellationToken.None);
        ui.RunAll();
        Assert.Equal(AiDecision.Deny, await ask);

        using var gone = new CancellationTokenSource();
        var never = new DialogAiApprover(new Fakes.FakeDialogs(), new Fakes.RecordingDispatcher()); // never runs the UI
        var waiting = never.ApproveClientAsync(Claude, gone.Token);
        gone.Cancel();
        Assert.Equal(AiDecision.Deny, await waiting);
    }

    private sealed class BrokenDialogs : IDialogService
    {
        private static Exception Boom() => new InvalidOperationException("boom");
        public Task<bool> ConfirmAsync(string title, string message) => throw Boom();
        public Task<bool> TrustAsync(string host, string fingerprint, bool changed) => throw Boom();
        public Task<(Ferry.Core.Transfer.ConflictAction Action, bool ForAll)?> AskConflictAsync(string name, string direction) => throw Boom();
        public Task<string?> PromptAsync(string title, string initial) => throw Boom();
        public Task<Stream?> PickPictureAsync(string title) => throw Boom();
        public Task ShowErrorAsync(string title, string message) => throw Boom();
        public Task<UserEdit?> EditUserAsync(UserEdit? existing) => throw Boom();
        public Task<string?> PickFolderAsync(string title) => throw Boom();
        public Task<bool> EditSiteAsync(SiteEditorViewModel editor) => throw Boom();
        public Task<Ferry.Screen.Host.Approval> ApproveScreenAsync(Ferry.Screen.Host.ScreenApprovalRequest request, CancellationToken ct) => throw Boom();
        public Task<Ferry.Screen.Viewer.ScreenCredentials?> AskScreenCredentialsAsync(string host, string? user, string? password) => throw Boom();
        public Task<AiDecision> ApproveAiClientAsync(AiClientIdentity client, CancellationToken ct) => throw Boom();
        public Task<AiDecision> ApproveAiWriteAsync(AiWriteRequest request, CancellationToken ct) => throw Boom();
    }

    [AvaloniaFact]
    public void A_cancelled_open_request_closes_its_dialog()
    {
        var time = new FakeTimeProvider();
        var (w, dialogs) = Host(time);
        using var gone = new CancellationTokenSource();
        var a = dialogs.ApproveAiWriteAsync(Upload(), gone.Token);
        Pump();
        Assert.Single(Open(w));
        gone.Cancel();
        Pump();
        Assert.True(a.IsCompleted);
        Assert.Equal(AiDecision.Deny, a.Result);
        Assert.Empty(Open(w));
        w.Close();
    }
}
