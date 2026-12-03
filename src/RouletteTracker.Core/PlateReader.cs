namespace RouletteTracker.Core;

/// <summary>Плашка из списка истории: где на картинке цифры и какого цвета фон.</summary>
public sealed record PlateBox(int Top, int Bottom, int Left, int Right, PocketColor? Color)
{
    public int Height => Bottom - Top + 1;
    public int Width => Right - Left + 1;
}

/// <summary>
/// Находит плашки списка истории (GTA 5 RP: белые цифры на красной/чёрной/зелёной плашке) на картинке BGRA.
/// Каждая плашка потом читается OCR отдельно, а цвет плашки проверяет прочитанное число.
/// </summary>
public static class PlateReader
{
    public static bool IsTextPixel(byte r, byte g, byte b)
    {
        int lum = (r * 299 + g * 587 + b * 114) / 1000;
        int sat = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
        return lum > 165 && sat < 70;
    }

    public static PocketColor? Classify(byte r, byte g, byte b)
    {
        if (r > 90 && r > 1.8 * g && r > 1.8 * b) return PocketColor.Red;
        if (g > r + 30 && g > b) return PocketColor.Green;
        if (Math.Max(r, Math.Max(g, b)) < 60) return PocketColor.Black;
        return null;
    }

    public static List<PlateBox> Find(byte[] bgra, int width, int height)
    {
        bool Text(int x, int y)
        {
            int i = (y * width + x) * 4;
            return IsTextPixel(bgra[i + 2], bgra[i + 1], bgra[i]);
        }

        // 1. Строки, где есть светлый текст → полосы.
        var rowHas = new bool[height];
        for (int y = 0; y < height; y++)
        {
            int n = 0;
            for (int x = 0; x < width && n < 2; x++) if (Text(x, y)) n++;
            rowHas[y] = n >= 2;
        }

        var bands = new List<(int Top, int Bottom)>();
        for (int y = 0; y < height;)
        {
            if (!rowHas[y]) { y++; continue; }
            int top = y;
            while (y < height && (rowHas[y] || (y + 1 < height && rowHas[y + 1] && y - top < 80))) y++;
            bands.Add((top, y - 1));
        }

        // 2. Для каждой полосы — рамка текста и цвет фона вокруг него.
        var plates = new List<PlateBox>();
        foreach (var (top, bottom) in bands)
        {
            int h = bottom - top + 1;
            if (h < 5 || h > 80) continue;
            int left = width, right = -1;
            for (int y = top; y <= bottom; y++)
            for (int x = 0; x < width; x++)
                if (Text(x, y)) { left = Math.Min(left, x); right = Math.Max(right, x); }
            if (right - left < 2) continue;

            int red = 0, black = 0, green = 0;
            for (int y = Math.Max(0, top - h / 2); y <= Math.Min(height - 1, bottom + h / 2); y++)
            for (int x = Math.Max(0, left - 3 * h); x <= Math.Min(width - 1, right + h / 2); x++)
            {
                int i = (y * width + x) * 4;
                byte b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
                if (IsTextPixel(r, g, b)) continue;
                switch (Classify(r, g, b))
                {
                    case PocketColor.Red: red++; break;
                    case PocketColor.Black: black++; break;
                    case PocketColor.Green: green++; break;
                }
            }
            int max = Math.Max(red, Math.Max(black, green));
            PocketColor? color = max < 20 ? null
                : max == red ? PocketColor.Red : max == green ? PocketColor.Green : PocketColor.Black;
            plates.Add(new PlateBox(top, bottom, left, right, color));
        }

        // 3. Отбрасываем то, что правее колонки цифр (иконки микрофона и т.п.) и без цвета плашки.
        if (plates.Count >= 3)
        {
            var rights = plates.Select(p => p.Right).OrderBy(x => x).ToArray();
            int median = rights[rights.Length / 2];
            plates = plates.Where(p => p.Left <= median).ToList();
        }
        return plates.Where(p => p.Color is not null).ToList();
    }

    /// <summary>Число подходит к цвету плашки (12 на чёрной плашке — ошибка чтения).</summary>
    public static bool Matches(int number, PocketColor? plate) => plate is null || Wheel.ColorOf(number) == plate;
}
