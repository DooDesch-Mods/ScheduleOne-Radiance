using System.Diagnostics;

namespace Radiance;

/// <summary>Processor time of the parts, as the mean over the frames since the last question.</summary>
internal static class Cost
{
    private static readonly SortedDictionary<string, (double Sum, double Worst, int Count)> All = new();

    internal static void Time(string name, Action work)
    {
#if DEBUG
        long t0 = Stopwatch.GetTimestamp();
        work();
        double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        All.TryGetValue(name, out var c);
        All[name] = (c.Sum + ms, Math.Max(c.Worst, ms), c.Count + 1);
#else
        work();
#endif
    }

    internal static string Report()
    {
        string s = "cpu ms mean/worst: " + string.Join(", ", All.Select(c => $"{c.Key} {c.Value.Sum / c.Value.Count:0.00}/{c.Value.Worst:0.0}"));
        All.Clear();
        return s;
    }
}
