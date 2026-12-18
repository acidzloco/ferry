using Avalonia.Headless.XUnit;
using Ferry.Mobile.Services;
using Ferry.Mobile.Tests.TestUtil;
using Ferry.Mobile.ViewModels;

namespace Ferry.Mobile.Tests;

public class SettingsPageTests
{
    [AvaloniaFact]
    public void Settings_page_shows_all_files_switch_trees_and_device_check()
    {
        using var platform = new FakePlatform();
        platform.FakeStorage.Trees.Add(new GrantedTree("k1", "content://fake/tree/1", "Download"));
        var app = Ui.Compose(platform);
        var w = Ui.Phone(app);
        app.Shell.Tab = MobileTab.Settings;
        w.UpdateLayout();
        var texts = Ui.Texts(w);
        Assert.Contains("All files access", texts);
        Assert.Contains("Download", texts);
        Assert.Contains("Pixel test", app.SettingsPage.DeviceName);
        foreach (var b in new[] { "Allow", "Forget", "Device check", "Share log" }) Assert.Contains(b, Ui.ButtonTexts(w));
        app.SettingsPage.RequestAllFilesCommand.Execute(null);
        Assert.Equal(1, platform.FakeStorage.AllFilesRequests);
        app.SettingsPage.ShareLogCommand.Execute(null);
        Assert.EndsWith("ferry.log", Assert.Single(platform.Shared));
        app.SettingsPage.ForgetCommand.Execute(app.SettingsPage.Trees.Single());
        Assert.Empty(platform.FakeStorage.Trees);
        Assert.Empty(app.PhoneFiles().Roots);
    }

    [AvaloniaFact]
    public void Device_name_and_download_folder_are_saved()
    {
        using var platform = new FakePlatform();
        platform.FakeStorage.Trees.Add(new GrantedTree("k1", "content://fake/tree/1", "Download"));
        var app = Ui.Compose(platform);
        app.SettingsPage.DeviceName = "Ali's Pixel";
        app.SettingsPage.DownloadRoot = app.SettingsPage.DownloadRoots.Single();
        var saved = MobileSettings.Load(Path.Combine(platform.Paths.Root, MobileSettings.FileName));
        Assert.Equal(("Ali's Pixel", "saf:k1"), (saved.DeviceName, saved.DefaultDownloadRoot));
        Assert.Equal("Ali's Pixel", app.DeviceName);
    }

    [AvaloniaFact]
    public void The_notices_ship_in_the_app_and_open_from_settings()
    {
        using var platform = new FakePlatform();
        var app = Ui.Compose(platform);
        var w = Ui.Phone(app);
        app.Shell.Tab = MobileTab.Settings;
        w.UpdateLayout();
        Assert.Contains("Notices", Ui.ButtonTexts(w));
        app.SettingsPage.ShowNoticesCommand.Execute(null);
        var sheet = Assert.IsType<NoticesSheet>(app.Dialogs.Top);
        foreach (var must in new[] { "Avalonia.Android", "Xamarin.AndroidX", "Concentus", "TERMS AND CONDITIONS FOR USE",
                     "Redistributions in binary form must reproduce", "# skia", "# freetype" })
            Assert.Contains(must, sheet.Text);
        sheet.CloseCommand.Execute(null);
        Assert.Null(app.Dialogs.Top);
    }
}
