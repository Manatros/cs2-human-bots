namespace BotRandomizer;

// Repeatable random numbers: the same name and purpose always give the same value, in every session and on every PC.
internal static class Draw
{
    internal static double Uniform(string key)
    {
        // FNV-1a over UTF-16, then the SplitMix64 finish. string.GetHashCode changes with every start.
        ulong hash = 14695981039346656037;
        foreach (char c in key) hash = unchecked((hash ^ c) * 1099511628211);
        hash = unchecked((hash ^ (hash >> 30)) * 0xBF58476D1CE4E5B9);
        hash = unchecked((hash ^ (hash >> 27)) * 0x94D049BB133111EB);
        hash ^= hash >> 31;
        return ((hash >> 11) + 0.5) / (1UL << 53);
    }

    internal static double Normal(string key) => Quantile(Uniform(key));

    // Standard normal distribution, error below 1e-7 (Abramowitz and Stegun 26.2.17).
    internal static double Cdf(double z)
    {
        double t = 1.0 / (1.0 + 0.2316419 * Math.Abs(z));
        double tail = Math.Exp(-z * z / 2.0) / Math.Sqrt(2.0 * Math.PI)
            * t * (0.319381530 + t * (-0.356563782 + t * (1.781477937 + t * (-1.821255978 + t * 1.330274429))));
        return z >= 0 ? 1.0 - tail : tail;
    }

    // Inverse of Cdf (Acklam), relative error about 1e-9.
    internal static double Quantile(double p)
    {
        p = Math.Clamp(p, 1e-12, 1.0 - 1e-12);
        if (p < 0.02425) return Tail(Math.Sqrt(-2.0 * Math.Log(p)));
        if (p > 1.0 - 0.02425) return -Tail(Math.Sqrt(-2.0 * Math.Log(1.0 - p)));
        double q = p - 0.5, r = q * q;
        return (((((-39.69683028665376 * r + 220.9460984245205) * r - 275.9285104469687) * r + 138.3577518672690) * r - 30.66479806614716) * r + 2.506628277459239) * q
            / (((((-54.47609879822406 * r + 161.5858368580409) * r - 155.6989798598866) * r + 66.80131188771972) * r - 13.28068155288572) * r + 1.0);

        static double Tail(double q) =>
            (((((-0.007784894002430293 * q - 0.3223964580411365) * q - 2.400758277161838) * q - 2.549732539343734) * q + 4.374664141464968) * q + 2.938163982698783)
            / ((((0.007784695709041462 * q + 0.3224671290700398) * q + 2.445134137142996) * q + 3.754408661907416) * q + 1.0);
    }

    // Index into a list of weights for a value between 0 and 1. Returns the last index with a weight if rounding leaves a rest.
    internal static int Index(IReadOnlyList<double> weights, double u)
    {
        double rest = u * weights.Sum();
        int last = -1;
        for (int i = 0; i < weights.Count; i++)
        {
            if (weights[i] <= 0) continue;
            last = i;
            if (rest < weights[i]) return i;
            rest -= weights[i];
        }
        return last;
    }
}
