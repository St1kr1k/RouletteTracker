namespace RouletteTracker.Core;

public enum SpinSource { Auto, Manual, History, Import }

/// <summary>
/// Один прокрут.
/// <para><see cref="Session"/> — номер сессии (непрерывное сидение за столом).</para>
/// <para><see cref="Linked"/> — можно ли считать этот прокрут прямым продолжением предыдущего
/// (та же сессия и между ними не пропущено ни одного прокрута). Только такие пары идут в статистику
/// «после X выпало Y».</para>
/// </summary>
public sealed record Spin(DateTimeOffset Time, int Number, long Session, bool Linked, SpinSource Source);

public readonly record struct Transition(int From, int To, DateTimeOffset Time);

public static class Transitions
{
    /// <summary>Пары «предыдущий → следующий» только внутри сессии и без пропусков (список — по порядку записи).</summary>
    public static List<Transition> From(IReadOnlyList<Spin> spins)
    {
        // Сессии могут идти вперемешку по времени (импорт записей друга) — предыдущее число берём из той же сессии.
        var list = new List<Transition>();
        var last = new Dictionary<long, Spin>();
        foreach (var cur in spins)
        {
            if (cur.Linked && last.TryGetValue(cur.Session, out var prev))
                list.Add(new Transition(prev.Number, cur.Number, cur.Time));
            last[cur.Session] = cur;
        }
        return list;
    }
}
