using Ferry.Screen.Windows.Capture;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Ferry.Screen.Tests;

public class SecureScreenCheckTests
{
    private bool _desktopDefault = true, _logonUi;
    private bool? _locked = false;
    private int _processScans;
    private readonly FakeTimeProvider _time = new();

    private SecureScreenCheck Make() => new(() => _desktopDefault, () => _locked, () => { _processScans++; return _logonUi; },
        _time, TimeSpan.FromMilliseconds(500));

    [Fact]
    public void The_normal_unlocked_desktop_is_showing() => Assert.True(Make().UserDesktopShowing());

    [Fact]
    public void A_secure_input_desktop_is_not_showing()
    {
        var c = Make();
        _desktopDefault = false;
        Assert.False(c.UserDesktopShowing());
    }

    [Fact]
    public void A_locked_session_is_not_showing_even_when_the_input_desktop_says_default()
    {
        // Windows 11 probe: OpenInputDesktop reports "Default" for almost the whole lock.
        var c = Make();
        _locked = true;
        Assert.False(c.UserDesktopShowing());
    }

    [Fact]
    public void An_unknown_lock_state_falls_back_to_the_other_signals()
    {
        var c = Make();
        _locked = null;
        Assert.True(c.UserDesktopShowing());
        _logonUi = true;
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.False(c.UserDesktopShowing());
    }

    [Fact]
    public void LogonUI_running_means_the_lock_or_sign_in_screen_is_up()
    {
        var c = Make();
        _logonUi = true;
        Assert.False(c.UserDesktopShowing());
    }

    [Fact]
    public void The_process_scan_runs_at_most_every_half_second()
    {
        var c = Make();
        for (var i = 0; i < 10; i++) c.UserDesktopShowing();
        Assert.Equal(1, _processScans);
        _logonUi = true;
        Assert.True(c.UserDesktopShowing()); // still the cached answer
        _time.Advance(TimeSpan.FromMilliseconds(501));
        Assert.False(c.UserDesktopShowing());
        Assert.Equal(2, _processScans);
    }
}
