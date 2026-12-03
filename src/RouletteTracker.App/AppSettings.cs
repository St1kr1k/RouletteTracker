using System.IO;
using RouletteTracker.Core;

namespace RouletteTracker.App;

public enum DetectMode { Result, History }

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
    public ScreenRegion? Region { get; set; }
    public DetectMode Mode { get; set; } = DetectMode.Result;
    public WheelType Wheel { get; set; } = WheelType.American; // на GTA 5 RP стол с 0 и 00
    public Preprocess Preprocess { get; set; } = Preprocess.Gray;
    public int IntervalMs { get; set; } = 400;
    public double MaxGapMinutes { get; set; } = 3;

    /// <summary>Полоска истории: true — числа идут сверху вниз, false — слева направо.</summary>
    public bool HistoryVertical { get; set; }

    /// <summary>Полоска истории: самое новое число слева (или сверху).</summary>
    public bool HistoryNewestFirst { get; set; } = true;

    public bool OverlayEnabled { get; set; } = true;
    public double OverlayLeft { get; set; } = double.NaN;
    public double OverlayTop { get; set; } = double.NaN;

    public static string DataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RouletteTracker");

    public static string SettingsPath => Path.Combine(DataDir, "settings.json");
    public static string SpinsPath => Path.Combine(DataDir, "spins.jsonl");
    public static string HypothesesPath => Path.Combine(DataDir, "hypotheses.json");

    public static AppSettings Load() => JsonFile.LoadOrDefault<AppSettings>(SettingsPath);
    public void Save() => JsonFile.Save(SettingsPath, this);
}
