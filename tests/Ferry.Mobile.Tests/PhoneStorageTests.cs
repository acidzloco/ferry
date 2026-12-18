using Ferry.Mobile.Services;
using Ferry.Mobile.Tests.TestUtil;

namespace Ferry.Mobile.Tests;

public class PhoneStorageTests
{
    [Fact]
    public async Task Storage_roots_follow_granted_trees_and_all_files()
    {
        var access = new FakeStorage();
        var settings = new MobileSettings(null, null, []);
        var storage = new PhoneStorage(access, () => settings);
        Assert.Empty(storage.Current().Roots);
        access.NextPick = new GrantedTree("k1", "content://fake/tree/1", "Download");
        await access.PickTreeAsync(); // raises Changed
        Assert.Equal([("saf:k1", "Download")], storage.Current().Roots.Select(r => (r.Path, r.Name)));
        var before = storage.Current();
        Assert.Same(before, storage.Current()); // cached until something changes
        access.Disks.Add(("/storage/emulated/0", "Phone storage"));
        access.AllFilesGranted = true;
        access.RaiseChanged();
        Assert.Equal(["Download", "Phone storage"], storage.Current().Roots.Select(r => r.Name));
        access.AllFilesGranted = false;
        access.RaiseChanged();
        Assert.Equal(["Download"], storage.Current().Roots.Select(r => r.Name));
    }

    [Fact]
    public void A_tree_revoked_in_system_settings_disappears_from_the_roots()
    {
        var access = new FakeStorage();
        var live = new GrantedTree("k1", "content://fake/tree/1", "Download");
        var gone = new GrantedTree("k2", "content://fake/tree/2", "DCIM");
        access.Trees.Add(live);
        var settings = new MobileSettings("Pixel", "saf:k2/Ferry", [live, gone]);
        var storage = new PhoneStorage(access, () => settings);
        Assert.Equal(["saf:k1"], storage.Current().Roots.Select(r => r.Path));
        var pruned = storage.Pruned(settings);
        Assert.Equal([live], pruned.Trees);
        Assert.Null(pruned.DefaultDownloadRoot); // it pointed into the revoked folder
        Assert.Equal("Pixel", pruned.DeviceName);
        Assert.Equal("saf:k1/x", storage.Pruned(settings with { DefaultDownloadRoot = "saf:k1/x" }).DefaultDownloadRoot);
    }
}
