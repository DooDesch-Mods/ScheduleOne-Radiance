using System.Globalization;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace Radiance;

/// <summary>Switches and the order of the work of one frame.</summary>
internal static partial class Lab
{
    internal static bool On;
    internal static readonly SortedDictionary<string, float> Values = new(StringComparer.OrdinalIgnoreCase)
    {
        // parts
        ["voxels"] = 1, ["gi"] = 1, ["mirror"] = 1, ["panes"] = 1, ["relight"] = 1,
        // indirect light
        ["gidiv"] = 2, ["rays"] = 2, ["screensteps"] = 10, ["screenreach"] = 1.5f, ["keep"] = 24, ["smooth"] = 4, ["raylength"] = 90,
        ["gigain"] = 1, ["even"] = 1, ["evenmax"] = 2, ["bleed"] = 1, ["contact"] = 0.7f, ["fill"] = 0.15f, ["ao"] = 0,
        // the look, set together by Style
        ["grade"] = 0, ["exposure"] = 1, ["bloom"] = 0, ["auto"] = 0, ["automin"] = 0.3f, ["automax"] = 6, ["vivid"] = 1, ["sun"] = 1, ["warm"] = 0, ["noon"] = 1, ["polish"] = 0, ["surfaces"] = 1, ["lampshadow"] = 0,
        // the scene's own light
        ["sparks"] = 64, ["slack"] = 0, ["torch"] = 1, ["torchin"] = 1, ["lampturn"] = 12, ["torchday"] = 1, ["rest"] = 0, ["fillin"] = 0.15f, ["giin"] = 1, ["hot"] = 1, ["hotkeep"] = 5, ["hue"] = 0.6f, ["lamp"] = 1, ["glow"] = 1, ["bounce"] = 1, ["sky"] = 1, ["blend"] = 0.15f, ["slices"] = 4, ["draws"] = 25,
        // mirrors
        ["mirrordiv"] = 2, ["mirrorkeep"] = 20, ["mirrorsmooth"] = 2, ["minsmooth"] = 0.45f, ["mirrorgain"] = 1, ["carmirror"] = 1, ["waterfar"] = 20, ["ownsky"] = 1, ["streak"] = 1, ["wet"] = 1, ["rainnow"] = -1, ["skymirror"] = 1, ["panegain"] = 1, ["panereach"] = 60, ["rough"] = 0.5f, ["coat"] = 0.6f, ["fog"] = 1,
        // upper bounds against glare, 0 is none: indirect light per pixel and what a glowing surface gives. voxcap bounds what a voxel holds
        ["gicap"] = 0, ["voxcap"] = 60, ["glowcap"] = 0,
        // the most a surface in the voxels throws back, 1 is all
        ["albedomax"] = 1,
        // indoors the traced light of a pixel bends off above this and never passes twice of it, 0 is no bound
        ["giknee"] = 0.25f,
        // lamp strength in the voxels while the camera is indoors, below 0 the same as outside
        ["lampin"] = -1,
        // 1 keeps the light of lamps the game has switched off because the camera cannot see them
        ["culled"] = 1,
        // looking at it
        ["show"] = 0, ["look"] = 0, ["proof"] = 0, ["load"] = 1,
    };
    private static Material _proof;
    private static bool _ready;
    private static Il2CppSystem.Action<ScriptableRenderContext, Camera> _end;

    internal static float V(string name) => Values[name];

    internal static void SceneReady(string scene)
    {
        On = false; _inWorld = false;
        _world = scene == "Main";
        if (!_world || _ready) return;
        Core.LoadBundle();
        _proof = Core.Material("Hidden/Radiance/Proof");
        Picture.Begin();
        Carrier.Wanted = Wanted;
        // Before the game copies the picture for the sea, which shows the ground through it, and before the sea itself.
        Carrier.Add("solid", RenderPassEvent.AfterRenderingSkybox, (cmd, cam) => Cost.Time("solid", () => Picture.Solid(cmd, cam)));
        // Passes at the same place run in the order they were added, so this comes before the game sharpens or, behind an open
        // menu, blurs the picture.
        Carrier.Add("glass", RenderPassEvent.AfterRenderingTransparents, (cmd, cam) => Cost.Time("glass", () => Picture.PaneLight(cmd, cam)));
        Carrier.Add("grade", RenderPassEvent.BeforeRenderingPostProcessing + 1, (cmd, cam) => Cost.Time("grade", () => Picture.Grade(cmd, cam)));
        _end = new Action<ScriptableRenderContext, Camera>((_, _) => { Style.SunBack(); Game.GiveBack(); });
        RenderPipelineManager.add_endCameraRendering(_end);
        _ready = true;
    }

    private static bool _world, _inWorld;
    internal static bool InWorld => _inWorld;

    /// <summary>Whether the effect draws at this moment, and if not, why.</summary>
    internal static string State() => !_inWorld ? "no, not in a world" : !Options.Any ? "no, everything is switched off"
        : !Carrier.Installed ? "NO, it could not hook into the renderer, see the MelonLoader log" : !On ? "NO, it could not start, see the MelonLoader log" : Elsewhere() ? "no, it stays off in the Backrooms" : "yes";

    /// <summary>Takes over what the player has chosen. In the menu there is nothing to do yet, the world asks again when it is loaded.</summary>
    internal static void Follow()
    {
        if (!_ready || !_inWorld) return;
        if (!Options.Any) { if (On) Core.Log.Msg("off"); On = false; return; }
        Style.Set("unreal");
        Levels.Set(Options.Light, Options.Mirror);
        if (!Options.Film) Style.WithoutFilm();
        Switch();
    }

    private static void Switch()
    {
        if (Sky.Blank == null) { Sky.Begin(); Scene.Begin(); }
        Game.Begin();
        // The first traced frame comes before the game's first copy of the picture. A compute step with an unset texture does not run.
        if (Shader.GetGlobalTexture("_CameraOpaqueTexture") == null) Shader.SetGlobalTexture("_CameraOpaqueTexture", Sky.Blank);
        if (!On) { Core.Log.Msg("on"); _jumped = true; }
        On = true;
        Picture.Forget();
    }

    // The world is built up while it loads. Listing its surfaces before that would miss most of them.
    private static void Arrive()
    {
        if (!_world || _inWorld || !_ready) return;
        var load = Il2CppScheduleOne.DevUtilities.Singleton<Il2CppScheduleOne.Persistence.LoadManager>.Instance;
        if (load == null || !load.IsGameLoaded || Camera.main == null) return;
        _inWorld = _jumped = true;
        try
        {
            if (Sky.Blank != null) { Sky.Probe(); Scene.Known.Clear(); Scene.Collect(); } // a second world in the same session
            Follow();
        }
        catch (Exception e) { On = false; Core.Log.Error("the effect cannot start in this world and stays off: " + e); }
    }

    private static bool Wanted(Camera cam)
    {
        if (!On || cam != Camera.main || Sky.Blank == null || Elsewhere()) return false;
        Game.Take(cam, cam.GetComponent<UniversalAdditionalCameraData>().scriptableRenderer);
        Style.SunUp();
        Cost.Time("prepare", () => Picture.Prepare(cam));
        Cost.Time("panes", () => Picture.PaneBuffer(cam));
        return true;
    }

    private static Func<bool> _backrooms;
    private static bool _asked;

    /// <summary>True in the Backrooms, which bring baked light of their own.</summary>
    private static bool Elsewhere()
    {
        if (!_asked)
        {
            _asked = true;
            var type = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Backrooms")?.GetType("Backrooms.State.BackroomsState");
            var get = type?.GetProperty("PlayerInBackrooms", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)?.GetGetMethod(true);
            var field = type?.GetField("PlayerInBackrooms", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            if (field != null) _backrooms = () => (bool)field.GetValue(null);
            else if (get != null) _backrooms = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), get);
            Core.Log.Msg(_backrooms != null ? "backrooms: found, the effect stays off in there" : "backrooms: mod not loaded or without its state, no switch needed");
        }
        return _backrooms != null && _backrooms();
    }

    private static bool _jumped;
    private static Vector3 _at;

    /// <summary>
    /// True when the camera is suddenly somewhere else: a world was loaded, the player was teleported or the effect was switched
    /// on. No car comes near this speed. The time is the one the game moves things by, which stays short when a frame hangs.
    /// </summary>
    private static bool Jumped(Vector3 at)
    {
        bool jump = _jumped || (at - _at).magnitude > 8 + 50 * Time.deltaTime;
#if DEBUG
        if (jump) Core.Log.Msg($"light: the camera jumped {(at - _at).magnitude:0} m");
#endif
        _jumped = false;
        _at = at;
        return jump;
    }

    internal static void Tick()
    {
        if (_ready) Carrier.TryInstall();
        Arrive();
        if (_ready && Camera.main != null) Style.Tick(On && Carrier.Installed && !Elsewhere(), Camera.main.transform.position);
        // Without the hook nothing gets drawn, so nothing is worked out for it either.
        if (!On || !_ready || !Carrier.Installed || Camera.main == null || Elsewhere()) return;
        var at = Camera.main.transform.position;
        Sky.Tick(at);
        Rain.Tick();
        Scene.PickSun();
        bool jump = Jumped(at);
        if (jump) { Scene.Rush(); Lamps.LookAtAll(); Picture.Forget(); }
        Style.Roof(at, jump);
        if (V("voxels") > 0) Cost.Time("lamps", () => Lamps.Tick(at));
        if (V("voxels") > 0) Cost.Time("voxels", () => Scene.Step(at, (int)V("draws")));
    }
}
