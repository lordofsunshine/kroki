using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kroki.Vision;

public static class VisualAttachmentFactory
{
    private const long MaxPixels = 60_000_000;
    private const int MaxEncodedBytes = 12 * 1024 * 1024;
    private const int PreferredPngBytes = 7 * 1024 * 1024;
    private const int MaxDimension = 2048;

    public static VisualAttachment Create(BitmapSource source, string fileName, string? extractedText = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        long pixels = (long)source.PixelWidth * source.PixelHeight;
        if (source.PixelWidth <= 0 || source.PixelHeight <= 0 || pixels > MaxPixels)
            throw new InvalidDataException(L.T("Изображение слишком большое", "Image is too large"));

        var preview = Resize(source, 1280);
        var encoded = Resize(source, MaxDimension);
        byte[] bytes = EncodePng(encoded);
        string mime = "image/png";

        if (bytes.Length > PreferredPngBytes)
        {
            bytes = EncodeJpeg(encoded, 88);
            mime = "image/jpeg";
        }

        if (bytes.Length > MaxEncodedBytes)
        {
            var smaller = Resize(encoded, 1536);
            bytes = EncodeJpeg(smaller, 82);
            encoded = smaller;
            mime = "image/jpeg";
        }

        if (bytes.Length > MaxEncodedBytes)
            throw new InvalidDataException(L.T("Не удалось уменьшить изображение до допустимого размера", "Could not reduce the image to the allowed size"));

        var safeName = Path.GetFileName(fileName ?? "image");
        if (string.IsNullOrWhiteSpace(safeName))
            safeName = "image";
        if (safeName.Length > 120)
            safeName = safeName[..120];

        return new VisualAttachment(bytes, mime, safeName, encoded.PixelWidth, encoded.PixelHeight, preview, CleanExtractedText(extractedText));
    }

    private static string CleanExtractedText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";

        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        return normalized.Length <= 16000 ? normalized : normalized[..16000];
    }

    private static BitmapSource Resize(BitmapSource source, int maxDimension)
    {
        double scale = Math.Min(1.0, maxDimension / (double)Math.Max(source.PixelWidth, source.PixelHeight));
        if (scale >= 1 && source.IsFrozen)
            return source;
        BitmapSource transformed = scale < 1
            ? new TransformedBitmap(source, new ScaleTransform(scale, scale))
            : source;
        var converted = new FormatConvertedBitmap(transformed, PixelFormats.Bgra32, null, 0);
        converted.Freeze();
        return converted;
    }

    private static byte[] EncodePng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static byte[] EncodeJpeg(BitmapSource source, int quality)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = quality };
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
