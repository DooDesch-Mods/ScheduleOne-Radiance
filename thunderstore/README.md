# Radiance (Beta) - New Lighting and Reflections

> 🛟 **Need help or found a bug?** Get support at [support.doodesch.de/radiance](https://support.doodesch.de/radiance).

📖 **Documentation:** [docs.doodesch.de/mods/radiance/](https://docs.doodesch.de/mods/radiance/)

> 🕕 **Updates on Thunderstore:** To avoid flooding Thunderstore with small releases, I upload there at most once a day, so it can be a bit behind. If you want the newest version right away, get it from [Nexus Mods](https://www.nexusmods.com/schedule1/mods/3589) or [GitHub](https://github.com/DooDesch-Mods/ScheduleOne-Radiance/releases/latest).

**This is a beta.** I tested it on one PC (RX 7900 XTX, DirectX 11, single player). Other graphics cards, co-op, controllers and DirectX 12 are untested. If something breaks or looks wrong, report it at [support.doodesch.de/radiance](https://support.doodesch.de/radiance) or as a [GitHub issue](https://github.com/DooDesch-Mods/ScheduleOne-Radiance/issues), and please add a report. The easiest way is [Snitch](https://www.nexusmods.com/schedule1/mods/2222): stand where the picture looks wrong, press F6 twice and click **Create report**. The file has your graphics card, frame times, mod list, Radiance settings and the spot you are looking at, without names or Steam ids, and you can read it yourself. With [Polyfill](https://www.nexusmods.com/schedule1/mods/2452) installed it also has the errors. Both are optional: your graphics card and your MelonLoader log (`MelonLoader/Latest.log` in the game folder) work too.

> Lumen-style lighting for Schedule I: light picks up colour, floors shine, and lamps glow in the water.

![Version](https://img.shields.io/badge/version-1.1.1-blue)
![Game](https://img.shields.io/badge/game-Schedule%20I-purple)
![MelonLoader](https://img.shields.io/badge/MelonLoader-0.7.5-green)
[![Discord](https://mods.doodesch.de/img/badge.svg)](https://mods.doodesch.de) [![Polyfill](https://polyfill.doomods.com/badge/radiance.svg)](https://polyfill.doomods.com/mod/radiance)

[![MLVScan Radiance.dll](https://mlvscan.com/attestations/att_sfUsKb6f4gHKpUshdujWwqb9/badge.svg)](https://mlvscan.com/attestations/att_sfUsKb6f4gHKpUshdujWwqb9)

![Radiance](https://raw.githubusercontent.com/DooDesch-Mods/ScheduleOne-Radiance/main/docs/img/header.jpg)

## Features

- **Light with colour:** Light bounces off walls and floors and takes their colour with it. Point your flashlight at something red at night and the ground next to it turns red too.
- **Reflections:** Polished floors, windows and water mirror what is around them. Glass, metal, tiles and wood have a fitting shine.
- **Wet streets:** When it rains, the pavement shines under the street lamps.
- **Stronger sun:** Days are brighter and houses in the shade keep their colours. A low sun turns golden.
- **Nights:** They stay dark, only a touch brighter than before, and street lamps show up in the water.
- **Your choice:** Off, Low, Medium, High and Ultra, right in the game's graphics settings.

![Without and with Radiance](https://raw.githubusercontent.com/DooDesch-Mods/ScheduleOne-Radiance/main/docs/img/dealership.jpg)

![A parking lot at noon](https://raw.githubusercontent.com/DooDesch-Mods/ScheduleOne-Radiance/main/docs/img/parking-lot.jpg)

## Settings

Open the game's settings and go to Graphics. Changes work right away.

| Row | Choices |
|---|---|
| Radiance | Off, Low, Medium, High, Ultra |
| Light | Off, Low, Medium, High, Ultra |
| Reflections | Off, Low, Medium, High, Ultra |
| Film look | Off, On |

It starts on Low. To switch it off, set the Radiance row to Off and the game looks like it did before. While Radiance runs, it takes over the game's own screen space reflections and ambient occlusion.

## Performance

How much longer a frame takes than without Radiance, on my PC (RX 7900 XTX, 1080p, rain at the waterfront):

| Step | Usually | Single measurements |
|---|---|---|
| Low | 7 % | 3 to 12 % |
| Medium | 9 % | 1 to 16 % |
| High | 10 % | 3 to 20 % |
| Ultra | 17 % | 14 to 28 % |

In four other places Low cost 8 to 12 %, about 1 to 2 ms per frame. A weaker card can lose more.

## Requirements

- Schedule I 0.4.9f5 or newer (IL2CPP, the normal Steam version). On older versions Radiance stays off.
- [MelonLoader 0.7.5 Open-Beta](https://github.com/LavaGang/MelonLoader/releases/tag/v0.7.5)

## Good to know

- It only changes your own picture, so other players in co-op should not need it. I have not tested it in co-op.
- It saves nothing in your savegame.
- After a long jump across the map, light needs up to about two seconds to settle.
- Moving cars show up late or blurry in reflections. Parked ones are fine.
- It stays off in my mod Backrooms, which has its own lighting. I have not tested the two together on 0.4.9f5 yet.
- English, German, French, Spanish, Italian, Japanese, Portuguese and Chinese.

## Community

[![DooDesch Mods on Discord](https://mods.doodesch.de/img/card.svg)](https://mods.doodesch.de)

Join the DooDesch Mods Discord: update pings, polls on what comes next, and playtests of new mods.

## Credits

Lumen is a feature of Unreal Engine by Epic Games. Radiance is my own code, inspired by it, and has nothing to do with Epic Games.

## License

MIT, see [LICENSE.md](https://github.com/DooDesch-Mods/ScheduleOne-Radiance/blob/main/LICENSE.md).

This mod is written with help from generative AI tools (Anthropic Claude, OpenAI Codex).

If you have fun with it, a like on the [Thunderstore page](https://thunderstore.io/c/schedule-i/p/DooDesch/Radiance/) really helps other people find it (thumbs up next to Download, you need to be logged in) - ty either way, and lemme know if anything breaks or you've got ideas
