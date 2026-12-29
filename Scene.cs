using System.Diagnostics;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Radiance;

/// <summary>
/// The surroundings as three nested voxel boxes on the graphics card, redrawn piece by piece from the game's own
/// renderers. Nothing is prepared by hand, so whatever players or mods build is in it after the next round.
/// </summary>
internal static class Scene
{
    internal const int Levels = 3, Side = 128, Tall = 64, Brick = 4;
    private static readonly float[] Size = { 0.25f, 0.5f, 1f };

    private sealed class Paint { internal Texture Map, GlowMap; internal Vector4 St; internal Color Color, Glow; internal float Cut, Flat; internal bool Solid; }
    private sealed class Piece { internal Renderer R; internal Vector3 Min, Max; internal Paint[] Paints; internal int[] Mats; internal int Layers; internal bool Moves, Skin, Fast; }
    internal sealed class Pane { internal Renderer R; internal Vector3 Min, Max; internal int Parts, Part, Clear; internal bool Water, Sea, Moves, Coat, Drawn = true; }

    private static readonly List<Piece> Pieces = new();
    internal static readonly List<Pane> Panes = new();
    private static readonly Dictionary<int, Paint> Paints = new();
    private static readonly HashSet<string> Skipped = new() { "TransparentFX", "UI", "Player", "Viewmodel", "Temporary", "Overlay", "Invisible", "RuntimePreviewGeneration", "Grass", "VehicleBlocker", "PlayerBlocker", "NPCTrigger", "Sky" };

    internal static RenderTexture Draft, Surface, Full, Bricks, Stored, Dummy;
    internal static readonly Vector4[] Box = new Vector4[Levels];
    private static readonly Vector4[] _old = new Vector4[Levels];
    private static Material _voxelize;
    private static readonly CommandBuffer Cmd = new() { name = "Radiance scene" };

    private static int _level = -1, _next, _round;
    private static Vector4 _box;
    private static readonly List<Piece> Todo = new(), Movers = new();
    private static int _mover;
    private static readonly int[] _drawn = new int[Levels];
    private static readonly float[] _took = new float[Levels], _redrawn = new float[Levels];
    private static Vector3 _lastCam;
    private static float _started, _worst;
    internal static bool Ready;

    // After a jump of the camera nothing that was gathered around it is of use. The boxes are then filled one after the other
    // as fast as at the start, and the light in them starts as a mean over few passes and gets calmer with every one.
    private const float Settled = 12;
    private static int _fill;
    private static float _passes = 1, _filled, _rushed;

    /// <summary>True for about a second after a jump, while the light builds up.</summary>
    internal static bool Rushing => _fill < Levels || (_passes < Settled && Time.unscaledTime - _filled < 3);

    /// <summary>Starts over around the camera.</summary>
    internal static void Rush() { _fill = 0; _level = -1; _passes = 1; _rushed = Time.unscaledTime; }

    /// <summary>How many frames the picture may average over. While the light builds up, old frames would hold it back.</summary>
    internal static float Keep(float frames) => Rushing ? Mathf.Min(frames, 4 + _passes) : frames;
    internal static long Memory;
    /// <summary>What lights the sky right now: the sun by day, the moon by night. The game switches one off when the other comes on.</summary>
    internal static Light Sun;
    private static Light _moon;
    private static readonly List<Light> Skies = new();
    private static bool _noSky;

    /// <summary>True while the light of the sky is the sun and not the moon.</summary>
    internal static bool Day => Sun != null && (_moon == null || Sun.GetInstanceID() != _moon.GetInstanceID());

    /// <summary>Looks which of the two shines. Kept from the moment of loading, a world loaded at night would never see the sun.</summary>
    internal static void PickSun()
    {
        if (Sun != null && Sun.isActiveAndEnabled && Time.frameCount % 30 != 0) return;
        var now = RenderSettings.sun;
        if (now == null || !now.isActiveAndEnabled)
        {
            now = null;
            foreach (var l in Skies) if (l != null && l.isActiveAndEnabled && (now == null || l.intensity > now.intensity)) now = l;
        }
        if (now == null && !_noSky) Core.Log.Warning("scene: neither sun nor moon found, the sky lights nothing");
        _noSky = now == null;
        Sun = now;
    }

    internal static string Notes = "";

    private static ComputeShader Build => Core.Computes["LabBuild"];
    private static ComputeShader Relight => Core.Computes["LabRelight"];

    internal static RenderTexture Volume(string name, int x, int y, int z, GraphicsFormat format)
    {
        var rt = new RenderTexture(x, y, 0, format) { name = "Radiance " + name, dimension = TextureDimension.Tex3D, volumeDepth = z, enableRandomWrite = true, filterMode = FilterMode.Point, useMipMap = false, hideFlags = HideFlags.HideAndDontSave };
        if (!rt.Create()) throw new InvalidOperationException("volume " + name + " could not be made");
        return rt;
    }

    internal static void Begin()
    {
        if (Draft != null) return;
        _voxelize = Core.Material("Hidden/Radiance/Voxelize");
        Draft = Volume("draft", Side * 6, Tall, Side, GraphicsFormat.R32_UInt);
        Surface = Volume("surface", Side * 6, Tall * Levels, Side, GraphicsFormat.R32_UInt);
        Stored = Volume("light", Side * 6, Tall * Levels, Side, GraphicsFormat.R32_UInt);
        Full = Volume("full", Side, Tall * Levels, Side, GraphicsFormat.R8_UInt);
        Bricks = Volume("bricks", Side / Brick, Tall * Levels / Brick, Side / Brick, GraphicsFormat.R8_UInt);
        Dummy = new RenderTexture(Side * 2, Side * 2, 0, RenderTextureFormat.R8) { name = "Radiance raster", hideFlags = HideFlags.HideAndDontSave };
        Dummy.Create();
        long mb = (3L * Side * 6 * Tall * Side * 4 / 3 * (1 + 2 * Levels) + Side * Tall * Levels * Side) >> 20;
        Memory = mb;
        Core.Log.Msg($"scene: volumes made, {mb} MB");
        Collect();
    }

    /// <summary>Every material on the solid pieces, gathered while listing them: asking all renderers again takes too long.</summary>
    internal static readonly Dictionary<int, Material> Known = new();

    // ---- what there is -------------------------------------------------------------------------------------------

    internal static void Collect()
    {
        var clock = Stopwatch.StartNew();
        Pieces.Clear(); Movers.Clear(); Panes.Clear(); Switched.Clear();
        var coarse = new HashSet<int>();
        int groups = 0;
        try
        {
            foreach (var g in Object.FindObjectsOfType<LODGroup>())
            {
                var lods = g.GetLODs();
                if (lods.Length < 2) continue;
                groups++;
                var first = new HashSet<int>();
                foreach (var r in lods[0].renderers) if (r != null) first.Add(r.GetInstanceID());
                for (int i = 1; i < lods.Length; i++)
                    foreach (var r in lods[i].renderers) if (r != null && !first.Contains(r.GetInstanceID())) coarse.Add(r.GetInstanceID());
            }
        }
        catch (Exception e) { Core.Log.Warning("scene: LOD groups cannot be read, far models are drawn on top of near ones: " + e.Message); }
        var skip = Enumerable.Range(0, 32).Select(i => Skipped.Contains(LayerMask.LayerToName(i))).ToArray();
        int vehicle = LayerMask.NameToLayer("Vehicle"), door = LayerMask.NameToLayer("Door"), npc = LayerMask.NameToLayer("NPC"), water = LayerMask.NameToLayer("Water");
        int failed = 0;
        void Take(Renderer r, bool skin)
        {
            if (r == null || coarse.Contains(r.GetInstanceID())) return;
            int layer = r.gameObject.layer;
            if (skip[layer] || r.shadowCastingMode == ShadowCastingMode.ShadowsOnly) return;
            var b = r.bounds;
            Vector3 min = b.min, max = b.max, size = b.size;
            // Only the sea may be this large, the rest are sky domes and distant hulls.
            bool vast = size.x > 1500;
            if (size.sqrMagnitude < 0.01f) return;
            bool moves = skin || layer == vehicle || layer == door || layer == npc;
            var mats = r.sharedMaterials;
            var paints = new Paint[mats.Length];
            bool any = false, pane = false, wet = layer == water;
            int clear = 0; // one bit for each part that is glass or water: a house and its windows are often one mesh
            for (int i = 0; i < mats.Length; i++)
            {
                if (mats[i] == null) continue;
                paints[i] = Look(mats[i]);
                if (!skin) Known[mats[i].GetInstanceID()] = mats[i];
                any |= paints[i].Solid;
                if (!paints[i].Solid)
                {
                    string n = (mats[i].name + " " + mats[i].shader.name).ToLowerInvariant();
                    // The game knows two seas. The one it shows is a sheet of water like the ponds. The newer one has no renderer
                    // but a pass of its own, see Picture.Sea, and is switched off in 0.4.9f5.
                    if (n.Contains("water") && !n.Contains("particle")) { wet = true; pane = true; clear |= 1 << (i & 31); }
                    else if (n.Contains("glass") || n.Contains("window")) { pane = true; clear |= 1 << (i & 31); }
                }
            }
            if (vast && !(pane && wet)) return;
            if (pane && !skin && size.magnitude > 0.4f) Panes.Add(new Pane { R = r, Min = min, Max = max, Parts = mats.Length, Clear = clear, Water = wet, Sea = vast, Moves = moves });
            if (any && !vast) Pieces.Add(new Piece { R = r, Min = min, Max = max, Paints = paints, Mats = mats.Select(m => m == null ? 0 : m.GetInstanceID()).ToArray(), Layers = LayersOf(r), Moves = moves, Skin = skin });
        }
        foreach (var r in Object.FindObjectsOfType<MeshRenderer>()) { try { Take(r, false); } catch (Exception e) { if (failed++ == 0) Core.Log.Warning("scene: a renderer cannot be read: " + e.Message); } }
        foreach (var r in Object.FindObjectsOfType<SkinnedMeshRenderer>()) { try { Take(r, true); } catch (Exception e) { if (failed++ == 0) Core.Log.Warning("scene: a figure cannot be read: " + e.Message); } }
        Movers.AddRange(Pieces.Where(p => p.Moves));
        int coats = Coats();
        Sun = null;
        var lights = Object.FindObjectsOfType<Light>(true);
        Skies.Clear();
        foreach (var l in lights) if (l.type == LightType.Directional) Skies.Add(l);
        var sky = Object.FindObjectOfType<Il2CppScheduleOne.Weather.DayNightController>();
        _moon = sky != null ? sky._moonLight : null;
        if (_moon == null) Core.Log.Warning("scene: the moon is not found, its light is treated like that of the sun");
        PickSun();
        Lamps.Collect(lights);
        Switches();
        Notes = $"{Pieces.Count} pieces ({Pieces.Count(p => p.Moves)} moving), {Panes.Count} panes ({Panes.Count(p => p.Water)} water, {coats} painted bodies), {Lamps.Known} lamps, {Switched.Count} glowing parts that are switched, {Paints.Count} materials, {groups} LOD groups, {failed} unreadable, listed in {clock.ElapsedMilliseconds} ms";
        Core.Log.Msg("scene: " + Notes);
    }

    /// <summary>
    /// Matt car paint gets a clear coat. Most bodies of the game are glossy enough by themselves and those, like all that shine,
    /// chrome of other mods included, are left alone.
    /// </summary>
    private static int Coats()
    {
        int found = 0;
        try
        {
            foreach (var v in Object.FindObjectsOfType<Il2CppScheduleOne.Vehicles.VehicleColor>())
                foreach (var b in v.BodyMeshes)
                {
                    if (b == null || b.Renderer == null) continue;
                    var mats = b.Renderer.sharedMaterials;
                    if (b.MaterialIndex < 0 || b.MaterialIndex >= mats.Length || mats[b.MaterialIndex] == null) continue;
                    var m = mats[b.MaterialIndex];
                    if ((m.HasProperty("_Smoothness") && m.GetFloat("_Smoothness") > 0.6f) || (m.HasProperty("_Metallic") && m.GetFloat("_Metallic") > 0.5f)) continue;
                    var box = b.Renderer.bounds;
                    Panes.Add(new Pane { R = b.Renderer, Min = box.min, Max = box.max, Parts = mats.Length, Part = b.MaterialIndex, Coat = true, Moves = true });
                    found++;
                }
        }
        catch (Exception e) { Core.Log.Warning("scene: car paint cannot be read, cars stay without a clear coat: " + e.Message); }
        return found;
    }

    private static int LayersOf(Renderer r) => (r.renderingLayerMask & 7) is var l && l != 0 ? (int)l : 7;

    // Street lamps, signs and headlights get another material when they go on or off. These are looked at again within a
    // second, everything else within half a minute.
    private static readonly List<Piece> Switched = new();
    private static readonly Dictionary<string, Paint> Copies = new();
    private static int _look, _lookSwitched, _repainted;

    private static void Switches()
    {
        var ids = new HashSet<int>();
        void All(IEnumerable<MeshRenderer> of) { if (of != null) foreach (var r in of) if (r != null) ids.Add(r.GetInstanceID()); }
        try
        {
            foreach (var t in Object.FindObjectsOfType<Il2CppScheduleOne.Misc.ToggleableLight>(true)) All(t.lightSurfacesMeshes);
            foreach (var v in Object.FindObjectsOfType<Il2CppScheduleOne.Vehicles.VehicleLights>(true)) { All(v.headLightMeshes); All(v.brakeLightMeshes); All(v.reverseLightMeshes); }
            foreach (var p in Object.FindObjectsOfType<Il2CppScheduleOne.Lighting.PoliceLight>(true)) { All(p.RedMeshes); All(p.BlueMeshes); }
        }
        catch (Exception e) { Core.Log.Warning("scene: the switches of lamps cannot be read, their glow follows late: " + e.Message); }
        Switched.AddRange(Pieces.Where(p => p.R != null && ids.Contains(p.R.GetInstanceID())));
    }

    private static void Repaint(Piece p)
    {
        if (p.R == null) return;
        var mats = p.R.sharedMaterials;
        for (int i = 0; i < mats.Length && i < p.Paints.Length; i++)
        {
            int id = mats[i] == null ? 0 : mats[i].GetInstanceID();
            if (id == p.Mats[i]) continue;
            p.Mats[i] = id;
            // The game makes a new copy of the material with every switch. One paint for all copies is enough.
            string name = mats[i] == null ? "" : mats[i].name;
            if (mats[i] == null) p.Paints[i] = null;
            else if (!name.EndsWith("(Instance)")) p.Paints[i] = Look(mats[i]);
            else if (Copies.TryGetValue(name, out var known)) p.Paints[i] = known;
            else { p.Paints[i] = Copies[name] = Look(mats[i]); Paints.Remove(id); }
            _repainted++;
        }
        p.Layers = LayersOf(p.R);
    }

    private static readonly string[] ColorMaps = { "_BaseMap", "_DiffuseTexture", "_MainTex", "_Albedo", "_Texture", "_Main", "_Color" };

    private static Paint Look(Material m)
    {
        int id = m.GetInstanceID();
        if (Paints.TryGetValue(id, out var p)) return p;
        string shader = m.shader.name;
        p = new Paint { Map = Texture2D.whiteTexture, GlowMap = Texture2D.whiteTexture, St = new Vector4(1, 1, 0, 0), Color = Color.white, Glow = Color.black };
        var types = new Dictionary<string, ShaderPropertyType>();
        for (int i = 0; i < m.shader.GetPropertyCount(); i++) types[m.shader.GetPropertyName(i)] = m.shader.GetPropertyType(i);
        bool Is(string n, ShaderPropertyType t) => types.TryGetValue(n, out var got) && got == t;
        bool Tint(string n) => Is(n, ShaderPropertyType.Color) || Is(n, ShaderPropertyType.Vector);
        foreach (string n in ColorMaps)
        {
            if (!Is(n, ShaderPropertyType.Texture)) continue;
            var t = m.GetTexture(n);
            if (t == null || t.dimension != TextureDimension.Tex2D) continue;
            p.Map = t;
            var s = m.GetTextureScale(n); var o = m.GetTextureOffset(n);
            p.St = new Vector4(s.x, s.y, o.x, o.y);
            break;
        }
        if (Tint("_BaseColor")) p.Color = m.GetColor("_BaseColor").linear;
        else if (Tint("_Color")) p.Color = m.GetColor("_Color").linear;
        else if (Tint("_Tint")) p.Color = m.GetColor("_Tint").linear;
        p.Flat = shader.Contains("Worldspace") || shader.Contains("riplanar") ? 1 : 0;
        if (Tint("_EmissionColor") && m.IsKeywordEnabled("_EMISSION"))
        {
            p.Glow = m.GetColor("_EmissionColor");
            var g = Is("_EmissionMap", ShaderPropertyType.Texture) ? m.GetTexture("_EmissionMap") : null;
            if (g != null) p.GlowMap = g;
        }
        if (Tint("_LightColor")) p.Glow = m.GetColor("_LightColor");
        bool cut = m.IsKeywordEnabled("_ALPHATEST_ON") || (Is("_AlphaClip", ShaderPropertyType.Float) && m.GetFloat("_AlphaClip") > 0.5f);
        p.Cut = cut ? 0.35f : 0;
        string name = shader.ToLowerInvariant();
        p.Solid = m.renderQueue <= 2600 && !name.Contains("textmeshpro") && !name.Contains("impost") && !name.Contains("billboard") && !name.Contains("particle") && !name.Contains("decal") && !name.Contains("grass") && !name.Contains("water") && !name.Contains("ocean") && !name.StartsWith("hidden/");
        return Paints[id] = p;
    }

    // ---- drawing it into the boxes -------------------------------------------------------------------------------

    private static Vector4 BoxAt(Vector3 cam, int level)
    {
        float s = Size[level];
        // Moves in whole bricks, so the coarse map stays aligned.
        float Snap(float v, int n) => Mathf.Floor(v / s / Brick) * Brick - n / 2;
        return new Vector4(Snap(cam.x, Side), Snap(cam.y, Tall), Snap(cam.z, Side), s);
    }

    private static bool Touches(Vector3 min, Vector3 max, Vector4 b)
    {
        float s = b.w;
        return max.x >= b.x * s && min.x <= (b.x + Side) * s && max.y >= b.y * s && min.y <= (b.y + Tall) * s && max.z >= b.z * s && min.z <= (b.z + Side) * s;
    }

    /// <summary>One step of the endless round: a share of the draw calls of the level at hand.</summary>
    internal static void Step(Vector3 cam, int budget)
    {
        long t0 = Stopwatch.GetTimestamp();
        Cmd.Clear();
        // Until the boxes are filled around the camera there is nothing to show, so that goes fast.
        if (_fill < Levels) budget = Mathf.Max(budget, 150);
        // Asking for bounds is slow, so the movers take turns. All of them have been asked after 60 frames.
        for (int i = Mathf.Min(Movers.Count / 60 + 1, Movers.Count); i > 0; i--)
        {
            var m = Movers[_mover++ % Movers.Count];
            if (m.R == null) continue;
            var b = m.R.bounds;
            // A car on the move would leave its shadow and its colour behind, the boxes are up to a second old.
            m.Fast = !m.Skin && (b.min - m.Min).sqrMagnitude > 0.25f;
            m.Min = b.min; m.Max = b.max;
        }
        for (int i = Mathf.Min(Rushing ? 60 : 4, Switched.Count); i > 0; i--) Repaint(Switched[_lookSwitched++ % Switched.Count]);
        for (int i = Mathf.Min(3, Pieces.Count); i > 0; i--) Repaint(Pieces[_look++ % Pieces.Count]);
        if (_level < 0)
        {
            // The near box is redrawn most often, a far one when it lags behind the camera or its turn comes.
            _round++;
            _level = _fill < Levels ? _fill : _round % 8 == 7 ? 2 : _round % 4 == 1 ? 1 : 0;
            _box = BoxAt(cam, _level);
            // Far boxes hold little that moves, so one that is still in place rests for a while.
            if (_fill == Levels && _level > 0 && _box == Box[_level] && Time.unscaledTime - _redrawn[_level] < (_level == 2 ? 20 : 3)) { _level = 0; _box = BoxAt(cam, 0); }
            // On the lower steps the near box rests between two rounds as well, shorter when the camera has moved on.
            if (!Rushing && _level == 0 && Time.unscaledTime - _redrawn[0] < Lab.V("rest") * (_box == Box[0] ? 1 : 0.25f)) { _level = -1; _round--; _lastCam = cam; return; }
            _started = Time.unscaledTime;
            Todo.Clear();
            float least = Size[_level] * 0.6f;
            foreach (var p in Pieces)
            {
                if (p.Moves && _level == 2) continue;
                if (p.Fast || (p.Skin && _level != 0)) continue;
                if (!Touches(p.Min, p.Max, _box)) continue;
                Vector3 d = p.Max - p.Min;
                if (Mathf.Max(d.x, Mathf.Max(d.y, d.z)) < least) continue;
                Todo.Add(p);
            }
            _next = 0;
            Cmd.SetComputeTextureParam(Build, 0, "_Draft", new RenderTargetIdentifier(Draft));
            Cmd.DispatchCompute(Build, 0, Side * 6 / 8, Tall / 4, Side / 8);
        }
        // No round takes longer than a second, and less when the camera is fast: the near box must not wait too long.
        float speed = Mathf.Min((cam - _lastCam).magnitude / Mathf.Max(Time.unscaledDeltaTime, 0.001f), 30);
        _lastCam = cam;
        budget = Mathf.Max(budget, (int)(Todo.Count * Time.unscaledDeltaTime * (1 + speed * 0.2f)));
        var boxes = new Il2CppStructArray<Vector4>(Levels);
        for (int i = 0; i < Levels; i++) boxes[i] = i == _level ? _box : Box[i];
        Cmd.SetGlobalVectorArray(Id("_LabLevel"), boxes);
        Cmd.SetComputeVectorArrayParam(Build, Id("_LabLevel"), boxes);
        Cmd.SetGlobalInt(Id("_LabDrawLevel"), _level);
        Cmd.SetComputeIntParam(Build, "_Level", _level);
        Cmd.SetRenderTarget(new RenderTargetIdentifier(Dummy));
        Cmd.SetRandomWriteTarget(1, new RenderTargetIdentifier(Draft));
        Paint last = null;
        int layers = -1;
        int calls = 0;
        for (; _next < Todo.Count && calls < budget; _next++)
        {
            var p = Todo[_next];
            if (p.R == null || !p.R.enabled || p.R.forceRenderingOff || !p.R.gameObject.activeInHierarchy) continue;
            for (int i = 0; i < p.Paints.Length; i++)
            {
                var m = p.Paints[i];
                if (m == null || !m.Solid) continue;
                if (m != last) { Set(m); last = m; }
                if (p.Layers != layers) { layers = p.Layers; Cmd.SetGlobalFloat(Id("_LabLayers"), layers); }
                Cmd.DrawRenderer(p.R, _voxelize, i, 0);
                calls++;
            }
        }
        Cmd.ClearRandomWriteTargets();
        bool done = _next >= Todo.Count;
        if (done)
        {
            Terrains();
            Cmd.SetComputeVectorParam(Build, "_OldBox", _old[_level]);
            Bind(Build, 2, "_DraftIn", Draft); Bind(Build, 2, "_SurfaceOut", Surface); Bind(Build, 2, "_FullOut", Full); Bind(Build, 2, "_LightOut", Stored);
            Cmd.DispatchCompute(Build, 2, Side / 4, Tall / 4, Side / 4);
            Bind(Build, 3, "_LabFull", Full); Bind(Build, 3, "_BrickOut", Bricks);
            Cmd.DispatchCompute(Build, 3, Side / Brick / 4, Tall / Brick / 4, Side / Brick / 4);
        }
        Graphics.ExecuteCommandBuffer(Cmd);
        if (done)
        {
            Box[_level] = _old[_level] = _box;
            _drawn[_level] = Todo.Count;
            _redrawn[_level] = Time.unscaledTime;
            _took[_level] = Time.unscaledTime - _started;
            _level = -1;
            if (_fill < Levels && ++_fill == Levels) _filled = Time.unscaledTime;
            if (!Ready && _fill == Levels) { Ready = true; Core.Log.Msg($"scene: all boxes filled, {string.Join("/", _drawn)} pieces"); }
        }
        _worst = Mathf.Max(_worst, (float)((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency));
    }

    private static void Bind(ComputeShader cs, int kernel, string name, RenderTexture rt) => Cmd.SetComputeTextureParam(cs, kernel, name, new RenderTargetIdentifier(rt));

#if DEBUG
    /// <summary>The glowing surfaces within reach, the brightest first.</summary>
    internal static IEnumerable<string> Glowing(Vector3 at, float range) =>
        Pieces.Where(p => p.R != null && Vector3.Distance(p.R.bounds.ClosestPoint(at), at) < range)
            .SelectMany(p => p.Paints.Where(m => m != null && m.Glow.maxColorComponent > 0).Select(m => (p.R, m.Glow, Map: m.GlowMap)))
            .OrderByDescending(g => g.Glow.maxColorComponent).Take(40)
            .Select(g => FormattableString.Invariant($"glow {g.R.transform.parent?.name}/{g.R.name} at {g.R.bounds.center} size {g.R.bounds.size} colour {g.Glow} map {g.Map?.name} shown {g.R.enabled}"));
#endif

    private static readonly Dictionary<string, int> Ids = new();
    internal static int Id(string name) => Ids.TryGetValue(name, out int id) ? id : Ids[name] = Shader.PropertyToID(name);

    private static void Set(Paint m)
    {
        Cmd.SetGlobalTexture(Id("_LabMap"), new RenderTargetIdentifier(m.Map != null ? m.Map : Texture2D.whiteTexture));
        Cmd.SetGlobalTexture(Id("_LabGlowMap"), new RenderTargetIdentifier(m.GlowMap != null ? m.GlowMap : Texture2D.whiteTexture));
        Cmd.SetGlobalVector(Id("_LabMapSt"), m.St);
        Cmd.SetGlobalVector(Id("_LabColor"), m.Color);
        Cmd.SetGlobalVector(Id("_LabGlow"), m.Glow);
        Cmd.SetGlobalFloat(Id("_LabCut"), m.Cut);
        Cmd.SetGlobalFloat(Id("_LabFlat"), m.Flat);
    }

    private static void Terrains()
    {
        foreach (var t in Terrain.activeTerrains)
        {
            if (t == null || !t.drawHeightmap || t.terrainData == null) continue;
            var d = t.terrainData;
            Vector3 at = t.transform.position, size = d.size;
            if (!Touches(at, at + size, _box)) continue;
            Cmd.SetComputeVectorParam(Build, "_TerrainAt", at);
            Cmd.SetComputeVectorParam(Build, "_TerrainSize", new Vector4(size.x, size.y, size.z, d.heightmapResolution));
            Cmd.SetComputeTextureParam(Build, 1, "_TerrainHeight", new RenderTargetIdentifier(d.heightmapTexture));
            Cmd.SetComputeTextureParam(Build, 1, "_TerrainMix", new RenderTargetIdentifier(d.alphamapTextureCount > 0 ? d.GetAlphamapTexture(0) : Texture2D.whiteTexture));
            Cmd.SetComputeVectorArrayParam(Build, Id("_TerrainTint"), Tints(d));
            Bind(Build, 1, "_Draft", Draft);
            Cmd.DispatchCompute(Build, 1, Side / 8, Side / 8, 1);
        }
    }

    private static readonly Dictionary<int, Il2CppStructArray<Vector4>> TerrainTints = new();

    // The mean colour of the first four ground textures, read back once from their smallest mip.
    private static Il2CppStructArray<Vector4> Tints(TerrainData d)
    {
        if (TerrainTints.TryGetValue(d.GetInstanceID(), out var known)) return known;
        var all = new Il2CppStructArray<Vector4>(4);
        for (int i = 0; i < 4; i++) all[i] = new Vector4(0.12f, 0.14f, 0.07f, 1);
        try
        {
            var layers = d.terrainLayers;
            for (int i = 0; i < 4 && i < layers.Length; i++)
            {
                if (layers[i] == null || layers[i].diffuseTexture == null) continue;
                var c = Mean(layers[i].diffuseTexture);
                all[i] = new Vector4(c.r, c.g, c.b, 1);
            }
            Core.Log.Msg("scene: ground colours " + string.Join(", ", Enumerable.Range(0, 4).Select(i => $"{all[i].x:0.00} {all[i].y:0.00} {all[i].z:0.00}")));
        }
        catch (Exception e) { Core.Log.Warning("scene: ground colours cannot be read, a plain green stands in: " + e.Message); }
        return TerrainTints[d.GetInstanceID()] = all;
    }

    private static Color Mean(Texture tex)
    {
        var rt = RenderTexture.GetTemporary(64, 64, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
        var before = RenderTexture.active;
        var read = new Texture2D(64, 64, TextureFormat.RGBAFloat, false, true);
        try
        {
            Graphics.Blit(tex, rt);
            RenderTexture.active = rt;
            read.ReadPixels(new Rect(0, 0, 64, 64), 0, 0, false);
            read.Apply(false, false);
            Color sum = Color.black;
            for (int y = 0; y < 64; y += 4) for (int x = 0; x < 64; x += 4) sum += read.GetPixel(x, y);
            return sum / 256f;
        }
        finally { RenderTexture.active = before; RenderTexture.ReleaseTemporary(rt); Object.Destroy(read); }
    }

    // ---- light in it ---------------------------------------------------------------------------------------------

    internal static void RecordRelight(CommandBuffer cmd)
    {
        var cs = Relight;
        Common(cmd, cs, 0, false);
        cmd.SetComputeTextureParam(cs, 0, "_LabLight", new RenderTargetIdentifier(Stored));
        Lamps.Bind(cmd, cs);
        Picture.BindSparks(cmd, cs, 0);
        cmd.SetComputeFloatParam(cs, "_LampGain", Mathf.Lerp(Lab.V("lamp"), Lab.V("lampin") < 0 ? Lab.V("lamp") : Lab.V("lampin"), Style.Inside));
        cmd.SetComputeFloatParam(cs, "_GlowGain", Lab.V("glow"));
        cmd.SetComputeFloatParam(cs, "_GlowCap", Lab.V("glowcap"));
        cmd.SetComputeFloatParam(cs, "_VoxelCap", Lab.V("voxcap"));
        cmd.SetComputeFloatParam(cs, "_AlbedoMax", Lab.V("albedomax"));
        cmd.SetComputeFloatParam(cs, "_BounceGain", Lab.V("bounce"));
        cmd.SetComputeFloatParam(cs, "_SkyGain", Lab.V("sky"));
        cmd.SetComputeFloatParam(cs, "_RayLength", Lab.V("raylength"));
        cmd.SetComputeIntParam(cs, "_Frame", Time.frameCount);
        int slices = Mathf.Max(1, (int)Lab.V("slices"));
        float blend = Lab.V("blend");
        if (Rushing)
        {
            slices = Mathf.Min(slices, 4);
            // Later passes count more than early ones, which still miss the light that comes over several surfaces.
            blend = Mathf.Max(blend, _fill < Levels ? 0.5f : 2 / (_passes + 2));
            if (_fill == Levels)
            {
                _passes += 1f / slices;
#if DEBUG
                if (!Rushing) Core.Log.Msg($"light: settled {Time.unscaledTime - _rushed:0.00} s after the jump, boxes filled after {_filled - _rushed:0.00} s");
#endif
            }
        }
        cmd.SetComputeFloatParam(cs, "_Blend", blend);
        cmd.SetComputeIntParam(cs, "_Slices", slices);
        cmd.SetComputeIntParam(cs, "_Slice", Time.frameCount % slices);
        for (int level = 0; level < Levels; level++)
        {
            cmd.SetComputeIntParam(cs, "_Level", level);
            cmd.DispatchCompute(cs, 0, Side / 4, Tall / 4, (Side + slices * 4 - 1) / (slices * 4));
        }
    }

    /// <summary>The boxes for shaders that draw instead of compute.</summary>
    internal static void ShareBoxes(CommandBuffer cmd)
    {
        var boxes = new Il2CppStructArray<Vector4>(Levels);
        for (int i = 0; i < Levels; i++) boxes[i] = Box[i];
        cmd.SetGlobalVectorArray(Id("_LabLevel"), boxes);
        cmd.SetGlobalTexture(Id("_LabFull"), new RenderTargetIdentifier(Full));
    }

    private static readonly Il2CppStructArray<Vector4> Boxes = new(Levels);

    /// <summary>What every tracing kernel needs: the boxes, the sun and the ambient light.</summary>
    internal static void Common(CommandBuffer cmd, ComputeShader cs, int kernel, bool light = true)
    {
        for (int i = 0; i < Levels; i++) Boxes[i] = Box[i];
        cmd.SetComputeVectorArrayParam(cs, Id("_LabLevel"), Boxes);
        cmd.SetComputeVectorArrayParam(cs, Id("_LabAmbient"), Picture.Ambient);
        bool shines = Sun != null && Sun.isActiveAndEnabled && Sun.intensity > 0.001f;
        Vector4 dir = shines ? -Sun.transform.forward : Vector3.up;
        dir.w = shines ? 1 : 0;
        cmd.SetComputeVectorParam(cs, "_LabSunDir", dir);
        cmd.SetComputeVectorParam(cs, "_LabSunColor", shines ? (Vector4)(Sun.color.linear * Sun.intensity) : Vector4.zero);
        cmd.SetComputeTextureParam(cs, kernel, "_LabFull", new RenderTargetIdentifier(Full));
        cmd.SetComputeTextureParam(cs, kernel, "_LabBrick", new RenderTargetIdentifier(Bricks));
        cmd.SetComputeTextureParam(cs, kernel, "_LabSurface", new RenderTargetIdentifier(Surface));
        if (light) cmd.SetComputeTextureParam(cs, kernel, "_LabLight", new RenderTargetIdentifier(Stored));
    }

    internal static string Describe()
    {
        string s = $"{Notes}; last rounds {string.Join("/", _drawn)} pieces in {string.Join("/", _took.Select(t => t.ToString("0.00")))} s; longest step {_worst:0.0} ms; {Lamps.Describe()}; {_repainted} parts got another material; {Rain.Describe()}; ready {Ready}";
        _worst = 0;
        return s;
    }
}
