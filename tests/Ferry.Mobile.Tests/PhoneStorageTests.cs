using Ferry.Mobile.Services;
using Ferry.Mobile.Tests.TestUtil;
using Ferry.Core.Tests.TestUtil;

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
    public void A_forgotten_folder_says_access_was_lost_not_outside()
    {
        var access = new FakeStorage();
        var tree = new GrantedTree("k1", FakeSafDocuments.Tree, "Download");
        access.Trees.Add(tree);
        var storage = new PhoneStorage(access, () => new MobileSettings(null, null, [tree]));
        Assert.Single(storage.Current().Roots);
        access.Forget(tree); // or revoked in system settings: the grant is gone from the list
        var e = Assert.Throws<UnauthorizedAccessException>(() => storage.Current().OpenWriteAt("saf:k1/clip.mkv.ferrypart", 0));
        Assert.Equal("Ferry no longer has access to Download.", e.Message);
    }

    [Fact]
    public void A_folder_on_a_removed_sd_card_leaves_the_roots_until_it_comes_back()
    {
        var access = new FakeStorage();
        var tree = new GrantedTree("k1", FakeSafDocuments.Tree, "SD card");
        access.Trees.Add(tree);
        var storage = new PhoneStorage(access, () => new MobileSettings(null, null, [tree]));
        Assert.Single(storage.Current().Roots);
        access.Docs.Unmounted = true;
        access.RaiseChanged(); // the storage-volume callback
        Assert.Empty(storage.Current().Roots);
        Assert.Equal("Ferry no longer has access to SD card.",
            Assert.Throws<UnauthorizedAccessException>(() => storage.Current().Stat("saf:k1/a.bin")).Message);
        access.Docs.Unmounted = false;
        access.RaiseChanged();
        Assert.Single(storage.Current().Roots);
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
