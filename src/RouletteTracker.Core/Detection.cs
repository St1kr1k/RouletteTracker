using System.Text;

namespace RouletteTracker.Core;

/// <summary>Разбор текста OCR в числа рулетки с поправкой на типичные ошибки (O→0, l→1, S→5…).</summary>
public static class NumberParser
{
    public static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            sb.Append(ch switch
            {
                'O' or 'o' or 'D' or 'Q' or 'О' or 'о' => '0',
                'l' or 'I' or 'i' or '|' or '!' => '1',
                'Z' or 'z' => '2',
                'S' or 's' => '5',
                'B' => '8',
                'g' => '9',
                _ => ch,
            });
        }
        return sb.ToString();
    }

    /// <summary>Все числа из одного слова OCR (обычно одно).</summary>
    public static IEnumerable<int> ParseWord(string word, WheelType type)
    {
        // Буквы превращаем в цифры только в коротких «цифровых» словах (l9 → 19, O → 0),
        // иначе «Ожидание» превратилось бы в число 0.
        bool numeric = word.Any(char.IsAsciiDigit) || word.Trim().Length <= 2;
        if (!numeric) yield break;
        var norm = Normalize(word);
        foreach (var part in norm.Split(c => !char.IsAsciiDigit(c)))
            if (Wheel.TryParse(part, type, out var n))
                yield return n;
    }

    /// <summary>Одно число из области результата. Если чисел нет или их несколько разных — null.</summary>
    public static int? ParseSingle(IEnumerable<string> words, WheelType type)
    {
        var all = words.SelectMany(w => ParseWord(w, type)).Distinct().ToList();
        return all.Count == 1 ? all[0] : null;
    }

    private static IEnumerable<string> Split(this string s, Func<char, bool> isSep)
    {
        var sb = new StringBuilder();
        foreach (var c in s)
        {
            if (isSep(c))
            {
                if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
            }
            else sb.Append(c);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }
}

/// <summary>
/// Режим «Число результата»: в выбранной области появляется выпавшее число.
/// Новый прокрут = число появилось после того, как область была пустой, или сменилось на другое.
/// Число, которое уже висит на экране в момент запуска, не записывается (оно старое).
/// </summary>
public sealed class ResultDetector
{
    /// <summary>Сколько кадров подряд должно читаться одно и то же число.</summary>
    public int ConfirmFrames { get; init; } = 2;

    /// <summary>Сколько пустых кадров подряд = число пропало с экрана.</summary>
    public int AbsentFrames { get; init; } = 4;

    /// <summary>То же число раньше этого срока — это не новый прокрут, а мигание распознавания.</summary>
    public TimeSpan MinRepeatInterval { get; init; } = TimeSpan.FromSeconds(12);

    private int? _shown;
    private int? _candidate;
    private int _candidateCount;
    private int _absentCount;
    private bool _armed;
    private int? _lastEmitted;
    private DateTimeOffset _lastEmittedAt;

    public int? Feed(int? reading, DateTimeOffset now)
    {
        if (reading is null)
        {
            _candidate = null;
            _candidateCount = 0;
            if (++_absentCount >= AbsentFrames)
            {
                _shown = null;
                _armed = true;
            }
            return null;
        }

        _absentCount = 0;
        if (reading == _candidate) _candidateCount++;
        else { _candidate = reading; _candidateCount = 1; }

        if (_candidateCount < ConfirmFrames || _shown == reading) return null;

        bool emit = _armed || _shown is not null;
        _shown = reading;
        _armed = false;
        if (!emit) return null;

        if (_lastEmitted == reading && now - _lastEmittedAt < MinRepeatInterval) return null;
        _lastEmitted = reading;
        _lastEmittedAt = now;
        return reading;
    }
}

/// <param name="NewSpins">Новые числа, от старых к новым.</param>
/// <param name="Initial">
/// true — это весь видимый список целиком (первый кадр или список сменился полностью),
/// его нужно сверить с уже записанным (<see cref="HistoryAligner.NewStart"/>), чтобы не задвоить.
/// </param>
public sealed record HistoryUpdate(IReadOnlyList<int> NewSpins, bool Initial);

public static class HistoryAligner
{
    /// <summary>
    /// С какого места видимого списка (от старых к новым) начинаются ещё не записанные числа.
    /// null — связи с записанным нет (другой стол или прошло много времени).
    /// </summary>
    public static int? NewStart(IReadOnlyList<int> recorded, IReadOnlyList<int> visible, int minOverlap = 3)
    {
        for (int p = visible.Count; p >= 1; p--)
        {
            int o = Math.Min(p, recorded.Count);
            if (o == 0 || o < Math.Min(minOverlap, p)) continue;
            bool match = true;
            for (int i = 0; i < o && match; i++)
                match = visible[p - o + i] == recorded[recorded.Count - o + i];
            if (match) return p;
        }
        return null;
    }
}

/// <summary>
/// Режим «Полоска истории»: на экране ряд последних чисел. Новый прокрут = ряд сдвинулся.
/// Работает и для повторов (19, 19), и если пару кадров пропустили — пропущенные числа берутся из ряда.
/// Списки — от самого нового к самому старому.
/// </summary>
public sealed class HistoryDetector
{
    /// <summary>1 — ловим историю с самого первого числа (на GTA 5 RP список растёт с нуля).</summary>
    public int MinLength { get; init; } = 1;
    public int MinOverlap { get; init; } = 3;
    public int ConfirmFrames { get; init; } = 2;

    private IReadOnlyList<int>? _baseline;
    private IReadOnlyList<int>? _candidate;
    private int _candidateCount;

    public HistoryUpdate? Feed(IReadOnlyList<int>? newestFirst)
    {
        if (newestFirst is null || newestFirst.Count < MinLength) return null;

        if (_candidate is not null && _candidate.SequenceEqual(newestFirst)) _candidateCount++;
        else { _candidate = newestFirst.ToArray(); _candidateCount = 1; }
        if (_candidateCount < ConfirmFrames) return null;

        var cur = _candidate;
        if (_baseline is null || FindShift(_baseline, cur, MinOverlap) is null)
        {
            // Первый кадр или список сменился целиком — отдаём весь список (от старых к новым).
            _baseline = cur;
            return new HistoryUpdate(cur.Reverse().ToList(), Initial: true);
        }
        if (_baseline.SequenceEqual(cur)) return null;

        int? shift = FindShift(_baseline, cur, MinOverlap);
        _baseline = cur;
        if (shift == 0) return null; // тот же список, просто нижнее (старое) число прочиталось иначе

        var fresh = new List<int>(shift.Value);
        for (int i = shift.Value - 1; i >= 0; i--) fresh.Add(cur[i]); // старые → новые
        return new HistoryUpdate(fresh, Initial: false);
    }

    /// <summary>
    /// Наименьший сдвиг s, при котором cur[s..] совпадает с началом prev.
    /// Сначала ищется точное совпадение; если его нет — допускается ошибка в самом старом
    /// (нижнем) сравниваемом числе: его часто перекрывают иконки или обрезает край списка.
    /// </summary>
    public static int? FindShift(IReadOnlyList<int> prev, IReadOnlyList<int> cur, int minOverlap)
    {
        return Search(prev, cur, minOverlap, tolerant: false) ?? Search(prev, cur, minOverlap, tolerant: true);
    }

    private static int? Search(IReadOnlyList<int> prev, IReadOnlyList<int> cur, int minOverlap, bool tolerant)
    {
        int required = Math.Min(minOverlap, prev.Count);
        for (int s = 0; s < cur.Count; s++)
        {
            int overlap = Math.Min(prev.Count, cur.Count - s);
            if (overlap < required || overlap < 1) break;
            if (tolerant && overlap < 4) break; // на коротком списке ошибки не прощаем
            int checkedCount = tolerant ? overlap - 1 : overlap;
            bool ok = true;
            for (int i = 0; i < checkedCount && ok; i++)
                ok = cur[s + i] == prev[i];
            if (ok) return s;
        }
        return null;
    }
}
