using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SDL;
using static SDL.SDL3;

namespace Pc98;

// SDL3 window showing a 640x400 framebuffer. PC-98 pixels are taller than wide, so 640x400 is stretched to 4:3.
public sealed unsafe class Window : IDisposable
{
    public readonly SDL_Window* Handle;
    readonly SDL_Renderer* ren;
    readonly SDL_Texture* tex, smoothTex, wideTex, smoothWideTex;
    readonly int[] big = new int[1920 * 1200], wideFb = new int[HudWide.W * 400];
    int[] bigWide;
    bool fullscreen, wide;
    public bool Smooth; // Scale3x pixel-art filter, then smooth scaling to the window
    public bool Crt;    // CRT shader (CrtShader), when the OpenGL renderer could run it
    public Dictionary<SDL_Scancode, int> KeyMap = new(); // user key bindings from the launcher: host key -> PC-98 scan code
    readonly CrtShader crt;
    public bool CrtAvailable => crt != null;
    // PC98_CRTSHOT=prefix: every 300th CRT frame is also saved as prefix_N.png at full framebuffer size
    readonly string crtShot = Environment.GetEnvironmentVariable("PC98_CRTSHOT"); int crtFrames;

    // 16:9: the 4:3 picture sits in the middle of an 854x480 logical screen; the side areas stay black unless HudWide can extend the HUD
    const int WideW = 854, Off = (WideW - 640) / 2;
    public bool Wide
    {
        get => wide;
        set
        {
            wide = value;
            SDL_SetRenderLogicalPresentation(ren, wide ? WideW : 640, 480, SDL_RendererLogicalPresentation.SDL_LOGICAL_PRESENTATION_LETTERBOX);
            if (!fullscreen) SDL_SetWindowSize(Handle, 1280, wide ? 720 : 960);
        }
    }

    public Window(string title)
    {
        if (!SDL_Init(SDL_InitFlags.SDL_INIT_VIDEO | SDL_InitFlags.SDL_INIT_AUDIO)) throw new Exception("SDL: " + SDL_GetError());
        Handle = SDL_CreateWindow(title, 1280, 960, SDL_WindowFlags.SDL_WINDOW_RESIZABLE);
        // OpenGL first: the CRT shader needs it; any other renderer still runs everything else
        ren = SDL_CreateRenderer(Handle, "opengl");
        if (ren == null) ren = SDL_CreateRenderer(Handle, (byte*)null);
        if (Handle == null || ren == null) throw new Exception("SDL: " + SDL_GetError());
        crt = CrtShader.TryCreate(ren);
        SDL_SetRenderVSync(ren, 1);
        if (!OperatingSystem.IsWindows()) SetIcon(); // Windows: SDL takes the exe's icon (icon.ico, 256 px down to 16)
        SDL_SetRenderLogicalPresentation(ren, 640, 480, SDL_RendererLogicalPresentation.SDL_LOGICAL_PRESENTATION_LETTERBOX);
        tex = SDL_CreateTexture(ren, SDL_PixelFormat.SDL_PIXELFORMAT_XRGB8888, SDL_TextureAccess.SDL_TEXTUREACCESS_STREAMING, 640, 400);
        SDL_SetTextureScaleMode(tex, SDL_ScaleMode.SDL_SCALEMODE_PIXELART);
        smoothTex = SDL_CreateTexture(ren, SDL_PixelFormat.SDL_PIXELFORMAT_XRGB8888, SDL_TextureAccess.SDL_TEXTUREACCESS_STREAMING, 1920, 1200);
        SDL_SetTextureScaleMode(smoothTex, SDL_ScaleMode.SDL_SCALEMODE_LINEAR);
        wideTex = SDL_CreateTexture(ren, SDL_PixelFormat.SDL_PIXELFORMAT_XRGB8888, SDL_TextureAccess.SDL_TEXTUREACCESS_STREAMING, HudWide.W, 400);
        SDL_SetTextureScaleMode(wideTex, SDL_ScaleMode.SDL_SCALEMODE_PIXELART);
        smoothWideTex = SDL_CreateTexture(ren, SDL_PixelFormat.SDL_PIXELFORMAT_XRGB8888, SDL_TextureAccess.SDL_TEXTUREACCESS_STREAMING, HudWide.W * 3, 1200);
        SDL_SetTextureScaleMode(smoothWideTex, SDL_ScaleMode.SDL_SCALEMODE_LINEAR);
    }

    // 16:9 HD art (HdArt): replacement textures, and the game's own drawing over the picture as an overlay
    List<HdArt> hd = [];
    SDL_Texture*[] hdTex = [];
    SDL_Texture* ovTex;
    readonly int[] ovBuf = new int[640 * 400];

    public void SetHd(List<HdArt> list)
    {
        var tx = new List<IntPtr>(); hd = [];
        foreach (var a in list)
        {
            var s = SDL_LoadPNG(a.Png);
            if (s == null) continue;
            var t = SDL_CreateTextureFromSurface(ren, s);
            SDL_DestroySurface(s);
            if (t == null) continue;
            SDL_SetTextureScaleMode(t, SDL_ScaleMode.SDL_SCALEMODE_LINEAR);
            hd.Add(a); tx.Add((IntPtr)t);
        }
        hdTex = new SDL_Texture*[tx.Count]; for (int i = 0; i < tx.Count; i++) hdTex[i] = (SDL_Texture*)tx[i];
        if (ovTex == null)
        {
            ovTex = SDL_CreateTexture(ren, SDL_PixelFormat.SDL_PIXELFORMAT_ARGB8888, SDL_TextureAccess.SDL_TEXTUREACCESS_STREAMING, 640, 400);
            SDL_SetTextureScaleMode(ovTex, SDL_ScaleMode.SDL_SCALEMODE_PIXELART);
            SDL_SetTextureBlendMode(ovTex, SDL_BlendMode.SDL_BLENDMODE_BLEND);
        }
    }

    // draws the HD art when the frame shows one of its pictures; false otherwise
    bool PresentHd(int[] fb)
    {
        for (int i = 0; i < hd.Count; i++)
        {
            if (!hd[i].Match(fb, ovBuf, out var k)) continue;
            SDL_SetRenderDrawColor(ren, 0, 0, 0, 255);
            SDL_RenderClear(ren);
            SDL_SetTextureColorMod(hdTex[i], (byte)(k.r * 255), (byte)(k.g * 255), (byte)(k.b * 255));
            var all = new SDL_FRect { x = 0, y = 0, w = WideW, h = 480 };
            SDL_RenderTexture(ren, hdTex[i], null, &all);
            fixed (int* p = ovBuf) SDL_UpdateTexture(ovTex, null, (IntPtr)p, 640 * 4);
            var mid = new SDL_FRect { x = Off, y = 0, w = 640, h = 480 };
            SDL_RenderTexture(ren, ovTex, null, &mid);
            SDL_RenderPresent(ren);
            return true;
        }
        return false;
    }

    public void Present(int[] fb)
    {
        // 16:9 on the main game screen: the HUD extended by HudWide, shown as one picture; elsewhere black bars
        bool hud = wide && HudWide.Extend(fb, wideFb);
        if (wide && !hud && PresentHd(fb)) return;
        int[] src = hud ? wideFb : fb; int w = hud ? HudWide.W : 640;
        var t = hud ? wideTex : tex;
        if (Crt && crt != null)
        {
            SDL_SetRenderDrawColor(ren, 0, 0, 0, 255);
            SDL_RenderClear(ren);
            SDL_FlushRenderer(ren);
            SDL_FRect r; SDL_GetRenderLogicalPresentationRect(ren, &r);
            int ow, oh; SDL_GetRenderOutputSize(ren, &ow, &oh); // the whole framebuffer, not just the letterboxed picture
            float k = r.w / (wide ? WideW : 640), lx = wide && !hud ? Off : 0;
            int[] shot = crtShot != null && ++crtFrames % 300 == 0 ? new int[ow * oh] : null;
            crt.Draw(src, w, (int)MathF.Round(r.x + lx * k), (int)MathF.Round(r.y), (int)MathF.Round(w * k), (int)MathF.Round(r.h), ow, oh, shot);
            if (shot != null)
            {
                var up = new int[shot.Length]; // GL rows are bottom-up
                for (int y = 0; y < oh; y++) Array.Copy(shot, (oh - 1 - y) * ow, up, y * ow, ow);
                Program.Save(up, $"{crtShot}_{crtFrames / 300}.png", ow, oh);
            }
            SDL_RenderPresent(ren);
            return;
        }
        if (Smooth)
        {
            var dstBuf = hud ? (bigWide ??= new int[HudWide.W * 3 * 1200]) : big;
            Scale3x(src, dstBuf, w);
            t = hud ? smoothWideTex : smoothTex;
            fixed (int* p = dstBuf) SDL_UpdateTexture(t, null, (IntPtr)p, w * 3 * 4);
        }
        else fixed (int* p = src) SDL_UpdateTexture(t, null, (IntPtr)p, w * 4);
        SDL_SetRenderDrawColor(ren, 0, 0, 0, 255);
        SDL_RenderClear(ren);
        var dst = hud ? new SDL_FRect { x = 0, y = 0, w = WideW, h = 480 } : new SDL_FRect { x = wide ? Off : 0, y = 0, w = 640, h = 480 };
        SDL_RenderTexture(ren, t, null, &dst);
        SDL_RenderPresent(ren);
    }

    // Scale3x (AdvMAME3x): each pixel becomes 3x3, copying a neighbour's colour where two neighbours meet at a
    // corner, which turns staircase edges into diagonals. src is W x 400, dst 3W x 1200.
    public static void Scale3x(int[] src, int[] dst, int W = 640)
    {
        const int H = 400; int DW = W * 3;
        for (int y = 0; y < H; y++)
        {
            int up = (y > 0 ? y - 1 : y) * W, row = y * W, dn = (y < H - 1 ? y + 1 : y) * W;
            for (int x = 0; x < W; x++)
            {
                int l = x > 0 ? x - 1 : x, r = x < W - 1 ? x + 1 : x;
                int A = src[up + l], B = src[up + x], C = src[up + r], D = src[row + l], E = src[row + x], F = src[row + r];
                int G = src[dn + l], H_ = src[dn + x], I = src[dn + r];
                int o = y * 3 * DW + x * 3;
                if (B != H_ && D != F)
                {
                    dst[o] = D == B ? D : E;
                    dst[o + 1] = (D == B && E != C) || (B == F && E != A) ? B : E;
                    dst[o + 2] = B == F ? F : E;
                    dst[o + DW] = (D == B && E != G) || (D == H_ && E != A) ? D : E;
                    dst[o + DW + 1] = E;
                    dst[o + DW + 2] = (B == F && E != I) || (H_ == F && E != C) ? F : E;
                    dst[o + 2 * DW] = D == H_ ? D : E;
                    dst[o + 2 * DW + 1] = (D == H_ && E != I) || (H_ == F && E != G) ? H_ : E;
                    dst[o + 2 * DW + 2] = H_ == F ? F : E;
                }
                else
                    for (int k = 0; k < 3; k++) { dst[o + k] = E; dst[o + DW + k] = E; dst[o + 2 * DW + k] = E; }
            }
        }
    }

    // Converts a mouse event to 640x400 screen coordinates.
    public (int x, int y) Mouse(SDL_Event* e)
    {
        SDL_ConvertEventToRenderCoordinates(ren, e);
        float x = e->type == (uint)SDL_EventType.SDL_EVENT_MOUSE_MOTION ? e->motion.x : e->button.x;
        float y = e->type == (uint)SDL_EventType.SDL_EVENT_MOUSE_MOTION ? e->motion.y : e->button.y;
        return (Math.Clamp((int)x - (wide ? Off : 0), 0, 639), Math.Clamp((int)(y * 400 / 480), 0, 399));
    }

    void SetIcon()
    {
        using var s = typeof(Window).Assembly.GetManifestResourceStream("icon.bmp");
        if (s == null) return;
        var b = new byte[s.Length]; s.ReadExactly(b);
        fixed (byte* p = b)
        {
            var surf = SDL_LoadBMP_IO(SDL_IOFromConstMem((IntPtr)p, (nuint)b.Length), true);
            if (surf == null) return;
            SDL_SetWindowIcon(Handle, surf);
            SDL_DestroySurface(surf);
        }
    }

    // Fullscreen kind for SetFullscreen(true) and Alt+Enter: exclusive takes over the monitor in its desktop mode (may
    // present a little faster; screen recorders that capture the desktop see black), borderless stays a desktop window.
    public bool Exclusive;
    bool borderless; // the Windows borderless window is in place (not SDL fullscreen)

    public void SetFullscreen(bool on)
    {
        if (borderless) { SDL_SetWindowBordered(Handle, true); borderless = false; }
        if (on && Exclusive)
        {
            SDL_SetWindowFullscreenMode(Handle, SDL_GetDesktopDisplayMode(SDL_GetDisplayForWindow(Handle)));
            SDL_SetWindowFullscreen(Handle, true);
        }
        else if (on && OperatingSystem.IsWindows())
        {
            // Windows switches an OpenGL window that exactly covers the monitor to exclusive presentation, past the desktop
            // compositor, so borderless would be exclusive after all. One pixel taller looks the same but stays composited.
            SDL_SetWindowFullscreen(Handle, false);
            SDL_Rect r;
            SDL_GetDisplayBounds(SDL_GetDisplayForWindow(Handle), &r);
            SDL_SetWindowBordered(Handle, false); borderless = true;
            SDL_SetWindowPosition(Handle, r.x, r.y);
            SDL_SetWindowSize(Handle, r.w, r.h + 1);
        }
        else if (on) { SDL_SetWindowFullscreenMode(Handle, null); SDL_SetWindowFullscreen(Handle, true); }
        else
        {
            SDL_SetWindowFullscreen(Handle, false);
            if (fullscreen)
            {
                SDL_SetWindowSize(Handle, 1280, wide ? 720 : 960);
                SDL_SetWindowPosition(Handle, (int)SDL_WINDOWPOS_CENTERED, (int)SDL_WINDOWPOS_CENTERED);
            }
        }
        fullscreen = on;
    }
    public void ToggleFullscreen() => SetFullscreen(!fullscreen);
    public void SetTitle(string t) => SDL_SetWindowTitle(Handle, t);

    public static bool IsAltEnter(SDL_Event* e) =>
        e->key.scancode == SDL_Scancode.SDL_SCANCODE_RETURN && (e->key.mod & SDL_Keymod.SDL_KMOD_ALT) != 0;

    public static void Message(string text, Window owner = null) =>
        SDL_ShowSimpleMessageBox(SDL_MessageBoxFlags.SDL_MESSAGEBOX_WARNING, "Giten Megami Tensei", text, owner == null ? null : owner.Handle);

    // Native open- or save-file dialog (on Linux through the desktop portal or zenity). The answer arrives via Picked:
    // a path, "" when cancelled, or null when no dialog could be shown. suggest: the save dialog's proposed file.
    public static volatile string Picked;
    public static volatile bool PickDone;
    public void PickFile(string name, string pattern, string suggest = null)
    {
        PickDone = false; Picked = null;
        var n = Marshal.StringToCoTaskMemUTF8(name); var p = Marshal.StringToCoTaskMemUTF8(pattern);
        var s = suggest == null ? IntPtr.Zero : Marshal.StringToCoTaskMemUTF8(suggest);
        var f = new SDL_DialogFileFilter { name = (byte*)n, pattern = (byte*)p }; // SDL copies the filters before returning
        if (suggest == null) SDL_ShowOpenFileDialog(&OnPicked, IntPtr.Zero, Handle, &f, 1, (byte*)null, false);
        else SDL_ShowSaveFileDialog(&OnPicked, IntPtr.Zero, Handle, &f, 1, (byte*)s);
        Marshal.FreeCoTaskMem(n); Marshal.FreeCoTaskMem(p); if (s != IntPtr.Zero) Marshal.FreeCoTaskMem(s);
    }
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnPicked(IntPtr user, byte** files, int filter)
    {
        Picked = files == null ? null : files[0] == null ? "" : Marshal.PtrToStringUTF8((IntPtr)files[0]);
        PickDone = true;
    }

    public void Dispose() { SDL_DestroyTexture(smoothTex); SDL_DestroyTexture(tex); SDL_DestroyRenderer(ren); SDL_DestroyWindow(Handle); SDL_Quit(); }

    // Runs the game until the window is closed.
    public void Run(Machine m)
    {
        int[] pending = null;
        m.Frame += f => Volatile.Write(ref pending, f);
        var emu = new Thread(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!m.Stop)
            {
                long target = (long)(sw.Elapsed.TotalSeconds * Machine.Ips);
                if (m.Cpu.Ticks < target - Machine.Ips / 5) m.Cpu.Ticks = target - Machine.Ips / 5; // don't spiral if host is slow
                if (m.Cpu.Ticks < target) m.Run(Math.Min(target - m.Cpu.Ticks, Machine.Ips / 100));
                else Thread.Sleep(2);
            }
        }) { IsBackground = true };
        emu.Start();
        SDL_HideCursor(); // the game draws its own pointer; SDL only hides it while over this window
        bool titled = false;
        SDL_Event e;
        while (!m.Stop)
        {
            while (SDL_PollEvent(&e))
            {
                switch ((SDL_EventType)e.type)
                {
                    case SDL_EventType.SDL_EVENT_QUIT: m.Stop = true; break;
                    case SDL_EventType.SDL_EVENT_KEY_DOWN:
                        if (IsAltEnter(&e)) { if (!e.key.repeat) ToggleFullscreen(); break; }
                        { int s = Mapped(e.key.scancode); if (s >= 0) m.KeyQueue.Enqueue(s); }
                        break;
                    case SDL_EventType.SDL_EVENT_KEY_UP:
                        { int s = Mapped(e.key.scancode); if (s >= 0) m.KeyQueue.Enqueue(s | 0x80); }
                        break;
                    case SDL_EventType.SDL_EVENT_MOUSE_MOTION:
                        (m.Bios.MouseX, m.Bios.MouseY) = Mouse(&e); break;
                    case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_DOWN:
                    case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_UP:
                        int bit = e.button.button == 1 ? 1 : e.button.button == 3 ? 2 : 0;
                        if (e.button.down) m.Bios.MouseButtons |= bit; else m.Bios.MouseButtons &= ~bit;
                        break;
                }
            }
            var f = Interlocked.Exchange(ref pending, null);
            if (f != null) Present(f); else Thread.Sleep(2);
            if (m.Fatal != null && !titled) { titled = true; SetTitle($"Giten Megami Tensei [{m.Fatal}]"); }
        }
        emu.Join(500);
    }

    int Mapped(SDL_Scancode k) => KeyMap.TryGetValue(k, out int s) ? s : Scan(k);

    static int Scan(SDL_Scancode k)
    {
        if (k >= SDL_Scancode.SDL_SCANCODE_1 && k <= SDL_Scancode.SDL_SCANCODE_9) return k - SDL_Scancode.SDL_SCANCODE_1 + 1;
        if (k >= SDL_Scancode.SDL_SCANCODE_F1 && k <= SDL_Scancode.SDL_SCANCODE_F10) return 0x62 + (k - SDL_Scancode.SDL_SCANCODE_F1);
        if (k >= SDL_Scancode.SDL_SCANCODE_A && k <= SDL_Scancode.SDL_SCANCODE_Z)
        {
            const string row1 = "QWERTYUIOP", row2 = "ASDFGHJKL", row3 = "ZXCVBNM";
            char ch = (char)('A' + (k - SDL_Scancode.SDL_SCANCODE_A));
            int i = row1.IndexOf(ch); if (i >= 0) return 0x10 + i;
            i = row2.IndexOf(ch); if (i >= 0) return 0x1D + i;
            return 0x29 + row3.IndexOf(ch);
        }
        return k switch
        {
            SDL_Scancode.SDL_SCANCODE_ESCAPE => 0x00, SDL_Scancode.SDL_SCANCODE_0 => 0x0A, SDL_Scancode.SDL_SCANCODE_MINUS => 0x0B,
            SDL_Scancode.SDL_SCANCODE_EQUALS => 0x0C, SDL_Scancode.SDL_SCANCODE_BACKSLASH => 0x0D, SDL_Scancode.SDL_SCANCODE_BACKSPACE => 0x0E,
            SDL_Scancode.SDL_SCANCODE_TAB => 0x0F, SDL_Scancode.SDL_SCANCODE_GRAVE => 0x1A, SDL_Scancode.SDL_SCANCODE_LEFTBRACKET => 0x1B,
            SDL_Scancode.SDL_SCANCODE_RETURN => 0x1C, SDL_Scancode.SDL_SCANCODE_KP_ENTER => 0x1C, SDL_Scancode.SDL_SCANCODE_SEMICOLON => 0x26,
            SDL_Scancode.SDL_SCANCODE_APOSTROPHE => 0x27, SDL_Scancode.SDL_SCANCODE_RIGHTBRACKET => 0x28, SDL_Scancode.SDL_SCANCODE_COMMA => 0x30,
            SDL_Scancode.SDL_SCANCODE_PERIOD => 0x31, SDL_Scancode.SDL_SCANCODE_SLASH => 0x32, SDL_Scancode.SDL_SCANCODE_SPACE => 0x34,
            SDL_Scancode.SDL_SCANCODE_PAGEDOWN => 0x36, SDL_Scancode.SDL_SCANCODE_PAGEUP => 0x37, SDL_Scancode.SDL_SCANCODE_INSERT => 0x38,
            SDL_Scancode.SDL_SCANCODE_DELETE => 0x39, SDL_Scancode.SDL_SCANCODE_UP => 0x3A, SDL_Scancode.SDL_SCANCODE_LEFT => 0x3B,
            SDL_Scancode.SDL_SCANCODE_RIGHT => 0x3C, SDL_Scancode.SDL_SCANCODE_DOWN => 0x3D, SDL_Scancode.SDL_SCANCODE_HOME => 0x3E,
            SDL_Scancode.SDL_SCANCODE_END => 0x3F, SDL_Scancode.SDL_SCANCODE_KP_MINUS => 0x40, SDL_Scancode.SDL_SCANCODE_KP_DIVIDE => 0x41,
            SDL_Scancode.SDL_SCANCODE_KP_7 => 0x42, SDL_Scancode.SDL_SCANCODE_KP_8 => 0x43, SDL_Scancode.SDL_SCANCODE_KP_9 => 0x44,
            SDL_Scancode.SDL_SCANCODE_KP_MULTIPLY => 0x45, SDL_Scancode.SDL_SCANCODE_KP_4 => 0x46, SDL_Scancode.SDL_SCANCODE_KP_5 => 0x47,
            SDL_Scancode.SDL_SCANCODE_KP_6 => 0x48, SDL_Scancode.SDL_SCANCODE_KP_PLUS => 0x49, SDL_Scancode.SDL_SCANCODE_KP_1 => 0x4A,
            SDL_Scancode.SDL_SCANCODE_KP_2 => 0x4B, SDL_Scancode.SDL_SCANCODE_KP_3 => 0x4C, SDL_Scancode.SDL_SCANCODE_KP_0 => 0x4E,
            SDL_Scancode.SDL_SCANCODE_KP_PERIOD => 0x50, SDL_Scancode.SDL_SCANCODE_PAUSE => 0x60,
            SDL_Scancode.SDL_SCANCODE_LSHIFT or SDL_Scancode.SDL_SCANCODE_RSHIFT => 0x70, SDL_Scancode.SDL_SCANCODE_CAPSLOCK => 0x71,
            SDL_Scancode.SDL_SCANCODE_LALT or SDL_Scancode.SDL_SCANCODE_RALT => 0x73,
            SDL_Scancode.SDL_SCANCODE_LCTRL or SDL_Scancode.SDL_SCANCODE_RCTRL => 0x74, _ => -1
        };
    }
}
