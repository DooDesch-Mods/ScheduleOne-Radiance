# Changelog

All notable changes to Radiance are documented here. This project adheres to
[Semantic Versioning](https://semver.org/).

## [1.1.1] - 2026-12-29

### Fixed

- The effect no longer stays off on PCs where Windows refused a memory snapshot of the game (log:
  `hook attempt failed`, error 1450).

## [1.1.0] - 2026-12-29

### Added

- With Snitch 2.4.0 or newer installed, Create report also has your Radiance settings and the spot you are looking at.
- The report names any part of the effect your graphics card does not support.

## [1.0.2] - 2026-12-29

### Fixed

- Bright indoor rooms, such as the back room of the laundromat, no longer glare white.

## [1.0.1] - 2026-12-29

### Changed

- Small touch-up: glass, metal, tiles and wood have a slightly more fitting shine.

### Fixed

- Indoor light is there much sooner after loading, teleporting or a long jump across the map. It could take ten seconds.
- Going back to the main menu no longer writes "no graphics page found in scene Menu" into the log.

## [1.0.0] - 2026-12-29

### Added

- Light bounces off walls and floors and takes their colour with it, also from your flashlight and street lamps.
- Polished floors, windows and water mirror what is around them, and wet pavement shines under the lamps.
- Stronger sun by day that turns golden when it stands low. Nights stay dark and only get a touch brighter.
- Four rows in the graphics settings: `Radiance`, `Light`, `Reflections` and `Film look`, from Off to Ultra. It starts on Low.
- Needs Schedule I 0.4.9f5 and MelonLoader 0.7.5. Menu texts in eight languages.
