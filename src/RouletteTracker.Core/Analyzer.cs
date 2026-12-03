namespace RouletteTracker.Core;

public sealed record PairStat(int From, int To, int Count, int FromTotal, double Expected, double PValue, double QValue);

public sealed record Follower(int To, int Count);

/// <summary>Проверка «ставь на то, что чаще всего шло после предыдущего числа» — только по прошлым данным.</summary>
public sealed record BacktestResult(int TopN, int Bets, int Hits, double ExpectedHits, double PValue, double ProfitUnits);

/// <summary>Гипотеза «после From выпадает To», проверяется только на прокрутах ПОСЛЕ её добавления.</summary>
public sealed record Hypothesis(int From, int To, DateTimeOffset Created);

public sealed record HypothesisResult(Hypothesis Hypothesis, int Hits, int Trials, double Expected, double PValue);

public sealed class AnalysisOptions
{
    /// <summary>Порог ложных открытий для пар (поправка на то, что пар 37×37 = 1369).</summary>
    public double Fdr { get; set; } = 0.05;

    /// <summary>Сколько раз число должно было встретиться раньше, чтобы бэктест делал по нему ставку.</summary>
    public int BacktestMinHistory { get; set; } = 5;

    /// <summary>Меньше переходов — выводы не делаем вообще.</summary>
    public int MinTransitionsForVerdict { get; set; } = 300;
}

public sealed class AnalysisReport
{
    public required WheelType Wheel { get; init; }
    public required int Pockets { get; init; }
    public required int TotalSpins { get; init; }
    public required int Sessions { get; init; }
    public required int ValidTransitions { get; init; }
    public required int[] Counts { get; init; }
    public required double ChiSquare { get; init; }
    public required double UniformityPValue { get; init; }
    public required int Red { get; init; }
    public required int Black { get; init; }
    public required int Green { get; init; }
    public required int Repeats { get; init; }
    public required double RepeatsExpected { get; init; }
    public required double RepeatsPValue { get; init; }
    public required int[,] Matrix { get; init; }
    public required int[] FromTotals { get; init; }
    public required IReadOnlyList<PairStat> TopPairs { get; init; }
    public required IReadOnlyList<PairStat> SignificantPairs { get; init; }
    public required IReadOnlyList<BacktestResult> Backtests { get; init; }
    public required IReadOnlyList<HypothesisResult> Hypotheses { get; init; }
    public required bool EnoughData { get; init; }
    public required PredictorBacktest PredictorCheck { get; init; }

    public double BaseProbability => 1.0 / Pockets;

    public IReadOnlyList<Follower> FollowersOf(int from) =>
        Enumerable.Range(0, Pockets)
            .Where(to => Matrix[from, to] > 0)
            .Select(to => new Follower(to, Matrix[from, to]))
            .OrderByDescending(f => f.Count).ThenBy(f => f.To)
            .ToList();

    /// <summary>Есть ли хоть какие-то признаки неслучайности.</summary>
    public bool AnySignal =>
        SignificantPairs.Count > 0
        || UniformityPValue < 0.01
        || RepeatsPValue < 0.01
        || Backtests.Any(b => b.Bets >= 50 && b.PValue < 0.01)
        || (PredictorCheck.Bets >= 50 && PredictorCheck.PValue < 0.01);
}

public static class Analyzer
{
    public static AnalysisReport Analyze(
        IReadOnlyList<Spin> spins, WheelType wheel, IReadOnlyList<Hypothesis>? hypotheses = null,
        AnalysisOptions? options = null)
    {
        options ??= new AnalysisOptions();
        int k = Wheel.PocketCount(wheel);
        var valid = spins.Where(s => Wheel.IsValid(s.Number, wheel)).ToList();
        var transitions = Transitions.From(valid);

        var counts = new int[k];
        foreach (var s in valid) counts[s.Number]++;
        int total = valid.Count;

        double chi = 0;
        if (total > 0)
        {
            double exp = (double)total / k;
            foreach (var c in counts) chi += (c - exp) * (c - exp) / exp;
        }
        double uniformP = total >= 5 * k ? StatMath.ChiSquareSurvival(chi, k - 1) : 1;

        var matrix = new int[k, k];
        var fromTotals = new int[k];
        foreach (var t in transitions)
        {
            matrix[t.From, t.To]++;
            fromTotals[t.From]++;
        }

        int repeats = transitions.Count(t => t.From == t.To);
        double p0 = 1.0 / k;

        // Пары: односторонний биномиальный тест «чаще, чем 1/K» + поправка на множественность.
        var pairs = new List<PairStat>();
        var pvals = new List<double>();
        for (int a = 0; a < k; a++)
        for (int b = 0; b < k; b++)
        {
            if (matrix[a, b] == 0) continue;
            double p = StatMath.BinomialUpperTail(matrix[a, b], fromTotals[a], p0);
            pairs.Add(new PairStat(a, b, matrix[a, b], fromTotals[a], fromTotals[a] * p0, p, 1));
            pvals.Add(p);
        }
        var q = StatMath.BenjaminiHochberg(pvals, k * k);
        for (int i = 0; i < pairs.Count; i++) pairs[i] = pairs[i] with { QValue = q[i] };

        var topPairs = pairs
            .Where(p => p.Count >= 2)
            .OrderByDescending(p => p.Count).ThenBy(p => p.PValue)
            .Take(15).ToList();
        var significant = pairs.Where(p => p.QValue < options.Fdr && p.Count >= 3)
            .OrderBy(p => p.QValue).ToList();

        var backtests = new[] { 1, 3 }
            .Select(n => Backtest(transitions, k, n, options.BacktestMinHistory)).ToList();

        var hyp = (hypotheses ?? [])
            .Select(h => TestHypothesis(h, transitions, k, (hypotheses ?? []).Count)).ToList();

        return new AnalysisReport
        {
            Wheel = wheel,
            Pockets = k,
            TotalSpins = total,
            Sessions = valid.Select(s => s.Session).Distinct().Count(),
            ValidTransitions = transitions.Count,
            Counts = counts,
            ChiSquare = chi,
            UniformityPValue = uniformP,
            Red = valid.Count(s => Wheel.ColorOf(s.Number) == PocketColor.Red),
            Black = valid.Count(s => Wheel.ColorOf(s.Number) == PocketColor.Black),
            Green = valid.Count(s => Wheel.ColorOf(s.Number) == PocketColor.Green),
            Repeats = repeats,
            RepeatsExpected = transitions.Count * p0,
            RepeatsPValue = StatMath.BinomialUpperTail(repeats, transitions.Count, p0),
            Matrix = matrix,
            FromTotals = fromTotals,
            TopPairs = topPairs,
            SignificantPairs = significant,
            Backtests = backtests,
            Hypotheses = hyp,
            EnoughData = transitions.Count >= options.MinTransitionsForVerdict,
            PredictorCheck = Predictor.Backtest(valid, wheel),
        };
    }

    /// <summary>
    /// Идём по переходам по порядку. Перед каждым прокрутом смотрим только на прошлое:
    /// «после числа X чаще всего было …» — ставим на topN таких чисел. Считаем попадания.
    /// Если паттерны реальны, попаданий будет заметно больше, чем topN/K.
    /// </summary>
    public static BacktestResult Backtest(IReadOnlyList<Transition> transitions, int k, int topN, int minHistory)
    {
        var m = new int[k, k];
        var totals = new int[k];
        int bets = 0, hits = 0;
        foreach (var t in transitions)
        {
            if (totals[t.From] >= minHistory)
            {
                var picks = Enumerable.Range(0, k)
                    .Where(b => m[t.From, b] > 0)
                    .OrderByDescending(b => m[t.From, b]).ThenBy(b => b)
                    .Take(topN).ToList();
                if (picks.Count == topN)
                {
                    bets++;
                    if (picks.Contains(t.To)) hits++;
                }
            }
            m[t.From, t.To]++;
            totals[t.From]++;
        }
        double p = (double)topN / k;
        // Ставка по 1 фишке на каждое из topN чисел, выигрыш на число 35:1.
        double profit = hits * (35 - (topN - 1)) - (bets - hits) * topN;
        return new BacktestResult(topN, bets, hits, bets * p, StatMath.BinomialUpperTail(hits, bets, p), profit);
    }

    private static HypothesisResult TestHypothesis(Hypothesis h, IReadOnlyList<Transition> transitions, int k, int count)
    {
        var after = transitions.Where(t => t.Time > h.Created && t.From == h.From).ToList();
        int hits = after.Count(t => t.To == h.To);
        double p0 = 1.0 / k;
        // Поправка Бонферрони на число гипотез.
        double p = Math.Min(1, StatMath.BinomialUpperTail(hits, after.Count, p0) * Math.Max(1, count));
        return new HypothesisResult(h, hits, after.Count, after.Count * p0, p);
    }

    /// <summary>
    /// Сколько примерно переходов ИЗ одного числа нужно, чтобы заметить, что пара выпадает
    /// в <paramref name="ratio"/> раз чаще нормы (с поправкой на все пары, мощность 80%).
    /// </summary>
    public static int RequiredTransitionsPerNumber(int k, double ratio = 2)
    {
        double p0 = 1.0 / k, p1 = p0 * ratio;
        double alpha = 0.05 / (k * k);
        double za = NormalQuantile(1 - alpha), zb = 0.8416;
        double n = Math.Pow((za * Math.Sqrt(p0 * (1 - p0)) + zb * Math.Sqrt(p1 * (1 - p1))) / (p1 - p0), 2);
        return (int)Math.Ceiling(n);
    }

    private static double NormalQuantile(double p)
    {
        // Аппроксимация Акклама — достаточно для оценки объёма данных.
        double[] a = [-3.969683028665376e+01, 2.209460984245205e+02, -2.759285104469687e+02, 1.383577518672690e+02, -3.066479806614716e+01, 2.506628277459239e+00];
        double[] b = [-5.447609879822406e+01, 1.615858368580409e+02, -1.556989798598866e+02, 6.680131188771972e+01, -1.328068155288572e+01];
        double[] c = [-7.784894002430293e-03, -3.223964580411365e-01, -2.400758277161838e+00, -2.549732539343734e+00, 4.374664141464968e+00, 2.938163982698783e+00];
        double[] d = [7.784695709041462e-03, 3.224671290700398e-01, 2.445134137142996e+00, 3.754408661907416e+00];
        if (p > 1 - 0.02425)
        {
            double qq = Math.Sqrt(-2 * Math.Log(1 - p));
            return -(((((c[0] * qq + c[1]) * qq + c[2]) * qq + c[3]) * qq + c[4]) * qq + c[5]) /
                   ((((d[0] * qq + d[1]) * qq + d[2]) * qq + d[3]) * qq + 1);
        }
        double q = p - 0.5, r = q * q;
        return (((((a[0] * r + a[1]) * r + a[2]) * r + a[3]) * r + a[4]) * r + a[5]) * q /
               (((((b[0] * r + b[1]) * r + b[2]) * r + b[3]) * r + b[4]) * r + 1);
    }
}
