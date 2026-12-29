using System.Reflection;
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

    private static ExecuteFn _original;
    private static ExecuteFn _detour;
    // Only set where MelonLoader's own NativeHook had to do the work, and kept so it is not collected.
    private static NativeHook<ExecuteFn> _hook;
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

    // Seconds to wait before each further try.
    private static readonly float[] Waits = { 3, 10, 30, 60 };
    private static float _nextTry;
    private static int _tries;
    internal static bool Installed => _begin != null;

    /// <summary>How the hook went, for a report.</summary>
    internal static string HookState { get; private set; } = "not tried yet";

    internal static void TryInstall()
    {
        if (Installed || _tries > Waits.Length || Time.unscaledTime < _nextTry) return;
        _tries++;
        try
        {
            Install();
            HookState = _tries == 1 ? "set" : $"set at try {_tries}";
            if (_tries > 1) Core.Log.Msg($"carrier: hook {HookState}, the effect is on");
        }
        catch (Exception e)
        {
            string cause = $"{e.GetType().Name}: {e.Message}";
            HookState = $"NOT set after {_tries} of {Waits.Length + 1} tries, {cause}";
            if (_tries > Waits.Length)
                Core.Log.Error($"carrier: the hook into the renderer failed {_tries} times, the effect stays off. Restart the game. Last cause: {cause}");
            else
            {
                _nextTry = Time.unscaledTime + Waits[_tries - 1];
                if (_tries == 1) Core.Log.Warning($"carrier: cannot hook into the game's renderer yet, the effect is off. Trying again for two minutes. Cause: {cause}");
            }
        }
    }

    private static void Install()
    {
#if DEBUG
        if (int.TryParse(Environment.GetEnvironmentVariable("RADIANCE_HOOKFAIL"), out int fail) && _tries <= fail)
            throw new InvalidOperationException("Could not create snapshot to process. Error 1450. (made by RADIANCE_HOOKFAIL)");
#endif
        // A try that failed after the hook was set must not set a second one.
        if (_original == null)
        {
            var field = typeof(CapturePass).GetFields(BindingFlags.NonPublic | BindingFlags.Static)
                .FirstOrDefault(f => f.Name.StartsWith("NativeMethodInfoPtr_Execute"))
                ?? throw new MissingFieldException("CapturePass has no Execute");
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(CapturePass).TypeHandle);
            IntPtr code = *(IntPtr*)(IntPtr)field.GetValue(null);
            _detour = OnExecute;
            _original = Hook(code, Marshal.GetFunctionPointerForDelegate(_detour));
            Core.Log.Msg($"carrier: hook on CapturePass.Execute at 0x{code:X}, {Slots.Count} passes");
        }
        Il2CppSystem.Action<ScriptableRenderContext, Camera> begin = new Action<ScriptableRenderContext, Camera>(OnBegin);
        RenderPipelineManager.add_beginCameraRendering(begin);
        _begin = begin;
    }

    /// <summary>
    /// MelonLoader's NativeHook takes a memory snapshot of the whole game before it hooks, to see whether the detour is a plain
    /// managed method. Windows refuses that on some PCs (error 1450). The detour here comes from a delegate and passes that look
    /// anyway, so the step behind it is called directly. NativeHook stays for a MelonLoader without that step.
    /// </summary>
    private static ExecuteFn Hook(IntPtr code, IntPtr detour)
    {
        var step = typeof(NativeHook<ExecuteFn>).Assembly.GetType("MelonLoader.InternalUtils.BootstrapInterop")
            ?.GetMethod("NativeHookAttachDirect", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(IntPtr), typeof(IntPtr) }, null);
#if DEBUG
        if (Environment.GetEnvironmentVariable("RADIANCE_HOOKOLD") == "1") step = null;
#endif
        if (step == null)
        {
            Core.Log.Warning("carrier: this MelonLoader has no direct hook step, using NativeHook");
            var hook = new NativeHook<ExecuteFn>(code, detour);
            hook.Attach();
            _hook = hook;
            return hook.Trampoline;
        }
        IntPtr target = code;
        step.CreateDelegate<Action<IntPtr, IntPtr>>()((IntPtr)(&target), detour);
        if (target == IntPtr.Zero || target == code) throw new InvalidOperationException("MelonLoader did not set the hook");
        return Marshal.GetDelegateForFunctionPointer<ExecuteFn>(target);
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
        if (mine == null) { _original(self, context, renderingData, method); return; }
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
