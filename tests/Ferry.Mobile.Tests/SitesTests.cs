using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Mobile.Tests.TestUtil;
using Ferry.Mobile.ViewModels;
using Ferry.Mobile.Views;

namespace Ferry.Mobile.Tests;

public class SitesTests
{
    private static Border Card(Window w, string name) =>
        w.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("card") && Ui.Texts(b).Contains(name));

    [AvaloniaFact]
    public void A_new_site_sheet_says_add_and_an_existing_one_says_edit()
    {
        using var platform = new FakePlatform();
        var app = Ui.Compose(platform);
        app.SitesPage.AddPs5Command.Execute(null); // the PS5 template comes with a name
        Assert.Equal("Add site", Assert.IsType<SiteEditorSheet>(app.Dialogs.Top).Title);
        app.Dialogs.CancelTop();
        app.Sites.Save("Gaming PC", new ConnectionProfile("192.168.1.20", 21, Protocol.Ftp, "ali"), kind: SiteKind.PC);
        app.SitesPage.Reload();
        app.SitesPage.EditCommand.Execute(app.SitesPage.Sites.Single());
        Assert.Equal("Edit site", Assert.IsType<SiteEditorSheet>(app.Dialogs.Top).Title);
        app.Dialogs.CancelTop();
    }

    [AvaloniaFact]
    public async Task The_card_menu_edits_and_deletes_the_site()
    {
        using var platform = new FakePlatform();
        var app = Ui.Compose(platform);
        app.Sites.Save("Trading PC", new ConnectionProfile("192.168.1.20", 2121, Protocol.Ftp, "ferry"), kind: SiteKind.PC);
        app.SitesPage.Reload();
        var w = Ui.Phone(app);
        var more = Ui.Buttons(Card(w, "Trading PC")).Single(b => b.Content as string == "⋮");

        Ui.Tap(Ui.Item(Ui.OpenMenu(more), "Edit"));
        var editor = Assert.IsType<SiteEditorSheet>(app.Dialogs.Top);
        Assert.Equal("Edit site", editor.Title);
        Assert.Equal("192.168.1.20", editor.Editor.Host);
        app.Dialogs.CancelTop();

        Ui.Tap(Ui.Item(Ui.OpenMenu(more), "Delete"));
        var confirm = Assert.IsType<ConfirmSheet>(app.Dialogs.Top);
        confirm.YesCommand.Execute(null);
        await Task.Yield();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Empty(app.Sites.Sites);
        Assert.Empty(app.SitesPage.Sites);
    }

    [AvaloniaFact]
    public void A_ps5_card_has_browse_but_no_screen_button()
    {
        using var platform = new FakePlatform();
        var app = Ui.Compose(platform);
        app.Sites.Save("PS5", new ConnectionProfile("192.168.1.30", 2121, Protocol.Ftp, "anonymous"), kind: SiteKind.PS5);
        app.SitesPage.Reload();
        var w = Ui.Phone(app);
        var card = Card(w, "PS5");
        Assert.Contains("Browse", Ui.ButtonTexts(card));
        Assert.DoesNotContain("Screen", Ui.ButtonTexts(card));
    }

    [AvaloniaFact]
    public void A_pc_card_has_browse_and_screen()
    {
        using var platform = new FakePlatform();
        var app = Ui.Compose(platform);
        app.Sites.Save("Gaming PC", new ConnectionProfile("192.168.1.20", 21, Protocol.FtpsExplicit, "ali"), kind: SiteKind.PC);
        app.SitesPage.Reload();
        var w = Ui.Phone(app);
        var card = Card(w, "Gaming PC");
        Assert.Contains("Browse", Ui.ButtonTexts(card));
        Assert.Contains("Screen", Ui.ButtonTexts(card));
        Assert.Contains(Ui.Texts(card), t => t.Contains("192.168.1.20"));
    }

    [AvaloniaFact]
    public async Task The_phone_editor_hides_push_staging_and_ai_fields()
    {
        using var platform = new FakePlatform();
        var app = Ui.Compose(platform);
        var w = Ui.Phone(app);
        app.SitesPage.AddPs5Command.Execute(null);
        w.UpdateLayout();
        var sheet = Assert.IsType<SiteEditorSheet>(app.Dialogs.Top);
        Assert.False(sheet.Editor.PushAvailable);
        var texts = Ui.Texts(w);
        Assert.Contains("Host", texts);
        Assert.Contains("Save", Ui.ButtonTexts(w));
        Assert.DoesNotContain(texts, t => t.Contains("Staging", StringComparison.OrdinalIgnoreCase)
            || t.Contains("Push", StringComparison.OrdinalIgnoreCase) || t.Contains("AI", StringComparison.Ordinal));
        sheet.Editor.Host = "192.168.1.30";
        sheet.SaveCommand.Execute(null);
        var until = DateTime.UtcNow.AddSeconds(5);
        while (app.Sites.Sites.Count == 0 && DateTime.UtcNow < until) await Task.Delay(5, TestContext.Current.CancellationToken);
        var site = Assert.Single(app.Sites.Sites);
        Assert.Equal((SiteKind.PS5, 2121, (string?)null), (site.Kind, app.Sites.Resolve(site).Port, site.StagingFolder));
    }
}
