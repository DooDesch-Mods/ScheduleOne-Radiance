using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using MelonLoader.NativeUtils;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Radiance;

/// <summary>
/// Runs own GPU commands inside the game's deferred renderer. A class with <c>ref RenderingData</c> overrides cannot be
/// injected into IL2CPP, so the carriers are instances of URP's own <c>CapturePass</c>, and a native hook on its Execute
/// tells them from the engine's instance by their address.
/// </summary>
internal static unsafe class Carrier
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ExecuteFn(IntPtr self, IntPtr context, IntPtr renderingData, IntPtr method);

    private static NativeHook<ExecuteFn> _hook;
    private static ExecuteFn _detour;
    private static Il2CppSystem.Action<ScriptableRenderContext, Camera> _begin;
    private static readonly List<Slot> Slots = new();
    private static bool _failed;

    internal sealed class Slot
    {
        internal string Name;
        internal CapturePass Pass;
        internal IntPtr Address;
        internal Action<CommandBuffer, Camera> Record;
        internal CommandBuffer Cmd;
        internal int Runs;
    }

    /// <summary>Called for the main camera before the renderer sets up its frame. False leaves the frame alone.</summary>
    internal static Func<Camera, bool> Wanted;
    internal static Camera Current { get; private set; }

    internal static void Add(string name, RenderPassEvent at, Action<CommandBuffer, Camera> record)
    {
        var pass = new CapturePass(at);
        Slots.Add(new Slot { Name = name, Pass = pass, Address = pass.Pointer, Record = record, Cmd = new CommandBuffer { name = "Radiance " + name } });
    }

    private static float _nextTry;
    private static int _tries;
    internal static bool Installed => _begin != null;

    /// <summary>
    /// MelonLoader takes a snapshot of the process before every native hook, and Windows refuses that when it is short of
    /// resources. That passes, so the hook is tried again for a while.
    /// </summary>
    internal static void TryInstall()
    {
        if (Installed || _tries >= 20 || Time.unscaledTime < _nextTry) return;
        _nextTry = Time.unscaledTime + 3;
        _tries++;
        try { Install(); }
        catch (Exception e)
        {
            string text = $"carrier: hook attempt {_tries} failed: {e.GetType().Name}: {e.Message}";
            if (_tries >= 20) Core.Log.Error(text + " - the effect stays off"); else Core.Log.Warning(text);
        }
    }

    private static void Install()
    {
        var field = typeof(CapturePass).GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            .FirstOrDefault(f => f.Name.StartsWith("NativeMethodInfoPtr_Execute"))
            ?? throw new MissingFieldException("CapturePass has no Execute");
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(CapturePass).TypeHandle);
        IntPtr code = *(IntPtr*)(IntPtr)field.GetValue(null);
        _detour = OnExecute;
        _hook = new NativeHook<ExecuteFn>(code, Marshal.GetFunctionPointerForDelegate(_detour));
        _hook.Attach();
        _begin = new Action<ScriptableRenderContext, Camera>(OnBegin);
        RenderPipelineManager.add_beginCameraRendering(_begin);
        Core.Log.Msg($"carrier: hook on CapturePass.Execute at 0x{code:X}, {Slots.Count} passes");
    }

    private static void OnBegin(ScriptableRenderContext context, Camera cam)
    {
        if (_failed) return;
        try
        {
#if DEBUG
            if (cam != null && cam == Camera.main) Clip.Place(cam);
#endif
            if (cam == null || cam.cameraType != CameraType.Game || Wanted == null || !Wanted(cam)) return;
            var data = cam.GetComponent<UniversalAdditionalCameraData>();
            if (data == null) return;
            Current = cam;
            var renderer = data.scriptableRenderer;
            foreach (var s in Slots) renderer.EnqueuePass(s.Pass);
        }
        catch (Exception e) { _failed = true; Core.Log.Error("carrier: adding the passes failed, the effect is off: " + e); }
    }

    private static void OnExecute(IntPtr self, IntPtr context, IntPtr renderingData, IntPtr method)
    {
        Slot mine = null;
        foreach (var s in Slots) if (s.Address == self) { mine = s; break; }
        if (mine == null) { _hook.Trampoline(self, context, renderingData, method); return; }
        if (_failed) return;
        try
        {
            if (mine == Slots[0]) FilmFirst();
            mine.Cmd.Clear();
            mine.Record(mine.Cmd, Current);
            ScriptableRenderContext ctx = *(ScriptableRenderContext*)&context;
            ctx.ExecuteCommandBuffer(mine.Cmd);
            if (mine.Runs++ == 0) { Core.Log.Msg($"carrier: first run of '{mine.Name}' on camera {Current.name}"); if (mine == Slots[0]) Order(); }
        }
        catch (Exception e) { _failed = true; Core.Log.Error($"carrier: pass '{mine.Name}' failed, the effect is off: {e}"); }
    }

    private static IntPtr _post;

    /// <summary>
    /// The game's own post-processing writes straight to the screen. Whatever draws into the picture after it is never seen, and the
    /// interface, which the engine draws last, lands in that lost picture too. Both passes ask for the same place in the frame and the
    /// game's comes first, so ours is moved in front of it, before either has run.
    /// </summary>
    private static void FilmFirst()
    {
        var queue = Current.GetComponent<UniversalAdditionalCameraData>().scriptableRenderer.activeRenderPassQueue;
        IntPtr film = Slots[^1].Address;
        int post = -1, ours = -1;
        for (int i = queue.Count - 1; i >= 0 && (post < 0 || ours < 0); i--)
        {
            var p = queue[i];
            if (p == null) continue;
            if (p.Pointer == film) ours = i;
            else if (p.Pointer == _post || _post == IntPtr.Zero && p.GetIl2CppType().Name == "PostProcessPass") { post = i; _post = p.Pointer; }
        }
        // Without post-processing in this frame there is nothing to be in front of. A new renderer brings a new pass.
        if (post < 0) { _post = IntPtr.Zero; FilmLate = true; return; }
        FilmLate = false;
        if (ours < post) return;
        var mine = queue[ours];
        for (int i = ours; i > post; i--) queue[i] = queue[i - 1];
        queue[post] = mine;
    }

    /// <summary>True when the film look would come too late in this frame and has to stay out.</summary>
    internal static bool FilmLate { get; private set; }

    /// <summary>Which passes the renderer runs in which order: the effect stands or falls with its place among them.</summary>
    private static void Order()
    {
        try
        {
            var all = new List<string>();
            foreach (var p in Current.GetComponent<UniversalAdditionalCameraData>().scriptableRenderer.activeRenderPassQueue)
                all.Add($"{(int)p.renderPassEvent} {Slots.FirstOrDefault(s => s.Address == p.Pointer)?.Name.ToUpperInvariant() ?? p.GetIl2CppType().Name}");
            Core.Log.Msg("carrier: order " + string.Join(", ", all));
        }
        catch (Exception e) { Core.Log.Warning("carrier: the order of the passes cannot be read: " + e.Message); }
    }

    internal static string Describe() => (!Installed ? "NOT HOOKED " : "") + (_failed ? "FAILED " : "") + string.Join(", ", Slots.Select(s => $"{s.Name} at {(int)s.Pass.renderPassEvent} ran {s.Runs}x"));
}
