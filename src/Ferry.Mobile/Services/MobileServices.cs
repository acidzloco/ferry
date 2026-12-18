using Ferry.App.Services;
using Ferry.Core.Sites;
using Ferry.Mobile.ViewModels;
using Ferry.Mobile.Views;

namespace Ferry.Mobile.Services;

/// <summary>The phone app's composition: stores, log and view models built over what the head supplies.</summary>
public sealed class MobileServices
{
    public MobileServices(IPlatform platform, IUiDispatcher? ui = null, TimeProvider? time = null)
    {
        Platform = platform;
        Directory.CreateDirectory(platform.Paths.Root);
        Log = new FileLog(platform.Paths.Logs);
        Sites = new SiteStore(platform.Paths.Sites, platform.Secrets);
        Ui = ui ?? new AvaloniaUiDispatcher();
        Time = time ?? TimeProvider.System;
        Dialogs = new MobileDialogService(Ui);
        Shell = new ShellViewModel(Dialogs, platform);
    }

    public IPlatform Platform { get; }
    public ILog Log { get; }
    public SiteStore Sites { get; }
    public IUiDispatcher Ui { get; }
    public TimeProvider Time { get; }
    public MobileDialogService Dialogs { get; }
    public ShellViewModel Shell { get; }

    public MainView CreateMainView() => new() { DataContext = Shell };
}
