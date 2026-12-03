using System.Globalization;
using System.Text;

namespace RouletteTracker.Core;

/// <summary>Текст отчёта и подсказки для окошка. Без выдумок: всё, что не прошло проверку, так и называется.</summary>
public static class ReportText
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private static string Pct(double v) => (v * 100).ToString("0.0", Ru) + "%";
    private static string P(double p) => p < 0.001 ? "< 0,001" : p.ToString("0.000", Ru);
    private static string L(int n) => Wheel.Label(n);
    private static string F(double v) => v.ToString("0.0", Ru);

    public static string Verdict(AnalysisReport r)
    {
        if (!r.EnoughData)
            return $"Собрано {r.ValidTransitions} пар внутри сессий. Запись идёт без ограничений — чем больше, тем точнее; " +
                   "после ~300 выводы заметно увереннее.";
        if (!r.AnySignal)
            return "Сильных закономерностей пока нет, прогноз строится на небольших перекосах " +
                   "(частые пары ниже, лучшие — в прогнозе).";
        var parts = new List<string>();
        if (r.SignificantPairs.Count > 0)
            parts.Add("есть пары, которые выпадают заметно чаще нормы: " +
                      string.Join(", ", r.SignificantPairs.Take(5).Select(p => $"{L(p.From)}→{L(p.To)}")));
        if (r.UniformityPValue < 0.01) parts.Add("числа выпадают неравномерно");
        if (r.RepeatsPValue < 0.01) parts.Add("повторы (дабл) чаще нормы");
        var bt = r.Backtests.FirstOrDefault(b => b.Bets >= 50 && b.PValue < 0.01);
        if (bt is not null) parts.Add($"ставки по прошлым парам (топ-{bt.TopN}) попадали чаще случайных");
        if (r.PredictorCheck.Bets >= 50 && r.PredictorCheck.PValue < 0.01) parts.Add("прогноз топ-3 попадал чаще случайного");
        return "Есть сигнал: " + string.Join("; ", parts) + ".";
    }

    public static string Full(AnalysisReport r)
    {
        var sb = new StringBuilder();
        double p0 = r.BaseProbability;
        sb.AppendLine("ИТОГ");
        sb.AppendLine("  " + Verdict(r));
        sb.AppendLine();

        sb.AppendLine("ДАННЫЕ");
        sb.AppendLine($"  Прокрутов: {r.TotalSpins}, сессий: {r.Sessions}, переходов внутри сессий без пропусков: {r.ValidTransitions}");
        sb.AppendLine($"  Колесо: {(r.Wheel == WheelType.American ? "0 и 00 (38 ячеек)" : "один 0 (37 ячеек)")}, " +
                      $"шанс любого числа: {Pct(p0)}");
        int need = Analyzer.RequiredTransitionsPerNumber(r.Pockets);
        sb.AppendLine($"  Чтобы надёжно заметить пару, выпадающую в 2 раза чаще нормы, нужно ~{need} переходов из одного числа " +
                      $"(≈ {(need * r.Pockets).ToString("N0", Ru)} прокрутов всего). " +
                      $"Сейчас в среднем: {((double)r.ValidTransitions / r.Pockets).ToString("0.0", Ru)}.");
        sb.AppendLine();

        if (r.TotalSpins > 0)
        {
            sb.AppendLine("ЦВЕТА");
            int reds = Wheel.Pockets(r.Wheel).Count(n => Wheel.ColorOf(n) == PocketColor.Red);
            int greens = r.Pockets - 2 * reds;
            sb.AppendLine($"  Красное {r.Red} ({Pct((double)r.Red / r.TotalSpins)}, норма {Pct((double)reds / r.Pockets)}), " +
                          $"чёрное {r.Black} ({Pct((double)r.Black / r.TotalSpins)}), " +
                          $"зеро {r.Green} ({Pct((double)r.Green / r.TotalSpins)}, норма {Pct((double)greens / r.Pockets)})");
            sb.AppendLine();

            sb.AppendLine("ЧАСТОТА ЧИСЕЛ");
            double exp = (double)r.TotalSpins / r.Pockets;
            var hot = Enumerable.Range(0, r.Pockets).OrderByDescending(n => r.Counts[n]).Take(5);
            var cold = Enumerable.Range(0, r.Pockets).OrderBy(n => r.Counts[n]).Take(5);
            sb.AppendLine($"  Ожидается по {F(exp)} на число.");
            sb.AppendLine("  Чаще всех: " + string.Join(", ", hot.Select(n => $"{L(n)} ({r.Counts[n]})")));
            sb.AppendLine("  Реже всех: " + string.Join(", ", cold.Select(n => $"{L(n)} ({r.Counts[n]})")));
            sb.AppendLine(r.TotalSpins < 5 * r.Pockets
                ? "  Проверка равномерности: мало данных."
                : $"  Проверка равномерности (χ²): p = {P(r.UniformityPValue)} " +
                  (r.UniformityPValue < 0.01 ? "— неравномерно!" : "— в пределах случайности."));
            sb.AppendLine();
        }

        sb.AppendLine("ПОВТОРЫ (то же число два раза подряд)");
        sb.AppendLine($"  {r.Repeats} раз, ожидалось {F(r.RepeatsExpected)}; p = {P(r.RepeatsPValue)}");
        sb.AppendLine();

        sb.AppendLine("ЧАСТЫЕ ПАРЫ «после X → Y»  (сырые счётчики; q — с поправкой на 1369 пар)");
        if (r.TopPairs.Count == 0) sb.AppendLine("  Пока ни одна пара не встретилась дважды.");
        foreach (var p in r.TopPairs)
        {
            string mark = p.QValue < 0.05 && p.Count >= 3 ? "  ← значимо" : "";
            sb.AppendLine($"  {L(p.From),2} → {L(p.To),-2}  {p.Count} из {p.FromTotal} " +
                          $"(норма {F(p.Expected)}), p = {P(p.PValue)}, q = {P(p.QValue)}{mark}");
        }
        sb.AppendLine();

        sb.AppendLine("ПРОВЕРКА НА ИСТОРИИ (бэктест)");
        sb.AppendLine("  Перед каждым прокрутом берём только прошлые данные и ставим на числа, которые чаще всего");
        sb.AppendLine("  шли после предыдущего. Если паттерны работают — попаданий будет больше нормы.");
        foreach (var b in r.Backtests)
        {
            if (b.Bets == 0) { sb.AppendLine($"  Топ-{b.TopN}: ещё не было ни одной ставки (мало данных)."); continue; }
            sb.AppendLine($"  Топ-{b.TopN}: ставок {b.Bets}, попаданий {b.Hits} ({Pct((double)b.Hits / b.Bets)}), " +
                          $"норма {F(b.ExpectedHits)} ({Pct((double)b.TopN / r.Pockets)}), p = {P(b.PValue)}, " +
                          $"итог по 1 фишке: {b.ProfitUnits:+0;-0;0}");
        }
        sb.AppendLine();

        sb.AppendLine("ТОЧНОСТЬ ПРОГНОЗА ТОП-3 (на прошлых прокрутах, модель знала только то, что было до них)");
        sb.AppendLine("  " + PredictorCheck(r.PredictorCheck));
        sb.AppendLine();

        if (r.Hypotheses.Count > 0)
        {
            sb.AppendLine("ГИПОТЕЗЫ (проверяются только на прокрутах после добавления)");
            foreach (var h in r.Hypotheses) sb.AppendLine("  " + Hypothesis(h));
        }
        return sb.ToString();
    }

    public static string Hypothesis(HypothesisResult h)
    {
        string head = $"{L(h.Hypothesis.From)} → {L(h.Hypothesis.To)}: ";
        if (h.Trials == 0) return head + "после добавления ещё не было ни одного " + L(h.Hypothesis.From);
        string verdict = h.Trials < 30 ? "мало данных"
            : h.PValue < 0.05 ? "подтверждается (чаще нормы)"
            : "не подтверждается";
        return head + $"{h.Hits} из {h.Trials} (норма {F(h.Expected)}), p = {P(h.PValue)} — {verdict}";
    }

    public static string PredictorCheck(PredictorBacktest b) => b.Bets == 0
        ? "проверка начнётся после первых 50 прокрутов"
        : $"попаданий {b.Hits} из {b.Bets} ({Pct(b.HitRate)}), наугад было бы {Pct(b.ExpectedRate)}" +
          (b.Bets >= 50 && b.PValue < 0.05 ? " — лучше случайного" : "");

    /// <summary>Прогноз: 3 самых вероятных числа с вероятностью и причиной.</summary>
    public static string Predictions(IReadOnlyList<Prediction> top, int pockets)
    {
        if (top.Count == 0) return "";
        var sb = new StringBuilder();
        sb.AppendLine($"Ставь: {string.Join(" · ", top.Select(p => L(p.Number)))}  ({Predictor.Strength(top[0], pockets)})");
        foreach (var p in top) sb.AppendLine($"  {L(p.Number),2} — {Pct(p.Probability)}: {p.Reason}");
        return sb.ToString().TrimEnd();
    }

    /// <summary>Строки для окошка поверх игры: что было после последнего числа.</summary>
    public static string Followers(AnalysisReport r, int last, int take = 4)
    {
        int total = r.FromTotals[last];
        if (total == 0) return $"После {L(last)} ещё нет данных.";
        var f = r.FollowersOf(last).Take(take)
            .Select(x => $"{L(x.To)} ({x.Count})");
        return $"После {L(last)} было ({total}): " + string.Join(", ", f);
    }
}
