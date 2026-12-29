using System.Diagnostics;
using System.Globalization;
using UnityEngine;
using UnityEngine.Rendering;

namespace Radiance;

/// <summary>
/// Compares settings in the same spot and the same run, taking turns so that a drift of the machine hits all alike.
/// "off" is the game without the effect. Writes one line per setting: median, 99th percentile and mean frame time.
/// </summary>
internal static class Bench
{
    internal static System.Collections.IEnumerator Run(string[] a)
    {
        int frames = int.Parse(a[0]), rounds = int.Parse(a[1]);
        var cases = a.Skip(2).Select(c =>
        {
            var parts = c.Split('=', 2);
            var set = parts.Length < 2 ? Array.Empty<(string, float)>() : parts[1].Split(',').Select(v => v.Split(':')).Select(v => (v[0], float.Parse(v[1], CultureInfo.InvariantCulture))).ToArray();
            return (Name: parts[0], Set: set, Times: new List<double>());
        }).ToArray();
        int vsync = QualitySettings.vSyncCount, limit = Application.targetFrameRate;
        bool on = Lab.On;
        var before = Lab.Values.ToDictionary(v => v.Key, v => v.Value);
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        for (int r = 0; r < rounds; r++)
            foreach (var c in cases)
            {
                foreach (var v in before) Lab.Values[v.Key] = v.Value;
                Lab.On = !c.Name.StartsWith("off");
                foreach (var (name, value) in c.Set) if (name == "level") Levels.Set((int)value, (int)value); else Lab.Values[name] = value;
                for (int i = 0; i < 30; i++) yield return null;
                long last = Stopwatch.GetTimestamp();
                int first = c.Times.Count;
                for (int i = 0; i < frames; i++)
                {
                    yield return null;
                    long now = Stopwatch.GetTimestamp();
                    c.Times.Add((now - last) * 1000.0 / Stopwatch.Frequency);
                    last = now;
                }
                // Each round on its own: the machine gets slower and faster while this runs, so a step is only compared with
                // the rounds right beside it.
                var round = c.Times.Skip(first).OrderBy(t => t).ToList();
                Lab.Say(string.Format(CultureInfo.InvariantCulture, "round;{0};{1};{2:0.000}", r, c.Name, round[round.Count / 2]));
            }
        foreach (var v in before) Lab.Values[v.Key] = v.Value;
        Lab.On = on;
        QualitySettings.vSyncCount = vsync;
        Application.targetFrameRate = limit;
        foreach (var c in cases)
        {
            c.Times.Sort();
            double At(double q) => c.Times[(int)(q * (c.Times.Count - 1))];
            Lab.Say(string.Format(CultureInfo.InvariantCulture, "bench;{0};{1:0.000};{2:0.000};{3:0.000};{4}", c.Name, At(0.5), At(0.99), c.Times.Average(), c.Times.Count));
        }
        Lab.Say("bench done");
    }
}
