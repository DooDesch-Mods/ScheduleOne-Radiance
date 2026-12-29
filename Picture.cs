using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace Radiance;

/// <summary>The work on the picture of the main camera: gather light, trace mirrors, put both onto the frame.</summary>
internal static class Picture
{
    internal static readonly Il2CppStructArray<Vector4> Ambient = new(7);
    private static Material _compose;
    private static ComputeShader Cs => Core.Computes["LabPicture"];
    private const int KGather = 0, KSettle = 1, KSmooth = 2, KMirror = 3, KMirrorSettle = 4, KMeter = 5, KThrow = 6, KHot = 7, KRain = 8;

    /// <summary>One traced picture with its past.</summary>
    private sealed class Trace
    {
        internal string Name;
        internal RenderTexture Raw, SwapA, SwapB;
        internal readonly RenderTexture[] Kept = new RenderTexture[2], Guide = new RenderTexture[2];
        internal RenderTexture Result;
        internal int W, H;

        internal bool Fit(int w, int h)
        {
            if (W == w && H == h && Raw != null) return false;
            foreach (var rt in new[] { Raw, SwapA, SwapB, Kept[0], Kept[1], Guide[0], Guide[1] }) if (rt != null) { rt.Release(); Object.Destroy(rt); }
            W = w; H = h;
            Raw = Make(Name + " raw", w, h); SwapA = Make(Name + " a", w, h); SwapB = Make(Name + " b", w, h);
            for (int i = 0; i < 2; i++) { Kept[i] = Make(Name + " past" + i, w, h); Guide[i] = Make(Name + " guide" + i, w, h); }
            return true;
        }

        internal Vector4 Size => new(W, H, 1f / W, 1f / H);
    }

    private static readonly Trace Gi = new() { Name = "gi" }, Mirror = new() { Name = "mirror" }, Glass = new() { Name = "pane" }, Hot = new() { Name = "hot" };
    private static RenderTexture _spark, _rain, _wide;
    private static bool _hotNow, _hotBefore;
    private static RenderTexture _meter;
    private static RenderTexture _paneNormal, _paneDepth, _paneZ;
    private static Matrix4x4 _toClip, _fromClip, _pastToClip;
    private static int _w, _h, _flip, _paneDraws, _paneTurn;
    private static bool _havePast;
    private static readonly CommandBuffer PaneCmd = new() { name = "Radiance panes" };

    private static RenderTexture Make(string name, int w, int h, RenderTextureFormat format = RenderTextureFormat.ARGBHalf, int depth = 0, bool write = true)
    {
        var rt = new RenderTexture(w, h, depth, format, RenderTextureReadWrite.Linear) { name = "Radiance " + name, enableRandomWrite = write, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        rt.Create();
        return rt;
    }

    internal static void Begin() => _compose = Core.Material("Hidden/Radiance/Compose");

    private static void ReadAmbient()
    {
        var sh = RenderSettings.ambientProbe;
        // The order Unity's own shaders use.
        for (int c = 0; c < 3; c++)
        {
            Ambient[c] = new Vector4(sh[c, 3], sh[c, 1], sh[c, 2], sh[c, 0] - sh[c, 6]);
            Ambient[3 + c] = new Vector4(sh[c, 4], sh[c, 5], sh[c, 6] * 3, sh[c, 7]);
        }
        Ambient[6] = new Vector4(sh[0, 8], sh[1, 8], sh[2, 8], 1);
    }

    /// <summary>Before the frame of the main camera is set up.</summary>
    internal static void Prepare(Camera cam)
    {
        float scale = GraphicsSettings.currentRenderPipeline.Cast<UniversalRenderPipelineAsset>().renderScale;
        _w = Mathf.Max(1, (int)(cam.pixelWidth * scale));
        _h = Mathf.Max(1, (int)(cam.pixelHeight * scale));
        _pastToClip = _toClip;
        _toClip = GL.GetGPUProjectionMatrix(cam.projectionMatrix, false) * cam.worldToCameraMatrix;
        _fromClip = _toClip.inverse;
        if (!_havePast) _pastToClip = _toClip;
        _flip = 1 - _flip;
        ReadAmbient();
    }

    private static void Frame(CommandBuffer cmd, int k, Camera cam, Trace t)
    {
        var cs = Cs;
        cmd.SetComputeMatrixParam(cs, "_FromClip", _fromClip);
        cmd.SetComputeMatrixParam(cs, "_ToClip", _toClip);
        cmd.SetComputeMatrixParam(cs, "_PastToClip", _pastToClip);
        cmd.SetComputeVectorParam(cs, "_Size", t.Size);
        cmd.SetComputeVectorParam(cs, "_FullSize", new Vector4(_w, _h, 1f / _w, 1f / _h));
        cmd.SetComputeVectorParam(cs, "_CamAt", cam.transform.position);
        cmd.SetComputeVectorParam(cs, "_CamFwd", cam.transform.forward);
        cmd.SetComputeVectorParam(cs, "_Depth", DepthParams(cam));
        cmd.SetComputeIntParam(cs, "_Frame", Time.frameCount);
        cmd.SetComputeFloatParam(cs, "_SkyGain", Lab.V("sky"));
        cmd.SetComputeFloatParam(cs, "_RayLength", Lab.V("raylength"));
        cmd.SetComputeIntParam(cs, "_UseVoxels", Lab.V("voxels") > 0 && Scene.Ready ? 1 : 0);
        cmd.SetComputeFloatParam(cs, "_MinSmooth", Lab.V("minsmooth"));
        cmd.SetComputeVectorParam(cs, "_LabSkyTint", Sky.Tint);
        cmd.SetComputeFloatParam(cs, "_Bounce", Lab.V("bounce"));
        cmd.SetComputeFloatParam(cs, "_Bleed", Lab.V("bleed"));
        cmd.SetComputeVectorParam(cs, "_LabFog", Fog.Color);
        cmd.SetComputeVectorParam(cs, "_LabFogShape", Fog.Shape);
        Scene.Common(cmd, cs, k);
        cmd.SetComputeTextureParam(cs, k, "_LabSky", new RenderTargetIdentifier(Sky.Cube != null ? Sky.Cube : (Texture)Sky.Black));
    }

    private static Vector4 DepthParams(Camera cam)
    {
        float n = cam.nearClipPlane, f = cam.farClipPlane, x = -1 + f / n;
        return new Vector4(x, 1, x / f, 1 / f);
    }

    private static void Tex(CommandBuffer cmd, int k, string name, Texture t) => cmd.SetComputeTextureParam(Cs, k, name, new RenderTargetIdentifier(t));
    private static void Run(CommandBuffer cmd, int k, Trace t) => cmd.DispatchCompute(Cs, k, (t.W + 7) / 8, (t.H + 7) / 8, 1);

    private static void Settle(CommandBuffer cmd, int k, Camera cam, Trace t, float keep)
    {
        Frame(cmd, k, cam, t);
        cmd.SetComputeFloatParam(Cs, "_Keep", _havePast ? Scene.Keep(keep) : 1);
        Tex(cmd, k, "_In", t.Raw); Tex(cmd, k, "_Past", t.Kept[1 - _flip]); Tex(cmd, k, "_PastGuide", t.Guide[1 - _flip]);
        Tex(cmd, k, "_Guide", t.Guide[_flip]); Tex(cmd, k, "_Out", t.Kept[_flip]);
        Run(cmd, k, t);
        t.Result = t.Kept[_flip];
    }

    private static void Smooth(CommandBuffer cmd, Trace t, int rounds, bool soft)
    {
        bool panes = t == Glass;
        cmd.SetComputeIntParam(Cs, "_Soft", soft ? 1 : 0);
        cmd.SetComputeIntParam(Cs, "_Panes", panes ? 1 : 0);
        cmd.SetComputeVectorParam(Cs, "_FullSize", new Vector4(_w, _h, 1f / _w, 1f / _h));
        cmd.SetComputeVectorParam(Cs, "_Size", t.Size);
        Tex(cmd, KSmooth, "_PaneNormal", panes ? _paneNormal : Sky.Blank);
        for (int i = 0; i < rounds; i++)
        {
            var to = i % 2 == 0 ? t.SwapA : t.SwapB;
            cmd.SetComputeIntParam(Cs, "_Step", 1 << i);
            Tex(cmd, KSmooth, "_In", t.Result); Tex(cmd, KSmooth, "_Guide", t.Guide[_flip]); Tex(cmd, KSmooth, "_Out", to);
            Run(cmd, KSmooth, t);
            t.Result = to;
        }
    }

    private static RenderTexture _now;

    /// <summary>
    /// The picture as the game has drawn it so far: sun, lamps and glow, without any ambient light. The game's own copy of the
    /// picture is made later and at half size.
    /// </summary>
    private static bool TakeNow(CommandBuffer cmd, Camera cam)
    {
        var from = Target(cam.GetComponent<UniversalAdditionalCameraData>().scriptableRenderer, out string tried);
        if (from == null || from.antiAliasing > 1) { Trouble("solid", from == null ? tried : from.antiAliasing + "x MSAA"); return false; }
        if (_now == null || _now.width != from.width || _now.height != from.height || _now.graphicsFormat != from.graphicsFormat)
        {
            if (_now != null) { _now.Release(); Object.Destroy(_now); }
            _now = new RenderTexture(from.width, from.height, 0, from.graphicsFormat) { name = "Radiance now", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            _now.Create();
        }
        cmd.CopyTexture(new RenderTargetIdentifier(from), 0, 0, new RenderTargetIdentifier(_now), 0, 0);
        cmd.SetGlobalTexture("_LabNow", new RenderTargetIdentifier(_now));
        return true;
    }

    // What a ray meets on the picture lacks its share of traced light, which these values add.
    private static void Seen(CommandBuffer cmd, int k, RenderTexture light, Matrix4x4 toClip, float gain)
    {
        Tex(cmd, k, "_GiSeen", light != null ? light : Sky.Blank);
        cmd.SetComputeMatrixParam(Cs, "_SeenToClip", toClip);
        cmd.SetComputeFloatParam(Cs, "_SeenGain", gain);
    }

    /// <summary>Solid surfaces: runs before the transparent ones are drawn.</summary>
    internal static void Solid(CommandBuffer cmd, Camera cam)
    {
        if (!TakeNow(cmd, cam)) return;
        if (Lab.V("gi") > 0) Game.SilenceAmbient();
        int times = Mathf.Max(1, (int)Lab.V("load"));
        bool gi = Lab.V("gi") > 0, mirror = Lab.V("mirror") > 0;
        Fog.Read();
        if (gi && Lab.V("even") > 0 && Lab.V("voxels") > 0 && Scene.Ready) Meter(cmd, cam);
        for (int n = 0; n < times; n++)
        {
            _hotNow = gi && Lab.V("voxels") > 0 && Scene.Ready && Lamps.HotCount > 0;
            if (_hotNow) Throw(cmd, cam);
            if (Lab.V("voxels") > 0 && Scene.Ready && (gi || mirror || Lab.V("panes") > 0) && Lab.V("relight") > 0) Scene.RecordRelight(cmd);
            if (gi)
            {
                int div = Mathf.Max(1, (int)Lab.V("gidiv"));
                Gi.Fit((_w + div - 1) / div, (_h + div - 1) / div);
                Frame(cmd, KGather, cam, Gi);
                cmd.SetComputeIntParam(Cs, "_Rays", Mathf.Max(1, (int)Lab.V("rays")));
                cmd.SetComputeIntParam(Cs, "_ScreenSteps", (int)Lab.V("screensteps"));
                cmd.SetComputeIntParam(Cs, "_Look", (int)Lab.V("look"));
                cmd.SetComputeFloatParam(Cs, "_ScreenReach", Lab.V("screenreach"));
                cmd.SetComputeIntParam(Cs, "_Panes", 0);
                Seen(cmd, KGather, _havePast ? Gi.Kept[1 - _flip] : null, _pastToClip, 1);
                Tex(cmd, KGather, "_Out", Gi.Raw); Tex(cmd, KGather, "_GuideOut", Gi.Guide[_flip]);
                Run(cmd, KGather, Gi);
                Settle(cmd, KSettle, cam, Gi, Lab.V("keep"));
                Smooth(cmd, Gi, (int)Lab.V("smooth"), true);
            }
            if (_hotNow) TraceHot(cmd, cam);
            _hotBefore = _hotNow;
            if (n == 0) TraceRain(cmd, cam);
            if (mirror) TraceMirror(cmd, cam, Mirror, false);
        }
        if (gi || mirror)
        {
            Uniforms(cmd, cam, gi, mirror);
            // The contact shadow comes first: it darkens the light of the lamps, not the traced one.
            if (Lab.V("contact") > 0 && Lab.V("voxels") > 0 && Scene.Ready)
            {
                Scene.ShareBoxes(cmd);
                Triangle(cmd, 5);
            }
            if (mirror) CarMirrors.Draw(cmd, cam, _compose, _w, _h); else cmd.SetGlobalFloat("_LabHasCars", 0);
            Triangle(cmd, 0);
        }
#if DEBUG
        if (Lab.V("proof") > 0) Lab.Proof(cmd);
#endif
    }

    /// <summary>Lets the moving lamps throw their rays and keeps where these land.</summary>
    private static void Throw(CommandBuffer cmd, Camera cam)
    {
        if (_spark == null) { _spark = Make("sparks", 96, 3, RenderTextureFormat.ARGBFloat); _spark.filterMode = FilterMode.Point; }
        // Any fitted picture will do for the shared values.
        FitHot();
        Frame(cmd, KThrow, cam, Hot);
        Lamps.BindHot(cmd, Cs);
        cmd.SetComputeIntParam(Cs, "_LabSparks", Mathf.Min(96, (int)Lab.V("sparks")));
        Tex(cmd, KThrow, "_SparkOut", _spark);
        cmd.DispatchCompute(Cs, KThrow, 3, 1, 1);
    }

    private static void FitHot()
    {
        // Half the size is enough: the light is wide and soft.
        int div = Mathf.Max(2, (int)Lab.V("gidiv"));
        if (Hot.Fit((_w + div - 1) / div, (_h + div - 1) / div)) _hotBefore = false;
    }

    internal static void BindSparks(CommandBuffer cmd, ComputeShader cs, int kernel)
    {
        cmd.SetComputeIntParam(cs, "_LabSparks", _hotNow ? Mathf.Min(96, (int)Lab.V("sparks")) : 0);
        cmd.SetComputeFloatParam(cs, "_LabSparkSlack", Lab.V("slack"));
        cmd.SetComputeTextureParam(cs, kernel, "_LabSpark", new RenderTargetIdentifier(_spark != null ? _spark : (Texture)Sky.Blank));
    }

    private static void TraceHot(CommandBuffer cmd, Camera cam)
    {
        Frame(cmd, KHot, cam, Hot);
        BindSparks(cmd, Cs, KHot);
        Tex(cmd, KHot, "_Out", Hot.Raw); Tex(cmd, KHot, "_GuideOut", Hot.Guide[_flip]);
        Run(cmd, KHot, Hot);
        Settle(cmd, KSettle, cam, Hot, _hotBefore ? Lab.V("hotkeep") : 1);
        Smooth(cmd, Hot, 4, true);
    }

    private static float Wetness => Mathf.Clamp01(Rain.Wet * Lab.V("wet"));

    private static void TraceRain(CommandBuffer cmd, Camera cam)
    {
        cmd.SetGlobalFloat("_LabWet", Wetness);
        cmd.SetComputeFloatParam(Cs, "_LabWet", Wetness);
        if (Wetness <= 0 || Lab.V("voxels") <= 0 || !Scene.Ready || Lab.V("mirror") <= 0)
        {
            cmd.SetGlobalFloat("_LabWet", 0); cmd.SetComputeFloatParam(Cs, "_LabWet", 0);
            return;
        }
        int w = (_w + 1) / 2, h = (_h + 1) / 2;
        if (_rain == null || _rain.width != w || _rain.height != h)
        {
            if (_rain != null) { _rain.Release(); Object.Destroy(_rain); }
            _rain = Make("rain", w, h, RenderTextureFormat.RHalf);
        }
        Frame(cmd, KRain, cam, Hot);
        cmd.SetComputeVectorParam(Cs, "_Size", new Vector4(w, h, 1f / w, 1f / h));
        Tex(cmd, KRain, "_RainOut", _rain);
        cmd.DispatchCompute(Cs, KRain, (w + 7) / 8, (h + 7) / 8, 1);
        cmd.SetGlobalTexture("_LabRainMap", new RenderTargetIdentifier(_rain));
    }

    private static void Meter(CommandBuffer cmd, Camera cam)
    {
        if (_meter == null) _meter = Make("meter", 1, 1, RenderTextureFormat.RFloat);
        // Any fitted picture will do for the shared values, the meter has no size of its own.
        if (Gi.Raw == null) return;
        Frame(cmd, KMeter, cam, Gi);
        cmd.SetComputeFloatParam(Cs, "_MeterBlend", _havePast ? 1 - Mathf.Exp(-Time.unscaledDeltaTime * (Scene.Rushing ? 8 : 2)) : 1);
        cmd.SetComputeFloatParam(Cs, "_MeterMax", Lab.V("evenmax"));
        Tex(cmd, KMeter, "_Meter", _meter);
        cmd.DispatchCompute(Cs, KMeter, 1, 1, 1);
    }

    private static void TraceMirror(CommandBuffer cmd, Camera cam, Trace t, bool panes)
    {
        int div = Mathf.Max(1, (int)Lab.V("mirrordiv"));
        t.Fit((_w + div - 1) / div, (_h + div - 1) / div);
        foreach (int k in new[] { KMirror, KMirrorSettle })
        {
            cmd.SetComputeIntParam(Cs, "_Panes", panes ? 1 : 0);
            Tex(cmd, k, "_PaneNormal", panes ? _paneNormal : Sky.Blank);
            Tex(cmd, k, "_PaneDepth", panes ? _paneDepth : Sky.Blank);
            Tex(cmd, k, "_LabRainMap", _rain != null ? _rain : Sky.Blank);
        }
        Frame(cmd, KMirror, cam, t);
        Lamps.Bind(cmd, Cs);
        cmd.SetComputeFloatParam(Cs, "_WaterFar", Lab.V("waterfar"));
        cmd.SetComputeFloatParam(Cs, "_Streak", Lab.V("voxels") > 0 && Scene.Ready ? Lab.V("streak") : 0);
        Seen(cmd, KMirror, Lab.V("gi") > 0 ? Gi.Result : null, _toClip, Lab.V("gi") > 0 ? Lab.V("gigain") : 1);
        Tex(cmd, KMirror, "_Out", t.Raw); Tex(cmd, KMirror, "_GuideOut", t.Guide[_flip]);
        Run(cmd, KMirror, t);
        Settle(cmd, KMirrorSettle, cam, t, Lab.V("mirrorkeep"));
        if (Lab.V("mirrorsmooth") > 0) Smooth(cmd, t, (int)Lab.V("mirrorsmooth") + (panes ? 1 : 0), !panes);
    }

    private static void Uniforms(CommandBuffer cmd, Camera cam, bool gi, bool mirror)
    {
        cmd.SetGlobalVectorArray(Scene.Id("_LabAmbient"), Ambient);
        cmd.SetGlobalMatrix("_LabFromClip", _fromClip);
        cmd.SetGlobalVector("_LabFullSize", new Vector4(_w, _h, 1f / _w, 1f / _h));
        cmd.SetGlobalVector("_LabDepth", DepthParams(cam));
        cmd.SetGlobalVector("_LabCamAt", cam.transform.position);
        cmd.SetGlobalFloat("_LabHasGi", gi ? 1 : 0);
        cmd.SetGlobalFloat("_LabHasMirror", mirror ? 1 : 0);
        cmd.SetGlobalFloat("_LabGiGain", Mathf.Lerp(Lab.V("gigain"), Lab.V("giin"), Style.Inside));
        cmd.SetGlobalFloat("_LabHasHot", _hotNow ? Lab.V("hot") : 0);
        cmd.SetGlobalVector("_LabHotSize", Hot.Raw != null ? Hot.Size : Vector4.one);
        if (_rain == null) cmd.SetGlobalTexture("_LabRainMap", new RenderTargetIdentifier(Sky.Blank));
        cmd.SetGlobalFloat("_LabGiCap", Lab.V("gicap"));
        cmd.SetGlobalFloat("_LabGiKnee", Lab.V("giknee"));
        cmd.SetGlobalFloat("_LabInside", Style.Inside);
        cmd.SetGlobalFloat("_LabFill", Mathf.Lerp(Lab.V("fill"), Lab.V("fillin"), Style.Inside));
        cmd.SetGlobalFloat("_LabContact", Lab.V("contact"));
        cmd.SetGlobalFloat("_LabEven", _meter != null && Lab.V("voxels") > 0 ? Lab.V("even") : 0);
        cmd.SetGlobalTexture("_LabMeter", new RenderTargetIdentifier(_meter != null ? _meter : (Texture)Sky.Blank));
        cmd.SetGlobalFloat("_LabCoat", Lab.V("coat"));
        cmd.SetGlobalFloat("_LabRough", Lab.V("rough"));
        cmd.SetGlobalFloat("_LabMirrorGain", Lab.V("mirrorgain"));
        cmd.SetGlobalFloat("_LabPaneGain", Lab.V("panegain"));
        cmd.SetGlobalFloat("_LabMinSmooth", Lab.V("minsmooth"));
        cmd.SetGlobalFloat("_LabTime", Time.time);
        foreach (var (t, name) in new[] { (Gi, "_LabGi"), (Mirror, "_LabMirror"), (Glass, "_LabPane"), (Hot, "_LabHot") })
        {
            cmd.SetGlobalTexture(name, new RenderTargetIdentifier(t.Result != null ? t.Result : (Texture)Sky.Blank));
            cmd.SetGlobalTexture(name + "Guide", new RenderTargetIdentifier(t.Raw != null ? t.Guide[_flip] : (Texture)Sky.Blank));
        }
        cmd.SetGlobalVector("_LabGiSize", Gi.Raw != null ? Gi.Size : Vector4.one);
        cmd.SetGlobalVector("_LabMirrorSize", Mirror.Raw != null ? Mirror.Size : Glass.Raw != null ? Glass.Size : Vector4.one);
    }

    private static void Triangle(CommandBuffer cmd, int pass) => cmd.DrawProcedural(Matrix4x4.identity, _compose, pass, MeshTopology.Triangles, 3, 1);

    // ---- glass and water -----------------------------------------------------------------------------------------

    /// <summary>Draws glass and water into a G-buffer of their own, before the frame: the renderer would not notice a changed target.</summary>
    internal static void PaneBuffer(Camera cam)
    {
        var cmd = PaneCmd;
        cmd.Clear();
        _paneDraws = 0;
        if (Lab.V("panes") <= 0) return;
        if (_paneNormal == null || _paneNormal.width != _w || _paneNormal.height != _h)
        {
            foreach (var rt in new[] { _paneNormal, _paneDepth, _paneZ }) if (rt != null) { rt.Release(); Object.Destroy(rt); }
            _paneNormal = Make("pane normal", _w, _h, RenderTextureFormat.ARGBHalf, 0, false);
            _paneDepth = Make("pane depth", _w, _h, RenderTextureFormat.RFloat, 0, false);
            _paneZ = Make("pane z", _w, _h, RenderTextureFormat.Depth, 32, false);
        }
        var targets = new Il2CppStructArray<RenderTargetIdentifier>(2);
        targets[0] = new RenderTargetIdentifier(_paneNormal);
        targets[1] = new RenderTargetIdentifier(_paneDepth);
        cmd.SetRenderTarget(targets, new RenderTargetIdentifier(_paneZ));
        cmd.ClearRenderTarget(true, true, Color.clear);
        cmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.projectionMatrix);
        cmd.SetGlobalFloat("_LabTime", Time.time);
        cmd.SetGlobalVector("_LabEyeAt", cam.transform.position);
        Vector3 at = cam.transform.position, fwd = cam.transform.forward;
        float reach = Lab.V("panereach");
        bool? water = null;
        bool? coat = null;
        // Most panes of the town are far away. Which are close is looked up now and then, and at once after a jump.
        if (++_paneAge >= 8 || (at - _paneFrom).sqrMagnitude > 9 || _paneOf != Scene.Panes.Count || _paneReach != reach) NearPanes(at, reach);
        foreach (var p in PanesNear)
        {
            Vector3 c = (p.Min + p.Max) * 0.5f, to = c - at;
            float r = (p.Max - p.Min).magnitude * 0.5f, d = to.magnitude;
            if (d - r > (p.Water ? 400 : reach) || Vector3.Dot(to, fwd) < -r) continue;
            if (p.R == null || !p.R.isVisible) continue;
            if (water != p.Water) { water = p.Water; cmd.SetGlobalFloat("_LabWater", p.Water ? 1 : 0); }
            if (coat != p.Coat) { coat = p.Coat; cmd.SetGlobalFloat("_LabGloss", p.Coat ? 0.9f : 0.97f); }
            for (int i = p.Coat ? p.Part : 0; i < (p.Coat ? p.Part + 1 : p.Parts); i++) 
            {
                if (!p.Coat && (p.Clear & 1 << (i & 31)) == 0) continue;
                cmd.DrawRenderer(p.R, _compose, i, 4); _paneDraws++;
            }
            if (p.Sea) _seas++;
        }
        Graphics.ExecuteCommandBuffer(cmd);
    }

    private static readonly List<Scene.Pane> PanesNear = new();
    private static Vector3 _paneFrom;
    private static int _paneAge, _paneOf;
    private static float _paneReach;

    private static void NearPanes(Vector3 at, float reach)
    {
        _paneAge = 0; _paneFrom = at; _paneOf = Scene.Panes.Count; _paneReach = reach;
        PanesNear.Clear();
        bool coat = Lab.V("coat") > 0;
        foreach (var p in Scene.Panes)
        {
            if (p.Coat && !coat) continue;
            // Questions to the engine are slow. Cars are asked each time, they may have come from afar, the rest take turns.
            if (p.Moves || (_paneTurn++ & 1) == 0)
            {
                p.Drawn = p.R != null && p.R.enabled && p.R.gameObject.activeInHierarchy;
                if (p.Moves && p.Drawn) { var b = p.R.bounds; p.Min = b.min; p.Max = b.max; }
            }
            if (!p.Drawn) continue;
            float r = (p.Max - p.Min).magnitude * 0.5f + 5;
            if (((p.Min + p.Max) * 0.5f - at).magnitude - r <= (p.Water ? 400 : reach)) PanesNear.Add(p);
        }
    }

    private static int _seas;

    /// <summary>
    /// The newer sea of the game writes its waves into the G-buffer. They join glass and ponds, so that the sea gets a traced mirror
    /// image in place of the game's sky probe, which is off. True when there is sea in view.
    /// </summary>
    private static bool Sea(CommandBuffer cmd, Camera cam)
    {
        if (Lab.V("mirror") <= 0 || !Game.SeaInView(cam)) return false;
        var renderer = cam.GetComponent<UniversalAdditionalCameraData>().scriptableRenderer;
        var from = Target(renderer, out string tried);
        if (from == null) { Trouble("sea", tried); return false; }
        var targets = new Il2CppStructArray<RenderTargetIdentifier>(2);
        targets[0] = new RenderTargetIdentifier(_paneNormal);
        targets[1] = new RenderTargetIdentifier(_paneDepth);
        cmd.SetRenderTarget(targets, new RenderTargetIdentifier(_paneZ));
        Triangle(cmd, 1);
        Back(cmd, renderer, from);
        _seas++;
        return true;
    }

    /// <summary>Gives the renderer the target of its picture back.</summary>
    internal static void Back(CommandBuffer cmd, Camera cam)
    {
        var renderer = cam.GetComponent<UniversalAdditionalCameraData>().scriptableRenderer;
        var from = Target(renderer, out string tried);
        if (from == null) Trouble("car mirrors", tried); else Back(cmd, renderer, from);
    }

    // The renderer believes its own target is still set and would not set it again.
    private static void Back(CommandBuffer cmd, ScriptableRenderer renderer, RenderTexture color)
    {
        var depth = renderer.cameraDepthTargetHandle;
        if (depth?.rt != null) cmd.SetRenderTarget(new RenderTargetIdentifier(color), new RenderTargetIdentifier(depth.rt)); else cmd.SetRenderTarget(new RenderTargetIdentifier(color));
    }

    private static readonly Dictionary<string, string> Troubles = new();

    private static void Trouble(string part, string why)
    {
        if (!Troubles.TryGetValue(part, out string last) || last != why) Core.Log.Error($"{part}: missing in this frame, the picture of the camera cannot be reached: {why}");
        Troubles[part] = why;
    }

    /// <summary>After the transparent surfaces: their mirror image goes on top.</summary>
    internal static void PaneLight(CommandBuffer cmd, Camera cam)
    {
        if (Lab.V("panes") > 0 && Sea(cmd, cam) | _paneDraws > 0)
        {
            int times = Mathf.Max(1, (int)Lab.V("load"));
            for (int n = 0; n < times; n++) TraceMirror(cmd, cam, Glass, true);
            Uniforms(cmd, cam, false, false);
            cmd.SetGlobalTexture("_PaneNormal", new RenderTargetIdentifier(_paneNormal));
            cmd.SetGlobalTexture("_PaneDepth", new RenderTargetIdentifier(_paneDepth));
            cmd.SetGlobalVector("_LabMirrorSize", Glass.Size);
            Triangle(cmd, 2);
        }
        if (Lab.V("show") > 0)
        {
            Uniforms(cmd, cam, true, true);
            if (Lab.V("show") == 3 && Glass.Raw != null) cmd.SetGlobalVector("_LabMirrorSize", Glass.Size);
            cmd.SetGlobalFloat("_LabShow", Lab.V("show"));
            Triangle(cmd, 3);
        }
        _havePast = true;
    }

    private static RenderTexture _shot, _eye;
    private static bool _eyeOpen;
    private static int _graded;

    /// <summary>
    /// The picture the camera draws into at this moment. The public property is empty when a feature of the game has set the
    /// target by its identifier only, so the renderer's own pair of buffers is asked first.
    /// </summary>
    private static RenderTexture Target(ScriptableRenderer renderer, out string tried)
    {
        var own = renderer.TryCast<UniversalRenderer>();
        var back = own?.m_ColorBufferSystem?.PeekBackBuffer();
        if (back?.rt != null) { tried = "back buffer " + back.name; return back.rt; }
        var active = own?.m_ActiveCameraColorAttachment;
        if (active?.rt != null) { tried = "active target " + active.name; return active.rt; }
        var open = renderer.cameraColorTargetHandle;
        tried = $"renderer {(own == null ? "is not the universal one" : "ok")}, back buffer {(back == null ? "none" : "without texture")}, active {(active == null ? "none" : "without texture")}, public {(open == null ? "none" : open.rt == null ? "without texture" : "ok")}";
        return open?.rt;
    }

    /// <summary>Soft light around bright things and a film curve for them, after the game's fog and before its own post-processing. Menus and phone come later.</summary>
    internal static void Grade(CommandBuffer cmd, Camera cam)
    {
        if (Lab.V("grade") <= 0 || cam == null || Carrier.FilmLate) return;
        var renderer = cam.GetComponent<UniversalAdditionalCameraData>().scriptableRenderer;
        var from = Target(renderer, out string tried);
        if (from == null || from.antiAliasing > 1) { Trouble("film look", from == null ? tried : from.antiAliasing + "x MSAA"); return; }
        if (_shot == null || _shot.width != from.width || _shot.height != from.height || _shot.graphicsFormat != from.graphicsFormat)
        {
            if (_shot != null) { _shot.Release(); Object.Destroy(_shot); }
            _shot = new RenderTexture(from.width, from.height, 0, from.graphicsFormat) { name = "Radiance shot", useMipMap = true, autoGenerateMips = false, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            _shot.Create();
            Core.Log.Msg($"grade: works on {from.width}x{from.height} {from.graphicsFormat}, {tried}");
        }
        cmd.CopyTexture(new RenderTargetIdentifier(from), 0, 0, new RenderTargetIdentifier(_shot), 0, 0);
        if (Lab.V("auto") > 0 || Lab.V("bloom") > 0) cmd.GenerateMips(_shot);
        cmd.SetGlobalTexture("_LabShot", new RenderTargetIdentifier(_shot));
        if (Lab.V("auto") > 0)
        {
            if (_eye == null) _eye = Make("eye", 1, 1, RenderTextureFormat.RFloat, 0, false);
            cmd.SetGlobalFloat("_LabAdapt", _eyeOpen ? 1 - Mathf.Exp(-Time.unscaledDeltaTime * 3) : 1);
            cmd.SetRenderTarget(new RenderTargetIdentifier(_eye));
            Triangle(cmd, 7);
        }
        _eyeOpen = Lab.V("auto") > 0;
        cmd.SetGlobalTexture("_LabEye", new RenderTargetIdentifier(_eye != null ? _eye : (Texture)Sky.Blank));
        cmd.SetGlobalVector("_LabAuto", new Vector4(Lab.V("auto"), Lab.V("automin"), Lab.V("automax"), Game.Exposure()));
        int w4 = Mathf.Max(1, from.width / 4), h4 = Mathf.Max(1, from.height / 4);
        if (_wide == null || _wide.width != w4 || _wide.height != h4)
        {
            if (_wide != null) { _wide.Release(); Object.Destroy(_wide); }
            _wide = Make("wide", w4, h4, RenderTextureFormat.ARGBHalf, 0, false);
        }
        cmd.SetGlobalVector("_LabFullSize", new Vector4(from.width, from.height, 1f / from.width, 1f / from.height));
        cmd.SetGlobalVector("_LabWideSize", new Vector4(w4, h4, 1f / w4, 1f / h4));
        if (Lab.V("bloom") > 0) { cmd.SetRenderTarget(new RenderTargetIdentifier(_wide)); Triangle(cmd, 8); }
        cmd.SetGlobalTexture("_LabWide", new RenderTargetIdentifier(_wide));
        cmd.SetGlobalFloat("_LabHue", Lab.V("hue"));
        Back(cmd, renderer, from);
        cmd.SetGlobalVector("_LabFullSize", new Vector4(from.width, from.height, 1f / from.width, 1f / from.height));
        cmd.SetGlobalFloat("_LabVivid", Lab.V("vivid"));
        cmd.SetGlobalVector("_LabGrade", new Vector4(Lab.V("grade"), Lab.V("exposure"), Lab.V("bloom"), 0));
        Triangle(cmd, 6);
        _graded++;
    }

#if DEBUG
    /// <summary>When set, the picture before the film look is written there as raw numbers, so that the look can be tuned without the game.</summary>
    internal static string SaveNext;

    internal static void Save()
    {
        if (SaveNext == null || _shot == null) return;
        string file = SaveNext;
        SaveNext = null;
        int w = _shot.width / 2, h = _shot.height / 2;
        var small = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
        var before = RenderTexture.active;
        var read = new Texture2D(w, h, TextureFormat.RGBAFloat, false, true);
        try
        {
            Graphics.Blit(_shot, small);
            RenderTexture.active = small;
            read.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
            byte[] raw = read.GetRawTextureData();
            using (var to = File.Create(file)) { to.Write(BitConverter.GetBytes(w)); to.Write(BitConverter.GetBytes(h)); to.Write(raw); }
            Lab.Say($"hdr: {w}x{h} written to {file}");
        }
        catch (Exception e) { Core.Log.Error($"hdr: {file} cannot be written: {e}"); }
        finally { RenderTexture.active = before; RenderTexture.ReleaseTemporary(small); Object.Destroy(read); }
    }
#endif

    /// <summary>Where the rays of the moving lamps landed, read back from the card: how many hit, how far, how bright.</summary>
    internal static string Sparks()
    {
        if (_spark == null) return "no moving lamp was traced yet";
        var before = RenderTexture.active;
        var read = new Texture2D(96, 3, TextureFormat.RGBAFloat, false, true);
        try
        {
            RenderTexture.active = _spark;
            read.ReadPixels(new Rect(0, 0, 96, 3), 0, 0, false);
            // Which way up the rows come back depends on the graphics interface, the normals tell.
            Color Row(int i, int row) => read.GetPixel(i, row);
            bool upside = false;
            for (int i = 0; i < 96; i++) if (Row(i, 0).a > 0 || Row(i, 2).a > 0) { upside = Row(i, 2).a > 0; break; }
            var lines = new List<string>();
            int hits = 0; Color sum = Color.black;
            for (int i = 0; i < 96; i++)
            {
                Color at = Row(i, upside ? 2 : 0), n = Row(i, 1), light = Row(i, upside ? 0 : 2);
                if (at.a <= 0) continue;
                hits++; sum += light;
                if (hits % 6 == 1) lines.Add($"{i}: at ({at.r:0.00}, {at.g:0.00}, {at.b:0.00}) area {at.a:0.000} normal ({n.r:0.0}, {n.g:0.0}, {n.b:0.0}) light ({light.r:0.0000}, {light.g:0.0000}, {light.b:0.0000})");
            }
            return $"{hits} of 96 patches lit, light in all ({sum.r:0.000}, {sum.g:0.000}, {sum.b:0.000}) | " + string.Join(" | ", lines);
        }
        finally { RenderTexture.active = before; Object.Destroy(read); }
    }

    /// <summary>Graphics memory of the pictures in MB, from their sizes.</summary>
    internal static float Memory()
    {
        long bytes = 0;
        foreach (var t in new[] { Gi, Mirror, Glass, Hot }) if (t.Raw != null) bytes += 7L * t.W * t.H * 8;
        if (_paneNormal != null) bytes += (long)_w * _h * (8 + 4 + 4);
        return bytes / 1048576f;
    }

    internal static void Forget() { _havePast = false; _eyeOpen = false; }
    internal static string Describe() => $"{_w}x{_h}, film look drawn {_graded}x, sea {_seas}x, gi {Gi.W}x{Gi.H}, mirror {Mirror.W}x{Mirror.H}, {_paneDraws} pane draws, sky {(Sky.Cube != null ? Sky.Cube.name + " " + Sky.Cube.width : "none")}, {Fog.Describe()}";
}

/// <summary>The sky for mirrors: the cube the game blends for time and weather, or a probe of our own when that is missing or tiny.</summary>
internal static class Sky
{
    internal static Texture Cube => Own ? (_probe != null && _done ? _probe.texture : null) : _game;
    /// <summary>rgb scales the sky as the game does with its cube, w = 1 when there is a cube.</summary>
    internal static Vector4 Tint { get { float g = Lab.V("skymirror") * (Own ? 1 : Game.Reflections); return new Vector4(g, g, g, Cube != null ? 1 : 0); } }
    // The cubes of the game are painted for a few hours of the day, with a warm glow that stands where the real sky has none.
    private static bool Own => Lab.V("ownsky") > 0 && _probe != null && _done || _game == null || _game.width < 32;
    private static Texture _game;
    private static string _said;
    internal static Cubemap Black;
    internal static Texture2D Blank;
    private static ReflectionProbe _probe;
    private static bool _done;
    private static int _render = -1;
    private static float _next;

    internal static void Begin()
    {
        Black = new Cubemap(4, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
        Blank = new Texture2D(4, 4, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave };
        for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++) Blank.SetPixel(x, y, Color.clear);
        Blank.Apply();
        Probe();
    }

    /// <summary>The probe belongs to the scene and goes with it, so every world needs a new one.</summary>
    internal static void Probe()
    {
        if (_probe != null) return;
        _done = false; _render = -1;
        if (RenderSettings.skybox == null) { Core.Log.Warning("sky: the scene has no skybox material, mirrors show the ambient colour"); return; }
        var go = new GameObject("Radiance_SkyProbe");
        _probe = go.AddComponent<ReflectionProbe>();
        _probe.mode = ReflectionProbeMode.Realtime;
        _probe.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
        _probe.timeSlicingMode = ReflectionProbeTimeSlicingMode.IndividualFaces;
        _probe.resolution = 128;
        _probe.hdr = true;
        _probe.size = Vector3.zero; // lights nothing by itself
        _probe.importance = 0;
        _probe.cullingMask = 0; // the sky alone
        _probe.nearClipPlane = 0.5f;
        _probe.farClipPlane = 1000f;
        _probe.clearFlags = ReflectionProbeClearFlags.Skybox;
        Core.Log.Msg("sky: probe of " + RenderSettings.skybox.name + " ready");
    }

    internal static void Tick(Vector3 cam)
    {
        _game = Il2CppScheduleOne.Reflections.SkyReflectionSource.Cube;
        string now = Own ? "own probe" : $"cube of the game, {_game.width} px, {_game.mipmapCount} mips";
        if (now != _said) { _said = now; Core.Log.Msg("sky: mirrors show the " + now); }
        if (_probe == null || Lab.V("ownsky") <= 0 && !Own) return;
        if (_render >= 0 && _probe.IsFinishedRendering(_render)) { _done = true; _render = -1; _next = Time.unscaledTime + 5f; }
        if (_render >= 0 || Time.unscaledTime < _next) return;
        var at = new Vector3(cam.x, 600f, cam.z);
        _probe.transform.position = at;
        _render = _probe.RenderProbe();
    }
}

/// <summary>The game's fog, which it draws over the finished picture and therefore not into mirrors.</summary>
internal static class Fog
{
    internal static Vector4 Color, Shape = new(0, 300, 600, 1);
    private static bool _failed;

    internal static void Read()
    {
        if (_failed) return;
        try
        {
            var c = Shader.GetGlobalColor("_FogColor").linear;
            float start = Shader.GetGlobalFloat("_FogStart"), end = Shader.GetGlobalFloat("_FogEnd");
            // At density 1 the game's fog hides 99 % at its end distance.
            Color = new Vector4(c.r, c.g, c.b, Shader.GetGlobalFloat("_FogDensity") * Lab.V("fog") * 4.6f / Mathf.Max(end - start, 1));
            Shape = new Vector4(start, Shader.GetGlobalFloat("_StartFogHeightFade"), Shader.GetGlobalFloat("_EndFogHeightFade"), 1);
        }
        catch (Exception e)
        {
            _failed = true;
            Color = Vector4.zero;
            Core.Log.Warning("fog: the game's values cannot be read, mirrors show the sky without it: " + e.Message);
        }
    }

    internal static string Describe() => $"fog {Color.x:0.000} {Color.y:0.000} {Color.z:0.000} per metre {Color.w:0.00000} from {Shape.x:0} m, fades {Shape.y:0}..{Shape.z:0} m";
}
