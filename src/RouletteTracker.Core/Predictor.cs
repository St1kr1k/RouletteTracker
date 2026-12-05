namespace RouletteTracker.Core;

public sealed record Prediction(int Number, double Probability, string Reason);

/// <summary>Насколько прогноз модели попадал раньше (проверено только на прошлых данных).</summary>
public sealed record PredictorBacktest(int Bets, int Hits, double ExpectedRate, double PValue)
{
    public double HitRate => Bets == 0 ? 0 : (double)Hits / Bets;
}

/// <summary>
/// Модель «что выпадет следующим» — ТОЛЬКО по парам: что выпадало после последнего числа
/// (и после двух последних, если такие тройки уже были). Общая частота чисел не учитывается
/// (по просьбе владельца: «просто часто выпадает» — это рандом).
/// Предлагаются только числа, которые реально шли после последнего; при равенстве — то, что было позже.
/// </summary>
public sealed class Predictor
{
    private const double Alpha1 = 5;  // сглаживание к равным шансам: одна случайная пара не даёт 100%
    private const double Alpha2 = 3;  // «вес» уровня 1 против статистики после двух последних чисел

    private readonly int _k;
    private readonly int[] _count;
    private readonly int[,] _t1;
    private readonly int[] _n1;
    private readonly int[,] _seen1; // когда пара встречалась последний раз (для равенства счётчиков)
    private int _clock;
    private readonly Dictionary<(int, int), int[]> _t2 = [];
    private readonly Dictionary<(int, int), int> _n2 = [];
    private int _total;

    public int Pockets => _k;

    /// <summary>Сколько раз уже было продолжение после числа.</summary>
    public int TransitionsFrom(int x) => _n1[x];

    public Predictor(int pockets)
    {
        _k = pockets;
        _count = new int[pockets];
        _t1 = new int[pockets, pockets];
        _n1 = new int[pockets];
        _seen1 = new int[pockets, pockets];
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
        // Своё состояние у каждой сессии: сессии могут идти вперемешку по времени (импорт).
        var state = new Dictionary<long, (int? A, int? B)>();
        foreach (var s in spins)
        {
            if (!Wheel.IsValid(s.Number, wheel)) { state.Remove(s.Session); continue; }
            var (a, b) = s.Linked && state.TryGetValue(s.Session, out var st) ? st : (null, null);
            yield return (a, b, s.Number);
            state[s.Session] = (b, s.Number);
        }
    }

    public void Learn(int? prev2, int? prev, int cur)
    {
        _count[cur]++;
        _total++;
        if (prev is not int x) return;
        _t1[x, cur]++;
        _n1[x]++;
        _seen1[x, cur] = ++_clock;
        if (prev2 is not int w) return;
        var key = (w, x);
        if (!_t2.TryGetValue(key, out var row)) _t2[key] = row = new int[_k];
        row[cur]++;
        _n2[key] = _n2.GetValueOrDefault(key) + 1;
    }

    public double[] Probabilities(int? prev2, int? prev)
    {
        var p = new double[_k];
        for (int y = 0; y < _k; y++) p[y] = 1.0 / _k; // без общей частоты: все числа равны
        if (prev is not int x) return p;

        for (int y = 0; y < _k; y++) p[y] = (_t1[x, y] + Alpha1 * p[y]) / (_n1[x] + Alpha1);
        if (prev2 is not int w || !_t2.TryGetValue((w, x), out var row)) return p;

        int n2 = _n2[(w, x)];
        for (int y = 0; y < _k; y++) p[y] = (row[y] + Alpha2 * p[y]) / (n2 + Alpha2);
        return p;
    }

    /// <summary>До <paramref name="top"/> чисел, которые уже выпадали после последнего; пусто — пар ещё нет.</summary>
    public IReadOnlyList<Prediction> Predict(int? prev2, int? prev, int top = 3)
    {
        if (prev is not int x) return [];
        var p = Probabilities(prev2, prev);
        return Enumerable.Range(0, _k)
            .Where(y => _t1[x, y] > 0)
            .OrderByDescending(y => p[y]).ThenByDescending(y => _seen1[x, y]).ThenBy(y => y)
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
        return "";
    }

    /// <summary>
    /// Честная проверка: идём по истории, перед каждым прокрутом прогнозируем топ-N
    /// по модели, обученной только на том, что было раньше.
    /// </summary>
    public static PredictorBacktest Backtest(IReadOnlyList<Spin> spins, WheelType wheel, int top = 3, int warmup = 50)
    {
        int k = Wheel.PocketCount(wheel);
        var model = new Predictor(k);
        int seen = 0, bets = 0, hits = 0, picked = 0;
        foreach (var (a, b, cur) in Chain(spins, wheel))
        {
            if (seen >= warmup && b is not null)
            {
                var pred = model.Predict(a, b, top);
                if (pred.Count > 0)
                {
                    bets++;
                    picked += pred.Count;
                    if (pred.Any(p => p.Number == cur)) hits++;
                }
            }
            model.Learn(a, b, cur);
            seen++;
        }
        // Если после числа было меньше 3 разных продолжений, ставка была на меньшее число чисел.
        double rate = bets == 0 ? (double)top / k : (double)picked / bets / k;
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
