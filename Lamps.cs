using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Weather;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Radiance;

/// <summary>
/// The lamps of the game. Those that stand still go into the voxels, where their light builds up over some frames. Those that
/// move or flicker, the player's flashlight always, are "hot": they are traced anew every frame, so their light never trails.
/// </summary>
internal static class Lamps
{
    internal const int Most = 64, MostHot = 4;

    private sealed class Lamp
    {
        internal Light L; internal Transform T; internal OptimizedLight Opt;
        internal Vector3 At, Forward; internal Vector4 Color; internal float Power, Range, Outer, Inner, HotUntil;
        internal int Layers; internal bool Torch, Near, On, Known, Spot, Shaded, Vehicle;
    }

    private static readonly List<Lamp> All = new(), Close = new();
    private static readonly HashSet<int> Ids = new();
    private static readonly Il2CppStructArray<Vector4> At = new(Most), Tint = new(Most), Dir = new(Most), Cone = new(Most);
    private static readonly Il2CppStructArray<Vector4> HotAt = new(MostHot), HotTint = new(MostHot), HotDir = new(MostHot), HotCone = new(MostHot);
    private static int _count, _hot, _turn, _hidden;
    private static bool _all;
    private static float _listed;
    private static Il2CppArrayBase<Light> _found;
    private static int _foundAt, _sorted;
    private static readonly List<Lamp> Hots = new();

    internal static int Known => All.Count;
    internal static int HotCount => _hot;
    internal static IEnumerable<Light> Nearby => Close.Where(l => l.L != null).Select(l => l.L);

    internal static void Collect(IEnumerable<Light> lights)
    {
        All.Clear(); Close.Clear(); Ids.Clear(); _count = _hot = 0;
        foreach (var l in lights) Add(l);
        _listed = Time.unscaledTime;
    }

    private static void Add(Light l)
    {
        if (l == null || l.type == LightType.Directional || !Ids.Add(l.GetInstanceID())) return;
        var parent = l.transform.parent;
        All.Add(new Lamp
        {
            L = l, T = l.transform, Opt = l.GetComponent<OptimizedLight>(),
            Torch = l.name.Contains("Flashlight") || (parent != null && parent.name.Contains("Flashlight")),
            Vehicle = l.GetComponentInParent<Il2CppScheduleOne.Vehicles.LandVehicle>() != null,
        });
    }

    /// <summary>
    /// Whether the lamp is meant to shine. The game switches lamps off that the camera cannot see, but their light still comes
    /// around the corner.
    /// </summary>
    private static bool Shines(Lamp a, out float power)
    {
        power = a.L.intensity;
        if (a.L.isActiveAndEnabled) return power > 0.001f;
        if (Lab.V("culled") <= 0 || a.Opt == null || !a.Opt.IsCulled || !a.Opt.Enabled || a.Opt.DisabledForOptimization || !a.L.gameObject.activeInHierarchy) return false;
        power = a.Opt.Intensity;
        return power > 0.001f;
    }

    private static void Read(Lamp a)
    {
        bool on = Shines(a, out float power);
        if (on)
        {
            Vector3 at = a.T.position, forward = a.T.forward;
            bool changed = a.Known && a.On && ((at - a.At).sqrMagnitude > 0.0004f || Vector3.Dot(forward, a.Forward) < 0.9998f || Mathf.Abs(power - a.Power) > 0.08f * Mathf.Max(power, a.Power));
            if (changed || a.Torch) a.HotUntil = Time.unscaledTime + 1;
            var c = a.L.color.linear * power;
            if (a.L.useColorTemperature) c *= Mathf.CorrelatedColorTemperatureToRGB(a.L.colorTemperature);
            a.Spot = a.L.type == LightType.Spot;
            a.At = at; a.Forward = forward; a.Power = power; a.Range = a.L.range; a.Shaded = a.L.shadows != LightShadows.None;
            a.Color = new Vector4(c.r, c.g, c.b, a.Spot ? 1 : 0);
            a.Outer = Mathf.Cos(a.L.spotAngle * 0.5f * Mathf.Deg2Rad); a.Inner = Mathf.Cos(a.L.innerSpotAngle * 0.5f * Mathf.Deg2Rad);
            a.Layers = a.L.renderingLayerMask & 7;
            a.Known = true;
        }
        a.On = on;
    }

    /// <summary>Looks at every lamp in the next frame, for a camera that is suddenly somewhere else.</summary>
    internal static void LookAtAll() => _all = true;

    /// <summary>Once per frame. Asking the engine is slow, so far lamps take turns and near ones are read in one frame out of twelve or more.</summary>
    internal static void Tick(Vector3 cam)
    {
        if (All.Count == 0) return;
        if (_found == null && Time.unscaledTime - _listed > 20)
        {
            // Cars and lamps that came into the world since. Looked through in small parts, all at once is a stutter.
            _listed = Time.unscaledTime;
            _found = Object.FindObjectsByType<Light>(FindObjectsSortMode.None);
            _foundAt = 0;
        }
        for (int i = 0; _found != null && i < 25; i++)
        {
            if (_foundAt >= _found.Length) { _found = null; All.RemoveAll(l => l.L == null); break; }
            var l = _found[_foundAt++];
            if (l != null && !Ids.Contains(l.GetInstanceID())) Add(l);
        }
        for (int i = Mathf.Min(All.Count, _all || Close.Count == 0 ? All.Count : All.Count / 60 + 1); i > 0; i--)
        {
            var a = All[_turn++ % All.Count];
            if (a.L == null) continue;
            bool near = a.Torch || Vector3.Distance(a.T.position, cam) - a.L.range < 60;
            if (near && !a.Near) { Close.Add(a); Read(a); }
            if (!near && a.Near) Close.Remove(a);
            a.Near = near;
        }
        int turn = Time.frameCount;
        bool more = _all;
        _all = false;
        int every = Mathf.Max(1, (int)Lab.V("lampturn"));
        foreach (var a in Close)
        {
            bool was = a.HotUntil > Time.unscaledTime;
            if (!was && !a.Torch && turn++ % every != 0) continue;
            if (a.L == null) { a.On = false; more = true; continue; }
            bool on = a.On;
            Read(a);
            more |= a.On != on || a.HotUntil > Time.unscaledTime != was;
        }
        if (more || --_sorted <= 0) { _sorted = every; Fill(cam); }
        else for (int i = 0; i < _hot; i++) PutHot(i);
    }

    private static void Fill(Vector3 cam)
    {
        Close.RemoveAll(l => l.L == null);
        var on = Close.Where(l => l.On).OrderBy(l => l.Torch ? -1000 : Vector3.Distance(l.At, cam) - l.Range).ToList();
        // Rays are few. With the flashlight on they are not spent on a fire across the street.
        bool torch = on.Count > 0 && on[0].Torch;
        var hot = Lab.V("sparks") > 0 && Lab.V("hot") > 0 ? on.Where(l => l.HotUntil > Time.unscaledTime && Vector3.Distance(l.At, cam) < l.Range + (torch ? 6 : 25)).Take(MostHot).ToList() : new List<Lamp>();
        Hots.Clear(); Hots.AddRange(hot);
        _hot = hot.Count;
        for (int i = 0; i < _hot; i++) PutHot(i);
        _count = 0; _hidden = 0;
        foreach (var l in on)
        {
            if (_count == Most) break;
            if (hot.Contains(l)) continue;
            Put(At, Tint, Dir, Cone, _count, l);
            Cone[_count++] = new Vector4(l.Inner, l.Shaded ? 1 : 0, l.Layers, 0);
            if (!l.L.enabled) _hidden++;
        }
    }

    private static void PutHot(int i)
    {
        var l = Hots[i];
        Put(HotAt, HotTint, HotDir, HotCone, i, l);
        // The flashlight of the game is weak and most ground is dark, so what it throws back is given more strength, as Unreal's
        // Indirect Lighting Intensity does for a single lamp.
        if (l.Torch) { var c = HotTint[i]; float k = Mathf.Lerp(Lab.V(Scene.Day ? "torchday" : "torch"), Lab.V("torchin"), Style.Inside); HotTint[i] = new Vector4(c.x * k, c.y * k, c.z * k, c.w); }
        // The way out of its own housing, which the ray must not take for a wall.
        HotCone[i] = new Vector4(l.Inner, 0, l.Layers, l.Vehicle ? 1.2f : 0.4f);
    }

    private static void Put(Il2CppStructArray<Vector4> at, Il2CppStructArray<Vector4> tint, Il2CppStructArray<Vector4> dir, Il2CppStructArray<Vector4> cone, int i, Lamp l)
    {
        at[i] = new Vector4(l.At.x, l.At.y, l.At.z, l.Range);
        tint[i] = l.Color;
        dir[i] = new Vector4(l.Forward.x, l.Forward.y, l.Forward.z, l.Outer);
    }

    internal static void Bind(CommandBuffer cmd, ComputeShader cs)
    {
        cmd.SetComputeVectorArrayParam(cs, Scene.Id("_LampAt"), At);
        cmd.SetComputeVectorArrayParam(cs, Scene.Id("_LampColor"), Tint);
        cmd.SetComputeVectorArrayParam(cs, Scene.Id("_LampDir"), Dir);
        cmd.SetComputeVectorArrayParam(cs, Scene.Id("_LampCone"), Cone);
        cmd.SetComputeIntParam(cs, "_Lamps", _count);
    }

    internal static void BindHot(CommandBuffer cmd, ComputeShader cs)
    {
        cmd.SetComputeVectorArrayParam(cs, Scene.Id("_HotAt"), HotAt);
        cmd.SetComputeVectorArrayParam(cs, Scene.Id("_HotColor"), HotTint);
        cmd.SetComputeVectorArrayParam(cs, Scene.Id("_HotDir"), HotDir);
        cmd.SetComputeVectorArrayParam(cs, Scene.Id("_HotCone"), HotCone);
        cmd.SetComputeIntParam(cs, "_HotLamps", _hot);
    }

    internal static string Describe() => $"{_count} lamps near ({_hidden} switched off by the game's culling), {_hot} hot: {string.Join(", ", Hots.Where(l => l.L != null).Select(l => $"{l.T.parent?.name}/{l.L.name} at {l.At} range {l.Range} strength {l.Power} layers {l.Layers}"))}";
}

/// <summary>How wet the ground is. The game knows the rain but no ground of it looks wet.</summary>
internal static class Rain
{
    private static float _falls, _next;
    private static bool _said;
    internal static float Wet { get; private set; }

    internal static void Tick()
    {
        if (Time.unscaledTime > _next)
        {
            _next = Time.unscaledTime + 0.5f;
            try
            {
                var world = NetworkSingleton<EnvironmentManager>.InstanceExists ? NetworkSingleton<EnvironmentManager>.Instance : null;
                int at = world == null ? -1 : world._targetWeatherVolumeIndex;
                _falls = at >= 0 && at < world._activeWeatherVolumes.Count ? Mathf.Clamp01(world._activeWeatherVolumes[at].WeatherProfile.Conditions.Rainy) : 0;
            }
            catch (Exception e)
            {
                _falls = 0;
                if (!_said) Core.Log.Error("rain: the weather cannot be read, the ground stays dry: " + e);
                _said = true;
            }
        }
        // Wet within a few seconds, dry again after a minute.
        Wet = Lab.V("rainnow") >= 0 ? Lab.V("rainnow") : Mathf.MoveTowards(Wet, _falls, Time.deltaTime * (_falls > Wet ? 0.15f : 0.016f));
    }

    internal static string Describe() => FormattableString.Invariant($"rain {_falls:0.00}, ground wet {Wet:0.00}");
}
