using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;
using DBitmap = System.Drawing.Bitmap;
using DGraphics = System.Drawing.Graphics;

namespace RouletteTracker.App;

public sealed record OcrWord(string Text, double X, double Y);

public sealed record ScreenReading(IReadOnlyList<OcrWord> Words, string RawText, BitmapSource Preview);

/// <summary>
/// Снимок выбранной области экрана (обычный GDI, как скриншот) + встроенный OCR Windows.
/// Ничего не читает из памяти игры и не трогает её файлы.
/// </summary>
public sealed class ScreenReader
{
    private readonly OcrEngine _engine;

    public ScreenReader()
    {
        _engine = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"))
                  ?? OcrEngine.TryCreateFromUserProfileLanguages()
                  ?? throw new InvalidOperationException(
                      "В Windows не найден движок распознавания текста. Установите английский язык " +
                      "(Параметры → Время и язык → Язык) — нужен компонент «Распознавание текста».");
    }

    public async Task<ScreenReading> ReadAsync(ScreenRegion r, Preprocess mode)
    {
        var (bytes, w, h) = Capture(r, mode);
        var preview = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bytes, w * 4);
        preview.Freeze();

        var buffer = CryptographicBuffer.CreateFromByteArray(bytes);
        using var sb = SoftwareBitmap.CreateCopyFromBuffer(buffer, BitmapPixelFormat.Bgra8, w, h);
        var result = await _engine.RecognizeAsync(sb);

        var words = new List<OcrWord>();
        foreach (var line in result.Lines)
        foreach (var word in line.Words)
            words.Add(new OcrWord(word.Text, word.BoundingRect.X + word.BoundingRect.Width / 2,
                word.BoundingRect.Y + word.BoundingRect.Height / 2));
        return new ScreenReading(words, result.Text ?? "", preview);
    }

    private static (byte[] Bytes, int W, int H) Capture(ScreenRegion r, Preprocess mode)
    {
        using var shot = new DBitmap(r.Width, r.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = DGraphics.FromImage(shot))
            g.CopyFromScreen(r.X, r.Y, 0, 0, new System.Drawing.Size(r.Width, r.Height));

        // Мелкие цифры OCR читает плохо: увеличиваем так, чтобы высота была ~80–120 px.
        double scale = Math.Clamp(100.0 / r.Height, 1, 4);
        int max = (int)OcrEngine.MaxImageDimension;
        scale = Math.Min(scale, Math.Min((double)max / r.Width, (double)max / r.Height));
        int w = Math.Max(1, (int)(r.Width * scale)), h = Math.Max(1, (int)(r.Height * scale));

        using var big = new DBitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = DGraphics.FromImage(big))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(shot, 0, 0, w, h);
        }

        var data = big.LockBits(new System.Drawing.Rectangle(0, 0, w, h),
            System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var bytes = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            Marshal.Copy(data.Scan0 + y * data.Stride, bytes, y * w * 4, w * 4);
        big.UnlockBits(data);

        if (mode != Preprocess.None) Filter(bytes, mode);
        return (bytes, w, h);
    }

    private static void Filter(byte[] px, Preprocess mode)
    {
        for (int i = 0; i < px.Length; i += 4)
        {
            byte b = px[i], g = px[i + 1], r = px[i + 2];
            int lum = (r * 299 + g * 587 + b * 114) / 1000;
            byte v;
            if (mode == Preprocess.BrightText)
            {
                // Белые цифры на цветной фишке → чёрный текст на белом фоне.
                int sat = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
                v = lum > 165 && sat < 70 ? (byte)0 : (byte)255;
            }
            else v = (byte)lum;
            px[i] = px[i + 1] = px[i + 2] = v;
            px[i + 3] = 255;
        }
    }
}
