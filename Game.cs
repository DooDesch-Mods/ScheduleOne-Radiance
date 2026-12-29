using Il2Cpp;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.FX;
using Il2CppScheduleOne.Reflections;
using Il2CppScheduleOne.Water;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace Radiance;

/// <summary>
/// The parts of the game's own picture that the traced light replaces. They are switched off when the frame of the player's
/// camera begins and get their old state back when it ends, so nothing outside that frame (the settings window, saved
/// options, other cameras) ever sees a changed value.
///
/// Replaced: the additive step in which the game puts ambient light and reflections onto the picture, its screen space
/// reflections, its ambient occlusion, bloom and contrast. Kept: sun, lamps and their shadows, fog, god rays, the shape and
/// colour of the sea, saturation, colour filters, vignette and depth of field.
/// </summary>
internal static class Game
{
    private static ReflectionFeature _step;
    private static IntPtr _renderer;
    private static ReflectionFeature.CompositeSettings _composite;
    private static readonly List<ScriptableRendererFeature> Occlusion = new(), Paused = new();
    private static ReflectionProbe _probe;

    private static bool _taken, _tookMirror, _tookGlass, _ssr, _probes;
    private static float _strength, _reflections, _probeStrength;
    private static string _trouble = "";

    /// <summary>The factor the game applies to its sky reflection, as it was before it was switched off.</summary>
    internal static float Reflections => _taken && _tookGlass ? _reflections : RenderSettings.reflectionIntensity;

    internal static void Begin() => _probe = Object.FindObjectsOfType<ReflectionProbe>().FirstOrDefault(p => p.mode == ReflectionProbeMode.Custom);

    private static void Find(ScriptableRenderer renderer)
    {
        if (_renderer == renderer.Pointer) return;
        _renderer = renderer.Pointer;
        _step = null; _composite = null; Occlusion.Clear();
        foreach (var f in renderer.rendererFeatures)
        {
            var step = f == null ? null : f.TryCast<ReflectionFeature>();
            if (step != null) { _step = step; _composite = step.settings.Composite; }
        }
        var settings = Singleton<Settings>.Instance;
        foreach (var f in new[] { settings?.HTraceAO, settings?.SSAO }) if (f != null) Occlusion.Add(f);
        if (_step == null) Core.Log.Error("game: its step for ambient light and reflections is not in the renderer, both would be drawn twice");
        else if (!_composite.OwnAmbient || !_composite.OwnReflections) Core.Log.Error($"game: its step owns ambient {_composite.OwnAmbient}, reflections {_composite.OwnReflections}; what it does not own is drawn twice");
        if (Occlusion.Count < 2) Core.Log.Warning($"game: {Occlusion.Count} of 2 ambient occlusion effects found, a missing one keeps running");
        var universal = renderer.TryCast<UniversalRenderer>();
        if (universal != null && universal.accurateGbufferNormals) Core.Log.Error("game: normals are packed, the effect reads them wrong");
    }

    internal static void Take(Camera cam, ScriptableRenderer renderer)
    {
        GiveBack();
        Find(renderer);
        bool gi = Lab.V("gi") > 0, mirror = Lab.V("mirror") > 0;
        _taken = true;
        if (mirror && _composite != null)
        {
            _tookMirror = true;
            _strength = _composite.Intensity; _composite.Intensity = 0;
            _ssr = ReflectionQuality.SSREnabled; ReflectionQuality.SSREnabled = false;
            _probes = ReflectionQuality.InteriorProbes; if (gi) ReflectionQuality.InteriorProbes = false;
        }
        // Glass and the sea shine by the game's sky probe, on top of which the traced mirror image would come.
        if (mirror && Lab.V("panes") > 0)
        {
            _tookGlass = true;
            _reflections = RenderSettings.reflectionIntensity; RenderSettings.reflectionIntensity = 0;
            if (_probe != null) { _probeStrength = _probe.intensity; _probe.intensity = 0; }
        }
        if (gi && Lab.V("ao") <= 0)
        {
            foreach (var f in Occlusion) if (f.isActive) { f.SetActive(false); Paused.Add(f); }
            // The effect switches this on for every frame it draws and leaves it on when it stops. The lamps would go on
            // reading its last picture.
            if (Paused.Count > 0) Shader.DisableKeyword("_SCREEN_SPACE_OCCLUSION");
        }
    }

    /// <summary>
    /// During the frame, before the game's step draws. The renderer decides about this when it sets the frame up, later than
    /// <see cref="Take"/>: the surfaces then come without ambient light, which is what the traced light needs, and only the
    /// step itself must not add it.
    /// </summary>
    internal static void SilenceAmbient()
    {
        if (_step?._compositePass != null) _step._compositePass.SetAmbientOwned(false);
    }

    internal static void GiveBack()
    {
        if (!_taken) return;
        _taken = false;
        if (_tookMirror) { _composite.Intensity = _strength; ReflectionQuality.SSREnabled = _ssr; ReflectionQuality.InteriorProbes = _probes; }
        if (_tookGlass) { RenderSettings.reflectionIntensity = _reflections; if (_probe != null) _probe.intensity = _probeStrength; }
        foreach (var f in Paused) if (f != null) f.SetActive(true);
        Paused.Clear();
        _tookMirror = _tookGlass = false;
    }

    /// <summary>What the game multiplies the finished picture with after us. At night it is far below 1.</summary>
    internal static float Exposure()
    {
        var post = Singleton<PostProcessingManager>.Instance;
        if (post == null || post.ColorAdjustments == null) { Complain("its exposure cannot be read, lamps may look dull at night"); return 1; }
        return Mathf.Clamp(Mathf.Pow(2, post.ColorAdjustments.postExposure.value), 0.05f, 8);
    }

    internal static bool SeaInView(Camera cam) => OceanClipmap.AnyVisibleTo(cam);

    private static void Complain(string text)
    {
        if (_trouble != text) Core.Log.Warning("game: " + text);
        _trouble = text;
    }

    /// <summary>The game's own values in one line. The same line before and after proves that everything was given back.</summary>
    internal static string Describe()
    {
        var post = Singleton<PostProcessingManager>.Instance;
        var renderer = Camera.main.GetComponent<UniversalAdditionalCameraData>().scriptableRenderer;
        Find(renderer);
        string features = string.Join(" ", Enumerable.Range(0, renderer.rendererFeatures.Count).Select(i => renderer.rendererFeatures[i]).Where(f => f != null).Select(f => f.name.Replace(" ", "") + (f.isActive ? "+" : "-")));
        return FormattableString.Invariant($"ssr {ReflectionQuality.SSREnabled}, probes {ReflectionQuality.InteriorProbes}, step {_composite?.Intensity} ambient {_composite?.OwnAmbient}, sky mirror {RenderSettings.reflectionIntensity}, bloom {post?.bloom?.active}, contrast {post?.ColorAdjustments?.contrast.value:0.##}, saturation {post?.ColorAdjustments?.saturation.value:0.##} | {features}");
    }

    /// <summary>What the picture of this place starts from, for tuning.</summary>
    internal static string Numbers()
    {
        var post = Singleton<PostProcessingManager>.Instance;
        var cube = SkyReflectionSource.Cube;
        var a = RenderSettings.ambientProbe;
        var parts = new List<string>();
        foreach (var c in post.GlobalVolume.sharedProfile.components) if (c != null) parts.Add(c.GetIl2CppType().Name + (c.active ? "+" : "-"));
        return FormattableString.Invariant($"sun {Scene.Sun?.name} {Scene.Sun?.intensity:0.00} {Scene.Sun?.color}, ambient {a[0, 0]:0.000} {a[1, 0]:0.000} {a[2, 0]:0.000}, exposure {post.ColorAdjustments.postExposure.value:0.00}, bloom {post.bloom.intensity.value:0.00} over {post.bloom.threshold.value:0.00}, sky cube {(cube != null ? $"{cube.name} {cube.width}px {cube.mipmapCount} mips {cube.graphicsFormat}" : "none")}, {Fog.Describe()} | {string.Join(" ", parts)}");
    }
}
