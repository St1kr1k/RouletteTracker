using System.Globalization;

namespace RouletteTracker.Core;

/// <summary>Прокрут из чужой записи (CSV друга).</summary>
public sealed record ImportedSpin(DateTimeOffset Time, int Number, string SessionKey, bool GapBefore);

public sealed record ImportResult(
    IReadOnlyList<Spin> ToAdd, int Total, int Duplicates, int Conflicts, int Sessions, int BadRows);

/// <summary>
/// Импорт записей друга (CSV с колонками number, ts_utc, session_id, gap_before — как в его приложении).
/// Числа, которые у нас уже есть (тот же стол в то же время), выкидываются: ищутся отрезки, где
/// числа идут в том же порядке и примерно в то же время. Добавляется только то, чего у нас нет.
/// Повторный импорт того же файла ничего не задвоит.
/// </summary>
public static class FriendImport
{
    /// <summary>Насколько могут расходиться часы/момент записи одного и того же прокрута у двух людей.</summary>
    public static readonly TimeSpan MatchWindow = TimeSpan.FromSeconds(120);

    /// <summary>Пауза внутри записи друга, после которой пару не считаем.</summary>
    public static readonly TimeSpan BreakGap = TimeSpan.FromMinutes(15);

    /// <summary>Сколько чисел подряд должно совпасть, чтобы считать отрезок общим (не случайность).</summary>
    public const int MinRun = 3;

    public static List<ImportedSpin> ParseCsv(string text, WheelType wheel, out int badRows)
    {
        badRows = 0;
        var result = new List<ImportedSpin>();
        var lines = text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return result;

        char sep = lines[0].Count(c => c == ';') > lines[0].Count(c => c == ',') ? ';' : ',';
        var header = lines[0].TrimStart('﻿').Split(sep).Select(h => h.Trim().ToLowerInvariant()).ToList();
        int iNum = header.IndexOf("number");
        int Col(params string[] names) => names.Select(x => header.IndexOf(x)).FirstOrDefault(i => i >= 0, -1);
        int iTime = Col("ts_utc", "time", "ts", "timestamp");
        int iSess = Col("session_id", "session");
        int iGap = Col("gap_before", "gap");
        int iTable = header.IndexOf("table");
        if (iNum < 0 || iTime < 0)
            throw new FormatException("В файле нет колонок number и ts_utc (или time).");

        foreach (var line in lines.Skip(1))
        {
            var c = line.Split(sep);
            if (c.Length <= Math.Max(iNum, iTime)
                || !Wheel.TryParse(c[iNum].Trim(), wheel, out var n)
                || !DateTimeOffset.TryParse(c[iTime].Trim(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var t))
            {
                badRows++;
                continue;
            }
            string table = iTable >= 0 && iTable < c.Length ? c[iTable].Trim() : "";
            string sess = iSess >= 0 && iSess < c.Length ? c[iSess].Trim() : "";
            bool gap = iGap >= 0 && iGap < c.Length && c[iGap].Trim() is "1" or "true" or "True";
            result.Add(new ImportedSpin(t, n, table + "/" + sess, gap));
        }
        return result.OrderBy(x => x.Time).ToList();
    }

    public static ImportResult Merge(IReadOnlyList<Spin> existing, IReadOnlyList<ImportedSpin> incoming, long maxSessionId)
    {
        int n = incoming.Count;
        var dup = new bool[n];
        var conflict = new bool[n];

        // Наши записи — отдельными цепочками по сессиям (сессии могут идти вперемешку по времени).
        var chains = existing.GroupBy(x => x.Session).Select(g => g.OrderBy(x => x.Time).ToList()).ToList();

        // 0. Уже импортированное раньше (то же число в ту же секунду) — повторный импорт ничего не задвоит.
        var exact = existing.Select(x => (x.Number, x.Time.ToUnixTimeSeconds())).ToHashSet();
        for (int i = 0; i < n; i++)
            if (exact.Contains((incoming[i].Number, incoming[i].Time.ToUnixTimeSeconds()))) dup[i] = true;

        bool Near(ImportedSpin f, Spin o) => (o.Time - f.Time).Duration() <= MatchWindow;
        bool Same(int i, List<Spin> c, int j) => i < n && j < c.Count && c[j].Number == incoming[i].Number && Near(incoming[i], c[j]);

        for (int i = 0; i < n;)
        {
            // 1. Начало общего отрезка: MinRun чисел подряд совпадают по порядку и примерно по времени.
            List<Spin>? chain = null;
            int j = -1;
            double best = double.MaxValue;
            foreach (var c in chains)
                for (int k = 0; k < c.Count; k++)
                {
                    if (!Same(i, c, k)) continue;
                    bool run = true;
                    for (int r = 1; r < MinRun && run; r++) run = Same(i + r, c, k + r);
                    double dt = (c[k].Time - incoming[i].Time).Duration().TotalSeconds;
                    if (run && dt < best) { best = dt; chain = c; j = k; }
                }
            if (chain is null || dup[i]) { i++; continue; }

            // 2. Тянем отрезок, пока совпадает; одно число, прочитанное по-разному, или одно пропущенное — не рвёт.
            while (i < n && j < chain.Count && Near(incoming[i], chain[j]))
            {
                if (Same(i, chain, j)) { dup[i++] = true; j++; continue; }
                if (Same(i + 1, chain, j + 1)) { conflict[i++] = true; j++; continue; } // тот же прокрут, другое число
                if (Same(i + 1, chain, j)) { i++; continue; }                            // у друга лишнее: мы пропустили
                if (Same(i, chain, j + 1)) { j++; continue; }                            // у нас лишнее: друг пропустил
                break;
            }
        }

        // 4. Остальное добавляем отдельными сессиями; пары — только между соседними добавленными числами.
        var add = new List<Spin>();
        long session = maxSessionId;
        ImportedSpin? prevAdded = null;
        int prevIndex = -2;
        int sessions = 0;
        for (int i = 0; i < n; i++)
        {
            if (dup[i] || conflict[i]) continue;
            var f = incoming[i];
            bool linked = prevAdded is not null
                          && prevIndex == i - 1
                          && prevAdded.SessionKey == f.SessionKey
                          && !f.GapBefore
                          && f.Time - prevAdded.Time <= BreakGap;
            if (!linked) { session++; sessions++; }
            add.Add(new Spin(f.Time, f.Number, session, linked, SpinSource.Import));
            prevAdded = f;
            prevIndex = i;
        }

        return new ImportResult(add, n, dup.Count(x => x), conflict.Count(x => x), sessions, 0);
    }
}
