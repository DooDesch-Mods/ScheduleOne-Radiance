using HarmonyLib;
using UnityEngine;
using GameConsole = Il2CppScheduleOne.Console;

namespace Radiance;

/// <summary>Brings the word "lab" into the game's console. Only part of a debug build.</summary>
[HarmonyPatch]
internal static class ConsolePatch
{
    private static int _frame = -1;
    private static string _line = "";

    [HarmonyPatch(typeof(GameConsole), nameof(GameConsole.SubmitCommand), typeof(string)), HarmonyPrefix]
    private static bool Text(string args) => !Handle(args);

    [HarmonyPatch(typeof(GameConsole), nameof(GameConsole.SubmitCommand), typeof(Il2CppSystem.Collections.Generic.List<string>)), HarmonyPrefix]
    private static bool Words(Il2CppSystem.Collections.Generic.List<string> args)
    {
        var parts = new List<string>();
        for (int i = 0; args != null && i < args.Count; i++) parts.Add(args[i]);
        return !Handle(string.Join(" ", parts));
    }

    private static bool Handle(string line)
    {
        var words = (line ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 1 && words[0].Equals("radiancehelp", StringComparison.OrdinalIgnoreCase)) words = new[] { "lab", "help" };
        if (words.Length == 0 || !words[0].Equals("lab", StringComparison.OrdinalIgnoreCase)) return false;
        string joined = string.Join(" ", words);
        if (_frame == Time.frameCount && _line == joined) return true;
        _frame = Time.frameCount;
        _line = joined;
        try { Lab.Command(words.Skip(1).ToArray()); }
        catch (Exception e) { Core.Log.Error($"command '{joined}' failed: {e}"); }
        return true;
    }
}
