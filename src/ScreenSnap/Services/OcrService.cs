using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace ScreenSnap.Services;

public sealed record OcrRecognitionResult(
    bool Success,
    string Text,
    IReadOnlyList<string> Lines,
    string? LanguageTag = null,
    string? ErrorMessage = null);

public static partial class OcrService
{
    public static string FormatRecognizedText(IEnumerable<string> lines, bool stripLineBreaks)
    {
        if (lines is null)
            return string.Empty;

        string[] nonEmpty = lines
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Select(l => l.Trim())
            .ToArray();

        if (nonEmpty.Length == 0)
            return string.Empty;

        if (!stripLineBreaks)
            return string.Join(Environment.NewLine, nonEmpty);

        string joined = string.Join(" ", nonEmpty);
        return WhitespaceRunRegex().Replace(joined, " ").Trim();
    }

    public static async Task<OcrRecognitionResult> RecognizeAsync(BitmapSource image, bool stripLineBreaks = false)
    {
        ArgumentNullException.ThrowIfNull(image);

        if (image.PixelWidth <= 0 || image.PixelHeight <= 0)
            return new OcrRecognitionResult(false, string.Empty, Array.Empty<string>(), ErrorMessage: "Пустое изображение.");

        try
        {
            OcrEngine? engine = CreateBestOcrEngine();
            if (engine is null)
            {
                return new OcrRecognitionResult(
                    false,
                    string.Empty,
                    Array.Empty<string>(),
                    ErrorMessage: "В Windows не найден языковой пакет распознавания текста (OCR). Добавьте язык в Параметры → Время и язык.");
            }

            BitmapSource bgra = image.Format == PixelFormats.Bgra32
                ? image
                : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);

            int width = bgra.PixelWidth;
            int height = bgra.PixelHeight;
            int stride = width * 4;
            byte[] pixels = new byte[stride * height];
            bgra.CopyPixels(pixels, stride, 0);

            using var softwareBitmap = SoftwareBitmap.CreateCopyFromBuffer(
                pixels.AsBuffer(),
                BitmapPixelFormat.Bgra8,
                width,
                height,
                BitmapAlphaMode.Premultiplied);

            OcrResult ocrResult = await engine.RecognizeAsync(softwareBitmap);
            string[] lines = ocrResult.Lines.Select(l => l.Text).ToArray();
            string formatted = FormatRecognizedText(lines, stripLineBreaks);
            return new OcrRecognitionResult(true, formatted, lines, engine.RecognizerLanguage.LanguageTag);
        }
        catch (Exception ex)
        {
            return new OcrRecognitionResult(false, string.Empty, Array.Empty<string>(), ErrorMessage: ex.Message);
        }
    }

    private static OcrEngine? CreateBestOcrEngine()
    {
        OcrEngine? profileEngine = OcrEngine.TryCreateFromUserProfileLanguages();
        if (profileEngine is not null)
            return profileEngine;

        IReadOnlyList<Language> available = OcrEngine.AvailableRecognizerLanguages;
        if (available.Count == 0)
            return null;

        Language? preferred =
            available.FirstOrDefault(l => l.LanguageTag.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
            ?? available.FirstOrDefault(l => l.LanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            ?? available[0];

        return OcrEngine.TryCreateFromLanguage(preferred);
    }

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex WhitespaceRunRegex();
}
