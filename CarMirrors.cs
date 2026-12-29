using Il2CppScheduleOne.Vehicles;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Radiance;

/// <summary>
/// A mod can give a car a mirror of its own: a realtime reflection probe on the car, as Chassis does for chrome paint. It sees
/// the street from the car at full sharpness, which the traced mirror image cannot match on a whole body of chrome. On such a
/// car its picture takes the place of the traced one, so nothing is mirrored twice.
/// </summary>
internal static class CarMirrors
{
    private const float Reach = 60;
    private sealed class Car { internal ReflectionProbe Probe; internal List<Renderer> Parts; }

    private static readonly List<Car> Cars = new();
    private static RenderTexture _picture;
    private static int _age;
    private static bool _off;
    internal static int Drawn;

    /// <summary>Draws the mirror image of every such car near the camera into a picture that the light step reads.</summary>
    internal static void Draw(CommandBuffer cmd, Camera cam, Material compose, int w, int h)
    {
        Drawn = 0;
        cmd.SetGlobalFloat("_LabHasCars", 0);
        if (_off || Lab.V("carmirror") <= 0) return;
        try
        {
            if (_age-- <= 0) { _age = 60; Find(); }
            if (Cars.Count == 0) return;
            Vector3 at = cam.transform.position;
            foreach (var c in Cars)
            {
                if (c.Probe == null || !c.Probe.isActiveAndEnabled || (c.Probe.transform.position - at).sqrMagnitude > Reach * Reach) continue;
                var image = c.Probe.texture;
                if (image == null) continue;
                if (Drawn == 0) Clear(cmd, w, h);
                cmd.SetGlobalTexture("_LabCarCube", new RenderTargetIdentifier(image));
                cmd.SetGlobalVector("_LabCarDecode", c.Probe.textureHDRDecodeValues);
                foreach (var r in c.Parts)
                {
                    if (r == null || !r.isVisible) continue;
                    int parts = r.sharedMaterials.Length;
                    for (int i = 0; i < parts; i++) cmd.DrawRenderer(r, compose, i, 9);
                }
                Drawn++;
            }
            if (Drawn == 0) return;
            cmd.SetGlobalTexture("_LabCars", new RenderTargetIdentifier(_picture));
            cmd.SetGlobalFloat("_LabHasCars", 1);
            Picture.Back(cmd, cam);
        }
        catch (Exception e)
        {
            _off = true;
            Core.Log.Error("car mirrors: cannot be read, chrome shows the traced mirror image instead: " + e);
            cmd.SetGlobalFloat("_LabHasCars", 0);
            Picture.Back(cmd, cam);
        }
    }

    private static void Clear(CommandBuffer cmd, int w, int h)
    {
        if (_picture == null || _picture.width != w || _picture.height != h)
        {
            if (_picture != null) { _picture.Release(); Object.Destroy(_picture); }
            _picture = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBHalf) { name = "Radiance car mirrors", filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
            _picture.Create();
        }
        cmd.SetRenderTarget(new RenderTargetIdentifier(_picture));
        cmd.ClearRenderTarget(false, true, Color.clear);
    }

    private static void Find()
    {
        int before = Cars.Count;
        Cars.Clear();
        foreach (var p in Object.FindObjectsOfType<ReflectionProbe>())
        {
            if (p.mode != ReflectionProbeMode.Realtime) continue;
            var car = p.GetComponentInParent<LandVehicle>();
            if (car == null) continue;
            var parts = new List<Renderer>();
            foreach (var r in car.GetComponentsInChildren<MeshRenderer>()) if (r != null && r.enabled) parts.Add(r);
            Cars.Add(new Car { Probe = p, Parts = parts });
        }
        if (Cars.Count != before) Core.Log.Msg($"car mirrors: {Cars.Count} cars bring their own mirror image");
    }
}
