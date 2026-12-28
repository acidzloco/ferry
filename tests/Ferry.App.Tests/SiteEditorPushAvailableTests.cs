using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.Core.Push;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.App.Tests;

/// <summary>The phone's site editor has no Push / staging / AI fields (PushAvailable = false); sites it makes must stay
/// sound on the desktop.</summary>
public class SiteEditorPushAvailableTests
{
    [Fact]
    public void Files_and_screen_on_one_port_is_pointed_out_but_can_be_saved()
    {
        var e = SiteEditorViewModel.New();
        (e.Name, e.Host) = ("Rig", "192.168.1.20");
        Assert.Null(e.PortWarning);
        var told = new List<string?>();
        e.PropertyChanged += (_, a) => told.Add(a.PropertyName);
        e.Port = e.ScreenPort;
        Assert.Contains("2121", e.PortWarning);
        Assert.Contains(nameof(e.PortWarning), told);
        Assert.True(e.IsValid);
        e.Kind = Ferry.Core.Sites.SiteKind.PS5; // has no screen port
        Assert.Null(e.PortWarning);
    }

    [Fact]
    public void A_ps5_site_saves_without_a_staging_folder_when_push_is_not_available()
    {
        var editor = SiteEditorViewModel.Ps5();
        editor.PushAvailable = false;
        editor.Host = "192.168.1.30";
        Assert.Equal("", editor.StagingFolder);
        Assert.True(editor.IsValid);
        Assert.Null(editor.EnsureStagingFolder()); // nothing is created on the phone
        editor.AiEnabled = true;
        editor.AiRemoteFolder = "not-absolute"; // hidden on the phone: never blocks Save
        Assert.True(editor.IsValid);
    }

    [Fact]
    public void The_desktop_editor_still_requires_staging_for_a_ps5()
    {
        var editor = SiteEditorViewModel.Ps5();
        editor.Host = "192.168.1.30";
        Assert.True(editor.PushAvailable);
        Assert.True(editor.IsValid);
        editor.StagingFolder = "";
        Assert.False(editor.IsValid);
    }

    /// <summary>What the phone's Sites page does: add a PS5 with the phone editor (no staging), save it.</summary>
    private static (SiteStore Store, Site Site, TempDir Dir) PhoneMadePs5()
    {
        var dir = new TempDir();
        var phone = new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore());
        var dialogs = new FakeDialogs { SiteEditor = e => { e.Host = "192.168.1.30"; return true; } };
        var sites = new SitesViewModel(phone, dialogs, pushAvailable: false);
        sites.AddPs5Command.Execute(null);
        var site = Assert.Single(phone.Sites);
        Assert.Null(site.StagingFolder);
        // The desktop reads the same sites.json (synced or copied over).
        var desktop = new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore());
        return (desktop, Assert.Single(desktop.Sites), dir);
    }

    [Fact]
    public async Task A_phone_made_ps5_site_loads_on_the_desktop_with_push_off_and_browse_available()
    {
        var (desktop, site, dir) = PhoneMadePs5();
        using var _ = dir;
        Assert.Equal(SiteKind.PS5, site.Kind);
        Assert.False(site.PushEnabled);
        await using var hub = new PushHub(desktop, new SiteLeaseRegistry(), new AppPaths(dir.Combine("appdata")), desktop.Resolve, new FakeTimeProvider());
        Assert.Null(hub.For(site.Id)); // no Push service without a staging folder
        hub.SetEnabled(site.Id, true); // the Overview switch can't turn Push on without one
        Assert.False(desktop.Sites.Single().PushEnabled);
        var sites = new SitesViewModel(desktop, new FakeDialogs());
        Site? browsed = null;
        sites.ConnectRequested += s => browsed = s;
        sites.ConnectCommand.Execute(Assert.Single(sites.Sites));
        Assert.Equal(site.Id, browsed?.Id);
        Assert.Equal(2121, desktop.Resolve(browsed!).Port);
    }

    [Fact]
    public void The_desktop_editor_requires_staging_before_push_can_be_enabled_on_a_phone_made_site()
    {
        var (desktop, site, dir) = PhoneMadePs5();
        using var _ = dir;
        var editor = SiteEditorViewModel.FromSite(site, desktop.Resolve(site));
        Assert.True(editor.PushAvailable);
        editor.PushEnabled = true;
        editor.StagingFolder = "";
        Assert.False(editor.IsValid);
        editor.StagingFolder = dir.Combine("staging");
        Assert.True(editor.IsValid);
    }

    [Fact]
    public void Editing_a_desktop_ps5_site_on_the_phone_keeps_its_push_and_ai_settings()
    {
        using var dir = new TempDir();
        var store = new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore());
        var site = store.Save("PS5", new ConnectionProfile("192.168.1.30", 2121, Protocol.Ftp, "anonymous"), kind: SiteKind.PS5);
        store.UpdatePush(site.Id, dir.Combine("staging"), "/data/ferry", true, false);
        store.UpdateAi(site.Id, true, "/data/ferry");
        var dialogs = new FakeDialogs { SiteEditor = e => { e.Name = "PS5 lounge"; return true; } };
        var sites = new SitesViewModel(store, dialogs, pushAvailable: false);
        sites.EditCommand.Execute(Assert.Single(sites.Sites));
        var after = store.Sites.Single();
        Assert.Equal("PS5 lounge", after.Name);
        Assert.Equal((dir.Combine("staging"), true, true, "/data/ferry"), (after.StagingFolder, after.PushEnabled, after.AiEnabled, after.AiRemoteFolder));
    }
}
