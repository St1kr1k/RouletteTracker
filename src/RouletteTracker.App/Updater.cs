using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace RouletteTracker.App;

public sealed record UpdateInfo(Version Version, string Tag, string DownloadUrl);

/// <summary>
/// Обновление в один клик: смотрит последний релиз на GitHub, скачивает новый RouletteTracker.exe,
/// подменяет текущий файл (запущенный exe в Windows можно переименовать) и перезапускает программу.
/// Данные лежат в %APPDATA% и при обновлении не трогаются.
/// </summary>
public static class Updater
{
    private const string LatestUrl = "https://api.github.com/repos/St1kr1k/RouletteTracker/releases/latest";
    private const string AssetName = "RouletteTracker.exe";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("RouletteTracker-Updater");
        return c;
    }

    public static Version Current =>
        Assembly.GetEntryAssembly()?.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 0, 0);

    public static string CurrentLabel => $"v{Current.Major}.{Current.Minor}.{Current.Build}";

    /// <summary>Старый файл после прошлого обновления.</summary>
    public static void CleanupOld()
    {
        try
        {
            var old = OldPath();
            if (old is not null && File.Exists(old)) File.Delete(old);
        }
        catch (Exception) { /* удалится в следующий раз */ }
    }

    /// <summary>null — обновлений нет или проверить не удалось (нет сети и т.п.).</summary>
    public static async Task<UpdateInfo?> CheckAsync()
    {
        try
        {
            using var resp = await Http.GetAsync(LatestUrl);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest)) return null;
            if (latest <= Current) return null;
            foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
                if (a.GetProperty("name").GetString() == AssetName)
                    return new UpdateInfo(latest, tag, a.GetProperty("browser_download_url").GetString()!);
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Скачивает новую версию, подменяет exe и запускает её. После успеха текущую программу нужно закрыть.</summary>
    public static async Task InstallAsync(UpdateInfo info, IProgress<double>? progress = null)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Не удалось определить путь к программе.");
        var dir = Path.GetDirectoryName(exe)!;
        var tmp = Path.Combine(dir, "RouletteTracker.new.exe");
        var old = OldPath()!;

        using (var resp = await Http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? 0;
            await using var src = await resp.Content.ReadAsStreamAsync();
            await using var dst = File.Create(tmp);
            var buf = new byte[81920];
            long done = 0;
            int n;
            while ((n = await src.ReadAsync(buf)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n));
                done += n;
                if (total > 0) progress?.Report((double)done / total);
            }
        }

        if (File.Exists(old)) File.Delete(old);
        File.Move(exe, old);          // запущенный файл переименовать можно
        try
        {
            File.Move(tmp, exe);
        }
        catch
        {
            File.Move(old, exe);      // откат, если что-то пошло не так
            throw;
        }
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
    }

    private static string? OldPath()
    {
        var exe = Environment.ProcessPath;
        return exe is null ? null : Path.Combine(Path.GetDirectoryName(exe)!, "RouletteTracker.old.exe");
    }
}
