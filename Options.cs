using DooDesch.Localization;
using MelonLoader;

namespace Radiance;

/// <summary>
/// What the player has chosen: a step for the light, a step for the reflections, and the film look on or off. The overall
/// step is not stored, it follows from the three, so it can never contradict them.
///
/// The values live in MelonPreferences and are only set here. Saving at once would wake the listeners of every installed
/// mod; MelonLoader writes the file when the game closes. The game's own settings are never written.
/// </summary>
internal static class Options
{
    /// <summary>Behind the steps of <see cref="Levels.Names"/>: the three parts do not match any overall step.</summary>
    internal const int Custom = 5;
    private const int Standard = 1;

    private static MelonPreferences_Entry<string> _light, _mirror;
    private static MelonPreferences_Entry<bool> _film;

    /// <summary>Raised after every change, also one from the console.</summary>
    internal static event Action Changed;

    internal static void Init()
    {
        var c = MelonPreferences.CreateCategory("Radiance", "Radiance");
        string steps = string.Join(", ", Levels.Names);
        _light = c.CreateEntry("Light", Levels.Names[Standard], "Light", "Light that bounces off surfaces: " + steps);
        _mirror = c.CreateEntry("Reflections", Levels.Names[Standard], "Reflections", "Traced reflections: " + steps);
        _film = c.CreateEntry("FilmLook", true, "Film look", "Exposure, contrast and glow like a camera");
        Core.Log.Msg("options: " + Describe());
    }

    private static int Step(MelonPreferences_Entry<string> e)
    {
        int at = Array.FindIndex(Levels.Names, n => n.Equals((e.Value ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
        if (at >= 0) return at;
        Core.Log.Warning($"options: '{e.Value}' is no step for {e.Identifier}, taking {Levels.Names[Standard]}");
        e.Value = Levels.Names[Standard];
        return Standard;
    }

    internal static int Light { get => Step(_light); set => Change(value, Mirror, Film); }
    internal static int Mirror { get => Step(_mirror); set => Change(Light, value, Film); }
    internal static bool Film { get => _film.Value; set => Change(Light, Mirror, value); }

    internal static int Overall
    {
        get => Light == Mirror && Film == (Light > 0) ? Light : Custom;
        set { if (value >= 0 && value < Custom) Change(value, value, value > 0); }
    }

    internal static bool Any => Light > 0 || Mirror > 0 || Film;

    private static void Change(int light, int mirror, bool film)
    {
        light = Math.Clamp(light, 0, Levels.Names.Length - 1);
        mirror = Math.Clamp(mirror, 0, Levels.Names.Length - 1);
        _light.Value = Levels.Names[light];
        _mirror.Value = Levels.Names[mirror];
        _film.Value = film;
        Core.Log.Msg("options: " + Describe());
        Lab.Follow();
        Changed?.Invoke();
    }

    internal static string Describe() => $"light {Levels.Names[Light]}, reflections {Levels.Names[Mirror]}, film look {(Film ? "on" : "off")}, overall {(Overall == Custom ? "custom" : Levels.Names[Overall])}";

    internal static string Name(int step) => step switch
    {
        0 => L10n.T("Off"), 1 => L10n.T("Low"), 2 => L10n.T("Medium"), 3 => L10n.T("High"), 4 => L10n.T("Ultra"), _ => L10n.T("Custom"),
    };
}
