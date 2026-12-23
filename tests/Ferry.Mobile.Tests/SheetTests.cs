using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Ferry.App.ViewModels;
using Ferry.Core.Transfer;
using Ferry.Mobile.Services;
using Ferry.Mobile.Tests.TestUtil;
using Ferry.Mobile.ViewModels;
using Ferry.Mobile.Views;
using Ferry.Screen.Viewer;

namespace Ferry.Mobile.Tests;

public class SheetTests
{
    private static (Window Window, MobileDialogService Dialogs) Show()
    {
        var platform = new FakePlatform();
        var dialogs = new MobileDialogService(new ImmediateDispatcher());
        var shell = new ShellViewModel(dialogs, platform);
        var window = new Window { Width = 412, Height = 915, Content = new MainView { DataContext = shell } };
        window.Show();
        return (window, dialogs);
    }

    private static IReadOnlyList<string> Texts(Window w) =>
        [.. w.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "")];

    private static IReadOnlyList<string> Buttons(Window w) =>
        [.. w.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content as string ?? "")];

    [AvaloniaTheory]
    [InlineData(915)]
    [InlineData(480)] // about what a phone's keyboard leaves
    public void The_site_editor_keeps_cancel_and_save_in_sight(double height)
    {
        var (w, dialogs) = Show();
        w.Height = height;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs(); // the window takes its new size
        var answer = dialogs.EditSiteAsync(SiteEditorViewModel.New());
        w.UpdateLayout();
        var scroll = w.GetVisualDescendants().OfType<ScrollViewer>().Where(s => s.IsEffectivelyVisible && s.Extent.Height > s.Viewport.Height + 1).ToList();
        foreach (var toEnd in new[] { false, true })
        {
            if (toEnd) foreach (var s in scroll) s.ScrollToEnd();
            w.UpdateLayout();
            foreach (var text in new[] { "Cancel", "Save" })
            {
                var b = w.GetVisualDescendants().OfType<Button>().Single(x => x.IsEffectivelyVisible && x.Content as string == text);
                var top = b.TranslatePoint(default, w)!.Value.Y;
                Assert.InRange(top, 0, 200);
            }
        }
        if (Environment.GetEnvironmentVariable("FERRY_SHOTS15") is { Length: > 0 } dir)
            Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(w)?.Save(Path.Combine(dir, $"editor-{height}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        var last = w.GetVisualDescendants().OfType<TextBox>().Last(t => t.IsEffectivelyVisible);
        Assert.InRange(last.TranslatePoint(new(0, last.Bounds.Height), w)!.Value.Y, 0, height); // every field can be reached
        w.GetVisualDescendants().OfType<Button>().Single(x => x.IsEffectivelyVisible && x.Content as string == "Cancel").Command!.Execute(null);
        Assert.False(answer.Result);
        Assert.Null(dialogs.Top);
    }

    [AvaloniaFact]
    public void Each_sheet_renders_its_title_and_buttons()
    {
        var (w, dialogs) = Show();

        var confirm = dialogs.ConfirmAsync("Delete files", "Delete 2 files?");
        w.UpdateLayout();
        Assert.Contains("Delete files", Texts(w));
        Assert.Contains("Delete 2 files?", Texts(w));
        Assert.Contains("Yes", Buttons(w));
        Assert.Contains("Cancel", Buttons(w));
        dialogs.CancelTop();
        Assert.False(confirm.Result);

        var trust = dialogs.TrustAsync("192.168.1.20", "SHA256:ab:cd:ef", changed: false);
        w.UpdateLayout();
        Assert.Contains("SHA256:ab:cd:ef", Texts(w));
        Assert.Contains("Trust", Buttons(w));
        ((TrustSheet)dialogs.Top!).TrustCommand.Execute(null);
        Assert.True(trust.Result);

        var conflict = dialogs.AskConflictAsync("match.mp4", "download");
        w.UpdateLayout();
        Assert.Contains("File already exists", Texts(w));
        foreach (var b in new[] { "Overwrite", "Resume", "Rename", "Skip" }) Assert.Contains(b, Buttons(w));
        ((ConflictSheet)dialogs.Top!).ChooseCommand.Execute(ConflictAction.Resume);
        Assert.Equal((ConflictAction.Resume, false), conflict.Result);

        var prompt = dialogs.PromptAsync("New folder", "clips");
        w.UpdateLayout();
        Assert.Contains("New folder", Texts(w));
        Assert.Equal("clips", w.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible).Text);
        ((PromptSheet)dialogs.Top!).OkCommand.Execute(null);
        Assert.Equal("clips", prompt.Result);

        var error = dialogs.ShowErrorAsync("Couldn't connect", "Login incorrect.");
        w.UpdateLayout();
        Assert.Contains("Login incorrect.", Texts(w));
        Assert.Contains("OK", Buttons(w));
        ((ErrorSheet)dialogs.Top!).OkCommand.Execute(null);
        Assert.True(error.IsCompletedSuccessfully);

        var creds = dialogs.AskScreenCredentialsAsync("4090", "ali", "pw");
        w.UpdateLayout();
        Assert.Contains("Sign in to view the screen", Texts(w));
        Assert.Contains("Connect", Buttons(w));
        var sheet = (ScreenCredentialsSheet)dialogs.Top!;
        Assert.False(sheet.UseCode); // a saved user prefills the login choice
        sheet.UseCode = true;
        sheet.Code = " 123456 ";
        sheet.ConnectCommand.Execute(null);
        Assert.Equal(new ScreenCredentials(null, null, "123456"), creds.Result);
        Assert.Null(dialogs.Top);
    }

    [AvaloniaFact]
    public void Sheets_stack_and_back_cancels_the_top_one()
    {
        var (_, dialogs) = Show();
        var first = dialogs.ConfirmAsync("One", "1");
        var second = dialogs.PromptAsync("Two", "2");
        Assert.IsType<PromptSheet>(dialogs.Top);
        Assert.True(dialogs.CancelTop());
        Assert.Null(second.Result);
        Assert.False(first.IsCompleted);
        Assert.IsType<ConfirmSheet>(dialogs.Top);
        Assert.True(dialogs.CancelTop());
        Assert.False(first.Result);
        Assert.False(dialogs.CancelTop());
    }
}
