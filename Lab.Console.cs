using System.Globalization;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace Radiance;

/// <summary>Console commands for checks and measurements. Only part of a debug build.</summary>
internal static partial class Lab
{
    internal static void Proof(CommandBuffer cmd)
    {
        cmd.SetGlobalFloat("_LabMode", V("proof"));
        cmd.DrawProcedural(Matrix4x4.identity, _proof, 0, MeshTopology.Triangles, 3, 1);
    }

    internal static void Say(string text) => Core.Log.Msg("[lab] " + text);
    private static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    private static float N(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    internal static void Command(string[] a)
    {
        string what = a.Length > 0 ? a[0].ToLowerInvariant() : "help";
        switch (what)
        {
            case "on":
                Switch(); Say("on"); break;
            case "off": On = false; Say("off"); break;
            case "level":
                int level = Math.Clamp((int)N(a[1]), 0, Levels.Names.Length - 1);
                if (level == 0) On = false; else Levels.Set(level, level);
                Say("level " + Levels.Names[level]);
                break;
            case "style": Style.Set(a.Length > 1 ? a[1] : "game"); break;
            case "clip": MelonLoader.MelonCoroutines.Start(Clip.Run(a[1], int.Parse(a[2]), a.Skip(3).Select(N).ToArray())); break;
            case "set":
                if (a.Length < 3 || !Values.ContainsKey(a[1])) { Say("values: " + string.Join(", ", Values.Select(v => v.Key + " " + F(v.Value)))); break; }
                for (int i = 1; i + 1 < a.Length; i += 2) Values[a[i]] = N(a[i + 1]);
                Say(string.Join(", ", a.Skip(1)));
                break;
            case "info": Info.Print(); break;
            case "options":
                // options | options light|reflections|film|overall <number>, picked in the row of the menu
                if (a.Length > 2)
                {
                    string row = a[1] switch { "light" => "RadianceLight", "reflections" => "RadianceReflections", "film" => "RadianceFilm", _ => "Radiance" };
                    if (!Menu.Pick(row, (int)N(a[2]))) { Say("no row " + row + " in the menu"); break; }
                    // Values set by hand go back to those of the step, also when the step stays the same.
                    Follow();
                }
                Say("options: " + Options.Describe() + " | " + Menu.Describe());
                break;
            case "game": Say("game: " + Game.Describe()); break;
            case "numbers": Say("numbers: " + Game.Numbers()); break;
            case "hdr": Picture.SaveNext = a[1]; Say("hdr: the next frame goes to " + a[1]); break;
            case "collect": Scene.Collect(); break;
            case "state": Say($"pictures {F(Picture.Memory())} MB, scene {Scene.Memory} MB | " + Carrier.Describe() + " | " + Picture.Describe() + " | " + Style.Describe() + " | " + Scene.Describe()); break;
            case "rush": Scene.Rush(); Picture.Forget(); Say("light starts over"); break;
            case "lights":
                // lights on | off: every light switch near the camera
                bool shine = a.Length < 2 || a[1] != "off";
                int found = 0;
                foreach (var s in Object.FindObjectsOfType<Il2CppScheduleOne.Misc.ModularSwitch>())
                {
                    if (Vector3.Distance(s.transform.position, Camera.main.transform.position) > 12) continue;
                    if (shine) s.SwitchOn(); else s.SwitchOff();
                    found++;
                    Say($"switch {s.transform.parent?.name}/{s.name} at {s.transform.position} on {s.isOn}");
                }
                Say($"lights {(shine ? "on" : "off")}: {found} switches");
                break;
            case "lamps":
                foreach (var t in Object.FindObjectsOfType<Light>(true))
                    if (Vector3.Distance(t.transform.position, Camera.main.transform.position) < 25)
                        Say($"{t.name} {t.type} at {t.transform.position} forward {t.transform.forward} range {F(t.range)} intensity {F(t.intensity)} x{F(t.bounceIntensity)} {t.color} shadows {t.shadows} spot {F(t.spotAngle)} layers {t.renderingLayerMask:X} mode {t.renderMode} enabled {t.enabled} active {t.gameObject.activeInHierarchy} culled {t.GetComponent<Il2CppScheduleOne.DevUtilities.OptimizedLight>()?.IsCulled}");
                break;
#if DEBUG
            case "glows": foreach (string line in Scene.Glowing(Camera.main.transform.position, 30)) Say(line); Say("glows listed"); break;
#endif
            case "sparks": Say("sparks: " + Picture.Sparks()); break;
            case "ui": Ui(); break;
            case "cost": Say(Cost.Report()); break;
            case "forget": Picture.Forget(); Say("past dropped"); break;
            case "menu":
                var menu = Il2CppScheduleOne.UI.PauseMenu.Instance;
                if (menu == null) { Say("no pause menu yet"); break; }
                if (a.Length > 1 && a[1] == "close") menu.Resume(); else menu.Pause();
                Say("pause menu " + (menu.IsPaused ? "open" : "closed"));
                break;
            case "torch":
                var phone = Il2CppScheduleOne.DevUtilities.PlayerSingleton<Il2CppScheduleOne.UI.Phone.Phone>.Instance;
                if (phone == null) { Say("torch: no phone yet"); break; }
                bool want = a.Length < 2 || a[1] != "off";
                if (phone.FlashlightOn != want) phone.ToggleFlashlight();
                Say("torch " + (phone.FlashlightOn ? "on" : "off"));
                break;
            case "freeze": Time.timeScale = a.Length > 1 && a[1] == "off" ? 1 : 0; Say("time scale " + F(Time.timeScale)); break;
            case "box": Spawn(a); break;
            case "bench": MelonLoader.MelonCoroutines.Start(Bench.Run(a.Skip(1).ToArray())); break;
            default: Say("on | off | style game | style unreal | set <name> <value> ... | options [light|reflections|film|overall <number>] | state | info | game | numbers | hdr <file> | collect | box <x y z> <sx sy sz> <r g b> [glow] | box clear | menu open | menu close | torch on | torch off | freeze on | freeze off | bench <frames> <rounds> <label=name:value,...> ..."); break;
        }
    }

    private static readonly List<GameObject> Boxes = new();

    /// <summary>A coloured or glowing box, to see what light from outside the picture does.</summary>
    /// <summary>Who draws the interface: all cameras and all canvases that are switched on.</summary>
    private static void Ui()
    {
        foreach (var c in Camera.allCameras)
        {
            var d = c.GetComponent<UniversalAdditionalCameraData>();
            var stack = d != null && d.renderType == CameraRenderType.Base ? d.cameraStack : null;
            string over = "";
            for (int i = 0; stack != null && i < stack.Count; i++) over += " " + stack[i].name;
            Say($"camera {c.name} depth {F(c.depth)} {(d == null ? "without data" : d.renderType.ToString())} main {c == Camera.main} to {(c.targetTexture == null ? "screen" : c.targetTexture.name)} mask 0x{c.cullingMask:x} clear {c.clearFlags} stack:{over}");
        }
        foreach (var c in Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None))
            if (c.isRootCanvas && c.isActiveAndEnabled) Say($"canvas {c.name} {c.renderMode} order {c.sortingOrder} plane {F(c.planeDistance)} camera {(c.worldCamera == null ? "none" : c.worldCamera.name)}");
        Say($"time scale {F(Time.timeScale)}, screen {Screen.width}x{Screen.height}");
    }

    private static void Spawn(string[] a)
    {
        if (a.Length > 1 && a[1] == "clear") { foreach (var b in Boxes) if (b != null) Object.Destroy(b); Boxes.Clear(); Scene.Collect(); Say("boxes gone"); return; }
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = "Radiance_Box";
        go.transform.position = new Vector3(N(a[1]), N(a[2]), N(a[3]));
        go.transform.localScale = new Vector3(N(a[4]), N(a[5]), N(a[6]));
        var color = new Color(N(a[7]), N(a[8]), N(a[9]));
        float glow = a.Length > 10 ? N(a[10]) : 0;
        var m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        m.SetColor("_BaseColor", color);
        if (glow > 0) { m.EnableKeyword("_EMISSION"); m.SetColor("_EmissionColor", color * glow); }
        go.GetComponent<MeshRenderer>().sharedMaterial = m;
        Boxes.Add(go);
        Scene.Collect();
        Say($"box at {go.transform.position}");
    }
}
