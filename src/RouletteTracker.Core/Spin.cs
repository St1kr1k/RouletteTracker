namespace RouletteTracker.Core;

public enum SpinSource { Auto, Manual, History }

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
    /// <summary>Пары «предыдущий → следующий» только внутри сессии и без пропусков.</summary>
    public static List<Transition> From(IReadOnlyList<Spin> spins)
    {
        var list = new List<Transition>();
        for (int i = 1; i < spins.Count; i++)
        {
            var cur = spins[i];
            var prev = spins[i - 1];
            if (cur.Linked && cur.Session == prev.Session)
                list.Add(new Transition(prev.Number, cur.Number, cur.Time));
        }
        return list;
    }
}
