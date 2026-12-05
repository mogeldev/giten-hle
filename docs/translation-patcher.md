# Translation patcher

The English versions are not shipped as patched game files. The program builds them on the player's machine from the player's own `.hdi`, the first time a language is played. The code is in `pc98/Patch/`, the translation data in `pc98/translations/`.

- [When it runs](#when-it-runs)
- [Pipeline](#pipeline)
- [Translation folder format](#translation-folder-format)
- [Game file formats](#game-file-formats)
- [Checks](#checks)
- [Adding or changing a translation](#adding-or-changing-a-translation)

## When it runs

`Patcher.IsCurrent(C-<code>)` is true when the folder has a `.patched` file whose first line equals `Patcher.Version` (currently `1`). Otherwise the launcher (or `Program.Main` in headless mode with `--lang`) runs `Patcher.Run(hdi, translations/<code>, C-<code>)`.

The `.hdi` is the one picked in the launcher (`hdi=` in `launcher.ini`), else the first `.hdi` below the game folder.

`.patched` contains two lines: the patcher version and the translation's display name from `meta.json`.

> **Saves:** a rebuild keeps the player's files. Before the old `C-<code>` is replaced, `KeepPlayerFiles` copies every file the new build lacks into the new build: the save files (`DDS98.EXE` writes `save%.4x.dds`) and the game's other runtime files (`VM/V0000.BUF`, `VSSTK.DMP`). None of these exist in the game image. A file the game rewrote in place would get the new build's copy; none is known. The old folder is renamed to `C-<code>.old`, the new one moved in, then `.old` deleted; a leftover `.old` (an interrupted swap) is moved back first.

## Pipeline

`Patcher.Run` works in `C-<code>.work` and `C-<code>.tmp` and only moves the result to `C-<code>` when every step succeeded. Both are deleted at the end, also on failure.

| Step (log text) | What happens | Code |
|---|---|---|
| Reading your HD image | Read the `.hdi`; extract its files to `work/orig` | `DiskImage.ExtractHdi` |
| Applying the fan translation | Apply `base.bps` to the whole image (BPS checks the source CRC32 `821888C0`, the patch and the result); extract the patched image to `tmp` | `Bps.Apply` |
| Merging translations | Decide the final text of every script line, EXE string, map name and place name (below) | `FanBase.Prepare` |
| Checking menus | Fail if a translated menu entry would wrap in the choice window | `Checks.Menus` |
| Rebuilding game files | Re-encode the event scripts with the merged text, insert QoL bytes, rewrite EXE strings and status labels, map and place names; patch `MIDE.DRV` | `Script.Apply`, `Qol`, `ExeFile`, `MapName`, `EtPlace`, `Mide` |
| Checking rebuilt scripts | Fail if any jump in a rebuilt script misses an instruction boundary; read the rebuilt scripts back and log the lines still in Japanese, per chunk | `Checks.Scripts`, `Checks.LeftJapanese` |
| Writing the patched game | Copy only the files that changed over the fan-patched copy | `CopyChanged` |
| Applying *name* (layer languages only) | Rebuild the finished game's scripts once more with the layer's `scripts.json`; check menus and jumps; log leftover Japanese (below) | `Patcher.Layer` |
| | Write `.patched`; carry the player's files over from the old `C-<code>`; swap the folders | `Patcher.Run`, `KeepPlayerFiles` |

### Layer languages (German)

A translation folder whose `meta.json` has `"over": "<code>"` is not written against the Japanese game but against another translation's **finished** game: `de` has `"over": "en-haiku"`. The patcher builds `en-haiku` completely (all steps above), then runs `Script.Apply` on its rebuilt scripts with `de/scripts.json`. Its keys are the keys `Script.Extract` gives for the finished `en-haiku` game, so they change whenever the `en-haiku` output changes: any change to `en-haiku` or the fan-base merge needs the German keys re-mapped.

Only script lines are layered. EXE strings, map names and place names stay as the base translation has them.

The menu check in this step lets an entry through when it is no longer than the base game's entry at that spot and adds no `{n}` the base did not have (some fan-patch menu entries are already longer than 23 characters).

Translated text may contain full-width Shift-JIS characters (the game's own `ＭＡＧ`, `◆`, `ＩＤ：` come back in the German lines); the encoder writes any character that is two bytes in Shift-JIS and decodes back to itself. Half-width kana are refused: a lone one in extracted text is a control byte after a jump label, not text. Anything else (umlauts) fails the record, which is then kept unchanged.

### How the text is merged

`FanBase.Prepare` treats the **fan translation as the base** and only fills its gaps:

1. **Repair the fan patch.** Some script chunks in `base.bps` have broken jumps (worse jump integrity than the original). For those chunks the jumps are recomputed from the original's targets; when that is not possible, the original Japanese chunk is restored. Fan lines from a restored chunk are salvaged and put back where the record layout still matches.
2. **Find the gaps.** Every script line of the fan-patched game that still contains Japanese (kana or kanji, outside `{tags}`) is a gap.
3. **Fill from `scripts.json`.** Its keys refer to the **original** Japanese game. A gap is matched to original lines with the same Japanese text (preferring the same file), and the first one that has a translation is used.
4. **Fill from `base_fixes.json`.** Its keys refer to the **fan-patched** game's lines directly. It covers gaps step 3 cannot match.
5. **Fix tags.** `TagFix` re-aligns each filled line's tags with the tag sequence of the line it replaces.
6. **EXE strings** (`exe.json`): only slots whose fan-patched bytes are still non-ASCII.
7. **Map names** (`mapnames.json`) and **place names** (`places.json`): only names still Japanese in the fan patch.
8. **QoL inserts** (`qol.json`) are passed through.

Lines no file can fill stay as the fan patch has them. The merge logs how many gaps it found a translation for and how many it did not ("translation found for N, none for M"). That is only what was asked for: whether the text really ends up in the game is decided by the rebuild, below.

### Lines that stay Japanese

`Script.RebuildChunk` keeps a chunk **byte-exact** when one of its jumps does not land on an instruction it can relocate (`DataDriven`), and keeps single records byte-exact when their jumps cannot be remapped. Translations for those lines are dropped silently at that point, so after the rebuild the patcher reads the rebuilt scripts back and logs what is still Japanese (full-width kana or kanji outside `{tags}`):

```text
Still Japanese after rebuilding: 226 lines in 6 script chunks (MS0031:c00 122, MS0080:c00 5, MS610D:c00 65, MS610D:c03 2, MS6200:c00 28, MS6500:c00 4)
```

This is the current result for both English versions and for German (the layer step logs it again for its own rebuild). These chunks are untranslated in the fan patch as well, and they are most likely never shown in play. The giten-win reverse-engineering notes (`docs/scripts.md`, `docs/scriptvm.md` in that project) find:

| File | Why it is probably never shown |
|---|---|
| `MS610D`, `MS6200`, `MS6500` | Only loaded by overlay code that has no callers (the 32-chunk talk banks and the `ms 0x62xx..0x65xx` banks) |
| `MS0031` | Record 00 is a developer menu (73-arm choice table, font test); its dialogue looks like test copies of story scenes |
| `MS0080` | Labelled shop texts; no map event or script refers to it |

None of the five files is referenced by a map event or called from another script. Their jumps point past their own record and into the middle of text runs (a record-relative target at or past the record end, and "label" targets that print the end of a line), which the rebuilder does not model. Translating them would mean teaching `RebuildChunk` those jump kinds; given the evidence above it is left alone.

If the log ever lists a chunk outside this set, a translation there is being dropped and needs a look.

## Translation folder format

`pc98/translations/<code>/`, copied next to the program at build time. All JSON files are flat objects of string keys to string values, except `meta.json` and `qol.json`.

| File | Keys | Values |
|---|---|---|
| `meta.json` | `code`, `name`, optional `base` or `over` | `name` is shown in `.patched`. `base` names another translation folder whose `base.bps` is used (`en-haiku` uses `"base": "en"`). `over` makes it a [layer language](#layer-languages-german): only `scripts.json` is read, keyed on that translation's finished game (`de` uses `"over": "en-haiku"`) |
| `base.bps` | | The fan translation as a BPS patch of the whole `.hdi`. Required (here or through `base`) |
| `scripts.json` | `STEM:cCC:rRR:OOOO`, for example `ID0099:c00:r97:0015` | Line text with tags |
| `base_fixes.json` | Same format, keyed on the fan-patched game | Line text with tags |
| `exe.json` | `EXE:offset` (hex offset in the EXE image), for example `EXE:4b48d` | ASCII string |
| `mapnames.json` | `M0000`... (the `M*.BIN` file) | Area name |
| `places.json` | `ET000D:001`... (index in chunk 1 of `ET000D.BIN`) | Tokyo place name |
| `qol.json` | `{"patches":[{"file","chunk","record","at","insert"}]}` | Raw bytes (hex) inserted into a script record |
| `tables.json` | `ET0000:c2:0068`... | Not used by the patcher |
| `CREDITS.md` | | Who made what |

Script keys: `STEM` is the script file name without `.BIN` (`MSxxxx` or `IDxxxx`), `cCC` the chunk (hex), `rRR` the record (hex), `OOOO` the byte offset of the text run in the record (hex), optionally `#n` when one offset holds several runs.

Tags in the text are the rendered script operations, for example `{n}` (new line), `{page}`, `{name}…{/name}`, `{wait:1,1}`, `{str:str0(0,#-17)}`. They must match the source line's tags (count and order); `TagFix` repairs small differences.

## Game file formats

| Format | Where | Code |
|---|---|---|
| `.hdi` (Anex86) | The player's image. The FAT boot sector is found by its `FAT12`/`FAT16` type field (the header's geometry does not match the real 1024-byte sectors) | `DiskImage.cs` |
| GMT container | All `DDS98/*.BIN`: a chain of `[u16 length][payload]` chunks; `ET` files XOR-chain chunks, chosen per file id and chunk | `Gmt.cs` |
| Event scripts | `MS*.BIN` and `ID*.BIN`: records of bytecode with inline Shift-JIS text, dictionary references (`MS7Fxx`) and jumps | `Script.cs` |
| EXE strings | UI strings and fixed status labels in `DDS98.EXE` | `ExeFile` in `Patcher.cs` |
| Map names | NUL-padded names inside `M*.BIN`, replaced in place | `MapName` |
| Place names | Chunk 1 of `ET000D.BIN`; offsets are rebuilt, so names may grow | `EtPlace` |
| FC graphics | `FC*.BIN` chunks: 8×8 cell characters, frames, palettes (`0x0GRB`) | `Gfx/Gfx.cs` (used by `--dump-gfx` and HD art) |

`Script.cs` must keep rendering tags exactly as it does now, because the translation files contain the rendered form.

### The MIDI driver fix

`Mide.Patch` changes how `MIDE.DRV` silences the music: Sustain Off, All Sound Off and All Notes Off on every channel, instead of Omni Off / All Notes Off, which the Windows GS synth does not treat as "stop everything". (The emulated MPU-401 also does the SC-55 behaviour for the unpatched Japanese version.)

## Checks

| Check | Fails when |
|---|---|
| BPS | Patch header, patch CRC, source CRC (the player's image) or result CRC is wrong |
| Menus (`Checks.Menus`) | A translated menu entry (the text right after a `menu_add` operation) is longer than 23 characters or contains `{n}`. Tags count with their full text |
| Scripts (`Checks.Scripts`) | A jump in a rebuilt script does not land on an instruction boundary |
| Leftover Japanese (`Checks.LeftJapanese`) | Never fails: logs the lines the rebuilt scripts still show in Japanese, per chunk (see [Lines that stay Japanese](#lines-that-stay-japanese)) |
| Round trip (`--script-selftest <DDS98 folder>`) | Rebuilding every script with no translations does not reproduce the file byte for byte (development check, not run during patching) |

Any failure aborts the patch with a message in the launcher; nothing is written to `C-<code>`.

## Adding or changing a translation

**Changing text** of a shipped language: edit `scripts.json` (or `base_fixes.json` for a line that only exists in the fan patch's version), then bump `Patcher.Version` so existing players get a rebuilt folder. Run the game headless with `--lang <code>` to see the patcher's log and checks:

```powershell
pc98\bin\Release\net10.0\pc98.exe . --lang en --headless 25 --shot title.png
```

**A new language** needs:

1. A folder `pc98/translations/<code>/` with `meta.json` and the files above. The patcher only supports fan-patch based languages: it needs a `base.bps`, its own or another folder's through `base`. Or a layer language (`"over"`) with only `scripts.json`: export the finished base game's lines with `Script.Extract`, translate the values and keep every tag. The keys are only valid for that exact base build.
2. An entry in `Launcher.Langs` (`pc98/Launcher.cs`): code, button text and button width in pixels (8 per character plus padding). The language row has room for about 600 pixels of buttons.
3. Credits in `CREDITS.md`.
