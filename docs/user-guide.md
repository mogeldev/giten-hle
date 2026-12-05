# User guide

How to install giten-hle, get the game running, and use every option in the launcher.

- [What you need](#what-you-need)
- [Installing](#installing)
- [First start](#first-start)
- [The launcher](#the-launcher)
- [Controls](#controls)
- [Translations](#translations)
- [Display options](#display-options)
- [Music options](#music-options)
- [Files and folders](#files-and-folders)
- [Troubleshooting](#troubleshooting)

## What you need

- **The game as a hard disk image (`.hdi`).** giten-hle ships no game data. The PC-98 version is available on [MyAbandonware](https://www.myabandonware.com/). The image must contain the folder `DDS98` with `DDS98.EXE`. The English translations are made for the image with CRC32 `821888C0` (see `pc98/translations/en/CREDITS.md`).
- **Windows 10/11 x64** or **Linux x64**. The release builds are self-contained, so no .NET install is needed.
- **Linux only:** SDL3 comes inside the program; MIDI music uses the bundled SC-55 SoundFont.
- **OpenGL** for the CRT filter. Without it the CRT button is greyed out and everything else still works.

No PC-98 BIOS, font ROM or sound ROM files are needed: the hardware, BIOS and DOS are implemented in the program itself.

## Installing

### From a release

1. Download the archive for your system from the [releases page](https://github.com/mogeldev/giten-hle/releases).
2. Unpack it anywhere you can write to (the program creates its game folders and `launcher.ini` next to itself).
   - Windows: unzip, then run `pc98.exe`.
   - Linux: `tar xzf giten-hle-*-linux-x64.tar.gz`, then run `giten-hle/pc98`.

A release contains:

| Path | What it is |
|---|---|
| `pc98.exe` / `pc98` | The program (single file, .NET runtime included) |
| `translations/` | The English translations, applied to your image on first use |
| `hd/` | Redrawn 16:9 art for the intro and title screens |
| `manual/` | The English manual (PDF) |
| `soundfonts/` | Linux only: the SC-55 SoundFont for MIDI music |
| `README.md` | Short overview |

### From source

See [development.md](development.md#building). In short: install the .NET 10 SDK, then run `run.bat` (Windows) or `./run.sh` (Linux) in the repository folder. Both build the program on first run.

## First start

1. Start the program. The launcher opens in the game window.
2. If no game is found, the launcher shows **Game not found** and a **Choose game image (.hdi)...** button. Pick your `.hdi` in the file dialog. The launcher copies the game's files out of the image into a folder named `C` next to the program; this is the game's C: drive.
   - Instead of picking, you can put the `.hdi` into a folder named `Pre-Made Hard Disk and Boot Floppy` next to the program (or anywhere below the program's folder). It is found automatically.
3. Choose a language, music, CPU speed and display mode, then press **Play** (or Enter).
4. The first time you play a translation, the launcher patches a copy of the game for it. This takes a few seconds and shows its progress at the bottom of the launcher. Later starts skip this step.

On Linux the file dialog uses the desktop portal or `zenity`. If neither is available, the launcher tells you to put the `.hdi` into the program's folder instead.

## The launcher

Every choice is saved in `launcher.ini` when you press **Play**, and preselected the next time.

Each setting with several options is a dropdown: click it to open the list, then click an option. A click outside the list, Esc or Enter closes it. Options that cannot be used on your system are greyed out.

| Setting | Options | Notes |
|---|---|---|
| Language | Japanese, English (DeepSeek v4.1), English (Haiku 5.5), Deutsch | Both English versions are the fan translation by Sneikkimies, with the lines it left untranslated filled in by AI. Deutsch is an AI translation of the English (Haiku 5.5) version. See [Translations](#translations). |
| Music | MIDI, FM, Off | See [Music options](#music-options). MIDI is greyed out when no MIDI synth is available. |
| CPU speed | Slow (8 MIPS), Normal (20 MIPS) | Million instructions per second. Slow is roughly a 286, Normal roughly a 486. Normal is the default. |
| Filter | Sharp, Smooth (Scale3x), CRT | Scaling filter. See [Display options](#display-options). CRT needs OpenGL. |
| Aspect | 4:3, 16:9 (widescreen) | Screen shape. |
| (next to Aspect) | Windowed, Fullscreen (borderless), Fullscreen (exclusive) | Applies right away. Borderless stays a normal desktop window covering the screen: screen recorders (OBS display capture) and Alt+Tab work as with any window. Exclusive gives the monitor to the game, which can present a little more directly, but recorders that capture the desktop see black. Alt+Enter switches between a window and the chosen fullscreen kind. |
| Saves | Export..., Import... | Save games of the selected language. See [Save games](#save-games). |
| | Remap keys... | Opens the Controls screen. See [Remapping keys](#remapping-keys). |
| | Manual | Opens the bundled English manual (PDF) in your default PDF viewer or browser. |

Keys in the launcher: **Enter** plays, **Esc** quits (or closes an open dropdown), **Alt+Enter** toggles fullscreen.

### Save games

The game saves into its own folder: `SAVE0000.DDS`, `SAVE0001.DDS` ... in `DDS98/` of the language's copy (`C/`, `C-en/`, `C-en-haiku/`, `C-de/`). The launcher shows how many saves the selected language has.

- **Export...** writes all save files of the selected language into one `.zip` (the file dialog suggests `giten-saves-<language>-<date>.zip` in the game folder).
- **Import...** copies the save files from a `.zip` into the selected language's copy. Only files named `SAVExxxx.DDS` are taken, from anywhere inside the zip. A slot that already has a save is overwritten, but first all current saves of that language are backed up to `save-backup-<language>-<date-time>.zip` in the game folder, so an import can always be undone by importing the backup.
- A language has to be played once (so its copy exists) before saves can be imported into it.
- Saves work across languages: export from one, import into another. The save stores the area name as text, so the load list shows it in the language it was saved in until you save again.

## Controls

The game is played with the mouse. The keyboard is only used to walk inside 3D areas (dungeons and buildings), with the numeric keypad, as described in the manual (page 13):

| Numpad | Action |
|---|---|
| 8 | Move forward |
| 2 | Move back |
| 4 | Strafe left |
| 6 | Strafe right |
| 7 or 1 | Turn left |
| 9 or 3 | Turn right |
| 5 | Turn around (180°) |

Other keys:

| Key | Action |
|---|---|
| Left mouse button | Select, talk to people, advance text (when ▽ shows), set a waypoint on the Tokyo map |
| Right mouse button | Passed to the game as the PC-98 mouse's right button |
| Alt+Enter | Toggle fullscreen |
| Close the window | Quit. In the game, prefer **SYSTEM → Quit Game**, as the manual asks. |

The full command reference (FIGHT, TALK, ITEM, MAGIC, DDS, CHANGE, SYSTEM, MAPING, STATUS) is in the manual, pages 12–14.

### Remapping keys

Keyboards without a numpad (most laptops) can use any other keys for walking:

1. In the launcher, press **Remap keys...**.
2. Click the box next to an action. It shows **press a key...**.
3. Press the key you want. Esc clears the binding instead.
4. Press **Done** (or Enter / Esc when no box is waiting), then **Play**.

Rules:

- The numpad keys always keep working. Your keys are added on top.
- One key can drive only one action. Binding a key that is already used moves it to the new action.
- Nothing is bound by default, because a letter key bound to movement no longer types that letter in the game.
- Turn left and turn right each get one extra key (the manual's 7/1 and 9/3 pairs both stay available on the numpad).
- Bindings are stored in `launcher.ini` as `key_<action>=<key name>`, for example `key_forward=W`. See [launcher.ini](#launcherini).

## Translations

| Choice | Folder used | Text |
|---|---|---|
| Japanese | `C` | The original game, unchanged |
| English (DeepSeek v4.1) | `C-en` | Fan translation by Sneikkimies; lines it left in Japanese (or half translated) filled in with DeepSeek v4.1 |
| English (Haiku 5.5) | `C-en-haiku` | Same fan translation; the gaps re-translated with Claude Haiku 5.5 in the fan translation's style and name spellings |
| Deutsch | `C-de` | AI translation of the English (Haiku 5.5) version into German. Map names, place names and the UI (FIGHT, TALK, status labels) stay English; no umlauts (the game font has none, so ae, oe, ue, ss) |

What this means in practice:

- The fan translation's text always wins. AI-translated lines only appear where the fan patch left Japanese.
- The AI lines were reviewed only selectively, so expect rougher wording there.
- About 226 lines stay Japanese in all three translations, in five script files the patcher cannot safely rebuild. The fan patch left them Japanese too, and as far as the game's code has been analysed they are never shown in play (unused talk banks, a developer menu, an unreferenced shop text file). Details: [translation-patcher.md](translation-patcher.md#lines-that-stay-japanese).
- The patch also fixes a few things in the game: menu entries are checked to fit their window, broken script jumps in the fan patch are repaired, and the MIDI driver is fixed so notes held by the sustain pedal stop when the music stops.

Each language plays from **its own copy** of the game, with **its own saves**. Switching language does not carry your save games over; use [Export and Import](#save-games) to move them.

The copy is made from your `.hdi` the first time you play that language. It is rebuilt when a new giten-hle version changes how the patch is made (the patcher version in the `.patched` file inside the folder). A rebuild **keeps your saves**: every file in the old copy that the new build does not contain (the game's `SAVExxxx.DDS` save files and its other runtime files) is copied into the new copy, and the old copy is only removed once the new one is in place.

Credits and details for each translation: `translations/<code>/CREDITS.md`. How the patcher works: [translation-patcher.md](translation-patcher.md).

## Display options

PC-98 pixels are taller than wide: the 640×400 picture was shown on 4:3 monitors. giten-hle always stretches it to 4:3 (640×480 shape).

### Filters

| Filter | Look | How |
|---|---|---|
| **Sharp** | Crisp square pixels | Pixel-art scaling (nearest neighbour with smoothed pixel edges) |
| **Smooth** | Rounded diagonals | Scale3x (AdvMAME3x) to 1920×1200, then linear scaling to the window |
| **CRT** | A CRT monitor on an LCD/OLED screen | OpenGL shader: scanlines that widen with brightness, a phosphor mask in your screen's own pixels, a faint glass glow, no loss of brightness |

The CRT filter adapts to your resolution: below 1300 picture lines it uses a 2-pixel magenta/green mask, above that a 3-pixel RGB stripe mask. It looks best fullscreen on a 1440p or 4K screen. Details: [display.md](display.md#crt-filter).

### 4:3 and 16:9

- **4:3** shows the picture as the game drew it, with black bars on a widescreen monitor.
- **16:9** fills the width where the game allows it:
  - **Main game screen:** the HUD's metal frame is extended to the sides, built from the HUD's own pixels.
  - **Intro and title:** redrawn 16:9 versions of the two full-screen pictures (`hd/`). The game's own logo, menu and animations are drawn on top, and fades work as in the original.
  - **Everything else** (menus, events, the Tokyo map): the 4:3 picture with black bars.

How both work, and how to add more 16:9 pictures: [display.md](display.md).

## Music options

| Option | Windows | Linux |
|---|---|---|
| **MIDI** | Microsoft GS Wavetable Synth (or whatever the Windows MIDI mapper uses) | Bundled Roland SC-55 SoundFont, rendered by the program |
| **FM** | Emulated YM2608 (OPNA, PC-9801-86 sound board) | Same |
| **Off** | No music | Same |

The game's music was written for a Roland SC-55 (MIDI) and for the PC-98's FM chip. MIDI is the default and sounds closest to the original release on a sound module.

On Linux, a `.sf2` file put into the game folder replaces the bundled SoundFont. If there is none there and none bundled, the usual distribution locations (for example `fluid-soundfont-gm`) are searched.

## Files and folders

Next to the program (the "game folder"):

| Path | Created by | Contents |
|---|---|---|
| `C/` | Launcher (when you pick an image) | The Japanese game, copied from your `.hdi` |
| `C-en/`, `C-en-haiku/`, `C-de/` | Patcher (first play of a language) | Patched copy of the game for that language, with its own saves |
| `launcher.ini` | Launcher (on Play) | Your settings |
| `save-backup-<language>-<date-time>.zip` | Launcher (Import...) | The saves an import replaced |
| `giten-saves-<language>-<date>.zip` | Launcher (Export...), suggested name | Exported save games |
| `pc98.log` | Every start | Log of unhandled hardware access and errors |
| `Pre-Made Hard Disk and Boot Floppy/` | You (optional) | Where an `.hdi` is found automatically |

The game folder is the first folder, starting at the program's own folder and going up, that contains `Pre-Made Hard Disk and Boot Floppy` or `C/DDS98`. If there is none, it is the program's folder.

### launcher.ini

Plain `key=value` lines. Unknown lines and invalid values are ignored.

| Key | Values | Default |
|---|---|---|
| `music` | `MIDI`, `FM`, `Off` | `MIDI` (`FM` when no MIDI synth is available) |
| `fullscreen` | `0` (windowed), `1` (borderless), `exclusive` | `0` |
| `cpu` | `8`, `20` | `20` |
| `filter` | `sharp`, `smooth`, `crt` | `sharp` (`crt` falls back to `sharp` without OpenGL) |
| `aspect` | `4:3`, `16:9` | `4:3` |
| `lang` | `en`, `en-haiku`, `de` (missing = Japanese) | Japanese |
| `hdi` | Full path of the image picked in the launcher | none |
| `key_forward`, `key_back`, `key_left`, `key_right`, `key_turnleft`, `key_turnright`, `key_around` | An SDL key name, for example `W`, `Up`, `Left Shift`, `Keypad 0` | none |

## Troubleshooting

**"Game not found" although the `.hdi` is there.** The image must be below the program's folder, or in `Pre-Made Hard Disk and Boot Floppy` in a parent folder. Or pick it with the button.

**"Could not read the image: this image does not contain Giten Megami Tensei".** The image has no `DDS98/DDS98.EXE` on its first FAT partition. Use an installed hard disk image of the game, not the CD or the boot floppy.

**"Translation failed: your HD image does not match the fan patch".** The fan patch only fits the image with CRC32 `821888C0`; any other dump, or an image that was changed (for example by saving inside it in another emulator), is refused. The Japanese version still works with any image.

**CRT is greyed out in the Filter list.** The OpenGL renderer could not be created, or the shader did not compile. The reason is printed on the console ("CRT filter unavailable: ..."). Update the graphics driver; on Linux check that Mesa or the vendor driver provides OpenGL 3.0 or newer.

**Recording or streaming (OBS) shows black.** Choose **Fullscreen (borderless)** (or Windowed), not exclusive: an exclusive fullscreen game bypasses the desktop that display capture records. On Windows, borderless is a window one pixel taller than the monitor, because Windows switches an OpenGL window that exactly covers the monitor to exclusive presentation by itself.

**No music on Linux.** Check that `soundfonts/Roland.SC-55.sf2` is next to the program, or choose FM.

**The game is too fast or too slow.** CPU speed sets how many instructions run per second, not the frame rate. Normal (20 million) is right for most of the game; Slow is closer to a 286 PC-98.

**Something else went wrong.** Look at `pc98.log` in the game folder, and open an issue on [GitHub](https://github.com/mogeldev/giten-hle/issues) with it.
