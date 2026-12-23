using ZXing;
using ZXing.Common;
using ZXing.QrCode;
using ZXing.QrCode.Internal;

namespace Ferry.App.Services;

/// <summary>QR codes: drawn on the PC, read from camera frames on the phone.</summary>
public static class QrCode
{
    /// <summary>[row, column], true = dark. No quiet zone: whoever draws it leaves four modules of white around it.</summary>
    public static bool[,] Encode(string text)
    {
        var matrix = Encoder.encode(text, ErrorCorrectionLevel.M, new Dictionary<EncodeHintType, object>()).Matrix;
        var modules = new bool[matrix.Height, matrix.Width];
        for (var y = 0; y < matrix.Height; y++)
            for (var x = 0; x < matrix.Width; x++) modules[y, x] = matrix[x, y] == 1;
        return modules;
    }

    /// <summary>The text of a QR code in a grey picture (one byte per pixel, no padding), or null.</summary>
    public static string? Decode(byte[] grey, int width, int height)
    {
        if (width <= 0 || height <= 0 || grey.Length < width * height) return null;
        var source = new PlanarYUVLuminanceSource(grey, width, height, 0, 0, width, height, false);
        var hints = new Dictionary<DecodeHintType, object> { [DecodeHintType.TRY_HARDER] = true };
        return new QRCodeReader().decode(new BinaryBitmap(new HybridBinarizer(source)), hints)?.Text;
    }
}
