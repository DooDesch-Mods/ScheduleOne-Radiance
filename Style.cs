using System.Text.RegularExpressions;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Radiance;

/// <summary>
/// The two looks. "game" keeps the brightness and the surfaces of the game, "unreal" goes for contrast: film curve and
/// bloom, polished floors, lamps with real shadows, signs that light their surroundings. What it changes on materials
/// and lamps of the game goes back when the look or the effect is switched off.
/// </summary>
internal static class Style
{
    private static readonly Dictionary<string, (float Game, float Unreal)> Values = new()
    {
        ["even"] = (1, 0.5f), ["fill"] = (0.15f, 0.16f), ["contact"] = (0.7f, 0.9f), ["fillin"] = (0.15f, 1.1f), ["giin"] = (1, 2.5f), ["coat"] = (0.6f, 0.9f), ["gigain"] = (1, 1.6f),
        ["glow"] = (1, 16), ["grade"] = (0, 1), ["exposure"] = (1, 1), ["bloom"] = (0, 0), ["auto"] = (0, 0), ["vivid"] = (1, 1.08f), ["sun"] = (1, 1.45f), ["warm"] = (0, 1), ["hue"] = (0.6f, 0.85f), ["hot"] = (1, 1.5f), ["torch"] = (1, 35), ["torchin"] = (1, 22), ["torchday"] = (1, 15), ["streak"] = (1, 2), ["lamp"] = (1, 4), ["polish"] = (0, 1), ["lampshadow"] = (0, 0),
    };

    /// <summary>
    /// The smoothness that marks a polished material. The shaders make floors with it shine and leave walls matt. It is low,
    /// because the lamps of the game see it too and a higher one puts bright spots on the walls.
    /// </summary>
    private const float Mark = 0.425f;
    private static readonly Regex Floors = new("concrete|tile|marble|checker|linoleum|floor|parquet|plank|laminate", RegexOptions.IgnoreCase);
    private static readonly Regex Outside = new("sidewalk|parking|dock|fence|road|court|ramp|roof|brick|carpet|path|trim|grime|decal", RegexOptions.IgnoreCase);
    // Roofs are seen at a flat angle. Polished, they would show the blue of the sky instead of their own colour.
    private static readonly Regex Metals = new("^metal_|^metal (?!warehouse)|dullgold", RegexOptions.IgnoreCase);

    private static readonly Dictionary<int, (Material M, float Before)> Changed = new();
    private static readonly HashSet<int> Seen = new();
    private static readonly Dictionary<int, (Light L, LightShadows Before, float Near, float Strength)> Shaded = new();
    private static float _next;

    internal static void Set(string name)
    {
        bool unreal = name == "unreal";
        foreach (var (key, v) in Values) Lab.Values[key] = unreal ? v.Unreal : v.Game;
        _next = 0;
    }

    internal static float Of(string key) => Lab.V("grade") > 0 ? Values[key].Unreal : Values[key].Game;

    /// <summary>
    /// Takes exposure, curve and bloom out again. The stronger sun goes too: only the curve keeps bright walls from burning out.
    /// </summary>
    internal static void WithoutFilm()
    {
        foreach (string key in new[] { "grade", "exposure", "bloom", "auto", "vivid", "sun", "warm" }) Lab.Values[key] = Values[key].Game;
    }

    internal static void Tick(bool on, Vector3 at)
    {
        if (Time.unscaledTime < _next) return;
        _next = Time.unscaledTime + 1;
        try
        {
            if (on && Lab.V("polish") > 0) Polish(); else Restore();
            Shade(on ? (int)Lab.V("lampshadow") : 0, at);
        }
        catch (Exception e) { _next = float.MaxValue; Core.Log.Error("style: floors and lamps cannot be changed, that part stays off: " + e); }
    }

    /// <summary>1 under a roof, 0 under the open sky, softly in between. Rooms are lit by a few weak lamps and get more of their light back.</summary>
    internal static float Inside { get; private set; }
    private static float _roof, _looked;
    private static readonly Vector3[] Upwards = { new(0, 1, 0), new(0.5f, 1, 0.2f), new(-0.5f, 1, -0.2f), new(0.2f, 1, -0.5f), new(-0.2f, 1, 0.5f) };

    internal static void Roof(Vector3 at)
    {
        if (Time.unscaledTime - _looked > 0.25f)
        {
            _looked = Time.unscaledTime;
            int hits = 0;
            foreach (var d in Upwards) if (Physics.Raycast(at + new Vector3(0, 0.3f, 0), d, 25, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) hits++;
            _roof = Mathf.Clamp01((hits - 2) / 2f);
        }
        Inside = Mathf.MoveTowards(Inside, _roof, Time.unscaledDeltaTime);
    }

    private static Light _sun;
    private static float _sunBefore;
    private static Color _sunColor;

    /// <summary>
    /// The sun is stronger for the picture of the player's camera only, and warmer while it stands low. High up it keeps the
    /// white of the game: the game raises the saturation of the finished picture by a third, so even a slight tint turns white
    /// walls and road lines yellow. The game sets and reads its strength for the time of day, so it gets its own value back as
    /// soon as the camera is through.
    /// </summary>
    internal static void SunUp()
    {
        float gain = Lab.V("sun");
        SunBack();
        // The moon stays as the game has it, nights are meant to be dark.
        if (gain == 1 || !Scene.Day) return;
        _sun = Scene.Sun; _sunBefore = _sun.intensity; _sunColor = _sun.color;
        _sun.intensity = _sunBefore * gain;
        float low = Low * Lab.V("warm");
        _sun.color = new Color(_sunColor.r, _sunColor.g * Mathf.Lerp(1, 0.96f, low), _sunColor.b * Mathf.Lerp(Lab.V("noon"), 0.84f, low), _sunColor.a);
    }

    /// <summary>1 while the sun is at most 12 degrees above the horizon, 0 from 35 degrees on.</summary>
    private static float Low
    {
        get
        {
            float up = Mathf.Asin(Mathf.Clamp(-_sun.transform.forward.y, -1, 1)) * Mathf.Rad2Deg;
            return 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(12, 35, up));
        }
    }

    internal static void SunBack()
    {
        if (_sun != null) { _sun.intensity = _sunBefore; _sun.color = _sunColor; }
        _sun = null;
    }

    private static void Polish()
    {
        int before = Changed.Count;
        foreach (var m in Scene.Known.Values)
        {
            if (m == null || !Seen.Add(m.GetInstanceID()) || !m.HasProperty("_Smoothness")) continue;
            float now = m.GetFloat("_Smoothness");
            bool metal = Metals.IsMatch(m.name), floor = Floors.IsMatch(m.name) && !Outside.IsMatch(m.name);
            if (now > 0.45f || (!metal && !floor)) continue;
            // A map would scale the mark, and the shaders would no longer know it.
            if (floor && m.HasProperty("_MetallicGlossMap") && m.GetTexture("_MetallicGlossMap") != null) continue;
            Changed[m.GetInstanceID()] = (m, now);
            m.SetFloat("_Smoothness", metal ? 0.62f : Mark);
        }
        if (Changed.Count != before) Core.Log.Msg($"style: {Changed.Count} floors and metals polished: " + string.Join(", ", Changed.Values.Skip(before).Take(25).Select(c => c.M.name)));
    }

    private static void Restore()
    {
        if (Changed.Count == 0) return;
        foreach (var (m, before) in Changed.Values) if (m != null) m.SetFloat("_Smoothness", before);
        Core.Log.Msg($"style: {Changed.Count} materials are as before");
        Changed.Clear(); Seen.Clear();
    }

    // Lamps the game shades itself. It takes the shadow away when they are far off, so the lamp alone does not tell.
    private static readonly Dictionary<int, bool> OwnShade = new();
    private static bool ShadedByGame(Light l)
    {
        int id = l.GetInstanceID();
        return OwnShade.TryGetValue(id, out bool own) ? own : OwnShade[id] = l.GetComponent<Il2CppScheduleOne.Lighting.LightShadowLOD>() != null;
    }

    // The closest downlights without a shadow get one. Lamps that shine to almost all sides are left out: one
    // shadow picture cannot cover them.
    private static void Shade(int count, Vector3 at)
    {
        var want = new Dictionary<int, Light>();
        if (count > 0)
            foreach (var l in Lamps.Nearby.Where(l => l != null && l.isActiveAndEnabled && l.type == LightType.Spot && l.range >= 4 && l.intensity > 0.5f && l.spotAngle <= 165 && (l.shadows == LightShadows.None || Shaded.ContainsKey(l.GetInstanceID())) && !ShadedByGame(l))
                         .Select(l => (L: l, Away: Vector3.Distance(l.transform.position, at))).Where(l => l.Away < 40).OrderBy(l => l.Away).Take(count))
                want[l.L.GetInstanceID()] = l.L;
        foreach (var (id, s) in Shaded.ToArray())
        {
            if (want.ContainsKey(id)) continue;
            if (s.L != null) { s.L.shadows = s.Before; s.L.shadowNearPlane = s.Near; s.L.shadowStrength = s.Strength; }
            Shaded.Remove(id);
        }
        foreach (var (id, l) in want)
        {
            if (Shaded.ContainsKey(id)) continue;
            Shaded[id] = (l, l.shadows, l.shadowNearPlane, l.shadowStrength);
            // The housing right at the lamp must not throw a shadow, or the lamp would go dark.
            l.shadowNearPlane = 0.5f; l.shadowStrength = 0.9f; l.shadows = LightShadows.Soft;
        }
    }

    internal static string Describe() => $"inside {Inside:0.0}, {Changed.Count} polished materials, {Shaded.Count} lamps with shadows";
}
