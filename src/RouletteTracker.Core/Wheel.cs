namespace RouletteTracker.Core;

/// <summary>Европейское колесо: 0..36 (37 ячеек). Американское: ещё «00» (38 ячеек).</summary>
public enum WheelType { European, American }

public enum PocketColor { Green, Red, Black }

public static class Wheel
{
    /// <summary>Внутренний код ячейки «00».</summary>
    public const int DoubleZero = 37;

    private static readonly HashSet<int> Reds =
        [1, 3, 5, 7, 9, 12, 14, 16, 18, 19, 21, 23, 25, 27, 30, 32, 34, 36];

    public static int PocketCount(WheelType type) => type == WheelType.American ? 38 : 37;

    public static IEnumerable<int> Pockets(WheelType type) => Enumerable.Range(0, PocketCount(type));

    public static bool IsValid(int n, WheelType type) => n >= 0 && n < PocketCount(type);

    public static PocketColor ColorOf(int n) =>
        n is 0 or DoubleZero ? PocketColor.Green : Reds.Contains(n) ? PocketColor.Red : PocketColor.Black;

    public static string Label(int n) => n == DoubleZero ? "00" : n.ToString();

    public static string ColorName(PocketColor c) => c switch
    {
        PocketColor.Red => "красное",
        PocketColor.Black => "чёрное",
        _ => "зеро",
    };

    /// <summary>Дюжина 1..3 (1–12, 13–24, 25–36); 0 для зеро.</summary>
    public static int Dozen(int n) => n is 0 or DoubleZero ? 0 : (n - 1) / 12 + 1;

    public static bool TryParse(string? text, WheelType type, out int n)
    {
        n = -1;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        if (text == "00")
        {
            if (type != WheelType.American) return false;
            n = DoubleZero;
            return true;
        }
        if (text.Length > 2 || !int.TryParse(text, out var v) || v < 0 || v > 36) return false;
        if (text.Length == 2 && text[0] == '0') return false; // «07» — скорее ошибка OCR
        n = v;
        return true;
    }
}
