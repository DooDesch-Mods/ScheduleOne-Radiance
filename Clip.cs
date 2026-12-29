using UnityEngine;

namespace Radiance;

/// <summary>Moves the camera along a line, the same way every time, and saves each frame: motion shows what stills hide.</summary>
internal static class Clip
{
    private static Vector3 _at, _turn;
    private static bool _runs;

    /// <summary>Holds the camera where the clip wants it. Runs before the frame is set up, so nothing overrides it.</summary>
    internal static void Place(Camera cam)
    {
        if (_runs) cam.transform.SetPositionAndRotation(_at, Quaternion.Euler(_turn));
    }

    // lab clip <folder> <frames> <x y z pitch yaw> <x y z pitch yaw>
    internal static System.Collections.IEnumerator Run(string folder, int frames, float[] v)
    {
        Directory.CreateDirectory(folder);
        int rate = Time.captureFramerate;
        Vector3 a = new(v[0], v[1], v[2]), b = new(v[5], v[6], v[7]), ta = new(v[3], v[4], 0), tb = new(v[8], v[9], 0);
        _at = a; _turn = ta; _runs = true;
        for (int i = 0; i < 60; i++) yield return null;
        Time.captureFramerate = 30;
        for (int i = 0; i < frames; i++)
        {
            float k = Mathf.SmoothStep(0, 1, i / (frames - 1f));
            _at = Vector3.Lerp(a, b, k); _turn = Vector3.Lerp(ta, tb, k);
            yield return null;
            ScreenCapture.CaptureScreenshot(Path.Combine(folder, $"{i:0000}.png"));
        }
        for (int i = 0; i < 5; i++) yield return null;
        Time.captureFramerate = rate;
        _runs = false;
        Lab.Say("clip done, " + Directory.GetFiles(folder, "*.png").Length + " pictures");
    }
}
