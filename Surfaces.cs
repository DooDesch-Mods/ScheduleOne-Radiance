using System.Text.RegularExpressions;

namespace Radiance;

/// <summary>What a surface is made of, as far as its name tells.</summary>
internal enum Kind { Unknown, Skip, Glass, BareMetal, Metal, DarkMetal, PaintedMetal, Floor, Tile, Stone, Wood, Plastic, Rubber, Cloth, Paper, Rough }

/// <summary>
/// Sorts the materials of the game by what they are made of. The game names them well ("concrete_grey3", "carpet blue mat"),
/// so the words of the name decide, and those of its texture when the name says nothing. Whole words only: "trim" is no rim
/// and a "rocker switch" no rock. What stays unknown is left as the game has it.
///
/// Knows nothing of Unity, so that the rules can be checked against a list of all materials without the game.
/// </summary>
internal static class Surfaces
{
    /// <summary>
    /// What a kind gets. Shiny kinds are only ever raised to their values and dull ones only lowered, so a material the game
    /// tuned further in the same direction keeps its own. A smoothness of <see cref="Marked"/> stands for the mark in
    /// <see cref="Style"/>: the shaders let what lies flat shine and leave walls of the same material matt.
    ///
    /// Without any metal a surface mirrors only four percent of what is in front of it, which nobody sees. So lacquer, tiles
    /// and polished wood get a little as well. More of it takes the colour away and turns dark things black, hence the
    /// difference between light, dark and painted metal.
    /// </summary>
    internal static (float Smooth, float Metal, bool Raise) Values(Kind k) => k switch
    {
        Kind.Glass => (0.94f, 0.4f, true),
        Kind.BareMetal => (0.84f, 0.85f, true),
        Kind.Metal => (0.72f, 0.5f, true),
        Kind.DarkMetal => (0.7f, 0.3f, true),
        Kind.PaintedMetal => (0.7f, 0.15f, true),
        Kind.Tile => (Marked, 0.18f, true),
        Kind.Wood => (Marked, 0.12f, true),
        Kind.Floor => (Marked, 0.08f, true),
        Kind.Plastic => (0.62f, 0.06f, true),
        // Clay tiles and natural stone: at most the shine the game gave them. With more, their joints glitter and the floor looks wet.
        Kind.Stone => (0.5f, -1, false),
        Kind.Rubber => (0.3f, -1, false),
        Kind.Paper => (0.15f, -1, false),
        Kind.Cloth => (0.05f, -1, false),
        Kind.Rough => (0.12f, -1, false),
        _ => (-1, -1, false),
    };

    internal const float Marked = 0.425f;

    // Lamps and screens glow, stickers and far pictures of whole buildings show several things at once, people have skin.
    private static readonly HashSet<string> Never = Words("billboard decal decals stain grime graffiti logo sign label banner poster icon map liquid acid eye eyelid eyeball brow eyebrow pupil skin hair face lit unlit neon screen display fluro lightbulb emissive preview glow bulb headlight taillight indicator indicatorlight indicatorlightmat brakelight foglight reflector reflectors trafficlight spotlamp spotlight lightbar lod imposter atlas props collider bullet clock blinker water ocean paint body housing fan cocaine");
    private static readonly Regex Lamp = new(@"\blight (on|off|surface|housing|mat|glass)\b|\bon mat$|\boff\b(?! white)|\blighton|\blightoff");

    // The first group with a word of the name wins, so what overrules another comes first: a rusty pipe is rough, a plastic
    // bottle is no glass, a carpet floor no floor that shines.
    private static readonly (Kind Kind, HashSet<string> Words)[] Groups =
    {
        (Kind.Rough, Words("rust rusty brick bricks plaster stucco wallpaper drywall roof roofs shingle shale dirt soil gravel grass hedge headstone headstones stone stones rock slate cliff sand foam leaves ceiling mushroom rubble junk pallet")),
        (Kind.Rubber, Words("tire tyre rubber")),
        (Kind.Cloth, Words("carpet fabric cloth curtain curtains pillow blanket cushion denim rug couch mattress awning tent felt towel shirt pants")),
        (Kind.Paper, Words("cardboard cardbox paper banknote pulp")),
        (Kind.Plastic, Words("plastic kunststoff vinyl")),
        (Kind.BareMetal, Words("chrome silver gold goldbar steel stainless copper coppermat brass dullgold screw screws bolt bolts mirror")),
        (Kind.Metal, Words("metal metall alum aluminum aluminium iron diamondplate sheetmetal rim scaffold")),
        (Kind.Stone, Words("terracotta granite clay cobble cobblestone paving pavers")),
        (Kind.Tile, Words("tile tiles marble checker checkered linoleum terrazzo")),
        (Kind.Wood, Words("parquet plank planks woodplanks laminate wood wooden brownwood blackwood whitewood")),
        (Kind.Floor, Words("concrete floor")),
        (Kind.Glass, Words("glass window windows")),
        // Things that are always made of metal, whatever their name says besides.
        (Kind.Metal, Words("sink tap key pan spoon railing truss vent grille bumper pipe hatch scissors knife machete")),
        (Kind.PaintedMetal, Words("dumpster atm lamppost rollerdoor garagedoor bollard locker register powernode storagerack floorrack")),
    };

    // Ground under the open sky gets its shine from the rain, and rough wood outside has none.
    private static readonly HashSet<string> Outside = Words("sidewalk parking dock docks fence concretefence road court ramp roof path tilepath trim block facade foundation planter woodplanter crate pallet barn cabin bench overpass pier canal wall walls");
    // Parts of a window that are no glass, and corrugated sheets whose shine would flicker.
    private static readonly HashSet<string> Frame = Words("frame windowframe trim windowtrim cover housing block door");

    private static readonly HashSet<string> Dark = Words("dark black darkgrey mediumdarkgrey verydarkgrey");
    private static readonly HashSet<string> Coloured = Words("white red orange green blue navy yellow brown carwash gasmart blacktrim");

    private static HashSet<string> Words(string s) => new(s.Split(' '));

    /// <summary>"Door_Metal01 (Instance)" becomes "door metal".</summary>
    internal static string Plain(string name)
    {
        string s = Regex.Replace(name ?? "", @"\(.*?\)", " ");
        s = Regex.Replace(s, "(?<=[a-z])(?=[A-Z])", " ");
        s = Regex.Replace(s, @"[^A-Za-z]+", " ");
        return s.Trim().ToLowerInvariant();
    }

    /// <param name="plain">The words that decide.</param>
    /// <param name="beside">The words of the material when those of its texture decide: they can still rule a kind out.</param>
    private static Kind OfWords(string plain, string beside = "")
    {
        if (plain.Length == 0) return Kind.Unknown;
        string[] words = plain.Split(' '), all = (plain + " " + beside).Split(' ');
        if (Lamp.IsMatch(plain) || words.Any(Never.Contains)) return Kind.Skip;
        foreach (var (kind, list) in Groups)
        {
            if (!words.Any(list.Contains)) continue;
            if ((kind is Kind.Floor or Kind.Tile or Kind.Wood) && all.Any(Outside.Contains)) return Kind.Skip;
            if (kind == Kind.Glass && all.Any(Frame.Contains)) return Kind.Skip;
            if (kind == Kind.Metal && words.Contains("warehouse")) return Kind.Skip;
            if (kind == Kind.Metal && all.Any(Dark.Contains)) return Kind.DarkMetal;
            if (kind == Kind.Metal && all.Any(Coloured.Contains)) return Kind.PaintedMetal;
            return kind;
        }
        return Kind.Unknown;
    }

    internal static Kind Of(string material, string texture)
    {
        string name = Plain(material);
        var kind = OfWords(name);
        return kind != Kind.Unknown ? kind : OfWords(Plain(texture), name);
    }
}
