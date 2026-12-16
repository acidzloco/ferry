using CommunityToolkit.Mvvm.ComponentModel;
using Ferry.App.Services;
using Ferry.Core.Transfer;

namespace Ferry.App.ViewModels;

/// <summary>The Settings page. Changes are saved at once; parallelism applies to the next connection.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly Func<AppSettings> _settings;
    private readonly Action<AppSettings> _save;
    private readonly Action<string> _applyTheme;
    private readonly bool _loading;

    public SettingsViewModel(Func<AppSettings> settings, Action<AppSettings> save, Action<string> applyTheme)
    {
        _settings = settings;
        _save = save;
        _applyTheme = applyTheme;
        _loading = true;
        var s = settings();
        Theme = s.Theme;
        Parallelism = s.Parallelism;
        DefaultConflict = s.DefaultConflict;
        _loading = false;
    }

    public IReadOnlyList<string> Themes { get; } = ["Dark", "Light"];
    public IReadOnlyList<int> ParallelismChoices { get; } = [1, 2, 3, 4];
    public IReadOnlyList<ConflictAction> ConflictChoices { get; } = [ConflictAction.Ask, ConflictAction.Overwrite, ConflictAction.Skip, ConflictAction.Rename];
    public string Version => AppVersionText;

    /// <summary>"Ferry 0.6.0" (from Directory.Build.props, shared by every Ferry assembly).</summary>
    public static string AppVersionText { get; } = "Ferry " + (typeof(SettingsViewModel).Assembly.GetName().Version?.ToString(3) ?? "?");

    [ObservableProperty] public partial string Theme { get; set; } = "Dark";
    [ObservableProperty] public partial int Parallelism { get; set; }
    [ObservableProperty] public partial ConflictAction DefaultConflict { get; set; }

    partial void OnThemeChanged(string value)
    {
        _applyTheme(value);
        Update(s => s.Theme = value);
    }

    partial void OnParallelismChanged(int value) => Update(s => s.Parallelism = Math.Clamp(value, 1, 4));
    partial void OnDefaultConflictChanged(ConflictAction value) => Update(s => s.DefaultConflict = value);

    private void Update(Action<AppSettings> change)
    {
        if (_loading) return;
        var s = _settings();
        change(s);
        _save(s);
    }
}
