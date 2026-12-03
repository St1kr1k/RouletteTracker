using System.IO;
using RouletteTracker.Core;

namespace RouletteTracker.App;

public enum DetectMode { Result, History }

/// <summary>За какой период показывать стол.</summary>
public enum TableScope { Session, SinceMark, All }

/// <summary>Как подготовить картинку перед OCR.</summary>
public enum Preprocess { None, Gray, BrightText }

public sealed class ScreenRegion
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public override string ToString() => $"{Width}×{Height} в точке ({X}, {Y})";
}

public sealed class AppSettings
{
    /// <summary>Версия умолчаний. Увеличивать при смене дефолтов, иначе у пользователя останутся старые.</summary>
    public const int CurrentVersion = 2;
    public int Version { get; set; }

    public ScreenRegion? Region { get; set; }
    public DetectMode Mode { get; set; } = DetectMode.History; // на GTA 5 RP справа внизу список последних чисел
    public WheelType Wheel { get; set; } = WheelType.American; // на GTA 5 RP стол с 0 и 00
    public Preprocess Preprocess { get; set; } = Preprocess.BrightText;
    public int IntervalMs { get; set; } = 400;
    public double MaxGapMinutes { get; set; } = 3;

    /// <summary>Полоска истории: true — числа идут сверху вниз, false — слева направо.</summary>
    public bool HistoryVertical { get; set; } = true;

    /// <summary>Полоска истории: самое новое число слева (или сверху).</summary>
    public bool HistoryNewestFirst { get; set; } = true;

    public TableScope TableScope { get; set; } = TableScope.Session;

    /// <summary>Момент «Обнулить стол»: в режиме «С обнуления» считаются только числа после него.</summary>
    public DateTimeOffset? TableMark { get; set; }

    public bool OverlayEnabled { get; set; } = true;
    public double OverlayLeft { get; set; } = double.NaN;
    public double OverlayTop { get; set; } = double.NaN;

    public static string DataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RouletteTracker");

    public static string SettingsPath => Path.Combine(DataDir, "settings.json");
    public static string SpinsPath => Path.Combine(DataDir, "spins.jsonl");
    public static string HypothesesPath => Path.Combine(DataDir, "hypotheses.json");

    /// <summary>Все настройки по умолчанию (под стол GTA 5 RP).</summary>
    public void ResetToDefaults()
    {
        Region = null;
        Wheel = WheelType.American;
        Mode = DetectMode.History;
        Preprocess = Preprocess.BrightText;
        HistoryVertical = true;
        HistoryNewestFirst = true;
        IntervalMs = 400;
        TableScope = TableScope.Session;
        TableMark = null;
        MaxGapMinutes = 3;
        OverlayEnabled = true;
        OverlayLeft = double.NaN;
        OverlayTop = double.NaN;
        Version = CurrentVersion;
    }

    public static AppSettings Load()
    {
        var s = JsonFile.LoadOrDefault<AppSettings>(SettingsPath);
        if (s.Version < 2)
        {
            // Умолчания под стол GTA 5 RP: колесо 0/00, вертикальный список истории (новое сверху).
            s.Wheel = WheelType.American;
            s.Mode = DetectMode.History;
            s.Preprocess = Preprocess.BrightText;
            s.HistoryVertical = true;
            s.HistoryNewestFirst = true;
        }
        s.Version = CurrentVersion;
        return s;
    }
    public void Save() => JsonFile.Save(SettingsPath, this);
}
