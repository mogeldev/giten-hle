# giten-hle

[![Build Status](https://github.com/mogeldev/giten-hle/actions/workflows/build.yml/badge.svg)](https://github.com/mogeldev/giten-hle/actions/workflows/build.yml)

A small, self-contained PC-98 high-level emulator (C#, .NET 10, SDL3) that runs **Giten Megami Tensei: Tokyo Mokushiroku** (偽典・女神転生 東京黙示録) on Windows and Linux. No ROMs or BIOS files needed: the 286 CPU, GDC/GRCG graphics, OPN sound, MPU-401 MIDI, BIOS and DOS are implemented directly.

You need your own copy of the game as a hard disk image (`.hdi`). The PC-98 version is available on [MyAbandonware](https://www.myabandonware.com/).

## Features
- Launcher: language, music (MIDI / FM / off), CPU speed, Sharp / Smooth (Scale3x) / CRT filter and 4:3 / 16:9 as dropdowns, windowed or borderless / exclusive fullscreen, save game export and import (zip), key remapping, and a button that opens the manual
- Translations: English, the fan translation by Sneikkimies with the lines it left untranslated filled in by AI (DeepSeek v4.1 and Haiku 5.5 versions), and a German AI translation of the Haiku version, applied to your image on first start
- MIDI music through the Windows GS synth, or on Linux the bundled SC-55 SoundFont
- 16:9 mode: the in-game HUD is extended to widescreen; the intro and title use redrawn 16:9 art (`pc98/hd`); other screens get black bars
- CRT filter (OpenGL shader) made for LCD/OLED screens: brightness-dependent scanlines that stay even at any scale, a phosphor mask aligned to the screen's own pixels, faint glass glow, no loss of brightness
- `pc98 --dump-gfx <DDS98 folder> <out>` exports all game graphics as PNG

## Run
**From a release** ([Releases](https://github.com/mogeldev/giten-hle/releases), no .NET install needed): Windows: unzip and run `pc98.exe`. Linux: extract and run `giten-hle/pc98`. On first start the launcher asks for your `.hdi`, or put it in a folder named `Pre-Made Hard Disk and Boot Floppy` next to the program.

**From source:** put the `.hdi` in a folder named `Pre-Made Hard Disk and Boot Floppy` next to this README (or pick it in the launcher), then:

- Windows: `run.bat`
- Linux: `./run.sh` (needs the .NET 10 SDK and SDL3)

Controls are the mouse, plus numpad 8/2/4/6 (move, strafe), 7/9 (turn) and 5 (turn around) in 3D areas; "Remap keys..." in the launcher adds your own keys for those. Alt+Enter toggles fullscreen. The English manual is in `manual/` (`pc98/manual` in the source).

Each language plays from its own copy of the game with its own saves; **Export...** and **Import...** in the launcher move save games between languages or computers as a zip.

## Documentation
See [docs/](docs/README.md): [user guide](docs/user-guide.md), [architecture](docs/architecture.md), [display](docs/display.md), [translation patcher](docs/translation-patcher.md) and [development](docs/development.md).

## Credits
- Fonts: X11 misc-misc JIS and Sony fonts (`pc98/fonts`, licences included)
- SoundFont: [nitro-shoe SC-55 SoundFont](https://github.com/nitro-shoe/sc-55-soundfont), CC BY 4.0 (`pc98/soundfonts/CREDITS.txt`)
- Graphics decoder: from giten-win
- Game © 1997 Atlus / ASCII / 西谷史 / SHIPS. This project contains no game data.

## License
MIT, see [LICENSE](LICENSE). Third-party fonts and the SoundFont keep their own licences (see Credits).
