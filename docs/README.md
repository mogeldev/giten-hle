# giten-hle documentation

giten-hle runs the PC-98 game **Giten Megami Tensei: Tokyo Mokushiroku** (1997) on Windows and Linux through a small high-level emulator, with optional English translations, 16:9 modes and a CRT filter.

## For players

- **[User guide](user-guide.md):** installing, getting the game image, the launcher, controls and key remapping, translations and saves, display and music options, `launcher.ini`, troubleshooting.
- **The game manual:** `manual/Giten Megami Tensei - English Manual.pdf` in every release (also opened by the launcher's **Manual** button). It covers the story, the interface, commands, items, demons and the Tokyo map.

## For developers

- **[Architecture](architecture.md):** start-up flow, threads, source map, the emulated PC-98 (CPU, memory, I/O, timing), the HLE BIOS and DOS, boot, video, audio and input.
- **[Display](display.md):** aspect ratio, the extended 16:9 HUD, 16:9 HD art (and how to add more), Sharp/Smooth, and the CRT shader.
- **[Translation patcher](translation-patcher.md):** how the English versions are built from the player's image, the translation file formats, the checks, and how to change or add a translation.
- **[Development](development.md):** building, the command line, headless test runs, debug environment variables, self-tests, testing Linux builds from Windows, and making a release.

## At a glance

```text
pc98.exe
 ├─ Launcher ─── launcher.ini, image picker, key remapping, patcher (translations/ -> C-<code>/)
 ├─ Machine ──── Cpu (286, real mode) · VRAM/GRCG · GDC · PIC · PIT · keyboard · OPNA (FM) · MPU-401 (MIDI)
 │    └─ HLE ─── Bios (INT 08h/09h/18h/1Ch/33h) · Dos (INT 21h, drivers, MCBs) · Xms
 ├─ Boot ─────── CONFIG.SYS drivers (MIDE.DRV, NMUSE.DRV) + AUTOEXEC.BAT -> DDS98.EXE
 └─ Window ───── SDL3: Sharp / Smooth (Scale3x) / CRT shader · 4:3 / 16:9 (HudWide, HdArt) · input · audio
```
