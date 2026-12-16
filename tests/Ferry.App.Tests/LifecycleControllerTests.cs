using Ferry.App.Services;

namespace Ferry.App.Tests;

public class LifecycleControllerTests
{
    private static (LifecycleController c, AppSettings s, List<AppSettings> saves) Make(bool keepAlive, bool closeToTray = true)
    {
        var s = new AppSettings { CloseToTray = closeToTray };
        var saves = new List<AppSettings>();
        return (new LifecycleController(() => s, saves.Add, () => keepAlive), s, saves);
    }

    [Fact]
    public void Close_hides_when_something_to_keep_alive_and_setting_on()
    {
        var (c, _, _) = Make(keepAlive: true);
        Assert.Equal(CloseAction.Hide, c.OnClose(CloseKind.UserClose, out _));
    }

    [Fact]
    public void Close_exits_when_nothing_to_keep_alive()
    {
        var (c, _, _) = Make(keepAlive: false);
        Assert.Equal(CloseAction.Exit, c.OnClose(CloseKind.UserClose, out var notice));
        Assert.Null(notice);
    }

    [Fact]
    public void Close_exits_when_setting_off()
    {
        var (c, _, _) = Make(keepAlive: true, closeToTray: false);
        Assert.Equal(CloseAction.Exit, c.OnClose(CloseKind.UserClose, out _));
    }

    [Theory]
    [InlineData(CloseKind.AppExit)]
    [InlineData(CloseKind.SessionEnd)]
    public void App_exit_and_session_end_always_exit(CloseKind kind)
    {
        var (c, _, _) = Make(keepAlive: true);
        Assert.Equal(CloseAction.Exit, c.OnClose(kind, out var notice));
        Assert.Null(notice);
    }

    [Fact]
    public void First_hide_shows_notice_once_and_mentions_hidden_icons()
    {
        var (c, s, saves) = Make(keepAlive: true);
        c.OnClose(CloseKind.UserClose, out var first);
        Assert.NotNull(first);
        Assert.Contains("tray", first);
        Assert.Contains("^", first);
        Assert.Contains("Exit", first);
        Assert.True(s.TrayNoticeShown);
        Assert.Single(saves);

        c.OnClose(CloseKind.UserClose, out var second);
        Assert.Null(second);
    }

    [Theory]
    [InlineData(new[] { "--tray" }, true)]
    [InlineData(new[] { "--TRAY" }, true)]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "--other" }, false)]
    public void Tray_launch_flag(string[] args, bool expected) => Assert.Equal(expected, LifecycleController.IsTrayLaunch(args));

    [Fact]
    public void Tooltip_text()
    {
        Assert.Equal("Ferry — server on (port 2121)", LifecycleController.TrayTooltip(true, 2121));
        Assert.Equal("Ferry — server off", LifecycleController.TrayTooltip(false, 0));
    }

    [Fact]
    public void Defaults_keep_running_in_tray_and_do_not_start_with_windows()
    {
        var s = new AppSettings();
        Assert.True(s.CloseToTray);
        Assert.False(s.TrayNoticeShown);
        Assert.False(s.StartWithWindows);
    }

    [Fact]
    public void Exit_warning_only_when_transfers_are_active()
    {
        Assert.Null(LifecycleController.ExitWarning(0));
        var one = LifecycleController.ExitWarning(1);
        Assert.Contains("1 transfer", one);
        Assert.Contains("3 transfers", LifecycleController.ExitWarning(3));
    }

    [Fact]
    public void Close_stays_while_a_dialog_is_open()
    {
        var s = new AppSettings();
        var c = new LifecycleController(() => s, _ => { }, () => true, dialogOpen: () => true);
        Assert.Equal(CloseAction.Stay, c.OnClose(CloseKind.UserClose, out var notice));
        Assert.Null(notice);
        Assert.False(s.TrayNoticeShown);
        Assert.Equal(CloseAction.Exit, c.OnClose(CloseKind.SessionEnd, out _));
    }
}
