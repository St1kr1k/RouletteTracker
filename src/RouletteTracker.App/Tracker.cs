using System.IO;
using System.Windows.Threading;
using RouletteTracker.Core;

namespace RouletteTracker.App;

/// <summary>Цикл: снимок области → OCR → детектор → сессия → запись в файл.</summary>
public sealed class Tracker
{
    private readonly AppSettings _settings;
    private readonly SpinStore _store;
    private readonly DispatcherTimer _timer = new();
    private ScreenReader? _reader;
    private ResultDetector _result = new();
    private HistoryDetector _history = new();
    private SessionTracker _sessions;
    private bool _busy;

    public List<Spin> Spins { get; }
    public bool Running => _timer.IsEnabled;

    public event Action<Spin>? SpinsChanged;
    public event Action<ScreenReading>? Read;
    public event Action<string>? Status;

    public Tracker(AppSettings settings)
    {
        _settings = settings;
        _store = new SpinStore(AppSettings.SpinsPath);
        Backup();
        Spins = _store.Load();
        _sessions = NewSessionTracker();
        _timer.Tick += async (_, _) => await TickAsync();
    }

    /// <summary>При каждом запуске — копия всех прокрутов в папку backups (хранятся 15 последних).</summary>
    private static void Backup()
    {
        try
        {
            if (!File.Exists(AppSettings.SpinsPath) || new FileInfo(AppSettings.SpinsPath).Length == 0) return;
            var dir = Path.Combine(AppSettings.DataDir, "backups");
            Directory.CreateDirectory(dir);
            File.Copy(AppSettings.SpinsPath, Path.Combine(dir, $"spins-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.jsonl"), overwrite: true);
            foreach (var old in new DirectoryInfo(dir).GetFiles("spins-*.jsonl").OrderByDescending(f => f.Name).Skip(15))
                old.Delete();
        }
        catch (IOException) { /* копия не критична — основной файл на месте */ }
    }

    public long CurrentSession => _sessions.CurrentSession;
    public bool SessionOpen => _sessions.IsSessionOpen;

    private SessionTracker NewSessionTracker() => new(
        new SessionOptions { MaxGap = TimeSpan.FromMinutes(_settings.MaxGapMinutes) },
        Spins.Count == 0 ? 0 : Spins.Max(s => s.Session));

    public void Start()
    {
        if (_settings.Region is null) { Status?.Invoke("Сначала выберите область на экране."); return; }
        try { _reader ??= new ScreenReader(); }
        catch (Exception e) { Status?.Invoke(e.Message); return; }
        ResetDetectors();
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_settings.IntervalMs, 150, 3000));
        _timer.Start();
        Status?.Invoke("Отслеживание идёт.");
    }

    public void Stop()
    {
        _timer.Stop();
        _sessions.BreakSession(); // пока не смотрели — могли пропустить прокруты
        Status?.Invoke("Остановлено. Следующий прокрут начнёт новую сессию.");
    }

    /// <summary>Настройки поменялись — начинаем чтение заново (и новую сессию, чтобы не склеить чужое).</summary>
    public void ApplySettings()
    {
        _sessions = NewSessionTracker();
        ResetDetectors();
        if (Running) _timer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_settings.IntervalMs, 150, 3000));
    }

    private void ResetDetectors()
    {
        _result = new ResultDetector();
        _history = new HistoryDetector();
    }

    public void NewSession()
    {
        _sessions.BreakSession();
        ResetDetectors();
        Status?.Invoke("Новая сессия: следующий прокрут не будет связан с предыдущим.");
    }

    public void AddManual(int number) => Add(number, SpinSource.Manual, knownConsecutive: true);

    public void FixLast(int number)
    {
        if (Spins.Count == 0) return;
        Spins[^1] = Spins[^1] with { Number = number, Source = SpinSource.Manual };
        _store.Rewrite(Spins);
        SpinsChanged?.Invoke(Spins[^1]);
    }

    public void RemoveLast()
    {
        if (Spins.Count == 0) return;
        var removed = Spins[^1];
        Spins.RemoveAt(Spins.Count - 1);
        _store.Rewrite(Spins);
        _sessions.MarkUncertain(); // неизвестно, что было между оставшимся и следующим
        SpinsChanged?.Invoke(removed);
    }

    private void Add(int number, SpinSource source, bool knownConsecutive)
    {
        var now = DateTimeOffset.Now;
        var (session, linked) = _sessions.Place(now, knownConsecutive);
        var spin = new Spin(now, number, session, linked, source);
        Spins.Add(spin);
        _store.Append(spin);
        SpinsChanged?.Invoke(spin);
    }

    private async Task TickAsync()
    {
        if (_busy || _reader is null || _settings.Region is null) return;
        _busy = true;
        try
        {
            var region = _settings.Region;
            var mode = _settings.Preprocess;
            var reading = await Task.Run(() => _reader.ReadAsync(region, mode));
            Read?.Invoke(reading);
            Process(reading);
        }
        catch (Exception e)
        {
            Status?.Invoke("Ошибка чтения экрана: " + e.Message);
        }
        finally { _busy = false; }
    }

    private void Process(ScreenReading reading)
    {
        var wheel = _settings.Wheel;
        if (_settings.Mode == DetectMode.Result)
        {
            int? n = NumberParser.ParseSingle(reading.Words.Select(w => w.Text), wheel);
            if (_result.Feed(n, DateTimeOffset.Now) is int got)
                Add(got, SpinSource.Auto, knownConsecutive: false);
            return;
        }

        var ordered = (_settings.HistoryVertical
                ? reading.Words.OrderBy(w => w.Y)
                : reading.Words.OrderBy(w => w.X))
            .SelectMany(w => NumberParser.ParseWord(w.Text, wheel))
            .ToList();
        if (!_settings.HistoryNewestFirst) ordered.Reverse();

        var upd = _history.Feed(ordered.Count == 0 ? null : ordered);
        if (upd is null) return;
        if (upd.Discontinuity)
        {
            _sessions.BreakSession();
            Status?.Invoke("Полоска истории сменилась целиком — начата новая сессия.");
            return;
        }
        foreach (var n in upd.NewSpins) Add(n, SpinSource.History, knownConsecutive: true);
    }
}
