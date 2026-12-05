namespace RouletteTracker.Core;

public sealed class SessionOptions
{
    /// <summary>Если между прокрутами прошло больше — это уже другая сессия (вы отходили от стола).</summary>
    public TimeSpan MaxGap { get; set; } = TimeSpan.FromMinutes(3);

    /// <summary>
    /// Если интервал больше обычного во столько раз — вероятно, один прокрут пропущен
    /// (не распознался), и пару «предыдущий → этот» в статистику не берём.
    /// </summary>
    public double MissedSpinFactor { get; set; } = 1.7;

    /// <summary>Сколько интервалов нужно, чтобы понять «обычный» темп стола.</summary>
    public int MinIntervalsForTypical { get; set; } = 3;
}

/// <summary>
/// Решает для каждого нового прокрута: та же ли это сессия и связан ли он с предыдущим.
/// Новая сессия начинается: при запуске программы, по кнопке «Встал из-за стола»,
/// после паузы длиннее <see cref="SessionOptions.MaxGap"/>, после сбоя распознавания.
/// </summary>
public sealed class SessionTracker(SessionOptions options, long lastSessionId)
{
    private readonly List<double> _intervals = [];
    private long _session = lastSessionId;
    private long _floor = lastSessionId;
    private DateTimeOffset? _last;
    private bool _forceBreak = true; // первый прокрут после запуска — всегда новая сессия
    private bool _uncertain;

    public long CurrentSession => _session;
    public DateTimeOffset? LastSpinTime => _last;
    public bool IsSessionOpen => !_forceBreak && _last is not null;

    /// <summary>
    /// Продолжить уже записанную сессию (перезапуск программы, не вставая из-за стола).
    /// <paramref name="intervals"/> — интервалы между прокрутами этой сессии, чтобы знать темп стола.
    /// </summary>
    public void Continue(long session, DateTimeOffset last, IEnumerable<double> intervals)
    {
        _session = session;
        _last = last;
        _intervals.Clear();
        _intervals.AddRange(intervals);
        _forceBreak = false;
        _uncertain = false;
    }

    /// <summary>Номера до этого заняты (например, импортированными сессиями) — новые сессии будут больше.</summary>
    public void ReserveUpTo(long sessionId) => _floor = Math.Max(_floor, sessionId);

    /// <summary>Снять пометку «могли пропустить» (список на экране подтвердил, что пропусков нет).</summary>
    public void ClearUncertain() => _uncertain = false;

    /// <summary>Встал из-за стола / остановил отслеживание.</summary>
    public void BreakSession() => _forceBreak = true;

    /// <summary>Следующий прокрут не связывать с предыдущим (что-то могли пропустить).</summary>
    public void MarkUncertain() => _uncertain = true;

    /// <param name="knownConsecutive">
    /// true — точно известно, что это следующий прокрут (из полоски истории или ручной ввод подряд),
    /// проверку темпа не делать.
    /// </param>
    public (long Session, bool Linked) Place(DateTimeOffset time, bool knownConsecutive = false)
    {
        bool newSession = _forceBreak || _last is null || time - _last.Value > options.MaxGap;
        bool linked;
        if (newSession)
        {
            _session = Math.Max(_session, _floor) + 1;
            _intervals.Clear();
            linked = false;
        }
        else if (_uncertain)
        {
            linked = false;
        }
        else if (knownConsecutive)
        {
            linked = true;
        }
        else
        {
            double interval = (time - _last!.Value).TotalSeconds;
            double? typical = Typical();
            linked = typical is null || interval <= typical.Value * options.MissedSpinFactor;
            if (linked) _intervals.Add(interval);
        }

        _forceBreak = false;
        _uncertain = false;
        _last = time;
        return (_session, linked);
    }

    private double? Typical()
    {
        if (_intervals.Count < options.MinIntervalsForTypical) return null;
        var sorted = _intervals.OrderBy(x => x).ToArray();
        return sorted[sorted.Length / 2];
    }
}
