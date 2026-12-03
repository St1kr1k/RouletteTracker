namespace RouletteTracker.Core;

public static class StatMath
{
    private static readonly double[] Lanczos =
    [
        0.99999999999980993, 676.5203681218851, -1259.1392167224028, 771.32342877765313,
        -176.61502916214059, 12.507343278686905, -0.13857109526572012, 9.9843695780195716e-6,
        1.5056327351493116e-7,
    ];

    public static double LogGamma(double x)
    {
        if (x < 0.5) return Math.Log(Math.PI / Math.Abs(Math.Sin(Math.PI * x))) - LogGamma(1 - x);
        x -= 1;
        double a = Lanczos[0];
        double t = x + 7.5;
        for (int i = 1; i < Lanczos.Length; i++) a += Lanczos[i] / (x + i);
        return 0.5 * Math.Log(2 * Math.PI) + (x + 0.5) * Math.Log(t) - t + Math.Log(a);
    }

    public static double LogChoose(int n, int k) => LogGamma(n + 1) - LogGamma(k + 1) - LogGamma(n - k + 1);

    /// <summary>P(X ≥ k), X ~ Binomial(n, p).</summary>
    public static double BinomialUpperTail(int k, int n, double p)
    {
        if (k <= 0) return 1;
        if (k > n) return 0;
        double lp = Math.Log(p), lq = Math.Log(1 - p), sum = 0;
        for (int i = k; i <= n; i++) sum += Math.Exp(LogChoose(n, i) + i * lp + (n - i) * lq);
        return Math.Min(1, sum);
    }

    /// <summary>P(χ² ≥ x) при df степенях свободы.</summary>
    public static double ChiSquareSurvival(double x, int df) => x <= 0 ? 1 : GammaQ(df / 2.0, x / 2.0);

    private static double GammaQ(double a, double x)
    {
        if (x < a + 1) return 1 - GammaPSeries(a, x);
        return GammaQFraction(a, x);
    }

    private static double GammaPSeries(double a, double x)
    {
        double ap = a, sum = 1 / a, del = sum;
        for (int n = 0; n < 1000; n++)
        {
            ap += 1;
            del *= x / ap;
            sum += del;
            if (Math.Abs(del) < Math.Abs(sum) * 1e-15) break;
        }
        return sum * Math.Exp(-x + a * Math.Log(x) - LogGamma(a));
    }

    private static double GammaQFraction(double a, double x)
    {
        const double tiny = 1e-300;
        double b = x + 1 - a, c = 1 / tiny, d = 1 / b, h = d;
        for (int i = 1; i < 1000; i++)
        {
            double an = -i * (i - a);
            b += 2;
            d = an * d + b; if (Math.Abs(d) < tiny) d = tiny;
            c = b + an / c; if (Math.Abs(c) < tiny) c = tiny;
            d = 1 / d;
            double del = d * c;
            h *= del;
            if (Math.Abs(del - 1) < 1e-15) break;
        }
        return Math.Exp(-x + a * Math.Log(x) - LogGamma(a)) * h;
    }

    /// <summary>
    /// Поправка Бенджамини–Хохберга. <paramref name="totalHypotheses"/> — сколько всего гипотез
    /// проверялось (включая пары, которых ни разу не было: для них p = 1).
    /// </summary>
    public static double[] BenjaminiHochberg(IReadOnlyList<double> p, int totalHypotheses)
    {
        var order = Enumerable.Range(0, p.Count).OrderBy(i => p[i]).ToArray();
        var q = new double[p.Count];
        double running = 1;
        for (int r = order.Length - 1; r >= 0; r--)
        {
            int i = order[r];
            running = Math.Min(running, p[i] * totalHypotheses / (r + 1));
            q[i] = Math.Min(1, running);
        }
        return q;
    }
}
