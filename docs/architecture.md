# Architecture

giten-hle is a **high-level emulator** (HLE) of an NEC PC-9801 built around one program: Giten Megami Tensei's `DDS98.EXE`. The CPU and the chips the game touches are emulated; the BIOS and MS-DOS are not run from ROM or disk images but implemented in C# and reached through a trap instruction. Everything is in one .NET 10 project, `pc98/`, using SDL3 (through `ppy.SDL3-CS`) for the window, rendering, input and audio, and MeltySynth for SoundFont MIDI on Linux.

- [Start-up flow](#start-up-flow)
- [Threads](#threads)
- [Source map](#source-map)
- [The emulated machine](#the-emulated-machine)
- [HLE BIOS and DOS](#hle-bios-and-dos)
- [Booting the game](#booting-the-game)
- [Video](#video)
- [Audio](#audio)
- [Input](#input)

## Start-up flow

`Program.Main` (`pc98/Program.cs`):

1. **Special modes** first: `--selftest`, `--script-selftest`, `--dump-gfx` run and exit (see [development.md](development.md#command-line)).
2. **Find the game folder** (`FindRoot`): from the program's folder, then the current folder, walk up to the first folder containing `Pre-Made Hard Disk and Boot Floppy` or `C/DDS98`. Without one, the program's own folder is used and the launcher offers a file picker.
3. **Window and launcher** (not in headless mode): `new Window(...)`, then `Launcher.Run()`. The launcher returns the player's choices, which are copied onto `Machine.Ips` (CPU speed) and the window (`Smooth`, `Crt`, `Wide`, `KeyMap`).
4. **Choose the C: drive folder:** `C` for Japanese, `C-<code>` for a translation. If the translated folder is missing or out of date (`Patcher.IsCurrent`), the patcher builds it from the `.hdi` ([translation-patcher.md](translation-patcher.md)). If `C/DDS98/DDS98.EXE` is missing, the first `.hdi` found is extracted (`DiskImage.ExtractHdi`).
5. **Build the machine:** `new Machine(log)`, `Init()` (palette, OPN, MPU, XMS, BIOS stubs, DOS).
6. **Music routing:** Windows MIDI (`Midi`, winmm) or the SoundFont synth (`SoftSynth`) is attached to the MPU. Without a synth the MPU is disabled, the game's MIDI driver reports "not found" and the game falls back to FM.
7. **Mount C:** on the chosen folder and **boot** (`Boot`): replay `CONFIG.SYS` and `AUTOEXEC.BAT` (see [Booting the game](#booting-the-game)).
8. **Load 16:9 HD art** (`HdArt.Load`) and hand it to the window.
9. **Run:** headless (`Headless`, for tests) or windowed (`Window.Run`) with SDL audio.

## Threads

| Thread | Runs | Talks to the others through |
|---|---|---|
| Main (UI) | SDL event loop, presenting frames (`Window.Run`, `Window.Present`) | `Machine.KeyQueue` (concurrent queue of PC-98 scan codes), `Bios.MouseX/MouseY/MouseButtons` (volatile), a `pending` frame reference |
| Emulation | `Machine.Run` in slices of at most 10 ms of emulated time, paced against a stopwatch | `Machine.Frame` event at each vertical sync, `Opn.Sink` with audio samples |
| Patcher (launcher only) | `Patcher.Run` on a task while the launcher keeps drawing | `patchStep` / `patchDone` fields |

The emulation thread targets `elapsed seconds × Ips` instructions. If the host falls more than 0.2 s behind, it skips ahead instead of trying to catch up. Frames are handed over by reference: the UI thread always shows the newest one and drops any it missed.

## Source map

| File | Role |
|---|---|
| `Program.cs` | Entry point, start-up flow, boot from CONFIG.SYS/AUTOEXEC.BAT, headless test runner, PNG writer |
| `Launcher.cs` | Start screen (drawn with the PC-98 font into the game window), `launcher.ini`, image picker, patch progress, key remapping |
| `Window.cs` | SDL window/renderer, presenting frames (Sharp / Smooth / CRT, 4:3 / 16:9, HD art), input events, file dialog |
| `Machine.cs` | Memory map, VRAM and GRCG, palette, GDCs, 8259 PICs, 8253 PIT, keyboard, CG window, I/O ports, run loop, traps |
| `Cpu.cs` | 80286 real-mode interpreter, with opcode `F1` as the host trap |
| `CpuTest.cs` | Differential self-test of the ALU against the host CPU (Windows x64) |
| `Bios.cs` | HLE BIOS: timer, keyboard, INT 18h (keyboard, CRT, graphics), INT 1Ch, INT 33h mouse with event callbacks |
| `Dos.cs` | HLE MS-DOS 6.2 (NEC): INT 21h files, memory (real MCB chain), processes, device drivers; INT DCh |
| `Console98.cs` | DOS console output on text VRAM (Shift-JIS, common ESC sequences) |
| `Xms.cs` | XMS 2.0 driver (what HIMEM.SYS provided), memory in host arrays |
| `Font.cs` | Character ROM stand-in built from embedded X11 bitmap fonts |
| `VideoOut.cs` | Composes the four graphics planes and text VRAM into a 640×400 RGB frame |
| `Opn.cs` | YM2608 (OPNA): timers, 6 FM channels, 3 SSG channels, synthesized rhythm |
| `Mpu.cs` | MPU-401 (MPU-PC98) intelligent-mode subset used by `MIDE.DRV` |
| `Midi.cs` | Windows MIDI output (winmm) |
| `SoftSynth.cs` | SoundFont MIDI (MeltySynth), mixed into the audio stream |
| `Audio.cs` | SDL audio stream; WAV writer for headless runs |
| `DiskImage.cs` | Extracts the first FAT partition of an Anex86 `.hdi` |
| `HudWide.cs` | 16:9 side panels built from the main HUD's pixels |
| `HdArt.cs` | 16:9 replacement art for full-screen pictures |
| `CrtShader.cs` | CRT filter (GLSL, raw OpenGL inside SDL's OpenGL renderer) |
| `Gfx/` | Decoder for the game's FC graphics and A fonts; `--dump-gfx` |
| `Patch/` | The translation patcher (BPS, script decoder/rebuilder, EXE/map/place strings, checks) |
| `fonts/`, `soundfonts/`, `translations/`, `hd/`, `manual/` | Data shipped with the program |

## The emulated machine

### CPU

`Cpu.cs` interprets the 80286 instruction set in real mode (no protected mode: the game runs in real mode with XMS). Time is counted in **instructions**, not clock cycles: `Cpu.Ticks` is the instruction counter and `Machine.Ips` (8 or 20 million) converts it to seconds. All devices advance from this counter, so emulated time is deterministic for a given input.

Opcode `F1 nn nn` (unused on the 286) is the **host trap**: when the CPU executes it, `Machine.Trap` runs the C# handler with id `nnnn`.

### Memory map

| Linear address | Contents |
|---|---|
| `00000–9FFFF` | 640 KB conventional RAM |
| `A0000–A1FFF` | Text VRAM (character codes) |
| `A2000–A3FFF` | Text VRAM (attributes) |
| `A4000–A4FFF` | CG window: the character generator (font) mapped in, read through `Font` |
| `A8000–BFFFF` | Graphics VRAM planes B, R, G (32 KB each) |
| `E0000–E7FFF` | Graphics VRAM plane I (4th plane of the 16-colour board) |
| `F8000–F87FF` | BIOS stub "ROM": one trap stub per interrupt vector, return/XMS/mouse stubs |
| `E8000–FFFFF` | Otherwise read-only |

Graphics VRAM has two pages (`AccessPage` for the CPU, `DisplayPage` for the screen, ports `A6h`/`A4h`). The **GRCG** (port `7Ch` mode, `7Eh` tiles) supports TDW/RMW writes and TCR compare reads, which the game uses to fill and test planes.

### I/O ports

| Ports | Device |
|---|---|
| `00h, 02h` / `08h, 0Ah` | Master / slave 8259 PIC |
| `41h, 43h` | Keyboard 8251 (data, status) |
| `60h, 62h` / `A0h, A2h` | Text / graphics µPD7220 GDC (status shows vertical sync) |
| `64h` | Vertical sync interrupt enable (IRQ 2) |
| `6Ah` | Mode register 2 (analog 16-colour palette on/off) |
| `71h–77h`, `3FD9h–3FDFh` | 8253 PIT (2.4576 MHz) |
| `7Ch, 7Eh` | GRCG mode and tile registers |
| `A1h, A3h, A5h, A9h` | CG window: character code, line, read |
| `A4h, A6h` | Display page, access page |
| `A8h–AEh` | Palette (analog: index + 4-bit G, R, B; digital: 4 registers) |
| `31h, 33h, 35h` | DIP switches (defaults) |
| `188h–18Eh` | YM2608 OPNA (PC-9801-86), IRQ 12 |
| `A460h` | Sound board ID (reports a PC-9801-86 at 188h) |
| `E0D0h, E0D2h` | MPU-PC98 (MPU-401), IRQ 6 |

Unknown ports read `FFh` and are written to `pc98.log` once per port and address.

### Timing

| Source | Rate | Effect |
|---|---|---|
| Display | 56.42 Hz frames; vertical sync in the last 9 % of each frame | IRQ 2 when armed through port `64h`; `Machine.Frame` delivers a rendered frame |
| PIT channel 0 | 2.4576 MHz input | IRQ 0 (timer, INT 08h) |
| Keyboard | at most one scan code per 2 ms | IRQ 1 (INT 09h) |
| Mouse | polled at 200 Hz | INT 33h user callback when the state changed |
| OPNA timers | from the chip's registers | IRQ 12 |
| MPU-401 | clock-to-host ticks | IRQ 6 |

Devices are advanced every 64 instructions (`Machine.Devices`).

## HLE BIOS and DOS

At start-up `Bios.Init` points all 256 interrupt vectors at 8-byte stubs in segment `F800h`. Each stub is `F1 nn 00` (trap with the vector number) followed by `IRET`. Programs can still hook vectors normally (the game and its drivers do), and calls they chain to land in the trap.

After a service call, `Machine.Trap` copies the result flags (carry, zero, ...) into the flags image on the stack, so the stub's `IRET` returns them. Hardware IRQ vectors (08h–17h) keep the interrupted code's flags.

### BIOS (`Bios.cs`)

| Vector | Implemented |
|---|---|
| 00h, 06h | Divide error / invalid opcode: stop with a message in the window title |
| 08h | Timer: the BIOS interval timer (INT 1Ch user routine) |
| 09h | Keyboard: scan code to key buffer at `0502h`, shift state, key-state bitmap at `052Ah` |
| 0Ah–17h | Other IRQs: end of interrupt |
| 18h | Keyboard read/peek/sense and key-state bitmap, text screen on/off and clear (16h), font read from the CG (14h), graphics on/off, graphics display area (42h, 200/400 lines), digital palette (43h), analog 16-colour mode (4Dh); other CRT functions accepted as no-ops |
| 1Ah | Printer: "ready", nothing attached |
| 1Bh | Disk BIOS: refused (all files go through DOS) |
| 1Ch | Interval timer set-up |
| 33h | Mouse (NEC MOUSE.COM style): reset (00h), position and buttons (03h), set position (04h), X/Y ranges (07h, 08h), event handler (0Ch); cursor show/hide and similar calls accepted as no-ops |

The mouse event handler is called like a real mouse interrupt: the run loop pushes an interrupt frame and jumps to a stub that saves the registers, sets the handler's arguments, far-calls it and restores everything (traps `101h` and `102h`).

### DOS (`Dos.cs`)

MS-DOS 6.2 (NEC) with drive C: mapped onto a host folder. Highlights:

- **Files:** create/open/close/read/write/seek/delete/rename, attributes, date/time, find first/next (with DTA), current directory, IOCTL (enough for drivers and the C runtime), duplicate handles. DOS names ignore case; on Linux, paths are matched case-insensitively part by part.
- **Memory:** a real MCB chain in emulated memory (allocate, free, resize; a failed grow still grows the block as far as possible, as DOS 2.1–6.x did).
- **Processes:** loading the game's `.EXE` with its PSP and environment, exit codes, `INT 20h/27h`. Child `EXEC` (function 4Bh) is refused: the game does not need it.
- **Device drivers:** `LoadDriver` loads a `.SYS`/`.DRV` file, runs its init and links it into the device chain. Character devices are read and written through the driver's strategy and interrupt routines.
- **Misc:** date/time from the host, version 6.20, DBCS table (Shift-JIS lead bytes), code page 932, list of lists, `INT 29h` fast console output, `INT 2Fh` XMS detection (`4300h`/`4310h`), `INT DCh` NEC console functions.

### XMS (`Xms.cs`)

What HIMEM.SYS provided: handles, allocate/free/resize, and block moves (function `0Bh`) between conventional memory and extended memory blocks kept in host arrays. The entry point is a far-called stub with the usual hook-chain header.

## Booting the game

`Program.Boot` replays the game's own start files from `C:\DDS98`:

1. **CONFIG.SYS:** every `DEVICE=`/`DEVICEHIGH=` line whose path is on C: is loaded with `Dos.LoadDriver`. These are the game's own drivers, `MIDE.DRV` (MIDI) and `NMUSE.DRV`. `HIMEM.SYS` and `EMM386.EXE` live on the boot floppy and are skipped: XMS is built in, and the game is run without EMS.
2. **AUTOEXEC.BAT:** `CD` sets the directory; `ECHO`, `LH`/`LOADHIGH` (the original loads `MOUSE` and `SMARTDRV` this way), `PROMPT`, `PATH`, `REM`, `SET` and drive letters are skipped; the first remaining command (`DDS98`) is run as `DDS98.EXE`.

The boot floppy image in the game's folder is not used.

## Video

1. At each vertical sync the emulation thread calls `VideoOut.Render`, which combines the four graphics planes of the display page with text VRAM (characters from `Font`) through the current palette into a 640×400 `int[]` (`0xRRGGBB`).
2. The frame is passed to the UI thread, which calls `Window.Present`:
   - **16:9 on the main screen:** `HudWide.Extend` builds an 854×400 frame with extended HUD panels.
   - **16:9 elsewhere:** `PresentHd` checks the HD art; on a match it draws the HD picture plus the game's overlay and returns.
   - **CRT:** `CrtShader.Draw` renders straight into the OpenGL framebuffer.
   - **Smooth:** `Window.Scale3x` to 1920×1200, then linear scaling.
   - **Sharp:** the frame as a texture with pixel-art scaling.
3. SDL's logical presentation (640×480, or 854×480 in 16:9) with letterboxing does the 4:3 stretch and centres the picture. Vertical sync is on.

Details on each mode: [display.md](display.md).

The text font comes from embedded X11 bitmap fonts: Sony `8x16rk` for ASCII and half-width kana, `jiskan16` for JIS X 0208 kanji (`pc98/fonts`, licences included).

## Audio

| Source | Emulated in | Output |
|---|---|---|
| FM, SSG, rhythm | `Opn.cs` on the emulation thread, from emulated time | `Opn.Sink` → `Audio.Push` (SDL audio stream) |
| MIDI (Windows) | `Mpu.cs` parses the MIDI byte stream | `Midi.Short` / `Midi.Long` → winmm MIDI mapper |
| MIDI (Linux) | `Mpu.cs` | `SoftSynth.Short`; rendered and mixed into each `Opn.Sink` buffer |

The YM2608's rhythm section normally plays samples from a ROM inside the chip. giten-hle synthesizes the six drums instead (bass drum, snare, top cymbal, hi-hat, tom, rim shot), so no ROM dump is needed.

The MPU implements the slice of intelligent mode the game's `MIDE.DRV` uses: command acknowledgements, want-to-send-data pass-through, tempo and timebase, and clock-to-host ticks. UART mode is accepted too. When the driver silences the music with Omni Off / All Notes Off, the MPU also does what an SC-55 does (stop everything), because the Windows GS synth would otherwise keep sustained notes ringing.

## Input

- **Keyboard:** SDL key events are turned into PC-98 scan codes (`Window.Scan`) and queued on `Machine.KeyQueue`. The emulated 8251 delivers one per IRQ 1. Key releases are sent with bit 7 set. Launcher bindings (`Window.KeyMap`) are checked first, so a remapped key sends the numpad scan code it stands for.
- **Mouse:** SDL positions are mapped to 640×400 (`Window.Mouse`) and read by INT 33h. Left and right buttons are passed through. The system cursor is hidden over the window; the game draws its own pointer.
