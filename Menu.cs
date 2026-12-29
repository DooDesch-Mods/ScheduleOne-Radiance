using DooDesch.Localization;
using Il2CppScheduleOne.UI.Settings;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Localization.Components;
using Object = UnityEngine.Object;

namespace Radiance;

/// <summary>
/// Four rows on the graphics page of the game's settings, in the main menu and in the pause menu. They are copies of the
/// game's own "Quality" row, placed right below it, so they look and work like the rest of the page. The page is a list
/// that grows with its rows and scrolls.
///
/// While Radiance draws the reflections or the light, the game's own option for them has no effect. Its row is then locked
/// and names Radiance; the player's choice in it stays as it was.
/// </summary>
internal static class Menu
{
    private sealed class Row
    {
        internal string Title;
        internal TextMeshProUGUI Label;
        internal TMP_Dropdown Box;
        internal Func<string[]> Names;
        internal Func<int> Read;
        internal Action<int> Write;
    }

    private sealed class Locked
    {
        internal CanvasGroup Group;
        internal TextMeshProUGUI Note;
        internal Func<bool> When;
    }

    private static readonly List<Row> Rows = new();
    private static readonly List<Locked> Locks = new();
    private static float _next;

    internal static void Init()
    {
        Options.Changed += Show;
        L10n.Changed += Show;
    }

    /// <summary>Both scenes bring a settings page of their own. It is there from the start, only switched off.</summary>
    internal static void Build(string scene)
    {
        Rows.RemoveAll(r => r.Box == null);
        Locks.RemoveAll(l => l.Group == null);
        int pages = 0, had = 0;
        foreach (var quality in Object.FindObjectsOfType<QualityDropdown>(true))
        {
            var row = quality.transform.parent;
            var page = row == null ? null : row.parent;
            if (page == null) { Core.Log.Warning($"menu: a quality option in {scene} stands outside of a page, no Radiance there"); continue; }
            // On the way back from a world the game reports its menu scene several times.
            if (page.Find("Radiance") != null) { had++; continue; }
            int at = row.GetSiblingIndex();
            Add(row, page, ++at, "Radiance", "Radiance", false, Overall, () => Options.Overall, v => Options.Overall = v);
            Add(row, page, ++at, "RadianceLight", "Light", true, Steps, () => Options.Light, v => Options.Light = v);
            Add(row, page, ++at, "RadianceReflections", "Reflections", true, Steps, () => Options.Mirror, v => Options.Mirror = v);
            Add(row, page, ++at, "RadianceFilm", "Film look", true, () => new[] { L10n.T("Off"), L10n.T("On") }, () => Options.Film ? 1 : 0, v => Options.Film = v == 1);
            Lock(page.GetComponentInChildren<SSRToggle>(true)?.transform, 245, () => Options.Mirror > 0, "reflections");
            Lock(page.GetComponentInChildren<AODropdown>(true)?.transform.parent, 345, () => Options.Light > 0, "ambient occlusion");
            pages++;
        }
        if (pages > 0) Core.Log.Msg($"menu: Radiance is on {pages} graphics page(s) of scene {scene}");
        else if (had == 0 && scene is ("Menu" or "Main")) Core.Log.Error($"menu: no graphics page found in scene {scene}, Radiance can only be set in MelonPreferences there");
        Show();
    }

    private static string[] Steps() => Enumerable.Range(0, Options.Custom).Select(Options.Name).ToArray();
    private static string[] Overall() => Enumerable.Range(0, Options.Custom + 1).Select(Options.Name).ToArray();

    private static void Add(Transform like, Transform page, int at, string name, string title, bool part, Func<string[]> names, Func<int> read, Action<int> write)
    {
        // Below a parent that is off, the copy does not wake up before the parts that belong to "Quality" are gone.
        var holder = new GameObject("Radiance holder");
        holder.SetActive(false);
        try
        {
            var copy = Object.Instantiate(like.gameObject, holder.transform).transform;
            copy.name = name;
            Object.DestroyImmediate(copy.GetComponentInChildren<QualityDropdown>(true));
            foreach (var l in copy.GetComponentsInChildren<LocalizeStringEvent>(true)) Object.DestroyImmediate(l);
            var popup = copy.Find("PopupSelector");
            if (popup != null) Object.DestroyImmediate(popup.gameObject);

            var row = new Row { Title = title, Names = names, Read = read, Write = write };
            row.Label = copy.Find("Label").GetComponent<TextMeshProUGUI>();
            row.Label.fontSizeMax = row.Label.fontSize;
            row.Label.fontSizeMin = row.Label.fontSize * 0.6f;
            row.Label.enableAutoSizing = true;
            if (part)
            {
                // The three parts stand a little to the right, below the overall step they belong to.
                var r = row.Label.rectTransform;
                r.anchoredPosition += new Vector2(14, 0);
                r.sizeDelta -= new Vector2(14, 0);
            }
            row.Box = copy.GetComponentInChildren<TMP_Dropdown>(true);
            row.Box.onValueChanged.AddListener((UnityEngine.Events.UnityAction<int>)(Action<int>)(v => Picked(row, v)));
            copy.SetParent(page, false);
            copy.SetSiblingIndex(at);
            Rows.Add(row);
        }
        finally { Object.Destroy(holder); }
    }

    private static void Lock(Transform row, float noteAt, Func<bool> when, string what)
    {
        if (row == null) { Core.Log.Warning($"menu: the game's option for {what} is not on the page, it stays usable without effect"); return; }
        var like = row.GetComponentInChildren<TextMeshProUGUI>(true);
        var note = Object.Instantiate(like.gameObject, row).GetComponent<TextMeshProUGUI>();
        note.name = "Radiance note";
        foreach (var l in note.GetComponents<LocalizeStringEvent>()) Object.DestroyImmediate(l);
        note.rectTransform.anchoredPosition = new Vector2(noteAt, 0);
        note.rectTransform.sizeDelta = new Vector2(200, note.rectTransform.sizeDelta.y);
        note.fontSize = like.fontSize * 0.8f;
        var group = row.gameObject.GetComponent<CanvasGroup>();
        if (group == null) group = row.gameObject.AddComponent<CanvasGroup>();
        Locks.Add(new Locked { Group = group, Note = note, When = when });
    }

    private static void Picked(Row row, int value)
    {
        try
        {
            if (value != row.Read()) row.Write(value);
            Show(); // "Custom" cannot be picked, it only names what the three parts are set to
        }
        catch (Exception e) { Core.Log.Error($"menu: {row.Title} cannot be set to {value}: {e}"); }
    }

    private static void Show()
    {
        try
        {
            foreach (var r in Rows)
            {
                if (r.Box == null) continue;
                r.Label.text = L10n.T(r.Title);
                var names = new Il2CppSystem.Collections.Generic.List<string>();
                foreach (var n in r.Names()) names.Add(n);
                r.Box.ClearOptions();
                r.Box.AddOptions(names);
                r.Box.SetValueWithoutNotify(r.Read());
                r.Box.RefreshShownValue();
            }
            foreach (var l in Locks)
            {
                if (l.Group == null) continue;
                bool ours = l.When();
                l.Group.interactable = l.Group.blocksRaycasts = !ours;
                l.Group.alpha = ours ? 0.45f : 1;
                l.Note.text = ours ? L10n.T("Handled by Radiance") : "";
            }
        }
        catch (Exception e) { Core.Log.Error("menu: the rows cannot be updated: " + e); }
    }

    /// <summary>The language is only checked when a text is asked for, so ask once a second while rows exist.</summary>
    internal static void Tick()
    {
        if (Rows.Count == 0 || Time.unscaledTime < _next) return;
        _next = Time.unscaledTime + 1;
        _ = L10n.Language;
    }

#if DEBUG
    /// <summary>Picks an entry the way a click in the open list does.</summary>
    internal static bool Pick(string name, int value)
    {
        var row = Rows.FirstOrDefault(r => r.Box != null && r.Box.transform.parent.name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (row == null) return false;
        row.Box.value = value;
        return true;
    }

    internal static string Describe() => string.Join("; ", Rows.Where(r => r.Box != null).Select(r => $"{r.Label.text}: {r.Box.captionText?.text} of {r.Box.options.Count}"))
        + " | locked: " + string.Join(", ", Locks.Where(l => l.Group != null && !l.Group.interactable).Select(l => l.Group.name));
#endif
}
