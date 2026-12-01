using System.Windows.Media.Imaging;

namespace Kroki.Vision;

public sealed record VisualAttachment(
    byte[] Bytes,
    string MimeType,
    string FileName,
    int Width,
    int Height,
    BitmapSource Preview,
    string ExtractedText = "")
{
    public string ToDataUrl() => "data:" + MimeType + ";base64," + Convert.ToBase64String(Bytes);
}
