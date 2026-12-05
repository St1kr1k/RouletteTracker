using RouletteTracker.Core;
using Xunit;

namespace RouletteTracker.Tests;

public class WheelTests
{
    [Theory]
    [InlineData(0, PocketColor.Green)]
    [InlineData(19, PocketColor.Red)]
    [InlineData(28, PocketColor.Black)]
    [InlineData(36, PocketColor.Red)]
    [InlineData(Wheel.DoubleZero, PocketColor.Green)]
    public void Colors(int n, PocketColor c) => Assert.Equal(c, Wheel.ColorOf(n));

    [Fact]
    public void ParsesOcrNoise()
    {
        Assert.Equal(19, NumberParser.ParseSingle(["l9"], WheelType.European));
        Assert.Equal(0, NumberParser.ParseSingle(["O"], WheelType.European));
        Assert.Null(NumberParser.ParseSingle(["37"], WheelType.European));
        Assert.Null(NumberParser.ParseSingle(["00"], WheelType.European));
        Assert.Equal(Wheel.DoubleZero, NumberParser.ParseSingle(["00"], WheelType.American));
        Assert.Null(NumberParser.ParseSingle(["19", "23"], WheelType.European));
        Assert.Null(NumberParser.ParseSingle(["Ожидание", "ставок"], WheelType.American));
        Assert.Null(NumberParser.ParseSingle(["Ozhidanie", "Stavok"], WheelType.American));
    }
}

public class SessionTrackerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 20, 0, 0, TimeSpan.Zero);

    [Fact]
    public void LongPauseStartsNewSession_SoNoFalsePair()
    {
        var t = new SessionTracker(new SessionOptions(), 0);
        var a = t.Place(T0);
        var b = t.Place(T0.AddSeconds(40));
        var c = t.Place(T0.AddHours(2)); // ушёл и вернулся
        Assert.False(a.Linked);
        Assert.True(b.Linked);
        Assert.False(c.Linked);
        Assert.NotEqual(b.Session, c.Session);
    }

    [Fact]
    public void RestartOrLeaveButtonBreaksSession()
    {
        var t = new SessionTracker(new SessionOptions(), 5);
        t.Place(T0);
        t.BreakSession();
        var x = t.Place(T0.AddSeconds(40));
        Assert.False(x.Linked);
        Assert.Equal(7, x.Session);
    }

    [Fact]
    public void ContinueAfterRestartKeepsSession()
    {
        var t = new SessionTracker(new SessionOptions(), 4);
        t.Continue(4, T0, [40, 40, 40]);
        var x = t.Place(T0.AddSeconds(40));
        Assert.Equal(4, x.Session);
        Assert.True(x.Linked);
        var y = t.Place(T0.AddSeconds(200)); // пропущены прокруты — та же сессия, но без пары
        Assert.Equal(4, y.Session);
        Assert.False(y.Linked);
    }

    [Fact]
    public void MissedSpinIsNotLinked()
    {
        var t = new SessionTracker(new SessionOptions(), 0);
        var time = T0;
        t.Place(time);
        for (int i = 0; i < 4; i++) { time = time.AddSeconds(40); Assert.True(t.Place(time).Linked); }
        time = time.AddSeconds(80); // один прокрут не распознался
        var gap = t.Place(time);
        Assert.False(gap.Linked);
        Assert.Equal(1, gap.Session); // та же сессия
        Assert.True(t.Place(time.AddSeconds(40)).Linked);
    }

    [Fact]
    public void TransitionsSkipUnlinked()
    {
        var spins = new List<Spin>
        {
            new(T0, 19, 1, false, SpinSource.Auto),
            new(T0.AddSeconds(40), 19, 1, true, SpinSource.Auto),
            new(T0.AddHours(1), 23, 2, false, SpinSource.Auto),
            new(T0.AddHours(1).AddSeconds(40), 5, 2, true, SpinSource.Auto),
        };
        var tr = Transitions.From(spins);
        Assert.Equal([(19, 19), (23, 5)], tr.Select(x => (x.From, x.To)));
    }
}

public class DetectorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 20, 0, 0, TimeSpan.Zero);

    private static List<int> Run(ResultDetector d, params int?[] frames)
    {
        var res = new List<int>();
        var t = T0;
        foreach (var f in frames)
        {
            t = t.AddSeconds(5);
            if (d.Feed(f, t) is int n) res.Add(n);
        }
        return res;
    }

    [Fact]
    public void StaleNumberOnStartIsIgnored_DoubleAfterBlankIsCounted()
    {
        var d = new ResultDetector();
        var got = Run(d, 7, 7, 7, null, null, null, null, 19, 19, 19, null, null, null, null, 19, 19);
        Assert.Equal([19, 19], got);
    }

    [Fact]
    public void FlickerDoesNotCreateFakeDouble()
    {
        var d = new ResultDetector { MinRepeatInterval = TimeSpan.FromSeconds(60) };
        var got = Run(d, null, null, null, null, 19, 19, null, null, null, null, 19, 19);
        Assert.Equal([19], got);
    }

    [Fact]
    public void DirectChangeCountsAsNewSpin()
    {
        var d = new ResultDetector();
        Assert.Equal([28, 36], Run(d, null, null, null, null, 28, 28, 36, 36));
    }

    [Fact]
    public void HistoryShiftHandlesDoublesAndMissedFrames()
    {
        var d = new HistoryDetector();
        int[] h1 = [5, 8, 1, 9, 30];
        int[] h2 = [19, 19, 5, 8, 1];      // два новых: 19, 19
        int[] h3 = [36, 28, 19, 19, 5];    // два новых: 28, 36
        Assert.Null(d.Feed(h1));
        var init = d.Feed(h1)!;
        Assert.True(init.Initial);
        Assert.Equal([30, 9, 1, 8, 5], init.NewSpins);
        Assert.Null(d.Feed(h2));
        Assert.Equal([19, 19], d.Feed(h2)!.NewSpins);
        Assert.Null(d.Feed(h3));
        Assert.Equal([28, 36], d.Feed(h3)!.NewSpins);
        var junk = new[] { 1, 2, 3, 4, 6 };
        d.Feed(junk);
        Assert.True(d.Feed(junk)!.Initial);
    }
}

public class StorageTests
{
    public sealed class WithNaN { public double Left { get; set; } = double.NaN; public int X { get; set; } = 5; }

    [Fact]
    public void SettingsWithNaNSaveAndLoad()
    {
        var path = Path.Combine(Path.GetTempPath(), $"rt-{Guid.NewGuid():N}.json");
        JsonFile.Save(path, new WithNaN());
        var back = JsonFile.LoadOrDefault<WithNaN>(path);
        Assert.True(double.IsNaN(back.Left));
        Assert.Equal(5, back.X);
        File.Delete(path);
    }
}

public class FriendImportTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 3, 20, 0, 0, TimeSpan.Zero);

    private static List<ImportedSpin> Friend(int count, int seed)
    {
        var rnd = new Random(seed);
        return Enumerable.Range(0, count)
            .Select(i => new ImportedSpin(T0.AddSeconds(40 * i), rnd.Next(38), "R5/1", false)).ToList();
    }

    [Fact]
    public void ParsesFriendCsv()
    {
        string csv = "\uFEFFserver,table,seq,session_id,user_id,number,ts_utc,epoch,gap_before\n" +
                     "mirror,R5,1,1,1,8,2026-12-02T23:51:36+00:00,2026-12-02,0\n" +
                     "mirror,R5,2,1,1,00,2026-12-02T23:52:01+00:00,2026-12-02,0\n" +
                     "mirror,R5,3,4,1,29,2026-12-03T02:48:30+00:00,2026-12-02,1\n" +
                     "mirror,R5,4,4,1,abc,2026-12-03T02:49:30+00:00,2026-12-02,0\n";
        var list = FriendImport.ParseCsv(csv, WheelType.American, out int bad);
        Assert.Equal(1, bad);
        Assert.Equal([8, Wheel.DoubleZero, 29], list.Select(x => x.Number));
        Assert.True(list[2].GapBefore);
        Assert.Equal(TimeSpan.Zero, list[0].Time.Offset);
    }

    [Fact]
    public void OverlapIsRemovedOnlyNewAdded()
    {
        var friend = Friend(100, 1);
        // Я сидел за тем же столом с 30-го по 69-й прокрут; мои отметки на 8 секунд позже, 50-й прочитан иначе.
        var mine = friend.Skip(30).Take(40).Select((f, k) => new Spin(
            f.Time.AddSeconds(8), k == 20 ? (f.Number + 1) % 38 : f.Number, 1, k > 0, SpinSource.History)).ToList();

        var r = FriendImport.Merge(mine, friend, maxSessionId: 1);
        Assert.Equal(39, r.Duplicates);
        Assert.Equal(1, r.Conflicts);
        Assert.Equal(60, r.ToAdd.Count);
        Assert.Equal(2, r.Sessions);
        Assert.All(r.ToAdd, s => Assert.True(s.Session > 1));
        Assert.Equal(friend.Take(30).Select(f => f.Number).Concat(friend.Skip(70).Select(f => f.Number)),
            r.ToAdd.Select(s => s.Number));

        // Повторный импорт того же файла ничего не добавляет.
        var all = mine.Concat(r.ToAdd).OrderBy(s => s.Time).ToList();
        Assert.Empty(FriendImport.Merge(all, friend, 3).ToAdd);
    }

    [Fact]
    public void OtherTableAtSameTimeIsNotRemoved()
    {
        var friend = Friend(200, 2);
        var other = Friend(200, 99).Select(f => new Spin(f.Time.AddSeconds(5), f.Number, 1, true, SpinSource.History)).ToList();
        var r = FriendImport.Merge(other, friend, 1);
        Assert.True(r.ToAdd.Count >= 195, $"добавлено {r.ToAdd.Count}");
    }

    [Fact]
    public void InterleavedSessionsKeepTheirPairs()
    {
        // Две сессии вперемешку по времени: пары считаются внутри каждой.
        var spins = new List<Spin>
        {
            new(T0, 1, 1, false, SpinSource.History),
            new(T0.AddSeconds(5), 7, 2, false, SpinSource.Import),
            new(T0.AddSeconds(40), 2, 1, true, SpinSource.History),
            new(T0.AddSeconds(45), 8, 2, true, SpinSource.Import),
        };
        Assert.Equal([(1, 2), (7, 8)], Transitions.From(spins).Select(t => (t.From, t.To)).OrderBy(x => x));
    }
}

public class PlateReaderTests
{
    [Fact]
    public void FindsPlatesOnRealScreenshot()
    {
        // Вырезка из скриншота GTA 5 RP: список 18, 19, 35, 14, 36, 18 + иконка микрофона.
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "gta_history_155x400.bgra"));
        var plates = PlateReader.Find(bytes, 155, 400);
        Assert.Equal(
            [PocketColor.Red, PocketColor.Red, PocketColor.Black, PocketColor.Red, PocketColor.Red, PocketColor.Red],
            plates.Select(p => p.Color!.Value));
        Assert.True(plates.Zip(plates.Skip(1)).All(t => t.First.Top < t.Second.Top));
        Assert.False(PlateReader.Matches(12, PocketColor.Black));
        Assert.True(PlateReader.Matches(35, PocketColor.Black));
    }
}

public class GtaRpHistoryTests
{
    private static HistoryUpdate? Twice(HistoryDetector d, params int[] list)
    {
        d.Feed(list);
        return d.Feed(list);
    }

    [Fact]
    public void ListGrowingFromOneItem()
    {
        var d = new HistoryDetector();
        Assert.True(Twice(d, 18)!.Initial);
        Assert.Equal([36], Twice(d, 36, 18)!.NewSpins);
        Assert.Equal([14], Twice(d, 14, 36, 18)!.NewSpins);
        Assert.Equal([35, 19], Twice(d, 19, 35, 14, 36, 18)!.NewSpins);
        Assert.Equal([18], Twice(d, 18, 19, 35, 14, 36, 18)!.NewSpins);
    }

    [Fact]
    public void VisibleListIsImportedWithoutDuplicates()
    {
        int[] recorded = [7, 18, 36, 14];
        // На экране (от старых к новым): 18, 36, 14 уже записаны, 35 и 19 — новые.
        Assert.Equal(3, HistoryAligner.NewStart(recorded, [18, 36, 14, 35, 19]));
        Assert.Equal(4, HistoryAligner.NewStart(recorded, [7, 18, 36, 14]));   // ничего нового
        Assert.Null(HistoryAligner.NewStart(recorded, [1, 2, 3, 4]));          // другой стол
        Assert.Null(HistoryAligner.NewStart([], [5, 6]));
    }

    [Fact]
    public void MisreadOldestNumberIsTolerated()
    {
        var d = new HistoryDetector();
        Twice(d, 19, 35, 14, 36, 18);
        Assert.Null(Twice(d, 19, 35, 14, 36, 16));            // низ перекрыт иконкой — не новый прокрут
        Assert.Equal([5], Twice(d, 5, 19, 35, 14, 36, 13)!.NewSpins);
        Assert.Equal([7], Twice(d, 7, 5, 19, 35, 14)!.NewSpins); // список упёрся в максимум, старое ушло
    }
}

public class StatsTests
{
    [Fact]
    public void MathSanity()
    {
        Assert.Equal(0.5, StatMath.BinomialUpperTail(1, 1, 0.5), 9);
        Assert.Equal(0.05, StatMath.ChiSquareSurvival(3.841, 1), 3);
        Assert.Equal(0.05, StatMath.ChiSquareSurvival(50.998, 36), 3);
    }

    private static List<Spin> Generate(int n, Func<int, Random, int> next, int seed)
    {
        var rnd = new Random(seed);
        var t = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var list = new List<Spin>();
        int prev = rnd.Next(37);
        for (int i = 0; i < n; i++)
        {
            int x = i == 0 ? prev : next(prev, rnd);
            list.Add(new Spin(t.AddSeconds(40 * i), x, 1 + i / 100, i % 100 != 0, SpinSource.Auto));
            prev = x;
        }
        return list;
    }

    [Fact]
    public void FairWheelShowsNoPatterns()
    {
        var spins = Generate(5000, (_, r) => r.Next(37), 42);
        var rep = Analyzer.Analyze(spins, WheelType.European);
        Assert.Empty(rep.SignificantPairs);
        Assert.Contains("Сильных закономерностей пока нет", ReportText.Verdict(rep));
    }

    [Fact]
    public void RealPatternIsFound()
    {
        // После 19 в 40% случаев снова 19, после 28 в 40% — 36.
        var spins = Generate(8000, (p, r) =>
            p == 19 && r.NextDouble() < 0.4 ? 19 :
            p == 28 && r.NextDouble() < 0.4 ? 36 : r.Next(37), 7);
        var rep = Analyzer.Analyze(spins, WheelType.European);
        Assert.Contains(rep.SignificantPairs, x => x is { From: 19, To: 19 });
        Assert.Contains(rep.SignificantPairs, x => x is { From: 28, To: 36 });
        Assert.True(rep.Backtests[0].PValue < 0.01);
        Assert.Contains("Есть сигнал", ReportText.Verdict(rep));
        Assert.True(rep.PredictorCheck.HitRate > 0.09, $"{rep.PredictorCheck}");
    }

    [Fact]
    public void HypothesisUsesOnlyNewData()
    {
        var spins = Generate(3000, (_, r) => r.Next(37), 1);
        var created = spins[1500].Time;
        var rep = Analyzer.Analyze(spins, WheelType.European, [new Hypothesis(19, 19, created)]);
        var h = rep.Hypotheses[0];
        int expected = Transitions.From(spins).Count(t => t.Time > created && t.From == 19);
        Assert.Equal(expected, h.Trials);
        Assert.NotEmpty(ReportText.Full(rep));
    }

    [Fact]
    public void PredictorAlwaysGivesThreeAndFindsPattern()
    {
        var empty = Predictor.Build([], WheelType.European);
        Assert.Empty(empty.Predict(null, null));
        Assert.Empty(empty.Predict(null, 5));

        var spins = Generate(3000, (p, r) => p == 19 && r.NextDouble() < 0.3 ? 19 : r.Next(37), 3);
        var model = Predictor.Build(spins, WheelType.European);
        var top = model.Predict(null, 19);
        Assert.Equal(3, top.Count);
        Assert.Equal(19, top[0].Number);
        Assert.Contains("после 19", top[0].Reason);
        Assert.NotEmpty(ReportText.Predictions(top, 37));
    }

    [Fact]
    public void FrequentNumberWithoutPairIsNotSuggested()
    {
        // 10 выпадает очень часто, но никогда сразу после 7 — после 7 его быть не должно.
        var t = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        int[] seq = [10, 10, 10, 10, 10, 7, 3, 10, 10, 10, 7, 3, 10, 10, 7, 22];
        var spins = seq.Select((n, i) => new Spin(t.AddSeconds(40 * i), n, 1, i > 0, SpinSource.Manual)).ToList();
        var top = Predictor.Build(spins, WheelType.European).Predict(10, 7);
        Assert.Equal([3, 22], top.Select(p => p.Number));
        Assert.DoesNotContain(top, p => p.Number == 10);
    }

    [Fact]
    public void PredictorOnFairWheelIsNearChance()
    {
        var spins = Generate(5000, (_, r) => r.Next(37), 11);
        var bt = Predictor.Backtest(spins, WheelType.European);
        Assert.InRange(bt.HitRate, 0.05, 0.11);
    }
}
