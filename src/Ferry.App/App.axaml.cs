using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Ferry.App.ViewModels;
using Ferry.App.Views;

namespace Ferry.App;

public partial class App : Application
{
    /// <summary>Set by the platform head before start; builds the main view model with real services.</summary>
    public static Func<MainViewModel>? CreateMainViewModel { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && CreateMainViewModel != null)
            desktop.MainWindow = new MainWindow { DataContext = CreateMainViewModel() };
        base.OnFrameworkInitializationCompleted();
    }
}
