namespace Radiance;

/// <summary>The steps a player chooses from. Light and reflections have a step each. Each step sets the same values, so they can be changed in any order.</summary>
internal static class Levels
{
    internal static readonly string[] Names = { "off", "low", "medium", "high", "ultra" };

    private static readonly string[] ForLight = { "gidiv", "rays", "smooth" };
    private static readonly float[][] Light = { new float[] { 4, 1, 5 }, new float[] { 2, 1, 5 }, new float[] { 2, 2, 4 }, new float[] { 1, 4, 4 } };

    private static readonly string[] ForMirror = { "mirrordiv", "mirrorsmooth", "panereach" };
    private static readonly float[][] Mirror = { new float[] { 4, 1, 25 }, new float[] { 2, 2, 40 }, new float[] { 2, 2, 60 }, new float[] { 1, 2, 80 } };

    // The picture of the world that both trace through. The higher of the two steps decides.
    private static readonly string[] ForBoth = { "screensteps", "slices", "draws", "keep", "sparks", "rest", "blend", "lampturn" };
    private static readonly float[][] Both = { new float[] { 5, 16, 8, 32, 32, 3, 0.1f, 24 }, new float[] { 8, 6, 20, 32, 48, 1, 0.1f, 16 }, new float[] { 10, 4, 25, 24, 64, 0.3f, 0.15f, 12 }, new float[] { 16, 2, 60, 24, 96, 0, 0.15f, 12 } };

    private static void Put(string[] keys, float[][] steps, int level)
    {
        for (int i = 0; i < keys.Length; i++) Lab.Values[keys[i]] = steps[Math.Max(level, 1) - 1][i];
    }

    internal static void Set(int light, int mirror)
    {
        Put(ForLight, Light, light); Put(ForMirror, Mirror, mirror); Put(ForBoth, Both, Math.Max(light, mirror));
        Lab.Values["gi"] = light > 0 ? 1 : 0;
        // Without traced light the game's flat light is back, and with it the game's own shading of corners.
        // On the lowest step it is left out as well, it reads 72 voxels for every pixel.
        Lab.Values["contact"] = light <= 1 ? 0 : Style.Of("contact");
        // The lowest step keeps the glow the game draws itself, and leaves car paint and glass to it.
        if (light <= 1 && mirror <= 1) Lab.Values["bloom"] = Lab.Values["coat"] = 0;
        Lab.Values["mirror"] = Lab.Values["panes"] = mirror > 0 ? 1 : 0;
        Lab.Values["voxels"] = light > 0 || mirror > 0 ? 1 : 0;
    }
}
