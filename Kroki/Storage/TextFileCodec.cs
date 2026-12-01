using System.Text;
using System.IO;

namespace Kroki.Storage;

public sealed record TextFileDocument(string Text, Encoding Encoding, byte[] Preamble, string NewLine = "\n", string[]? LineEndings = null)
{
    public byte[] Encode(string text)
    {
        var payload = Encoding.GetBytes(text);
        if (Preamble.Length == 0)
            return payload;
        var result = new byte[Preamble.Length + payload.Length];
        Buffer.BlockCopy(Preamble, 0, result, 0, Preamble.Length);
        Buffer.BlockCopy(payload, 0, result, Preamble.Length, payload.Length);
        return result;
    }
}

public static class TextFileCodec
{
    private const int SampleBytes = 65536;
    private static readonly Encoding Utf8Strict = new UTF8Encoding(false, true);
    private static readonly Encoding Utf16Le = new UnicodeEncoding(false, false, true);
    private static readonly Encoding Utf16Be = new UnicodeEncoding(true, false, true);
    private static readonly Encoding Utf32Le = new UTF32Encoding(false, false, true);
    private static readonly Encoding Utf32Be = new UTF32Encoding(true, false, true);

    static TextFileCodec()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static TextFileDocument Read(string path) => Decode(File.ReadAllBytes(path));

    public static TextFileDocument Inspect(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        Encoding encoding;
        byte[] preamble;

        if (bytes.AsSpan().StartsWith(new byte[] { 0x00, 0x00, 0xFE, 0xFF }))
        {
            encoding = Utf32Be;
            preamble = new byte[] { 0x00, 0x00, 0xFE, 0xFF };
        }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE, 0x00, 0x00 }))
        {
            encoding = Utf32Le;
            preamble = new byte[] { 0xFF, 0xFE, 0x00, 0x00 };
        }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
        {
            encoding = Utf8Strict;
            preamble = new byte[] { 0xEF, 0xBB, 0xBF };
        }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE }))
        {
            encoding = Utf16Le;
            preamble = new byte[] { 0xFF, 0xFE };
        }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xFE, 0xFF }))
        {
            encoding = Utf16Be;
            preamble = new byte[] { 0xFE, 0xFF };
        }
        else
        {
            if (LooksLikeBinary(bytes))
                throw new InvalidDataException("binary files are not supported by text tools");

            try
            {
                _ = Utf8Strict.GetCharCount(bytes);
                encoding = Utf8Strict;
            }
            catch (DecoderFallbackException)
            {
                var candidate = Encoding.GetEncoding(1251, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                string decoded;
                try
                {
                    decoded = candidate.GetString(bytes, 0, Math.Min(bytes.Length, SampleBytes));
                }
                catch (DecoderFallbackException)
                {
                    throw new InvalidDataException("file encoding is not supported or the file contains invalid bytes");
                }
                int letters = decoded.Count(char.IsLetter);
                int cyrillic = decoded.Count(character => character is >= '\u0400' and <= '\u052F');
                if (letters == 0 || cyrillic * 2 < letters)
                    throw new InvalidDataException("file is not valid UTF-8 or Windows-1251; refusing to rewrite it with a guessed encoding");
                encoding = candidate;
            }
            preamble = Array.Empty<byte>();
        }

        string[] lineEndings = DetectLineEndings(bytes, encoding, preamble.Length);
        string newline = SelectDominantNewLine(lineEndings);
        if (lineEndings.Length == 0)
            newline = DetectNewLine(bytes, encoding, preamble.Length);
        return new TextFileDocument("", encoding, preamble, newline, lineEndings);
    }

    public static TextFileDocument Decode(byte[] bytes)
    {
        var format = Inspect(bytes);
        string text = format.Encoding.GetString(bytes, format.Preamble.Length, bytes.Length - format.Preamble.Length);
        return format with { Text = text };
    }

    public static string NormalizeLineEndings(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    public static string RestoreLineEndings(string text, TextFileDocument format)
    {
        string normalized = NormalizeLineEndings(text);
        if (format.LineEndings is not { Length: > 0 } endings)
            return format.NewLine == "\n" ? normalized : normalized.Replace("\n", format.NewLine, StringComparison.Ordinal);
        var output = new StringBuilder(normalized.Length + Math.Max(0, endings.Length) * 2);
        int line = 0;
        foreach (char character in normalized)
        {
            if (character != '\n')
            {
                output.Append(character);
                continue;
            }
            output.Append(line < endings.Length ? endings[line] : format.NewLine);
            line++;
        }
        return output.ToString();
    }

    public static string RestoreLineEndings(string text, string original)
    {
        int crlf = CountOccurrences(original, "\r\n");
        int lf = CountOccurrences(original, "\n") - crlf;
        int cr = CountOccurrences(original, "\r") - crlf;
        string newline = crlf >= lf && crlf >= cr && crlf > 0
            ? "\r\n"
            : cr > lf && cr > 0 ? "\r" : "\n";
        string normalized = NormalizeLineEndings(text);
        return newline == "\n" ? normalized : normalized.Replace("\n", newline, StringComparison.Ordinal);
    }

    private static string[] DetectLineEndings(byte[] bytes, Encoding encoding, int offset)
    {
        int unit = GetCodeUnitSize(encoding);
        var endings = new List<string>();
        for (int index = offset; index + unit <= bytes.Length; index += unit)
        {
            int value = ReadCodeUnit(bytes, index, encoding.CodePage);
            if (value == 13)
            {
                if (index + unit * 2 <= bytes.Length && ReadCodeUnit(bytes, index + unit, encoding.CodePage) == 10)
                {
                    endings.Add("\r\n");
                    index += unit;
                }
                else
                {
                    endings.Add("\r");
                }
            }
            else if (value == 10)
            {
                endings.Add("\n");
            }
            if (endings.Count > 200000)
                return Array.Empty<string>();
        }
        return endings.ToArray();
    }

    private static int GetCodeUnitSize(Encoding encoding) => encoding.CodePage is 12000 or 12001 ? 4
        : encoding.CodePage is 1200 or 1201 ? 2 : 1;

    private static int ReadCodeUnit(byte[] bytes, int index, int codePage)
    {
        return codePage switch
        {
            1200 => bytes[index] | bytes[index + 1] << 8,
            1201 => bytes[index] << 8 | bytes[index + 1],
            12000 => bytes[index] | bytes[index + 1] << 8 | bytes[index + 2] << 16 | bytes[index + 3] << 24,
            12001 => bytes[index] << 24 | bytes[index + 1] << 16 | bytes[index + 2] << 8 | bytes[index + 3],
            _ => bytes[index]
        };
    }

    private static string SelectDominantNewLine(IEnumerable<string> endings)
    {
        int crlf = 0;
        int lf = 0;
        int cr = 0;
        foreach (string ending in endings)
        {
            if (ending == "\r\n")
                crlf++;
            else if (ending == "\r")
                cr++;
            else
                lf++;
        }
        if (crlf == 0 && lf == 0 && cr == 0)
            return "\n";
        if (crlf >= lf && crlf >= cr)
            return "\r\n";
        return cr > lf ? "\r" : "\n";
    }

    private static string DetectNewLine(byte[] bytes, Encoding encoding, int offset)
    {
        int unit = GetCodeUnitSize(encoding);
        int length = Math.Min(bytes.Length - offset, SampleBytes);
        length -= length % unit;
        int crlf = 0;
        int lf = 0;
        int cr = 0;
        int end = offset + length;
        for (int index = offset; index + unit <= end; index += unit)
        {
            int value = ReadCodeUnit(bytes, index, encoding.CodePage);
            if (value == 13)
            {
                if (index + unit * 2 <= end && ReadCodeUnit(bytes, index + unit, encoding.CodePage) == 10)
                {
                    crlf++;
                    index += unit;
                }
                else
                {
                    cr++;
                }
            }
            else if (value == 10)
            {
                lf++;
            }
        }
        if (crlf == 0 && lf == 0 && cr == 0)
            return "\n";
        if (crlf >= lf && crlf >= cr)
            return "\r\n";
        return cr > lf ? "\r" : "\n";
    }

    private static bool LooksLikeBinary(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0)
            return false;

        if (bytes.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47 }) ||
            bytes.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }) ||
            bytes.StartsWith("GIF8"u8) ||
            bytes.StartsWith("BM"u8) ||
            bytes.StartsWith("%PDF"u8) ||
            bytes.StartsWith(new byte[] { 0x50, 0x4B, 0x03, 0x04 }) ||
            bytes.StartsWith(new byte[] { 0x1F, 0x8B }) ||
            bytes.StartsWith("MZ"u8))
            return true;

        int sampleLength = Math.Min(bytes.Length, 4096);
        int controls = 0;
        for (int index = 0; index < sampleLength; index++)
        {
            byte value = bytes[index];
            if (value == 0 || value < 0x09 || value is > 0x0D and < 0x20)
                controls++;
        }

        return controls > Math.Max(4, sampleLength / 30);
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }
}
