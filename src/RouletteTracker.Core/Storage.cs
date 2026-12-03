using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RouletteTracker.Core;

/// <summary>Прокруты в файле JSON Lines: одна строка — один прокрут. Дописывается, не переписывается.</summary>
public sealed class SpinStore(string path)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public string Path { get; } = path;

    public List<Spin> Load()
    {
        var list = new List<Spin>();
        if (!File.Exists(Path)) return list;
        foreach (var line in File.ReadLines(Path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var s = JsonSerializer.Deserialize<Spin>(line, Json);
                if (s is not null) list.Add(s);
            }
            catch (JsonException) { /* битая строка (например, обрыв записи) — пропускаем */ }
        }
        return list;
    }

    public void Append(Spin spin)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        File.AppendAllText(Path, JsonSerializer.Serialize(spin, Json) + "\n", Encoding.UTF8);
    }

    public void Rewrite(IEnumerable<Spin> spins)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var tmp = Path + ".tmp";
        File.WriteAllLines(tmp, spins.Select(s => JsonSerializer.Serialize(s, Json)), Encoding.UTF8);
        File.Move(tmp, Path, overwrite: true);
    }

    public static void ExportCsv(IEnumerable<Spin> spins, string path)
    {
        var sb = new StringBuilder("time;number;color;session;linked;source\n");
        foreach (var s in spins)
            sb.Append($"{s.Time:yyyy-MM-dd HH:mm:ss};{Wheel.Label(s.Number)};{Wheel.ColorName(Wheel.ColorOf(s.Number))};" +
                      $"{s.Session};{(s.Linked ? 1 : 0)};{s.Source}\n");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
    }
}

public static class JsonFile
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        // «Не задано» хранится как NaN (например, позиция окошка до первого перетаскивания).
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter() },
    };

    public static T LoadOrDefault<T>(string path) where T : new()
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? new T();
        }
        catch (JsonException) { }
        return new T();
    }

    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(value, Options));
    }
}
