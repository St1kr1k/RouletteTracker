using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RouletteTracker.Core;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;
using DBitmap = System.Drawing.Bitmap;
using DGraphics = System.Drawing.Graphics;

namespace RouletteTracker.App;

public sealed record OcrWord(string Text, double X, double Y);

/// <summary>Результат одного кадра.</summary>
/// <param name="History">Режим истории: числа сверху вниз; null — кадр не прочитан надёжно.</param>
/// <param name="Raw">Что было на экране (для сохранения при отладке).</param>
public sealed record ScreenReading(
    IReadOnlyList<OcrWord> Words, IReadOnlyList<int>? History, string RawText, BitmapSource Preview, BitmapSource Raw);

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

    public async Task<ScreenReading> ReadAsync(ScreenRegion r, Preprocess mode, DetectMode detect, WheelType wheel)
    {
        var raw = CaptureRaw(r);
        var rawSource = ToSource(raw.Bytes, raw.W, raw.H);
        return detect == DetectMode.History
            ? await ReadHistoryAsync(raw.Bytes, raw.W, raw.H, wheel, rawSource)
            : await ReadWholeAsync(raw.Bytes, raw.W, raw.H, mode, rawSource);
    }

    // ---------- режим «список истории»: каждая плашка отдельно ----------

    private async Task<ScreenReading> ReadHistoryAsync(byte[] px, int w, int h, WheelType wheel, BitmapSource rawSource)
    {
        var plates = PlateReader.Find(px, w, h);
        var numbers = new List<int>();
        var parts = new List<string>();
        var ok = new List<bool>();
        bool broken = false;

        for (int i = 0; i < plates.Count; i++)
        {
            var p = plates[i];
            int? n = await ReadPlateAsync(px, w, h, p, wheel);
            bool good = n is int v && PlateReader.Matches(v, p.Color);
            ok.Add(good);
            string color = p.Color switch { PocketColor.Red => "к", PocketColor.Green => "з", _ => "ч" };
            if (good)
            {
                numbers.Add(n!.Value);
                parts.Add(Wheel.Label(n.Value) + color);
            }
            else
            {
                parts.Add(n is int bad ? $"{Wheel.Label(bad)}?{color}" : "?" + color);
                // Нижняя (самая старая) плашка часто перекрыта иконками — её можно потерять,
                // а ошибка в середине списка ломает весь кадр.
                if (i < plates.Count - 1) broken = true;
            }
        }

        string text = plates.Count == 0
            ? "Плашки с числами не найдены — обведите колонку с цифрами списка истории."
            : $"Плашек {plates.Count}: " + string.Join(" ", parts) + (broken ? "  (кадр пропущен)" : "");
        var preview = DrawBoxes(px, w, h, plates, ok);
        IReadOnlyList<int>? history = broken || numbers.Count == 0 ? null : numbers;
        return new ScreenReading([], history, text, preview, rawSource);
    }

    /// <summary>Вырезаем плашку, увеличиваем цифры до ~48 px, делаем чёрный текст на белом с полями и читаем.</summary>
    private async Task<int?> ReadPlateAsync(byte[] px, int w, int h, PlateBox p, WheelType wheel)
    {
        int pad = Math.Max(2, p.Height / 3);
        int x0 = Math.Max(0, p.Left - pad), x1 = Math.Min(w - 1, p.Right + pad);
        int y0 = Math.Max(0, p.Top - pad), y1 = Math.Min(h - 1, p.Bottom + pad);
        int cw = x1 - x0 + 1, ch = y1 - y0 + 1;

        var mask = new float[cw * ch];
        for (int y = 0; y < ch; y++)
        for (int x = 0; x < cw; x++)
        {
            int i = ((y0 + y) * w + x0 + x) * 4;
            mask[y * cw + x] = PlateReader.IsTextPixel(px[i + 2], px[i + 1], px[i]) ? 1 : 0;
        }

        double s = Math.Clamp(48.0 / p.Height, 2, 8);
        const int margin = 24;
        int ow = (int)(cw * s) + 2 * margin, oh = (int)(ch * s) + 2 * margin;
        var outPx = new byte[ow * oh * 4];
        for (int y = 0; y < oh; y++)
        for (int x = 0; x < ow; x++)
        {
            double sx = (x - margin) / s - 0.5, sy = (y - margin) / s - 0.5;
            float v = Bilinear(mask, cw, ch, sx, sy);
            byte c = v > 0.5f ? (byte)0 : (byte)255;
            int o = (y * ow + x) * 4;
            outPx[o] = outPx[o + 1] = outPx[o + 2] = c;
            outPx[o + 3] = 255;
        }

        var words = await RecognizeAsync(outPx, ow, oh);
        var texts = words.Select(t => t.Text).ToList();
        int? n = NumberParser.ParseSingle(texts, wheel);
        if (n is null && texts.Count > 1)
            n = NumberParser.ParseSingle([string.Concat(texts)], wheel); // «1 8» → 18
        return n;
    }

    private static float Bilinear(float[] m, int w, int h, double x, double y)
    {
        if (x < -0.5 || y < -0.5 || x > w - 0.5 || y > h - 0.5) return 0;
        int xi = (int)Math.Floor(x), yi = (int)Math.Floor(y);
        double fx = x - xi, fy = y - yi;
        float At(int xx, int yy) => xx < 0 || yy < 0 || xx >= w || yy >= h ? 0 : m[yy * w + xx];
        return (float)(At(xi, yi) * (1 - fx) * (1 - fy) + At(xi + 1, yi) * fx * (1 - fy)
                       + At(xi, yi + 1) * (1 - fx) * fy + At(xi + 1, yi + 1) * fx * fy);
    }

    private static BitmapSource DrawBoxes(byte[] px, int w, int h, List<PlateBox> plates, List<bool> ok)
    {
        var copy = (byte[])px.Clone();
        for (int k = 0; k < plates.Count; k++)
        {
            var p = plates[k];
            (byte b, byte g, byte r) col = ok[k] ? ((byte)80, (byte)220, (byte)80) : ((byte)60, (byte)60, (byte)255);
            int x0 = Math.Max(0, p.Left - 2), x1 = Math.Min(w - 1, p.Right + 2);
            int y0 = Math.Max(0, p.Top - 2), y1 = Math.Min(h - 1, p.Bottom + 2);
            for (int x = x0; x <= x1; x++) { Put(copy, w, x, y0, col); Put(copy, w, x, y1, col); }
            for (int y = y0; y <= y1; y++) { Put(copy, w, x0, y, col); Put(copy, w, x1, y, col); }
        }
        return ToSource(copy, w, h);
    }

    private static void Put(byte[] px, int w, int x, int y, (byte b, byte g, byte r) c)
    {
        int i = (y * w + x) * 4;
        px[i] = c.b; px[i + 1] = c.g; px[i + 2] = c.r; px[i + 3] = 255;
    }

    // ---------- режим «выпавшее число»: вся область целиком ----------

    private async Task<ScreenReading> ReadWholeAsync(byte[] raw, int rw, int rh, Preprocess mode, BitmapSource rawSource)
    {
        var (bytes, w, h) = Scale(raw, rw, rh, 3);
        if (mode != Preprocess.None) Filter(bytes, mode);
        var words = await RecognizeAsync(bytes, w, h);
        string text = string.Join(" ", words.Select(x => x.Text));
        return new ScreenReading(words, null, text, ToSource(bytes, w, h), rawSource);
    }

    private async Task<List<OcrWord>> RecognizeAsync(byte[] bgra, int w, int h)
    {
        var buffer = CryptographicBuffer.CreateFromByteArray(bgra);
        using var sb = SoftwareBitmap.CreateCopyFromBuffer(buffer, BitmapPixelFormat.Bgra8, w, h);
        var result = await _engine.RecognizeAsync(sb);
        var words = new List<OcrWord>();
        foreach (var line in result.Lines)
        foreach (var word in line.Words)
            words.Add(new OcrWord(word.Text, word.BoundingRect.X + word.BoundingRect.Width / 2,
                word.BoundingRect.Y + word.BoundingRect.Height / 2));
        return words;
    }

    // ---------- захват и картинки ----------

    private static (byte[] Bytes, int W, int H) CaptureRaw(ScreenRegion r)
    {
        using var shot = new DBitmap(r.Width, r.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = DGraphics.FromImage(shot))
            g.CopyFromScreen(r.X, r.Y, 0, 0, new System.Drawing.Size(r.Width, r.Height));
        return (ToBytes(shot), r.Width, r.Height);
    }

    private static (byte[] Bytes, int W, int H) Scale(byte[] src, int w, int h, double scale)
    {
        int max = (int)OcrEngine.MaxImageDimension;
        scale = Math.Max(1, Math.Min(scale, Math.Min((double)max / w, (double)max / h)));
        int nw = Math.Max(1, (int)(w * scale)), nh = Math.Max(1, (int)(h * scale));
        using var srcBmp = FromBytes(src, w, h);
        using var big = new DBitmap(nw, nh, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = DGraphics.FromImage(big))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(srcBmp, 0, 0, nw, nh);
        }
        return (ToBytes(big), nw, nh);
    }

    private static byte[] ToBytes(DBitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h),
            System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var bytes = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            Marshal.Copy(data.Scan0 + y * data.Stride, bytes, y * w * 4, w * 4);
        bmp.UnlockBits(data);
        for (int i = 3; i < bytes.Length; i += 4) bytes[i] = 255;
        return bytes;
    }

    private static DBitmap FromBytes(byte[] bytes, int w, int h)
    {
        var bmp = new DBitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h),
            System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        for (int y = 0; y < h; y++)
            Marshal.Copy(bytes, y * w * 4, data.Scan0 + y * data.Stride, w * 4);
        bmp.UnlockBits(data);
        return bmp;
    }

    private static BitmapSource ToSource(byte[] bytes, int w, int h)
    {
        var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bytes, w * 4);
        src.Freeze();
        return src;
    }

    private static void Filter(byte[] px, Preprocess mode)
    {
        for (int i = 0; i < px.Length; i += 4)
        {
            byte b = px[i], g = px[i + 1], r = px[i + 2];
            byte v = mode == Preprocess.BrightText
                ? (PlateReader.IsTextPixel(r, g, b) ? (byte)0 : (byte)255)
                : (byte)((r * 299 + g * 587 + b * 114) / 1000);
            px[i] = px[i + 1] = px[i + 2] = v;
            px[i + 3] = 255;
        }
    }
}
