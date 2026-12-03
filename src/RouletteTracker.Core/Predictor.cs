namespace RouletteTracker.Core;

public sealed record Prediction(int Number, double Probability, string Reason);

/// <summary>Насколько прогноз модели попадал раньше (проверено только на прошлых данных).</summary>
public sealed record PredictorBacktest(int Bets, int Hits, double ExpectedRate, double PValue)
{
    public double HitRate => Bets == 0 ? 0 : (double)Hits / Bets;
}

/// <summary>
/// Модель «что выпадет следующим»: учитывает два последних числа, последнее число и общую частоту.
/// Чем меньше данных о паре, тем сильнее прогноз опирается на более общий уровень (сглаживание),
/// поэтому один случайный повтор не перевешивает всё. Самые вероятные числа показываются всегда,
/// даже если перевес маленький.
/// </summary>
public sealed class Predictor
{
    private const double Alpha1 = 5;  // «вес» общей частоты против статистики после последнего числа
    private const double Alpha2 = 3;  // «вес» уровня 1 против статистики после двух последних чисел

    private readonly int _k;
    private readonly int[] _count;
    private readonly int[,] _t1;
    private readonly int[] _n1;
    private readonly Dictionary<(int, int), int[]> _t2 = [];
    private readonly Dictionary<(int, int), int> _n2 = [];
    private int _total;

    public int Pockets => _k;

    public Predictor(int pockets)
    {
        _k = pockets;
        _count = new int[pockets];
        _t1 = new int[pockets, pockets];
        _n1 = new int[pockets];
    }

    /// <summary>Строит модель по всем прокрутам; цепочки — только внутри сессии без пропусков.</summary>
    public static Predictor Build(IReadOnlyList<Spin> spins, WheelType wheel)
    {
        var p = new Predictor(Wheel.PocketCount(wheel));
        foreach (var (prev2, prev, cur) in Chain(spins, wheel)) p.Learn(prev2, prev, cur);
        return p;
    }

    /// <summary>Каждый прокрут с одним-двумя предыдущими из той же непрерывной цепочки.</summary>
    public static IEnumerable<(int? Prev2, int? Prev, int Cur)> Chain(IReadOnlyList<Spin> spins, WheelType wheel)
    {
        int? a = null, b = null;
        Spin? last = null;
        foreach (var s in spins)
        {
            if (!Wheel.IsValid(s.Number, wheel)) { a = b = null; last = null; continue; }
            bool linked = last is not null && s.Linked && s.Session == last.Session;
            if (!linked) a = b = null;
            yield return (a, b, s.Number);
            a = b;
            b = s.Number;
            last = s;
        }
    }

    public void Learn(int? prev2, int? prev, int cur)
    {
        _count[cur]++;
        _total++;
        if (prev is not int x) return;
        _t1[x, cur]++;
        _n1[x]++;
        if (prev2 is not int w) return;
        var key = (w, x);
        if (!_t2.TryGetValue(key, out var row)) _t2[key] = row = new int[_k];
        row[cur]++;
        _n2[key] = _n2.GetValueOrDefault(key) + 1;
    }

    public double[] Probabilities(int? prev2, int? prev)
    {
        var p = new double[_k];
        for (int y = 0; y < _k; y++) p[y] = (_count[y] + 1.0) / (_total + _k);
        if (prev is not int x) return p;

        for (int y = 0; y < _k; y++) p[y] = (_t1[x, y] + Alpha1 * p[y]) / (_n1[x] + Alpha1);
        if (prev2 is not int w || !_t2.TryGetValue((w, x), out var row)) return p;

        int n2 = _n2[(w, x)];
        for (int y = 0; y < _k; y++) p[y] = (row[y] + Alpha2 * p[y]) / (n2 + Alpha2);
        return p;
    }

    public IReadOnlyList<Prediction> Predict(int? prev2, int? prev, int top = 3)
    {
        var p = Probabilities(prev2, prev);
        return Enumerable.Range(0, _k)
            .OrderByDescending(y => p[y]).ThenByDescending(y => _count[y]).ThenBy(y => y)
            .Take(top)
            .Select(y => new Prediction(y, p[y], Reason(prev2, prev, y)))
            .ToList();
    }

    private string Reason(int? prev2, int? prev, int y)
    {
        string L(int n) => Wheel.Label(n);
        if (prev2 is int w && prev is int x && _t2.TryGetValue((w, x), out var row) && row[y] > 0)
            return $"после {L(w)}, {L(x)} было {L(y)}: {row[y]} из {_n2[(w, x)]}";
        if (prev is int x1 && _t1[x1, y] > 0)
            return $"после {L(x1)} было {L(y)}: {_t1[x1, y]} из {_n1[x1]}";
        return _total == 0 ? "данных ещё нет" : $"всего выпадало {_count[y]} из {_total}";
    }

    /// <summary>
    /// Честная проверка: идём по истории, перед каждым прокрутом прогнозируем топ-N
    /// по модели, обученной только на том, что было раньше.
    /// </summary>
    public static PredictorBacktest Backtest(IReadOnlyList<Spin> spins, WheelType wheel, int top = 3, int warmup = 50)
    {
        int k = Wheel.PocketCount(wheel);
        var model = new Predictor(k);
        int seen = 0, bets = 0, hits = 0;
        foreach (var (a, b, cur) in Chain(spins, wheel))
        {
            if (seen >= warmup && b is not null)
            {
                bets++;
                if (model.Predict(a, b, top).Any(p => p.Number == cur)) hits++;
            }
            model.Learn(a, b, cur);
            seen++;
        }
        double rate = (double)top / k;
        return new PredictorBacktest(bets, hits, rate, StatMath.BinomialUpperTail(hits, bets, rate));
    }

    /// <summary>Уровень 0..3 для индикатора силы намёка.</summary>
    public static int StrengthLevel(Prediction best, int pockets)
    {
        double ratio = best.Probability * pockets;
        return ratio >= 2.0 ? 3 : ratio >= 1.4 ? 2 : ratio >= 1.1 ? 1 : 0;
    }

    /// <summary>Словами: насколько лучшее число вероятнее обычного.</summary>
    public static string Strength(Prediction best, int pockets)
    {
        double ratio = best.Probability * pockets;
        return ratio switch
        {
            >= 2.0 => "сильный намёк",
            >= 1.4 => "заметный намёк",
            >= 1.1 => "слабый намёк",
            _ => "почти равные шансы",
        };
    }
}
