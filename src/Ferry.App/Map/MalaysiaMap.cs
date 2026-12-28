using System.Text.Json;
using Avalonia.Platform;

namespace Ferry.App.Map;

/// <summary>The default map: coastlines as SVG path data in map space (Natural Earth, public domain; built by
/// tools/make_malaysia_map.py).</summary>
public static class MalaysiaMap
{
    private static readonly Lazy<(string, string)> Loaded = new(() =>
    {
        using var stream = AssetLoader.Open(new Uri("avares://Ferry.App/Assets/malaysia-map.json"));
        using var json = JsonDocument.Parse(stream);
        return (json.RootElement.GetProperty("my").GetString()!, json.RootElement.GetProperty("nb").GetString()!);
    });

    public static (string Malaysia, string Neighbours) Paths => Loaded.Value;
}
