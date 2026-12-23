using System.Text;
using Avalonia;
using Avalonia.Headless.XUnit;
using Ferry.App.Map;
using Ferry.App.Services;
using Ferry.Core.Tests;
using SkiaSharp;

namespace Ferry.App.Tests;

public class OverviewMapStoreTests
{
    private sealed class World : IDisposable
    {
        public TempDir Dir { get; } = new();
        public AppPaths Paths => new(Dir.Path);
        public OverviewMapStore Open() => new(Paths);
        public string[] Pictures => Directory.Exists(Paths.MapPictures) ? Directory.GetFiles(Paths.MapPictures) : [];
        public void Dispose() => Dir.Dispose();
    }

    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid();

    /// <summary>Left half red, right half blue.</summary>
    private static byte[] Picture(int w, int h, SKEncodedImageFormat format = SKEncodedImageFormat.Png)
    {
        using var surface = SKSurface.Create(new SKImageInfo(w, h));
        surface.Canvas.Clear(SKColors.Blue);
        using var red = new SKPaint { Color = SKColors.Red };
        surface.Canvas.DrawRect(0, 0, w / 2f, h, red);
        using var image = surface.Snapshot();
        using var data = image.Encode(format, 90);
        return data.ToArray();
    }

    /// <summary>The same JPG with an EXIF block: orientation and a place.</summary>
    private static byte[] WithExif(byte[] jpg, ushort orientation)
    {
        var tiff = new List<byte>();
        void U16(int v) { tiff.Add((byte)v); tiff.Add((byte)(v >> 8)); }
        void U32(int v) { U16(v & 0xFFFF); U16(v >> 16); }
        tiff.AddRange("II"u8.ToArray()); U16(42); U32(8);
        U16(2);
        U16(0x0112); U16(3); U32(1); U16(orientation); U16(0);
        U16(0x010E); U16(2); U32(20); U32(38);
        U32(0);
        tiff.AddRange(Encoding.ASCII.GetBytes("GPS 5.28N 115.24E  \0"));
        var body = "Exif\0\0"u8.ToArray().Concat(tiff).ToArray();
        var length = body.Length + 2;
        return [.. jpg[..2], 0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. body, .. jpg[2..]];
    }

    private static MemoryStream S(byte[] b) => new(b);
    private static async Task Put(OverviewMapStore store, byte[] picture) => Assert.Null(await store.SetPictureAsync(S(picture)));

    [AvaloniaFact]
    public async Task Everything_comes_back_and_the_two_maps_keep_their_own_ports()
    {
        using var w = new World();
        var store = w.Open();
        Assert.True(store.Animate);
        Assert.False(store.UseOwnPicture);
        store.Slots = new Dictionary<Guid, int> { [A] = 3 };
        store.MovePort(A, new MapPoint(0.25, 0.75));
        store.MovePort(B, new MapPoint(-4, 9)); // clamped
        store.MovePort(B, new MapPoint(double.NaN, 0));
        await Put(store, Picture(200, 100));
        Assert.Null(store.PortAt(A));
        store.MovePort(A, new MapPoint(0.5, 0.5));
        store.Animate = false;
        Assert.True(store.Save());

        store = w.Open();
        Assert.False(store.Animate);
        Assert.Equal(3, store.Slots[A]);
        Assert.Equal(new PixelSize(200, 100), store.Picture!.PixelSize);
        Assert.Equal(new MapPoint(0.5, 0.5), store.PortAt(A));
        store.UseMalaysia();
        Assert.Null(store.Picture);
        Assert.Equal(new MapPoint(0.25, 0.75), store.PortAt(A));
        Assert.Equal(new MapPoint(0, 1), store.PortAt(B));
        store.ResetPorts();
        Assert.Null(store.PortAt(A));
        store.Reload(); // not saved: as it was
        Assert.Equal(new MapPoint(0.5, 0.5), store.PortAt(A));
        Assert.True(store.UseOwnPicture);
    }

    [AvaloniaFact]
    public async Task Only_the_picture_in_use_is_kept()
    {
        using var w = new World();
        var store = w.Open();
        await Put(store, Picture(50, 50));
        store.Save();
        var first = Assert.Single(w.Pictures);
        await Put(store, Picture(60, 50));
        Assert.Equal(2, w.Pictures.Length); // Cancel must still find the first one
        store.Reload();
        Assert.Equal([first], w.Pictures);
        Assert.Equal(50, store.Picture!.PixelSize.Width);
        await Put(store, Picture(60, 50));
        store.Save();
        Assert.NotEqual(first, Assert.Single(w.Pictures));
        store.UseMalaysia();
        store.Save();
        Assert.Empty(w.Pictures);
    }

    [AvaloniaTheory]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("""{"Ports":{"x":[1]}}""")]
    public void A_damaged_file_is_kept_as_bad_and_Malaysia_shows(string text)
    {
        using var w = new World();
        File.WriteAllText(w.Paths.OverviewMap, text);
        var store = w.Open();
        Assert.Empty(store.Slots);
        Assert.False(store.UseOwnPicture);
        Assert.Equal(text, File.ReadAllText(w.Paths.OverviewMap + ".bad"));
        Assert.True(store.Save());
        Assert.True(w.Open().Animate);
    }

    [AvaloniaFact]
    public void Odd_values_in_the_file_do_no_harm()
    {
        using var w = new World();
        var secret = w.Dir.Combine("outside.png");
        File.WriteAllBytes(secret, Picture(10, 10));
        File.WriteAllText(w.Paths.OverviewMap, $$"""{"Slots":null,"Picture":"..\\outside.png","Ports":{"{{A}}":[1],"{{B}}":[7,-7]},"PicturePorts":null}""");
        var store = w.Open();
        Assert.Null(store.Picture);
        Assert.Null(store.PortAt(A));
        Assert.Equal(new MapPoint(1, 0), store.PortAt(B));
        Assert.True(File.Exists(secret));
    }

    [AvaloniaFact]
    public async Task A_photo_is_saved_upright_smaller_and_without_its_place()
    {
        using var w = new World();
        var store = w.Open();
        var original = w.Dir.Combine("photo.jpg");
        File.WriteAllBytes(original, WithExif(Picture(4000, 1000, SKEncodedImageFormat.Jpeg), 6)); // 6 = turn right to stand up
        Assert.Contains("GPS 5.28N", Encoding.Latin1.GetString(File.ReadAllBytes(original)));
        await using (var s = File.OpenRead(original)) Assert.Null(await store.SetPictureAsync(s));
        store.Save();
        File.Delete(original);
        Assert.Equal(new PixelSize(640, 2560), w.Open().Picture!.PixelSize);
        var saved = File.ReadAllBytes(Assert.Single(w.Pictures));
        var text = Encoding.Latin1.GetString(saved);
        Assert.DoesNotContain("Exif", text);
        Assert.DoesNotContain("eXIf", text);
        Assert.DoesNotContain("GPS", text);
        using var bmp = SKBitmap.Decode(saved);
        Assert.True(bmp.GetPixel(320, 300).Red > 200, "the left side is on top now");
        Assert.True(bmp.GetPixel(320, 2300).Blue > 200);
    }

    [AvaloniaTheory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, true)]
    [InlineData(5, true)] // red on top
    [InlineData(6, true)]
    [InlineData(7, false)]
    [InlineData(8, false)]
    public async Task Every_photo_orientation_stands_up(int orientation, bool redFirst)
    {
        using var w = new World();
        var store = w.Open();
        await Put(store, WithExif(Picture(80, 40, SKEncodedImageFormat.Jpeg), (ushort)orientation));
        using var bmp = SKBitmap.Decode(Assert.Single(w.Pictures));
        Assert.Equal(orientation >= 5 ? (40, 80) : (80, 40), (bmp.Width, bmp.Height));
        var first = bmp.GetPixel(10, 10);
        Assert.Equal(redFirst, first.Red > first.Blue);
        var last = bmp.GetPixel(bmp.Width - 10, bmp.Height - 10);
        Assert.Equal(!redFirst, last.Red > last.Blue);
    }

    [AvaloniaTheory]
    [InlineData(SKEncodedImageFormat.Png, 4000, 2000, 2560, 1280)]
    [InlineData(SKEncodedImageFormat.Jpeg, 4000, 2000, 2560, 1280)]
    [InlineData(SKEncodedImageFormat.Webp, 300, 200, 300, 200)]
    public async Task Large_pictures_become_2560_and_small_ones_stay(SKEncodedImageFormat format, int w0, int h0, int w1, int h1)
    {
        using var w = new World();
        var store = w.Open();
        await Put(store, Picture(w0, h0, format));
        Assert.Equal(new PixelSize(w1, h1), store.Picture!.PixelSize);
    }

    /// <summary>A PNG that only says it is this large.</summary>
    private static byte[] Claims(int width, int height)
    {
        var png = Picture(1, 1);
        void Put32(int at, uint v) { for (var i = 0; i < 4; i++) png[at + i] = (byte)(v >> (24 - 8 * i)); }
        Put32(16, (uint)width);
        Put32(20, (uint)height);
        uint crc = 0xFFFFFFFF;
        for (var i = 12; i < 29; i++) { crc ^= png[i]; for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1; }
        Put32(29, ~crc);
        return png;
    }

    [AvaloniaFact]
    public async Task What_cannot_be_used_says_why_and_the_map_stays()
    {
        using var w = new World();
        var store = w.Open();
        await Put(store, Picture(64, 32));
        store.Save();
        var before = Assert.Single(w.Pictures);
        var random = new byte[5000];
        new Random(1).NextBytes(random);
        const string unreadable = "That file could not be read as a picture. Use a PNG, JPG or WebP.";
        Assert.Equal(unreadable, await store.SetPictureAsync(S(random)));
        Assert.Equal(unreadable, await store.SetPictureAsync(S([])));
        Assert.Equal(unreadable, await store.SetPictureAsync(S(Picture(400, 400)[..300]))); // cut off
        Assert.Equal("That picture is over 100 megapixels. Pick a smaller one.", await store.SetPictureAsync(S(Claims(20_000, 20_000))));
        Assert.Equal("That picture is over 40 MB. Pick a smaller one.", await store.SetPictureAsync(S(new byte[OverviewMapStore.MaxBytes + 1])));
        Assert.Equal([before], w.Pictures);
        Assert.Equal(64, store.Picture!.PixelSize.Width);
    }
}
