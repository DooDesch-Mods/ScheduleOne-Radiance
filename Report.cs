using System.Runtime.CompilerServices;
using System.Text;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.GameTime;
using Snitch.Api;
using UnityEngine;

namespace Radiance;

/// <summary>
/// What a report about the picture needs and Snitch cannot know: the steps the player chose, what the card refused, and where
/// and when the player is looking. Shown in Snitch's panel of Radiance and written into its report. Nothing happens without Snitch.
/// </summary>
internal static class Report
{
    internal static void Offer(bool runs, string why)
    {
        var panel = Profiler.RegisterPanel("Radiance", "Radiance");
        if (runs) panel.Text(() => Describe(why));
        else panel.Text(() => "off: " + why);
    }

    // Names parts of the game, so it must not be looked at on a version Radiance does not run on.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Describe(string note)
    {
        var text = new StringBuilder();
        Line(text, "Version", () => DooDesch.ModVersion.Current + (note == null ? "" : ", " + note));
        Line(text, "Settings", Options.Describe);
        Line(text, "Working now", Lab.State);
        Line(text, "Renderer hook", () => Carrier.HookState);
        Line(text, "Shaders", () => Core.Shaders.Count == 0 ? "not loaded yet" : Core.Unsupported.Count == 0
            ? $"all {Core.Shaders.Count} supported" : "NOT supported on this card: " + string.Join(", ", Core.Unsupported));
        Line(text, "Compute shaders", () => SystemInfo.supportsComputeShaders ? "supported" : "NOT supported on this card");
        if (!Lab.InWorld || Camera.main == null) return text.ToString();
        Line(text, "Place", () =>
        {
            var at = Camera.main.transform;
            return FormattableString.Invariant($"{at.position.x:0.0}, {at.position.y:0.0}, {at.position.z:0.0}, looking {at.eulerAngles.y:0} degrees, up/down {at.eulerAngles.x:0}");
        });
        Line(text, "Game time", () => NetworkSingleton<TimeManager>.Instance.CurrentTime.ToString("0000").Insert(2, ":"));
        Line(text, "Weather", Rain.Describe);
        return text.ToString();
    }

    private static void Line(StringBuilder text, string name, Func<string> read)
    {
        string value;
        try { value = read(); }
        catch (Exception e) { value = "not readable, " + e.GetType().Name + " " + e.Message.Split('\n')[0]; }
        text.Append(name).Append(": ").Append(value).Append('\n');
    }
}
