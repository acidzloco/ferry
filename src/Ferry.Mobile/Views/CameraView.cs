using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Ferry.Mobile.Services;

namespace Ferry.Mobile.Views;

/// <summary>The scanner's viewfinder: fills its place with the latest camera picture and marks where to hold the code.</summary>
public sealed class CameraView : Control
{
    public static readonly StyledProperty<ScanPicture?> PictureProperty = AvaloniaProperty.Register<CameraView, ScanPicture?>(nameof(Picture));
    private WriteableBitmap? _bitmap;

    static CameraView()
    {
        AffectsRender<CameraView>(PictureProperty);
        ClipToBoundsProperty.OverrideDefaultValue<CameraView>(true);
    }

    public ScanPicture? Picture { get => GetValue(PictureProperty); set => SetValue(PictureProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != PictureProperty) return;
        if (Picture is not { } p) { Clear(); return; }
        if (_bitmap?.PixelSize != new PixelSize(p.Width, p.Height))
        {
            Clear();
            _bitmap = new WriteableBitmap(new PixelSize(p.Width, p.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        }
        using var to = _bitmap.Lock();
        for (var y = 0; y < p.Height; y++) Marshal.Copy(p.Pixels, y * p.Width, to.Address + y * to.RowBytes, p.Width);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Clear();
    }

    private void Clear()
    {
        _bitmap?.Dispose();
        _bitmap = null;
    }

    public override void Render(DrawingContext context)
    {
        var all = new Rect(Bounds.Size);
        context.FillRectangle(Brushes.Black, all);
        if (_bitmap is { } b && all.Width > 0 && all.Height > 0)
        {
            var scale = Math.Max(all.Width / b.Size.Width, all.Height / b.Size.Height);
            var size = b.Size * scale;
            context.DrawImage(b, new Rect(b.Size), all.CenterRect(new Rect(size)));
        }
        var side = Math.Min(all.Width, all.Height) * 0.68;
        context.DrawRectangle(null, new Pen(Brushes.White, 3), all.CenterRect(new Rect(0, 0, side, side)), 20, 20);
    }
}
