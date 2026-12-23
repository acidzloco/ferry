using ZXing;
using ZXing.Common;
using ZXing.QrCode;
using ZXing.QrCode.Internal;

namespace Ferry.App.Services;

/// <summary>QR codes: drawn on the PC, read from camera frames on the phone.</summary>
public static class QrCode
{
    /// <summary>[row, column], true = dark. No quiet zone: whoever draws it leaves four modules of white around it.
    /// About one code in fifty happens to contain a pattern the reader takes for a corner mark; such a code is drawn with
    /// another of the eight QR masks, which changes the pattern and not the text.</summary>
    public static bool[,] Encode(string text)
    {
        var usual = Encode(text, null);
        if (IsReadable(usual, text)) return usual;
        for (var mask = 0; mask < 8; mask++)
            if (Encode(text, mask) is var other && IsReadable(other, text)) return other;
        return usual;
    }

    /// <summary>Reads its own clean drawing, turned all four ways.</summary>
    internal static bool IsReadable(bool[,] code, string text)
    {
        const int square = 4;
        var n = code.GetLength(0);
        var side = (n + 8) * square;
        for (var turn = 0; turn < 4; turn++)
        {
            var grey = new byte[side * side];
            for (var y = 0; y < side; y++)
                for (var x = 0; x < side; x++)
                {
                    var (r, c) = (y / square - 4, x / square - 4);
                    for (var t = 0; t < turn; t++) (r, c) = (n - 1 - c, r);
                    grey[y * side + x] = r >= 0 && c >= 0 && r < n && c < n && code[r, c] ? (byte)0 : (byte)255;
                }
            if (Decode(grey, side, side) != text) return false;
        }
        return true;
    }

    private static bool[,] Encode(string text, int? mask)
    {
        var hints = new Dictionary<EncodeHintType, object>();
        if (mask is { } m) hints[EncodeHintType.QR_MASK_PATTERN] = m;
        var matrix = Encoder.encode(text, ErrorCorrectionLevel.M, hints).Matrix;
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
