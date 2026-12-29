using System.Text.RegularExpressions;

namespace Radiance;

/// <summary>
/// Which versions of the game Radiance can run on. It draws inside the game's own renderer, which 0.4.9 rebuilt, so older
/// versions lack parts it calls. This class names no type of the game, so it also loads where those parts are missing.
/// </summary>
internal static class Support
{
    internal const string Oldest = "0.4.9f5";

    /// <summary>Compares versions like "0.4.9f5". Anything that cannot be read counts as not supported.</summary>
    internal static bool Allows(string version, out string why)
    {
        int[] is_ = Parts(version), needs = Parts(Oldest);
        if (is_ == null)
        {
            why = $"the game version '{version}' cannot be read. Radiance needs {Oldest} or newer and stays off.";
            return false;
        }
        for (int i = 0; i < needs.Length; i++)
        {
            if (is_[i] == needs[i]) continue;
            bool newer = is_[i] > needs[i];
            why = newer
                ? $"made for game {Oldest}, this is {version}. If something looks wrong, look for an update of Radiance."
                : $"needs game {Oldest} or newer, this is {version}. Radiance stays off and changes nothing.";
            return newer;
        }
        why = null;
        return true;
    }

    private static int[] Parts(string version)
    {
        var m = Regex.Match(version ?? "", @"^\s*(\d{1,6})\.(\d{1,6})\.(\d{1,6})(?:f(\d{1,6}))?");
        return m.Success ? Enumerable.Range(1, 4).Select(i => m.Groups[i].Success ? int.Parse(m.Groups[i].Value) : 0).ToArray() : null;
    }
}
