using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Kroki.Vision;

public sealed record OcrResult(string Text, string Language, string Error)
{
    public bool Ok => Error.Length == 0;
}

public static class Ocr
{
    public static async Task<OcrResult> ReadAsync(BitmapSource source, CancellationToken ct = default)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            if ((long)source.PixelWidth * source.PixelHeight > 60_000_000)
                return new OcrResult("", "", L.T("Изображение слишком большое для OCR", "Image is too large for OCR"));

            var engine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine == null)
            {
                foreach (var tag in new[] { L.Ru ? "ru-RU" : "en-US", "en-US", "ru-RU" })
                {
                    if (!OcrEngine.IsLanguageSupported(new Language(tag)))
                        continue;
                    engine = OcrEngine.TryCreateFromLanguage(new Language(tag));
                    if (engine != null)
                        break;
                }
            }

            if (engine == null)
                return new OcrResult("", "", L.T("Нет языкового пакета OCR", "No OCR language pack"));

            var prepared = ResizeForOcr(source, 2048);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(prepared));
            using var memory = new MemoryStream();
            encoder.Save(memory);
            ct.ThrowIfCancellationRequested();

            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(memory.ToArray());
                await writer.StoreAsync();
            }
            stream.Seek(0);
            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            ct.ThrowIfCancellationRequested();

            var operation = engine.RecognizeAsync(bitmap);
            Windows.Media.Ocr.OcrResult recognized;
            try
            {
                recognized = await AwaitRecognitionAsync(operation).WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                operation.Cancel();
                throw;
            }

            var lines = recognized.Lines.Select(line => line.Text).Where(text => text.Trim().Length > 0).ToArray();
            return new OcrResult(string.Join(Environment.NewLine, lines), engine.RecognizerLanguage.LanguageTag, "");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new OcrResult("", "", L.T("OCR недоступен", "OCR unavailable") + ": " + ex.Message);
        }
    }


    private static BitmapSource ResizeForOcr(BitmapSource source, int maxDimension)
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

    private static async Task<Windows.Media.Ocr.OcrResult> AwaitRecognitionAsync(
        Windows.Foundation.IAsyncOperation<Windows.Media.Ocr.OcrResult> operation)
    {
        return await operation;
    }
}
