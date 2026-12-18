using Ferry.Mobile.Services;

namespace Ferry.Mobile.Tests;

public class MobileSettingsTests
{
    [Fact]
    public void Settings_round_trip_and_a_damaged_file_gives_defaults()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ferry-mobile-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "mobile-settings.json");
        Assert.Equal(MobileSettings.Default, MobileSettings.Load(path)); // no file yet
        var s = new MobileSettings("Pixel 9", "saf:k1", [new GrantedTree("k1", "content://x/tree/1", "Download")]);
        s.Save(path);
        var back = MobileSettings.Load(path);
        Assert.Equal(("Pixel 9", "saf:k1"), (back.DeviceName, back.DefaultDownloadRoot));
        Assert.Equal(s.Trees, back.Trees);
        File.WriteAllText(path, "{ not json");
        Assert.Equal(MobileSettings.Default, MobileSettings.Load(path));
        File.WriteAllText(path, "null");
        Assert.Equal(MobileSettings.Default, MobileSettings.Load(path));
    }
}
