# Display

How a 640×400 PC-98 frame reaches the screen: aspect ratio, the 16:9 modes, and the three filters. All of it is in `pc98/Window.cs`, `HudWide.cs`, `HdArt.cs` and `CrtShader.cs`.

- [Aspect ratio](#aspect-ratio)
- [16:9: extended HUD](#169-extended-hud)
- [16:9: HD art](#169-hd-art)
- [Sharp and Smooth](#sharp-and-smooth)
- [CRT filter](#crt-filter)
- [Order of decisions in Present](#order-of-decisions-in-present)

## Aspect ratio

The PC-98's 640×400 picture filled a 4:3 monitor, so its pixels are 1.2 times taller than wide. The window uses SDL's logical presentation with letterboxing:

| Mode | Logical size | Picture |
|---|---|---|
| 4:3 | 640×480 | 640×400 stretched to 640×480 |
| 16:9 | 854×480 | 640×480 picture centred (107 logical pixels on each side), or a full-width 854×480 picture when the HUD is extended or HD art is shown |

SDL scales the logical screen to the window and adds black bars when the window's shape differs. The windowed default is 1280×960 (4:3) or 1280×720 (16:9).

## 16:9: extended HUD

`HudWide.Extend(fb, wide)` turns the main game screen into an 854×400 frame. It returns false, leaving the frame alone, when the frame does not show the HUD's metal plate at both edges. Everything else then gets black bars.

The HUD background is a metal plate: a checker of two colours, crossed by seam lines and studded with rivets. The 107-pixel side panels are built from the frame itself, not from stored art:

- **Plate:** the two-colour checker continued in its global phase, so the join is invisible.
- **Seams:** every seam row found at the picture edge is continued outward with its 2-pixel pattern.
- **Rivets:** the bolt sprite is the most common one among the rivets at the edge (some are half hidden under frame lines). Rivets cut by the screen edge are completed and repeated every 60 pixels further out.
- **Frames** (window borders that reach the edge) simply end at the picture edge, with plate beyond.

Rows are classified by run length: a rivet is 4–10 non-plate rows with plate above and below; shorter runs are seams, longer ones frames. Colours are compared in a colour-independent form, so palette fades do not break the detection.

## 16:9: HD art

`HdArt` replaces specific full-screen pictures with 16:9 art. The shipped ones are the intro picture and the title logo (`pc98/hd/FC50F0_00.png` and `FC50F0_07.png`).

### How a picture is recognised

Each HD file is tied to one picture of the game: `hd/FCxxxx_cc.png` is chunk `cc` (decimal) of `DDS98/FCxxxx.BIN`. At start-up the chunk is decoded to its 640×400 colour indices. For every frame in 16:9 mode that is not the HUD, each HD picture is tested (`HdArt.Match`):

1. **Recolouring test.** For each colour index of the picture, the frame's colours at those pixels vote; the majority colour is that index's colour in this frame. A frame "shows" the picture when the picture, recoloured this way, explains the frame. This works through any palette fade.
2. **Better than flat.** The recoloured picture must explain the frame much better than one flat colour would (a plain screen agrees with any picture). Up to half of the rest may be the game's own drawing on top. Near-uniform frames never match.
3. **Fade.** The per-channel brightness `k` of the frame relative to the picture's own palette.
4. **Overlay.** Frame pixels that differ from the recoloured picture (the title logo, menu, animation strips) are kept, grown by 1 pixel to keep outlines, everything else transparent.

On a match, `Window.PresentHd` draws the HD texture across the whole 854×480 screen, tinted by `k` (so fades work), then the overlay at the picture's 640×480 position with pixel-art scaling.

### Adding HD art

1. Find the picture's file and chunk: run `pc98 --dump-gfx <game>/C/DDS98 <out>` and look for the picture. Files are named `FCxxxx_cc.png` (`_pN` suffixes are the same chunk in other palettes).
2. Draw a 16:9 version. The centre 4:3 part should line up with the original, because the game's overlay (text, sprites) is drawn there at the original positions. The shipped files are 1376×768; any 16:9 size works, as it is scaled with linear filtering.
3. Save it as `pc98/hd/FCxxxx_cc.png`. It is copied next to the program at build time (`hd/*.png` in `Pc98.csproj`).
4. Only full-screen (640×400) chunks are accepted; others are reported on the console at start-up.
5. Test in headless mode at a moment the picture is on screen:

   ```powershell
   $env:PC98_HDTEST = "overlay.png"; pc98\bin\Release\net10.0\pc98.exe . --headless 20 --shot frame.png
   ```

   It prints `HD FCxxxx_cc.png k=(...) overlay px=...` or `no HD match`, and saves the overlay.

Keep the art to pictures that are only ever shown full screen, and check that similar screens do not match by mistake (`no HD match` on neighbouring frames).

## Sharp and Smooth

| Filter | Texture | Scaling |
|---|---|---|
| Sharp | The frame as is (640×400, or 854×400 with the HUD extended) | `SDL_SCALEMODE_PIXELART`: nearest neighbour with anti-aliased pixel edges, so uneven scale factors do not make some pixels wider than others |
| Smooth | `Window.Scale3x` (AdvMAME3x) to 1920×1200 (2562×1200 with the HUD extended) | Linear |

Scale3x turns each pixel into a 3×3 block and copies a neighbour's colour into a corner where two neighbours of the same colour meet, which turns staircase edges into diagonals while keeping flat areas sharp.

## CRT filter

`CrtShader` draws the frame with a GLSL 1.30 fragment shader, straight into the window's OpenGL framebuffer, inside SDL's own `opengl` renderer.

### How it fits into SDL

- `Window` asks SDL for the `opengl` renderer first and falls back to SDL's default renderer when that fails; only the CRT filter needs OpenGL.
- `CrtShader.TryCreate` returns null (and prints "CRT filter unavailable: ..." on the console) when the renderer is not OpenGL, a GL function is missing, or the shader does not build. The launcher then greys out the CRT button and a saved `filter=crt` falls back to Sharp.
- Per frame, `Window.Present` clears, calls `SDL_FlushRenderer` (which runs SDL's queued work and makes SDL re-send its GL state afterwards), then `CrtShader.Draw`, then `SDL_RenderPresent`.
- `Draw` saves and restores the client attribute state SDL relies on, uploads the frame to an sRGB texture with mipmaps, sets the viewport to the letterboxed picture rectangle in real framebuffer pixels (`SDL_GetRenderOutputSize`), and draws one full-screen triangle.

### What the shader does

Everything is computed in linear light and gamma-encoded (2.2) at the end.

| Part | Behaviour | Constant |
|---|---|---|
| Horizontal beam | 4-tap gaussian along the scanline, so neighbouring pixels blend as the beam sweeps | `BeamX = 0.40` source pixels |
| Vertical beam | Each scanline is a gaussian whose width grows with brightness (by the square root): dark lines show gaps, bright lines fill them | `BeamY = (0.20, 0.42)` scanlines, for black and white |
| Integration | The beam's light is integrated over each screen pixel's height (with `erf`), so scanlines stay even at any non-integer scale, without moiré | |
| Energy | Each scanline's total light equals the source pixel's: no dimming | |
| Phosphor mask | In the screen's own pixels. 2-pixel magenta/green when the picture is under 1300 pixels high, 3-pixel RGB stripes above; normalised to keep the average brightness | `MaskStrength = 0.35` |
| Halation | A faint, wide glow from the glass: a 3×3 gaussian over the 1/8-size mipmap, squared | `Halation = 0.03` |

To tune the look, change the constants at the top of the fragment shader in `CrtShader.cs` and rebuild. `PC98_CRTSHOT=prefix` saves every 300th CRT frame at full framebuffer size as `prefix_N.png` for comparisons.

## Order of decisions in Present

```text
16:9 and the frame shows the HUD?  -> HUD extended to 854x400, continue with it
16:9 and HD art matches?           -> draw HD art + overlay, done
CRT filter on and available?       -> shader into the framebuffer, done
Smooth?                            -> Scale3x, linear texture
otherwise                          -> pixel-art texture
```

HD art is drawn with SDL even when the CRT filter is on.
