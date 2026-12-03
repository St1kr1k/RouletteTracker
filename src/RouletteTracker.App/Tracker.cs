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

    public event Action? SpinsChanged;
    public event Action<ScreenReading>? Read;
    public event Action<string>? Status;

    public Tracker(AppSettings settings)
    {
        _settings = settings;
        _store = new SpinStore(AppSettings.SpinsPath);
        Backup();
        Spins = _store.Load();
        _sessions = NewSessionTracker();
        ResumeIfRecent();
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

    /// <summary>Перезапуск программы за тем же столом: если прошлое число было недавно — сессия продолжается.</summary>
    private void ResumeIfRecent()
    {
        if (Spins.Count == 0) return;
        var last = Spins[^1];
        if (DateTimeOffset.Now - last.Time > TimeSpan.FromMinutes(_settings.MaxGapMinutes)) return;
        _sessions.Continue(last.Session, last.Time, SessionIntervals(last.Session));
    }

    private IEnumerable<double> SessionIntervals(long session)
    {
        var list = Spins.Where(s => s.Session == session).ToList();
        for (int i = 1; i < list.Count; i++)
            if (list[i].Linked && list[i].Source == SpinSource.Auto)
                yield return (list[i].Time - list[i - 1].Time).TotalSeconds;
    }

    /// <summary>
    /// «Это та же сессия»: склеить последнюю сессию с предыдущей
    /// (например, после перезапуска программы, когда вы не вставали из-за стола).
    /// </summary>
    public bool MergeWithPrevious()
    {
        if (Spins.Count == 0) return false;
        long cur = Spins[^1].Session;
        int first = Spins.FindIndex(s => s.Session == cur);
        if (first <= 0) return false;
        long prev = Spins[first - 1].Session;
        for (int i = first; i < Spins.Count; i++) Spins[i] = Spins[i] with { Session = prev };
        Spins[first] = Spins[first] with { Linked = true };
        _store.Rewrite(Spins);
        _sessions.Continue(prev, Spins[^1].Time, SessionIntervals(prev));
        Status?.Invoke($"Сессии склеены: теперь это одна сессия №{prev}.");
        SpinsChanged?.Invoke();
        return true;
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
        // Пока не смотрели, могли пропустить прокруты: следующий не свяжем с предыдущим
        // (если только список истории на экране не покажет, что пропусков не было).
        _sessions.MarkUncertain();
        Status?.Invoke("Остановлено. Сессия продолжится; новую начинает «Встал из-за стола» или пауза.");
    }

    /// <summary>Настройки поменялись — начинаем чтение заново.</summary>
    public void ApplySettings()
    {
        _sessions = NewSessionTracker();
        ResumeIfRecent(); // смена настроек за столом не рвёт сессию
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

    /// <summary>Стереть все записи (копия остаётся в backups) и начать с нуля.</summary>
    public void ResetAll()
    {
        try
        {
            if (File.Exists(AppSettings.SpinsPath))
            {
                var dir = Path.Combine(AppSettings.DataDir, "backups");
                Directory.CreateDirectory(dir);
                File.Copy(AppSettings.SpinsPath, Path.Combine(dir, $"before-reset-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.jsonl"), overwrite: true);
            }
        }
        catch (IOException) { }
        Spins.Clear();
        _store.Rewrite(Spins);
        _sessions = NewSessionTracker();
        ResetDetectors();
        Status?.Invoke("Все записи стёрты. Копия старых — в папке backups.");
        SpinsChanged?.Invoke();
    }

    public void AddManual(int number) => Add(number, SpinSource.Manual, knownConsecutive: true);

    public void FixLast(int number)
    {
        if (Spins.Count == 0) return;
        Spins[^1] = Spins[^1] with { Number = number, Source = SpinSource.Manual };
        _store.Rewrite(Spins);
        SpinsChanged?.Invoke();
    }

    public void RemoveLast()
    {
        if (Spins.Count == 0) return;
        var removed = Spins[^1];
        Spins.RemoveAt(Spins.Count - 1);
        _store.Rewrite(Spins);
        _sessions.MarkUncertain(); // неизвестно, что было между оставшимся и следующим
        SpinsChanged?.Invoke();
    }

    private void Add(int number, SpinSource source, bool knownConsecutive)
    {
        var now = DateTimeOffset.Now;
        var (session, linked) = _sessions.Place(now, knownConsecutive);
        var spin = new Spin(now, number, session, linked, source);
        Spins.Add(spin);
        _store.Append(spin);
        if (source != SpinSource.Manual) Status?.Invoke($"Записано: {Wheel.Label(number)} ({now:HH:mm:ss})");
        SpinsChanged?.Invoke();
    }

    private async Task TickAsync()
    {
        if (_busy || _reader is null || _settings.Region is null) return;
        _busy = true;
        try
        {
            var region = _settings.Region;
            var mode = _settings.Preprocess;
            var detect = _settings.Mode;
            var wheel = _settings.Wheel;
            var reading = await Task.Run(() => _reader.ReadAsync(region, mode, detect, wheel));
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

        // Плашки уже прочитаны сверху вниз (или слева направо) с проверкой цвета.
        List<int>? ordered = reading.History?.ToList();
        if (ordered is not null && !_settings.HistoryNewestFirst) ordered.Reverse();

        var upd = _history.Feed(ordered);
        if (upd is null) return;
        if (upd.Initial)
        {
            ImportVisible(upd.NewSpins);
            return;
        }
        foreach (var n in upd.NewSpins) Add(n, SpinSource.History, knownConsecutive: true);
    }

    /// <summary>
    /// Числа, которые уже были в списке на экране: записываем те, которых ещё нет.
    /// Если список продолжает уже записанное — продолжаем, иначе это новая сессия.
    /// </summary>
    private void ImportVisible(IReadOnlyList<int> visible)
    {
        var recorded = Spins.TakeLast(60).Select(s => s.Number).ToList();
        int? start = HistoryAligner.NewStart(recorded, visible);
        if (start is null) _sessions.BreakSession();
        else _sessions.ClearUncertain(); // список продолжает записанное — пропусков не было
        int from = start ?? 0;
        for (int i = from; i < visible.Count; i++) Add(visible[i], SpinSource.History, knownConsecutive: true);
        int added = visible.Count - from;
        Status?.Invoke(added == 0
            ? "Список на экране уже записан — ждём новые прокруты."
            : $"Подхвачено из списка на экране: {added} чисел.");
    }
}
