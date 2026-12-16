using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Core.Transfer;

namespace Ferry.App.Tests;

public class SettingsViewModelTests
{
    [Fact]
    public void Changes_are_saved_and_theme_applied()
    {
        var s = new AppSettings();
        var saves = 0;
        string? theme = null;
        var vm = new SettingsViewModel(() => s, _ => saves++, t => theme = t);
        Assert.Equal(0, saves);
        vm.Parallelism = 3;
        vm.DefaultConflict = ConflictAction.Skip;
        vm.Theme = "Light";
        Assert.Equal(3, s.Parallelism);
        Assert.Equal(ConflictAction.Skip, s.DefaultConflict);
        Assert.Equal("Light", s.Theme);
        Assert.Equal("Light", theme);
        Assert.Equal(3, saves);
    }
}
