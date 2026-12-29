using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace Radiance;

/// <summary>What the running game offers to a lighting mod: card, render path, meshes, lights.</summary>
internal static class Info
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte BoolCall();

    // The managed getter is stripped, the engine call behind it may still be registered.
    private static string Native(string name)
    {
        IntPtr p = IL2CPP.il2cpp_resolve_icall(name);
        return p == IntPtr.Zero ? "call not in the engine" : Marshal.GetDelegateForFunctionPointer<BoolCall>(p)() != 0 ? "yes" : "no";
    }

    internal static void Print()
    {
        Try("card", () => $"{SystemInfo.graphicsDeviceName}, {SystemInfo.graphicsDeviceType}, {SystemInfo.graphicsDeviceVersion}, {SystemInfo.graphicsMemorySize} MB, compute {SystemInfo.supportsComputeShaders}, screen {Screen.width}x{Screen.height}, multithreaded {SystemInfo.graphicsMultiThreaded}");
        Try("raytracing", () => Native("UnityEngine.SystemInfo::SupportsRayTracing()") + " / " + Native("UnityEngine.SystemInfo::SupportsRayTracing"));
        Try("urp", () =>
        {
            var u = GraphicsSettings.currentRenderPipeline.Cast<UniversalRenderPipelineAsset>();
            return $"{u.name}, scale {u.renderScale}, hdr {u.supportsHDR}, depth {u.supportsCameraDepthTexture}, opaque {u.supportsCameraOpaqueTexture}, shadows {u.shadowDistance} m, quality {QualitySettings.GetQualityLevel()}, vsync {QualitySettings.vSyncCount}, limit {Application.targetFrameRate}";
        });
        Try("cameras", () => string.Join(" | ", Camera.allCameras.Select(c =>
        {
            var d = c.GetComponent<UniversalAdditionalCameraData>();
            return $"{c.name} depth {c.depth} mask 0x{c.cullingMask:X} type {(d != null ? d.renderType.ToString() : "-")} renderer {(d != null && d.scriptableRenderer != null ? d.scriptableRenderer.GetIl2CppType().Name : "-")} target {(c.targetTexture != null ? c.targetTexture.name : "screen")}{(c == Camera.main ? " MAIN" : "")}";
        })));
        Try("ambient", () => $"mode {RenderSettings.ambientMode}, sky {RenderSettings.ambientSkyColor}, equator {RenderSettings.ambientEquatorColor}, ground {RenderSettings.ambientGroundColor}, intensity {RenderSettings.ambientIntensity}, reflections {RenderSettings.reflectionIntensity} {RenderSettings.defaultReflectionMode}, fog {RenderSettings.fog}");
        Try("probes", () => string.Join(" | ", Object.FindObjectsOfType<ReflectionProbe>().Select(p => $"{p.name} {p.mode} {p.resolution}px at {p.transform.position:F0} size {p.size:F0} x{p.intensity} tex {(p.texture != null ? p.texture.name + " " + p.texture.width : "-")}")));
        Try("lights", () =>
        {
            var all = Object.FindObjectsOfType<Light>();
            var at = Camera.main.transform.position;
            var near = all.Where(l => l.isActiveAndEnabled && l.type != LightType.Directional && Vector3.Distance(l.transform.position, at) < 64f).ToArray();
            var sun = all.Where(l => l.isActiveAndEnabled && l.type == LightType.Directional).Select(l => $"{l.name} {l.color} x{l.intensity}");
            return $"{all.Length} active, {near.Length} on within 64 m ({near.Count(l => l.type == LightType.Spot)} spot, {near.Count(l => l.shadows != LightShadows.None)} with shadows), directional: {string.Join("; ", sun)}";
        });
        Try("meshes", () =>
        {
            var at = Camera.main.transform.position;
            var all = Object.FindObjectsOfType<MeshRenderer>();
            int readable = 0, isStatic = 0, near = 0, near16 = 0, big = 0;
            long triangles = 0;
            var layers = new Dictionary<string, int>();
            var shaders = new Dictionary<string, int>();
            var seen = new HashSet<int>();
            float x0 = 1e9f, x1 = -1e9f, z0 = 1e9f, z1 = -1e9f;
            foreach (var r in all)
            {
                if (!r.enabled) continue;
                var b = r.bounds;
                if (b.size.magnitude < 500f) { x0 = Mathf.Min(x0, b.min.x); x1 = Mathf.Max(x1, b.max.x); z0 = Mathf.Min(z0, b.min.z); z1 = Mathf.Max(z1, b.max.z); }
                if (r.isPartOfStaticBatch) isStatic++;
                float d = Mathf.Sqrt(b.SqrDistance(at));
                if (d > 64f) continue;
                near++;
                if (d < 16f) near16++;
                if (b.size.magnitude > 0.5f) big++;
                string layer = LayerMask.LayerToName(r.gameObject.layer);
                layers[layer] = layers.GetValueOrDefault(layer) + 1;
                var m = r.sharedMaterial;
                if (m != null) { string s = m.shader.name; shaders[s] = shaders.GetValueOrDefault(s) + 1; }
                var f = r.GetComponent<MeshFilter>();
                if (f == null || f.sharedMesh == null || !seen.Add(f.sharedMesh.GetInstanceID())) continue;
                if (f.sharedMesh.isReadable) readable++;
                for (int i = 0; i < f.sharedMesh.subMeshCount; i++) triangles += f.sharedMesh.GetIndexCount(i) / 3;
            }
            string Top(Dictionary<string, int> d) => string.Join(", ", d.OrderByDescending(k => k.Value).Take(14).Select(k => $"{k.Key} {k.Value}"));
            return $"{all.Length} renderers, {isStatic} static batched; within 64 m: {near} ({near16} within 16 m, {big} larger than 0.5 m), {seen.Count} different meshes, {readable} readable, {triangles} triangles in them; map {x0:F0}..{x1:F0} x {z0:F0}..{z1:F0}\n  layers: {Top(layers)}\n  shaders: {Top(shaders)}";
        });
        Try("skinned", () => Object.FindObjectsOfType<SkinnedMeshRenderer>().Length + " skinned renderers active");
    }

    private static void Try(string name, Func<string> read)
    {
        try { Lab.Say(name + ": " + read()); }
        catch (Exception e) { Lab.Say(name + ": not readable, " + e.GetType().Name + " " + e.Message.Split('\n')[0]); }
    }
}
