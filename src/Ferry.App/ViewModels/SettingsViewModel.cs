using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;
using Ferry.Core.Ai;
using Ferry.Core.Transfer;

namespace Ferry.App.ViewModels;

/// <summary>The Settings page. Changes are saved at once; parallelism applies to the next connection.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly Func<AppSettings> _settings;
    private readonly Action<AppSettings> _save;
    private readonly Action<string> _applyTheme;
    private readonly AiHelpersService? _ai;
    private readonly IDialogService? _dialogs;
    private readonly Action<string>? _open;
    private bool _loading;

    /// <param name="ai">AI helpers (null = this platform has none: the section is hidden).</param>
    /// <param name="open">Opens a file with its app (the AI log).</param>
    public SettingsViewModel(Func<AppSettings> settings, Action<AppSettings> save, Action<string> applyTheme,
        AiHelpersService? ai = null, IDialogService? dialogs = null, Action<string>? open = null, PairedDevicesViewModel? paired = null)
    {
        Paired = paired;
        _settings = settings;
        _save = save;
        _applyTheme = applyTheme;
        _ai = ai;
        _dialogs = dialogs;
        _open = open;
        _loading = true;
        var s = settings();
        Theme = s.Theme;
        Parallelism = s.Parallelism;
        DefaultConflict = s.DefaultConflict;
        AiEnabled = ai?.Enabled == true;
        foreach (var f in s.Ai.Folders) AiFolders.Add(new AiFolderRow(f, SaveAiFolders));
        _loading = false;
        LoadAiClients();
        if (ai != null)
            ai.Changed += () =>
            {
                _loading = true;
                AiEnabled = ai.Enabled;
                _loading = false;
                LoadAiClients();
            };
    }

    /// <summary>Who may use this PC after pairing.</summary>
    public PairedDevicesViewModel? Paired { get; }
    public bool HasPaired => Paired != null;

    // ---- AI helpers ----

    /// <summary>The AI helpers section is shown (this platform has a pipe and can identify callers).</summary>
    public bool HasAi => _ai?.IsAvailable == true;

    [ObservableProperty] public partial bool AiEnabled { get; set; }

    /// <summary>The last switch change (tests await it).</summary>
    internal Task AiSwitching { get; private set; } = Task.CompletedTask;

    partial void OnAiEnabledChanged(bool value)
    {
        if (_loading || _ai == null) return;
        AiSwitching = _ai.SetEnabledAsync(value);
    }

    /// <summary>Local folders an AI may use (each read-only until unticked).</summary>
    public ObservableCollection<AiFolderRow> AiFolders { get; } = [];

    /// <summary>Programs allowed before (by path); Forget makes the next connect ask again.</summary>
    public ObservableCollection<AiClientRow> AiClients { get; } = [];

    /// <summary>Paste into a terminal to add Ferry to Claude Code.</summary>
    public string SetupLine => $"claude mcp add ferry -- \"{ShimPath}\"";

    private string ShimPath => _ai?.ShimPath ?? AiHelpersService.DefaultShimPath;

    /// <summary>For apps configured with JSON (mcpServers).</summary>
    public string SetupJson => $"{{\"mcpServers\": {{\"ferry\": {{\"command\": {JsonSerializer.Serialize(ShimPath)}}}}}}}";

    [RelayCommand]
    private async Task AddAiFolderAsync()
    {
        if (_dialogs == null || await _dialogs.PickFolderAsync("Folder an AI may use") is not { } picked) return;
        if (AiReach.FolderProblem(picked) is { } problem)
        {
            await _dialogs.ShowErrorAsync("AI folder", problem);
            return;
        }
        var path = Path.GetFullPath(picked).TrimEnd(Path.DirectorySeparatorChar);
        if (AiFolders.Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase))) return;
        var stem = Path.GetFileName(path) is { Length: > 0 } n ? n : "Folder";
        var name = stem;
        for (var i = 2; AiFolders.Any(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)); i++) name = $"{stem} {i}";
        AiFolders.Add(new AiFolderRow(new AiFolder(name, path, ReadOnly: true), SaveAiFolders));
        SaveAiFolders();
    }

    [RelayCommand]
    private void RemoveAiFolder(AiFolderRow? row)
    {
        if (row == null || !AiFolders.Remove(row)) return;
        SaveAiFolders();
    }

    private void SaveAiFolders() => Update(s => s.Ai.Folders = [.. AiFolders.Select(f => f.ToFolder())]);

    [RelayCommand]
    private async Task ForgetAiClientAsync(AiClientRow? row)
    {
        if (row == null || _ai == null) return;
        await _ai.ForgetAsync(row.Key);
        LoadAiClients();
    }

    [RelayCommand]
    private void OpenAiLog()
    {
        if (_ai != null) _open?.Invoke(_ai.AuditPath);
    }

    private void LoadAiClients()
    {
        AiClients.Clear();
        foreach (var c in _ai?.Clients.All.OrderByDescending(c => c.LastUsedUtc) ?? Enumerable.Empty<AiClientRecord>())
            AiClients.Add(new AiClientRow(c));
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

/// <summary>One AI folder in Settings. Unticking read-only lets the AI write there (after asking each time).</summary>
public sealed partial class AiFolderRow : ObservableObject
{
    private readonly Action _changed;

    internal AiFolderRow(AiFolder folder, Action changed)
    {
        Name = folder.Name;
        Path = folder.Path;
        _readOnly = folder.ReadOnly;
        _changed = changed;
    }

    public string Name { get; }
    public string Path { get; }
    public string Token => "local:" + Name;

    private bool _readOnly;
    public bool ReadOnly
    {
        get => _readOnly;
        set
        {
            if (!SetProperty(ref _readOnly, value)) return;
            _changed();
        }
    }

    internal AiFolder ToFolder() => new(Name, Path, ReadOnly);
}

/// <summary>A remembered AI program (by its path, never by what it calls itself).</summary>
public sealed class AiClientRow(AiClientRecord c)
{
    public string Key { get; } = c.Key;
    public string Label { get; } = SafeText.Escape(c.Label);
    public string Program { get; } = SafeText.Escape(c.ImagePath ?? "") + (c.ScriptPath is { } s ? " " + SafeText.Escape(s) : "");
    public string LastUsed { get; } = "last used " + c.LastUsedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
}
