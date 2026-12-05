# Development

Building, running, testing and releasing giten-hle.

- [Repository layout](#repository-layout)
- [Building](#building)
- [Command line](#command-line)
- [Headless runs](#headless-runs)
- [Debug environment variables](#debug-environment-variables)
- [Self-tests](#self-tests)
- [Testing on Linux from Windows](#testing-on-linux-from-windows)
- [Making a release](#making-a-release)

## Repository layout

| Path | Contents |
|---|---|
| `pc98/` | The program (one C# project, `Pc98.csproj`); see the [source map](architecture.md#source-map) |
| `pc98/fonts/` | X11 bitmap fonts, embedded as resources |
| `pc98/soundfonts/` | SC-55 SoundFont, copied next to Linux builds only |
| `pc98/translations/` | Translation folders ([format](translation-patcher.md#translation-folder-format)) |
| `pc98/hd/` | 16:9 HD art ([display.md](display.md#169-hd-art)) |
| `pc98/manual/` | English manual (PDF) |
| `docs/` | This documentation |
| `run.bat`, `run.sh` | Build on first use, then start with the repository as the game folder |

Ignored by git (`.gitignore`): build output, the game (`C/`, `C-*/`, `Pre-Made Hard Disk and Boot Floppy/`, `*.hdi`), `launcher.ini`, logs, `gfx_dump/`. Never commit game files.

## Building

Requirements: the [.NET 10 SDK](https://dotnet.microsoft.com/download). NuGet packages: `ppy.SDL3-CS` (SDL3 bindings with native SDL3 libraries) and `MeltySynth` (SoundFont synth).

```powershell
dotnet build pc98 -c Release
```

Output: `pc98\bin\Release\net10.0\pc98.exe`, with `translations\`, `hd\` and `manual\` copied next to it.

On Linux, `run.sh` publishes a self-contained build to `pc98/bin/Release/net10.0/linux-x64/publish/` (including `soundfonts/`) and starts it. Building for Linux from Windows works the same way with `-r linux-x64`.

While the game is running, its `.exe` is locked; build to another folder with `-o <dir>` to test changes side by side.

## Command line

```text
pc98 [gameRoot] [--fm] [--lang <code>] [--headless <seconds> [--shot out.png] [--keys "<events>"] [--wav out.wav]]
pc98 --dump-gfx <DDS98 folder> <out folder>
pc98 --script-selftest <DDS98 folder>
pc98 --selftest
```

| Option | Meaning |
|---|---|
| `gameRoot` | Game folder (otherwise found automatically, see [Files and folders](user-guide.md#files-and-folders)) |
| `--fm` | Headless: FM music (no MPU) |
| `--lang <code>` | Headless: play a translation (`en`, `en-haiku`); patches the folder first if needed |
| `--headless <s>` | Run without window, launcher or audio for `<s>` emulated seconds, as fast as possible |
| `--shot <png>` | Headless: save the last frame (default `shot.png`) |
| `--keys "<events>"` | Headless: scripted input (below) |
| `--wav <file>` | Headless: record the FM output (plus MIDI through a SoundFont, if one is found) |
| `--dump-gfx` | Export every FC graphics chunk (one PNG per palette) and the `A000x` fonts |
| `--script-selftest` | Rebuild every script with no translation and compare byte for byte |
| `--selftest` | CPU ALU differential test (Windows x64 only) |

In the windowed mode the launcher's choices replace `--fm` and `--lang`.

## Headless runs

Headless runs are the main test tool: deterministic (emulated time only), fast, and scriptable.

`--keys` takes comma-separated events:

| Event | Meaning |
|---|---|
| `<sec>:<scan>` | At `<sec>` emulated seconds, press PC-98 scan code `<scan>` (hex) for 0.1 s |
| `<sec>:M:<x>:<y>` | At `<sec>`, left-click at screen position `<x>,<y>` (640×400) for 0.1 s |

Example: wait for the title screen, click NEW GAME, and save the screen 15 seconds later (the first room of the game):

```powershell
pc98\bin\Release\net10.0\pc98.exe . --headless 40 --keys "25:M:300:312" --shot after.png
```

At the end a headless run prints:

- `midi messages=... note-ons per 5s: ...` (to see when music starts and stops)
- `palette ...` (the 16 current colours), `analog=`, `page=`, `gon=` (graphics on)
- `ticks=... at CS:IP fatal=...` (instructions run, where the CPU stopped, and any fatal error)

A run that reaches the title screen at the default speed ends with `ticks=500003993 at 100D:83B6 fatal=` after 25 seconds; a changed value there is the first sign that boot or timing behaviour changed.

Useful PC-98 scan codes: Enter `1C`, Esc `00`, Space `34`, cursor keys `3A` (up) `3B` (left) `3C` (right) `3D` (down), numpad 7/8/9 `42 43 44`, 4/5/6 `46 47 48`, 1/2/3 `4A 4B 4C`, F1–F10 `62`–`6B`. The full table is `Window.Scan`.

## Debug environment variables

All are read at start-up. Most only act in headless runs.

| Variable | Effect |
|---|---|
| `PC98_SHOTS=<dir>` | Headless: one screenshot per emulated second (`s001.png`, ...) |
| `PC98_WIDESHOT=<png>` | Headless: the last frame through `HudWide.Extend` (prints whether the HUD was found) |
| `PC98_HDTEST=<png>` | Headless: which HD picture the last frame shows, its fade, and the overlay image |
| `PC98_SMOOTHSHOT=<png>` | Headless: the last frame through Scale3x (1920×1200) |
| `PC98_CRTSHOT=<prefix>` | Windowed with CRT: every 300th frame read back at full framebuffer size as `<prefix>_N.png` |
| `PC98_AUTOPLAY=1` | Windowed: skip the launcher and play with the saved settings |
| `PC98_MID=<file.mid>` | Headless: save the MIDI the game sends as a standard MIDI file (1 tick = 1 ms) |
| `PC98_MIDILOG=1` | Headless: print the first 400 MIDI messages |
| `PC98_FIND=<hex>` | Headless: print every address in conventional memory holding these bytes |
| `PC98_TRACE=1` | Log port statistics, interrupt vectors, IRQs and a 1M-instruction history to `pc98.log` (slow) |
| `PC98_WATCH=<lo>-<hi>` | Log reads and writes of linear addresses `lo..hi` (hex, first 300) |
| `PC98_BREAK=<seg:off>` | On reaching this address (up to 20 times): registers, stack frame, BP caller chain, history |
| `PC98_BREAKAFTER=<sec>` | Only break after this many emulated seconds |
| `PC98_DUMPSEG=<seg>`, `PC98_DUMPFILE=<path>` | At a break, dump 64 KB of memory from segment `seg` |

`pc98.log` in the game folder always collects unknown port accesses, unhandled BIOS/DOS calls and similar notes (each distinct line once, at most 5000).

## Self-tests

| Test | Command | Checks |
|---|---|---|
| CPU | `pc98 --selftest` | Every 8/16-bit ALU instruction against the host CPU with random operands, results and defined flags; also that the synthesized bass drum sounds and stops. Windows x64 only (runs the reference natively) |
| Scripts | `pc98 --script-selftest C\DDS98` | Decoding and rebuilding every event script reproduces the original files exactly |
| Boot | `pc98 . --headless 25 --shot title.png` | Reaches the title screen (look at `title.png` and the final `ticks=` line) |
| Translation | `pc98 . --lang en --headless 25 --shot title.png` | Patcher log and checks, then the patched game boots |
| Graphics | `pc98 --dump-gfx C\DDS98 gfx_dump` | All FC files decode (exit code 0, about 2900 PNGs) |

## Testing on Linux from Windows

A WSL distribution with WSLg can run the Linux build with a window, OpenGL (Mesa) and sound:

```powershell
dotnet publish pc98 -c Release -r linux-x64 --self-contained -o linux-test
wsl -- sh -c "rm -rf ~/giten-test && cp -r linux-test ~/giten-test && chmod +x ~/giten-test/pc98 && ~/giten-test/pc98 /path/to/game/folder"
```

The copy under the Linux home folder (instead of running from `/mnt/c`) makes file permissions and case-sensitive paths behave as on a real Linux system. Keep the game folder on the Linux side too, for the same reason. Headless runs work the same as on Windows.

## Making a release

Releases are single-file, self-contained builds for `win-x64` and `linux-x64`:

```powershell
dotnet publish pc98 -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o rel\win-x64
```

```powershell
dotnet publish pc98 -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o rel\linux-x64
```

Then, for each:

1. Copy `README.md` into the folder.
2. Smoke-test: a headless run to the title, and a short windowed run with the CRT filter.
3. Package:
   - Windows: zip the folder's contents (files at the top level of the zip).
   - Linux: on Linux (or WSL), put the files in a folder `giten-hle/`, make `pc98` executable, use LF line endings in `README.md`, and `tar czf giten-hle-<version>-linux-x64.tar.gz giten-hle`.
4. Create the GitHub release from `main`, naming the archives `giten-hle-<version>-windows-x64.zip` and `giten-hle-<version>-linux-x64.tar.gz`:

   ```powershell
   gh release create v<version> --target main --title "giten-hle v<version>" --notes-file notes.md <zip> <tar.gz>
   ```

If the release changes `Patcher.Version`, say in the notes that translated game folders are rebuilt on first start (saves are kept).
