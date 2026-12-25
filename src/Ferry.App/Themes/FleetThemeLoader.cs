using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ferry.Themes;

public sealed record FleetAccessibility(
    [property: JsonPropertyName("reducedMotion")] bool ReducedMotion = false,
    [property: JsonPropertyName("highContrastOutlines")] bool HighContrastOutlines = true);

public sealed record FleetTheme(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("map")] string Map,
    [property: JsonPropertyName("routes")] string Routes,
    [property: JsonPropertyName("defaultsByDeviceKind")] Dictionary<string, string> DefaultsByDeviceKind,
    [property: JsonPropertyName("states")] Dictionary<string, string> States,
    [property: JsonPropertyName("ships")] List<ShipDefinition> Ships,
    [property: JsonPropertyName("accessibility")] FleetAccessibility? Accessibility = null);

public sealed record ShipDefinition(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("sprite")] string Sprite,
    [property: JsonPropertyName("anchor")] double[] Anchor,
    [property: JsonPropertyName("scale")] double Scale,
    [property: JsonPropertyName("art")] ShipArt? Art = null);

/// <summary>Where things are in a side-view picture, as fractions of it (0..1). <paramref name="Box"/>: left, top, right, bottom of the ship.
/// <paramref name="Sink"/>: how it goes down: "roll", "dive", "ghost", or (default) broken in two.</summary>
public sealed record ShipArt(
    [property: JsonPropertyName("waterline")] double Waterline,
    [property: JsonPropertyName("box")] double[]? Box = null,
    [property: JsonPropertyName("material")] string? Material = null,
    [property: JsonPropertyName("muzzle")] double[]? Muzzle = null,
    [property: JsonPropertyName("sink")] string? Sink = null);

public sealed record FleetRoutes(
    [property: JsonPropertyName("coordinateSpace")] string CoordinateSpace,
    [property: JsonPropertyName("ports")] List<FleetPort> Ports,
    [property: JsonPropertyName("routes")] List<FleetRoute> Routes);

public sealed record FleetPort(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("pos")] double[] Pos);

public sealed record FleetRoute(
    [property: JsonPropertyName("slot")] int Slot,
    [property: JsonPropertyName("from")] string From,
    [property: JsonPropertyName("to")] string To,
    [property: JsonPropertyName("waypoints")] List<double[]> Waypoints);

public sealed record LoadedFleetTheme(
    string RootDirectory,
    FleetTheme Manifest,
    FleetRoutes RouteMap)
{
    private readonly Dictionary<string, string> _svgCache = new(StringComparer.OrdinalIgnoreCase);

    public string ResolveAssetPath(string relativePath) =>
        string.IsNullOrEmpty(RootDirectory) ? relativePath : Path.GetFullPath(Path.Combine(RootDirectory, relativePath));

    /// <summary>Reads an SVG asset from disk when loaded from a folder, else from embedded resources.</summary>
    public string? ReadAssetText(string relativePath)
    {
        if (_svgCache.TryGetValue(relativePath, out var cached)) return cached;
        string? text = null;
        if (!string.IsNullOrEmpty(RootDirectory))
        {
            var full = ResolveAssetPath(relativePath);
            // Path confinement: never escape the theme root folder.
            var root = Path.GetFullPath(RootDirectory);
            if (!root.EndsWith(Path.DirectorySeparatorChar)) root += Path.DirectorySeparatorChar;
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                text = File.ReadAllText(full);
        }
        text ??= FleetThemeLoader.ReadEmbedded(Manifest.Id, relativePath);
        if (text != null) _svgCache[relativePath] = text;
        return text;
    }

    /// <summary>Reads a picture from the theme folder (never outside it), else from embedded resources.</summary>
    public byte[]? ReadAssetBytes(string relativePath)
    {
        if (!string.IsNullOrEmpty(RootDirectory))
        {
            var full = ResolveAssetPath(relativePath);
            var root = Path.GetFullPath(RootDirectory);
            if (!root.EndsWith(Path.DirectorySeparatorChar)) root += Path.DirectorySeparatorChar;
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full)) return File.ReadAllBytes(full);
        }
        using var stream = FleetThemeLoader.OpenEmbedded(Manifest.Id, relativePath);
        if (stream == null) return null;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    public ShipDefinition ResolveShip(string? overrideShipId, string deviceKind)
    {
        if (!string.IsNullOrWhiteSpace(overrideShipId))
        {
            var custom = Manifest.Ships.FirstOrDefault(
                s => string.Equals(s.Id, overrideShipId, StringComparison.OrdinalIgnoreCase));
            if (custom is not null)
                return custom;
        }
        if (Manifest.DefaultsByDeviceKind.TryGetValue(deviceKind, out var defaultId))
        {
            var mapped = Manifest.Ships.FirstOrDefault(
                s => string.Equals(s.Id, defaultId, StringComparison.OrdinalIgnoreCase));
            if (mapped is not null)
                return mapped;
        }
        return Manifest.Ships[0];
    }

    public FleetRoute GetRouteForSlot(int zeroBasedDeviceIndex)
    {
        var slotNumber = (Math.Abs(zeroBasedDeviceIndex) % RouteMap.Routes.Count) + 1;
        return RouteMap.Routes.FirstOrDefault(r => r.Slot == slotNumber)
            ?? RouteMap.Routes[0];
    }

    public static (double X, double Y) ToCanvasPoint(
        double[] normalizedPos,
        double canvasWidth,
        double canvasHeight) =>
        (normalizedPos[0] * canvasWidth, normalizedPos[1] * canvasHeight);
}

public static class FleetThemeLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static LoadedFleetTheme? _defaultTheme;

    /// <summary>Loads the active theme from disk if present next to the app or repo root, falling back to the embedded Borneo pack.</summary>
    public static LoadedFleetTheme Default => _defaultTheme ??= LoadOrDefault(FindThemesDirectory(), "borneo");

    public static LoadedFleetTheme Load(string themesBaseDir, string themeId = "borneo")
    {
        var themeDir = Path.Combine(themesBaseDir, themeId);
        var manifestPath = Path.Combine(themeDir, "theme.json");
        var manifest = JsonSerializer.Deserialize<FleetTheme>(
            File.ReadAllText(manifestPath),
            JsonOptions) ?? throw new InvalidDataException($"Invalid theme manifest: {manifestPath}");

        var routesPath = Path.Combine(themeDir, manifest.Routes);
        var routes = JsonSerializer.Deserialize<FleetRoutes>(
            File.ReadAllText(routesPath),
            JsonOptions) ?? throw new InvalidDataException($"Invalid routes file: {routesPath}");

        Validate(themeId, manifest, routes);
        return new LoadedFleetTheme(themeDir, manifest, routes);
    }

    public static LoadedFleetTheme LoadOrDefault(string? themesBaseDir, string themeId = "borneo")
    {
        if (!string.IsNullOrWhiteSpace(themesBaseDir))
        {
            try
            {
                if (File.Exists(Path.Combine(themesBaseDir, themeId, "theme.json")))
                    return Load(themesBaseDir, themeId);
            }
            catch (Exception) { /* fall back to embedded Borneo theme */ }
        }
        return LoadEmbedded("borneo");
    }

    public static LoadedFleetTheme LoadEmbedded(string themeId = "borneo")
    {
        var manifestJson = ReadEmbedded(themeId, "theme.json")
            ?? throw new InvalidDataException($"Embedded theme manifest missing for '{themeId}'.");
        var manifest = JsonSerializer.Deserialize<FleetTheme>(manifestJson, JsonOptions)
            ?? throw new InvalidDataException($"Invalid embedded theme manifest: {themeId}");

        var routesJson = ReadEmbedded(themeId, manifest.Routes)
            ?? throw new InvalidDataException($"Embedded routes file missing: {manifest.Routes}");
        var routes = JsonSerializer.Deserialize<FleetRoutes>(routesJson, JsonOptions)
            ?? throw new InvalidDataException($"Invalid embedded routes file: {manifest.Routes}");

        Validate(themeId, manifest, routes);
        return new LoadedFleetTheme("", manifest, routes);
    }

    internal static Stream? OpenEmbedded(string themeId, string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        var asm = Assembly.GetExecutingAssembly();
        return asm.GetManifestResourceStream($"themes/{themeId}/{normalized}")
            ?? asm.GetManifestResourceStream($"themes/{themeId}/{normalized.Replace('/', '\\')}");
    }

    internal static string? ReadEmbedded(string themeId, string relativePath)
    {
        using var stream = OpenEmbedded(themeId, relativePath);
        if (stream == null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string? FindThemesDirectory()
    {
        var probe = AppContext.BaseDirectory;
        for (var i = 0; i < 6 && !string.IsNullOrEmpty(probe); i++)
        {
            var candidate = Path.Combine(probe, "themes");
            if (Directory.Exists(candidate)) return candidate;
            probe = Path.GetDirectoryName(probe.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }
        return null;
    }

    private static void Validate(string themeId, FleetTheme manifest, FleetRoutes routes)
    {
        if (manifest.Ships.Count == 0)
            throw new InvalidDataException($"Theme '{themeId}' must define at least one ship.");
        if (routes.Routes.Count == 0)
            throw new InvalidDataException($"Theme '{themeId}' must define at least one route.");
    }
}
