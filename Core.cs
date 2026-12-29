using System.Reflection;
using System.Runtime.CompilerServices;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(Radiance.Core), "Radiance", DooDesch.ModVersion.Current, "DooDesch",
    "https://github.com/DooDesch-Mods/ScheduleOne-Radiance")]
[assembly: MelonGame("TVGS", "Schedule I")]
// Patches wait until the version of the game is known, see OnInitializeMelon.
[assembly: HarmonyDontPatchAll]

namespace Radiance;

public sealed class Core : MelonMod
{
    internal static MelonLogger.Instance Log;
    private static Il2CppAssetBundle _bundle;
    internal static readonly Dictionary<string, Shader> Shaders = new();
    internal static readonly Dictionary<string, ComputeShader> Computes = new();
    internal static readonly List<string> Unsupported = new();

    public override void OnInitializeMelon()
    {
        Log = LoggerInstance;
        _runs = Support.Allows(Application.version, out string why);
        if (why != null) Log.Warning(why);
        Report.Offer(_runs, why);
        if (_runs) Start();
    }

    private static bool _runs;

    // Everything that touches the game sits in methods of its own. The runtime looks up the parts of the game a method names
    // when that method is first called, so on an unsupported version nothing is looked up that is not there.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Start()
    {
        Options.Init();
        Menu.Init();
#if DEBUG
        HarmonyInstance.PatchAll(typeof(ConsolePatch));
#endif
    }

    public override void OnSceneWasInitialized(int index, string name) { if (_runs) Enter(name); }
    public override void OnUpdate() { if (_runs) Frame(); }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Enter(string name)
    {
        try { Menu.Build(name); }
        catch (Exception e) { Log.Error($"menu in scene {name} failed: {e}"); }
        try { Lab.SceneReady(name); }
        catch (Exception e) { Log.Error($"start in scene {name} failed: {e}"); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Frame()
    {
        Menu.Tick();
        Lab.Tick();
#if DEBUG
        Picture.Save();
#endif
    }

    internal static void LoadBundle()
    {
        if (_bundle != null) return;
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Radiance.bundle")
            ?? throw new InvalidOperationException("this build has no shader bundle, run unity/build.ps1");
        var bytes = new byte[stream.Length];
        for (int off = 0; off < bytes.Length;) off += stream.Read(bytes, off, bytes.Length - off);
        _bundle = Il2CppAssetBundleManager.LoadFromMemory(bytes) ?? throw new InvalidOperationException("the shader bundle did not load");
        foreach (var s in _bundle.LoadAllAssets<Shader>())
        {
            s.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            Shaders[s.name] = s;
            if (s.isSupported) continue;
            Unsupported.Add(s.name);
            Log.Warning("shader " + s.name + " is not supported on this card");
        }
        foreach (var c in _bundle.LoadAllAssets<ComputeShader>()) { c.hideFlags |= HideFlags.DontUnloadUnusedAsset; Computes[c.name] = c; }
        Log.Msg($"bundle: {string.Join(", ", Shaders.Keys)}, compute {string.Join(", ", Computes.Keys)}");
    }

    internal static Material Material(string shader) => new(Shaders[shader]) { hideFlags = HideFlags.HideAndDontSave };
}
