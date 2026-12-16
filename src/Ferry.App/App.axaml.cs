using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Ferry.App.Services;
using Ferry.App.Views;
using Ferry.Core.Sites;

namespace Ferry.App;

public partial class App : Application
{
    /// <summary>Set by the platform head: the secret store for this platform (Windows: DPAPI).</summary>
    public static Func<AppPaths, ISecretStore>? CreateSecretStore { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public static void ApplyTheme(string theme)
    {
        if (Current != null) Current.RequestedThemeVariant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && CreateSecretStore != null)
        {
            var window = new MainWindow();
            var paths = AppPaths.Default;
            Directory.CreateDirectory(paths.Root);
            var services = AppServices.Create(paths, CreateSecretStore(paths), new AvaloniaUiDispatcher(), new AvaloniaTicker(),
                new DialogService(() => TopLevel.GetTopLevel(window)), ApplyTheme);
            window.DataContext = services.Main;
            window.Opened += async (_, _) => await services.StartAsync();
            var closing = false;
            window.Closing += async (_, e) =>
            {
                if (closing) return;
                e.Cancel = true; // finish saving and stopping first, then close for real
                closing = true;
                try { await services.ShutdownAsync(); }
                finally { window.Close(); }
            };
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
