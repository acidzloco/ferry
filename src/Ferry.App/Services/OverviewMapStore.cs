using System.Text.Json;
using Avalonia.Media.Imaging;
using Ferry.App.Map;
using SkiaSharp;

namespace Ferry.App.Services;

/// <summary>
/// The owner's map: which port each device has, moved ports, an own picture and animation. Ports are kept as 0–1 parts of
/// the map, apart for Malaysia and the own picture. Changes count at once; <see cref="Save"/> keeps them,
/// <see cref="Reload"/> goes back to what was saved. UI thread. Nothing here leaves this device.
/// </summary>
public sealed class OverviewMapStore
{
    public const int MaxSide = 2560;
    public const long MaxBytes = 40L * 1024 * 1024;
    public const long MaxPixels = 100_000_000;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private sealed class State
    {
        public Dictionary<Guid, int> Slots { get; set; } = [];
        public string? Picture { get; set; }
        public bool Animate { get; set; } = true;
        public Dictionary<Guid, double[]> Ports { get; set; } = [];
        public Dictionary<Guid, double[]> PicturePorts { get; set; } = [];
        public Dictionary<Guid, string> DeviceShips { get; set; } = [];
        public string ThemeId { get; set; } = "borneo";
    }

    private readonly string _file, _folder;
    private State _state = new();

    public OverviewMapStore(AppPaths paths)
    {
        _file = paths.OverviewMap;
        _folder = paths.MapPictures;
        Reload();
    }

    /// <summary>Ports, picture or animation changed.</summary>
    public event Action? Changed;

    public IReadOnlyDictionary<Guid, int> Slots { get => _state.Slots; set => _state.Slots = new(value); }
    public bool UseOwnPicture => Picture != null;
    public Bitmap? Picture { get; private set; }
    public bool Animate
    {
        get => _state.Animate;
        set
        {
            if (_state.Animate == value) return;
            _state.Animate = value;
            Changed?.Invoke();
        }
    }

    public string ThemeId
    {
        get => string.IsNullOrWhiteSpace(_state.ThemeId) ? "borneo" : _state.ThemeId;
        set
        {
            var next = string.IsNullOrWhiteSpace(value) ? "borneo" : value.Trim();
            if (string.Equals(_state.ThemeId, next, StringComparison.OrdinalIgnoreCase)) return;
            _state.ThemeId = next;
            Changed?.Invoke();
        }
    }

    /// <summary>The owner's chosen ship class for <paramref name="device"/> (null = theme default for its device kind).</summary>
    public string? ShipOf(Guid device) => _state.DeviceShips.TryGetValue(device, out var id) && !string.IsNullOrWhiteSpace(id) ? id : null;

    /// <summary>Assigns a ship class to a device (saved immediately to overview-map.json).</summary>
    public void SetShip(Guid device, string? shipId)
    {
        if (string.IsNullOrWhiteSpace(shipId))
        {
            if (!_state.DeviceShips.Remove(device)) return;
        }
        else
        {
            var clean = shipId.Trim();
            if (_state.DeviceShips.TryGetValue(device, out var existing) && string.Equals(existing, clean, StringComparison.OrdinalIgnoreCase))
                return;
            _state.DeviceShips[device] = clean;
        }
        Save();
        Changed?.Invoke();
    }

    private Dictionary<Guid, double[]> Moved => UseOwnPicture ? _state.PicturePorts : _state.Ports;

    /// <summary>Where the owner put this device's port (0–1), or null when it is at its usual place.</summary>
    public MapPoint? PortAt(Guid device) => Moved.TryGetValue(device, out var p) ? new MapPoint(p[0], p[1]) : null;

    public void MovePort(Guid device, MapPoint at)
    {
        if (!double.IsFinite(at.X) || !double.IsFinite(at.Y)) return;
        Moved[device] = [Math.Clamp(at.X, 0, 1), Math.Clamp(at.Y, 0, 1)];
        Changed?.Invoke();
    }

    /// <summary>All ports of the map in use go back to their usual place.</summary>
    public void ResetPorts()
    {
        Moved.Clear();
        Changed?.Invoke();
    }

    /// <summary>Uses the owner's picture. It is made smaller and saved again as PNG in Ferry's folder, so what a photo says
    /// about place and camera is dropped and the original isn't needed any more.</summary>
    /// <returns>Null when it worked, else what to tell the owner (the map stays as it was).</returns>
    public async Task<string?> SetPictureAsync(Stream source)
    {
        try
        {
            var (name, error) = await Task.Run(() =>
            {
                var (png, problem) = Convert(source);
                if (png == null) return (null, problem);
                Directory.CreateDirectory(_folder);
                var file = $"{Guid.NewGuid():N}.png";
                File.WriteAllBytes(Path.Combine(_folder, file), png);
                return ((string?)file, (string?)null);
            });
            if (name == null) return error;
            Picture = Open(name);
            _state.Picture = Picture == null ? null : name;
            Changed?.Invoke();
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return $"Could not use that picture: {e.Message}";
        }
    }

    public void UseMalaysia()
    {
        if (!UseOwnPicture) return;
        (Picture, _state.Picture) = (null, null);
        Changed?.Invoke();
    }

    /// <summary>Keeps the map as it is now. A picture no longer used is deleted.</summary>
    /// <returns>False when it could not be written.</returns>
    public bool Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_state, Json));
            File.Move(tmp, _file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        DropUnused();
        return true;
    }

    /// <summary>Back to what was last saved. A damaged file is kept as *.bad and Malaysia is shown.</summary>
    public void Reload()
    {
        _state = new State();
        try
        {
            if (File.Exists(_file))
            {
                var read = JsonSerializer.Deserialize<State>(File.ReadAllText(_file), Json) ?? throw new JsonException("empty");
                static Dictionary<Guid, double[]> Good(Dictionary<Guid, double[]>? ports) => (ports ?? []).Where(p => p.Value is { Length: 2 })
                    .ToDictionary(p => p.Key, p => new[] { Math.Clamp(p.Value[0], 0, 1), Math.Clamp(p.Value[1], 0, 1) });
                read.Slots ??= [];
                read.DeviceShips ??= [];
                read.ThemeId = string.IsNullOrWhiteSpace(read.ThemeId) ? "borneo" : read.ThemeId.Trim();
                (read.Ports, read.PicturePorts) = (Good(read.Ports), Good(read.PicturePorts));
                _state = read;
            }
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            try { File.Move(_file, _file + ".bad", overwrite: true); }
            catch (Exception m) when (m is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Picture = _state.Picture is { } name ? Open(name) : null;
        if (Picture == null) _state.Picture = null;
        DropUnused();
        Changed?.Invoke();
    }

    private Bitmap? Open(string name)
    {
        try
        {
            // Only a plain name in Ferry's own folder, whatever the file says.
            using var s = File.OpenRead(Path.Combine(_folder, Path.GetFileName(name)));
            return new Bitmap(s);
        }
        catch (Exception) { return null; } // gone or damaged: Malaysia
    }

    /// <summary>Pictures Ferry made that no saved or current map uses.</summary>
    private void DropUnused()
    {
        try
        {
            if (!Directory.Exists(_folder)) return;
            foreach (var file in Directory.EnumerateFiles(_folder, "*.png"))
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _) && Path.GetFileName(file) != _state.Picture) File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ---- pictures ----

    private const string Unreadable = "That file could not be read as a picture. Use a PNG, JPG or WebP.";

    /// <summary>A PNG of at most <see cref="MaxSide"/> pixels, upright, without the original's metadata.</summary>
    private static (byte[]? Png, string? Error) Convert(Stream source)
    {
        using var copy = new MemoryStream();
        var buffer = new byte[81920];
        for (int n; (n = source.Read(buffer, 0, buffer.Length)) > 0;)
        {
            if (copy.Length + n > MaxBytes) return (null, "That picture is over 40 MB. Pick a smaller one.");
            copy.Write(buffer, 0, n);
        }
        copy.Position = 0;
        using var data = SKData.Create(copy);
        using var codec = data == null ? null : SKCodec.Create(data);
        if (codec == null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp))
            return (null, Unreadable);
        int w = codec.Info.Width, h = codec.Info.Height; // from the header: nothing is decoded yet
        if (w < 1 || h < 1) return (null, Unreadable);
        if ((long)w * h > MaxPixels) return (null, "That picture is over 100 megapixels. Pick a smaller one.");

        var scale = Math.Min(1, (float)MaxSide / Math.Max(w, h));
        // A JPG can be decoded smaller; take the smallest step that is still large enough.
        var decode = new SKSizeI(w, h);
        for (var s = scale; s < 1; s += 0.125f)
            if (codec.GetScaledDimensions(s) is var d && Math.Max(d.Width, d.Height) >= MaxSide) { decode = d; break; }
        using var bitmap = new SKBitmap(new SKImageInfo(decode.Width, decode.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success) return (null, Unreadable);

        int tw = Math.Max(1, (int)Math.Round(w * scale)), th = Math.Max(1, (int)Math.Round(h * scale));
        var origin = codec.EncodedOrigin; // phones save portrait photos lying down
        var turned = (int)origin >= 5;
        using var surface = SKSurface.Create(new SKImageInfo(turned ? th : tw, turned ? tw : th, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface == null) return (null, Unreadable);
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Black);
        canvas.Concat(origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, tw, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, tw, 0, -1, th, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, th, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, th, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, th, -1, 0, tw, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, tw, 0, 0, 1),
            _ => SKMatrix.Identity,
        });
        using var image = SKImage.FromBitmap(bitmap);
        canvas.DrawImage(image, new SKRect(0, 0, tw, th), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        using var result = surface.Snapshot();
        using var png = result.Encode(SKEncodedImageFormat.Png, 100);
        return png == null ? (null, Unreadable) : (png.ToArray(), null);
    }
}
