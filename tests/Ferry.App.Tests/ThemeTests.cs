using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;

namespace Ferry.App.Tests;

public class ThemeTests
{
    public static readonly string[] BrushKeys =
    [
        "Ferry.Bg", "Ferry.Sidebar", "Ferry.Card", "Ferry.CardRaised", "Ferry.Line", "Ferry.LineInner", "Ferry.Ink",
        "Ferry.Ink2", "Ferry.Muted", "Ferry.Mint", "Ferry.MintHover", "Ferry.OnMint", "Ferry.Amber", "Ferry.Violet",
        "Ferry.Red", "Ferry.Offline", "Ferry.RowHover", "Ferry.RowSelected", "Ferry.Overlay",
    ];

    [AvaloniaFact]
    public void Every_token_resolves_in_dark_and_light()
    {
        var app = Application.Current!;
        var missing = new List<string>();
        foreach (var key in BrushKeys)
            foreach (var variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
                if (!app.TryGetResource(key, variant, out var value) || value is not IBrush)
                    missing.Add($"{key} ({variant})");
        foreach (var key in new[] { "Ferry.UiFont", "Ferry.MonoFont" })
            if (!app.TryGetResource(key, ThemeVariant.Dark, out var font) || font is not FontFamily)
                missing.Add(key);
        Assert.True(missing.Count == 0, "Missing: " + string.Join(", ", missing));

        app.TryGetResource("Ferry.Bg", ThemeVariant.Dark, out var dark);
        app.TryGetResource("Ferry.Bg", ThemeVariant.Light, out var light);
        Assert.NotEqual(((ISolidColorBrush)dark!).Color, ((ISolidColorBrush)light!).Color);
    }

    [Fact]
    public void Views_use_tokens_not_hex()
    {
        var views = Path.Combine(RepoRoot(), "src", "Ferry.App", "Views");
        var offenders = Directory.EnumerateFiles(views, "*.axaml", SearchOption.AllDirectories)
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => Regex.IsMatch(x.line, @"#[0-9A-Fa-f]{6,8}\b"))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}")
            .ToList();
        Assert.True(offenders.Count == 0, "Hard-coded colours (use Ferry.* tokens): " + string.Join(", ", offenders));
    }

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Ferry.slnx")) && !Directory.Exists(Path.Combine(dir.FullName, "src", "Ferry.App")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("repo root");
    }
}
