using System.Collections.Concurrent;

namespace Pc98;

// PC-9801 hardware: memory map, VRAM + GRCG, palette, GDCs, 8259 PICs, 8253 PIT, keyboard 8251, CG window.
public sealed class Machine
{
    public static int Ips = 20_000_000;          // emulated instructions per second (launcher's CPU speed); set before creating a Machine
    const double PitHz = 2457600, FrameHz = 56.42;
    public readonly byte[] Mem = new byte[0x100000];
    public readonly byte[][] Vram = { new byte[0x20000], new byte[0x20000] }; // page -> planes B,R,G,I at 0x8000 each
    public readonly Cpu Cpu;
    public Bios Bios; public Dos Dos; public Opn Opn; public Mpu Mpu; public Xms Xms;
    public readonly Font Font = new();
    public volatile bool Stop;
    public readonly bool TraceOn = Environment.GetEnvironmentVariable("PC98_TRACE") != null;
    public string Fatal;
    readonly StreamWriter log;
    readonly HashSet<string> logged = new();

    public Machine(string logPath) { Cpu = new Cpu(this); if (Environment.GetEnvironmentVariable("PC98_TRACE") != null) Cpu.History = new int[0x100000]; log = new StreamWriter(logPath) { AutoFlush = true }; }
    public void Log(string s) { lock (logged) if (logged.Count < 5000 && logged.Add(s)) log.WriteLine(s); }
    public void Trace(string s) { lock (logged) log.WriteLine(s); }

    // ---------------- memory ----------------
    public int AccessPage, DisplayPage;
    public int GrcgMode; readonly int[] tile = new int[4]; int tileIdx;
    public int Rd16(int a) => Rd8(a) | (Rd8(a + 1) << 8);
    public void Wr16(int a, int v) { Wr8(a, v); Wr8(a + 1, v >> 8); }
    readonly int watchLo = Environment.GetEnvironmentVariable("PC98_WATCH") is string ws ? Convert.ToInt32(ws.Split('-')[0], 16) : -1;
    readonly int watchHi = Environment.GetEnvironmentVariable("PC98_WATCH") is string ws2 ? Convert.ToInt32(ws2.Split('-')[1], 16) : -1;
    int watchCount;
    public int Rd8(int a)
    {
        a &= 0xFFFFF;
        if (a >= watchLo && a <= watchHi && Cpu.S[1] != 0xF800 && watchCount++ < 300) Trace($"RD {a:X5}={Mem[a]:X2} at {Cpu.S[1]:X4}:{Cpu.StartIP:X4}");
        if (a < 0xA4000) return Mem[a];
        if (a < 0xA5000) return CgWindowRead(a);
        if (a >= 0xA8000 && a < 0xC0000) return VramRd((a - 0xA8000) >> 15, a & 0x7FFF);
        if (a >= 0xE0000 && a < 0xE8000) return VramRd(3, a & 0x7FFF);
        return Mem[a];
    }
    public void Wr8(int a, int v)
    {
        a &= 0xFFFFF;
        if (a >= watchLo && a <= watchHi && watchCount++ < 300) Trace($"WR {a:X5}={v & 0xFF:X2} at {Cpu.S[1]:X4}:{Cpu.StartIP:X4}");
        if (a < 0xA4000) { Mem[a] = (byte)v; return; }
        if (a >= 0xA8000 && a < 0xC0000) { VramWr((a - 0xA8000) >> 15, a & 0x7FFF, v); return; }
        if (a >= 0xE0000 && a < 0xE8000) { VramWr(3, a & 0x7FFF, v); return; }
        if (a < 0xE8000) Mem[a] = (byte)v; // ROM area above stays read-only
    }
    int VramRd(int plane, int off)
    {
        var p = Vram[AccessPage];
        if ((GrcgMode & 0xC0) == 0x80) // TCR: compare all enabled planes with tile
        {
            int r = 0xFF;
            for (int i = 0; i < 4; i++) if ((GrcgMode & (1 << i)) == 0) r &= ~(p[i * 0x8000 + off] ^ tile[i]);
            return r & 0xFF;
        }
        return p[plane * 0x8000 + off];
    }
    void VramWr(int plane, int off, int v)
    {
        var p = Vram[AccessPage];
        if ((GrcgMode & 0x80) == 0) { p[plane * 0x8000 + off] = (byte)v; return; }
        for (int i = 0; i < 4; i++)
        {
            if ((GrcgMode & (1 << i)) != 0) continue;
            int o = i * 0x8000 + off;
            p[o] = (GrcgMode & 0x40) != 0 ? (byte)((p[o] & ~v) | (tile[i] & v)) : (byte)tile[i];
        }
    }

    // ---------------- CG (kanji font) window ----------------
    int cgCode, cgLine;
    int CgWindowRead(int a)
    {
        int o = a & 0xFFF; // A4000: 16 lines x (L,R) interleaved per 2 bytes... we expose left at even, right at odd
        return CgByte(((o >> 1) & 0xF), (o & 1) != 0);
    }
    int CgByte(int line, bool right)
    {
        int hi = cgCode & 0xFF, lo = cgCode >> 8; // hi: JIS row-0x20 (port A3), lo: JIS cell (port A1)
        if (hi == 0)
        {
            var g = Font.Ank(lo); return g[line];
        }
        var k = Font.Kanji(hi + 0x20, lo);
        return k[line * 2 + (right ? 1 : 0)];
    }

    // ---------------- palette ----------------
    public bool Analog;
    public readonly int[] Pal = new int[16];
    readonly int[] digital = { 0x37, 0x15, 0x26, 0x04 };
    int palIdx;
    public int Mode2;
    void InitPalette()
    {
        for (int i = 0; i < 16; i++)
        {
            int l = i == 8 ? 7 : i < 8 ? 7 : 15;
            Pal[i] = ((i & 2) != 0 || i == 8 ? Ex(l) << 16 : 0) | ((i & 4) != 0 || i == 8 ? Ex(l) << 8 : 0) | ((i & 1) != 0 || i == 8 ? Ex(l) : 0);
        }
    }
    static int Ex(int v) => v * 0x11;
    public int[] CurrentPalette()
    {
        if (Analog) return Pal;
        var p = new int[16];
        for (int i = 0; i < 8; i++)
        {
            int reg = digital[(i & 3) switch { 3 => 0, 1 => 1, 2 => 2, _ => 3 }];
            int c = (i & 4) != 0 ? reg & 7 : (reg >> 4) & 7;
            p[i] = p[i + 8] = ((c & 2) != 0 ? 0xFF0000 : 0) | ((c & 4) != 0 ? 0xFF00 : 0) | ((c & 1) != 0 ? 0xFF : 0);
        }
        return p;
    }

    // ---------------- GDC ----------------
    public sealed class Gdc
    {
        public bool On; public int Cmd = -1, ParamIdx; public readonly byte[] Pram = new byte[16];
        public int Sad(int area) => Pram[area * 4] | (Pram[area * 4 + 1] << 8) | ((Pram[area * 4 + 2] & 3) << 16);
        public int Len(int area) => (Pram[area * 4 + 2] >> 4) | ((Pram[area * 4 + 3] & 0x3F) << 4);
        public void Command(int c)
        {
            Cmd = c; ParamIdx = 0;
            if (c == 0x0D || c == 0x6B) On = true;
            else if (c == 0x0C || c == 0x05 || c == 0x00 || c == 0x01 || c == 0x09) On = false;
        }
        public void Param(int v)
        {
            if (Cmd >= 0x70 && Cmd <= 0x7F) { int i = (Cmd & 0xF) + ParamIdx++; if (i < 16) Pram[i] = (byte)v; }
        }
    }
    public readonly Gdc Text = new() { On = true }, Graph = new();
    public bool Lines200;
    bool vsyncArmed;

    // ---------------- PIC ----------------
    sealed class Pic
    {
        public int Irr, Imr, Isr, Base, icw; bool readIsr;
        public void Out(int port, int v)
        {
            if ((port & 2) == 0)
            {
                if ((v & 0x10) != 0) { icw = (v & 1) != 0 ? 3 : 2; Imr = 0; Isr = 0; return; } // ICW1 (ICW4 expected if bit0)
                if ((v & 0x18) == 0x08) { readIsr = (v & 3) == 3; return; } // OCW3
                int cmd = v & 0xE0;
                if (cmd == 0x20) { for (int i = 0; i < 8; i++) if ((Isr & (1 << i)) != 0) { Isr &= ~(1 << i); break; } }
                else if (cmd == 0x60) Isr &= ~(1 << (v & 7));
                return;
            }
            if (icw > 0)
            {
                if (icw == 3 || icw == 2) { Base = v & 0xF8; icw = icw == 3 ? 5 : 4; } // next: ICW3 then maybe ICW4
                else if (icw == 5) icw = 6; else if (icw == 6 || icw == 4) icw = 0;
                return;
            }
            Imr = v;
        }
        public int In(int port) => (port & 2) != 0 ? Imr : readIsr ? Isr : Irr;
        public int Pending() // returns irq or -1
        {
            int req = Irr & ~Imr;
            for (int i = 0; i < 8; i++)
            {
                if ((Isr & (1 << i)) != 0) return -1;
                if ((req & (1 << i)) != 0) return i;
            }
            return -1;
        }
    }
    // BIOS leaves unused IRQs masked; drivers such as NMUSE toggle their bit with XOR assuming that.
    readonly Pic master = new() { Base = 0x08, Imr = 0x7C }, slave = new() { Base = 0x10, Imr = 0xFF };
    public void Irq(int n) { if (n < 8) master.Irr |= 1 << n; else slave.Irr |= 1 << (n - 8); }
    public void IrqOff(int n) { if (n < 8) master.Irr &= ~(1 << n); else slave.Irr &= ~(1 << (n - 8)); }
    int PendingVector()
    {
        int s = slave.Pending();
        if (s >= 0) master.Irr |= 0x80; else master.Irr &= ~0x80;
        int mi = master.Pending();
        if (mi < 0) return -1;
        master.Isr |= 1 << mi; master.Irr &= ~(1 << mi);
        if (mi == 7 && s >= 0) { slave.Isr |= 1 << s; slave.Irr &= ~(1 << s); return slave.Base + s; }
        return master.Base + mi;
    }
    public void Eoi(int irq) { if (irq >= 8) { slave.Isr &= ~(1 << (irq - 8)); master.Isr &= ~0x80; } else master.Isr &= ~(1 << irq); }

    // ---------------- PIT ----------------
    sealed class PitCh { public int Mode, Rw = 3, Reload = 0x10000, Count = 0x10000, Latch = -1; public bool Hi, LatchHi, Armed; public double Frac; }
    readonly PitCh[] pit = { new(), new(), new() };
    void PitOut(int ch, int v)
    {
        var c = pit[ch];
        if (c.Rw == 1) c.Reload = v; else if (c.Rw == 2) c.Reload = v << 8;
        else if (!c.Hi) { c.Reload = (c.Reload & 0xFF00) | v; c.Hi = true; return; }
        else { c.Reload = (c.Reload & 0xFF) | (v << 8); c.Hi = false; }
        if (c.Reload == 0) c.Reload = 0x10000;
        c.Count = c.Reload; c.Armed = true;
    }
    public void PitOneShot(int count) { var c = pit[0]; c.Mode = 0; c.Reload = c.Count = count; c.Armed = true; }
    int PitIn(int ch)
    {
        var c = pit[ch]; int v = c.Latch >= 0 ? c.Latch : c.Count & 0xFFFF;
        if (c.Rw == 1) { c.Latch = -1; return v & 0xFF; }
        if (c.Rw == 2) { c.Latch = -1; return v >> 8; }
        if (!c.LatchHi) { c.LatchHi = true; return v & 0xFF; }
        c.LatchHi = false; c.Latch = -1; return v >> 8;
    }
    void PitCtrl(int v)
    {
        int ch = v >> 6; if (ch == 3) return;
        var c = pit[ch];
        if ((v & 0x30) == 0) { c.Latch = c.Count & 0xFFFF; c.LatchHi = false; return; }
        c.Rw = (v >> 4) & 3; c.Mode = (v >> 1) & 7; c.Hi = false; c.Armed = false;
    }
    void PitAdvance(double ticks)
    {
        var c = pit[0];
        c.Frac += ticks; int t = (int)c.Frac; c.Frac -= t;
        if (t == 0) return;
        c.Count -= t;
        while (c.Count <= 0)
        {
            if (c.Armed) Irq(0);
            if (c.Mode == 2 || c.Mode == 3) c.Count += c.Reload;
            else { c.Armed = false; c.Count += 0x10000; }
        }
    }

    // ---------------- keyboard ----------------
    public readonly ConcurrentQueue<int> KeyQueue = new();
    int kbData; bool kbReady; long kbNext;

    // ---------------- I/O ----------------
    public int In16(int p) => In8(p) | (In8(p + 1) << 8);
    public void Out16(int p, int v) { Out8(p, v & 0xFF); Out8(p + 1, v >> 8); }
    public readonly Dictionary<string, int> PortStats = new();
    public int In8(int port)
    {
        port &= 0xFFFF;
        if (TraceOn) { string k = $"IN {port:X4} at {Cpu.S[1]:X4}:{Cpu.StartIP:X4}"; PortStats[k] = PortStats.GetValueOrDefault(k) + 1; }
        switch (port)
        {
            case 0x00: case 0x02: return master.In(port);
            case 0x08: case 0x0A: return slave.In(port);
            case 0x41: kbReady = false; return kbData;
            case 0x43: return 0x85 | (kbReady ? 2 : 0);
            case 0x60: case 0xA0: return 0x04 | (InVsync ? 0x20 : 0) | ((Cpu.Ticks & 8) != 0 ? 0x40 : 0);
            case 0x62: case 0xA2: return 0;
            case 0x71: case 0x3FD9: return PitIn(0);
            case 0x73: case 0x3FDB: return PitIn(1);
            case 0x75: case 0x3FDD: return PitIn(2);
            case 0x31: return 0xF3; // DIP SW: defaults
            case 0x33: return 0x08;
            case 0x35: return 0x00;
            case 0xA9: return CgByte(cgLine & 0xF, (cgLine & 0x20) == 0);
            case 0xA8: return palIdx;
            case 0xAA: return Analog ? (Pal[palIdx] >> 12) & 0xF : digital[1];
            case 0xAC: return Analog ? (Pal[palIdx] >> 20) & 0xF : digital[2];
            case 0xAE: return Analog ? (Pal[palIdx] >> 4) & 0xF : digital[3];
            case 0x188: case 0x18A: case 0x18C: case 0x18E: return Opn.In(port);
            case 0xA460: return 0x40; // sound board ID: PC-9801-86 at 0x188
            case 0xE0D0: case 0xE0D2: return Mpu.In(port);
        }
        Log($"IN {port:X4} at {Cpu.S[1]:X4}:{Cpu.StartIP:X4}");
        return 0xFF;
    }
    public void Out8(int port, int v)
    {
        port &= 0xFFFF; v &= 0xFF;
        if (TraceOn && port is 0x00 or 0x02 or 0x08 or 0x0A or 0x64 or 0x71 or 0x77) Trace($"OUT {port:X2},{v:X2} at {Cpu.S[1]:X4}:{Cpu.StartIP:X4} IF={(Cpu.Flags >> 9) & 1}");
        switch (port)
        {
            case 0x00: case 0x02: master.Out(port, v); return;
            case 0x08: case 0x0A: slave.Out(port, v); return;
            case 0x41: case 0x43: return;
            case 0x60: Text.Param(v); return;
            case 0x62: Text.Command(v); return;
            case 0xA0: Graph.Param(v); return;
            case 0xA2: Graph.Command(v); return;
            case 0x64: vsyncArmed = true; return;
            case 0x68: return;
            case 0x6A: Mode2 = v; if ((v & 0xFE) == 0) Analog = (v & 1) != 0; else if ((v & 0xFE) == 0x04 && (v & 1) != 0) Log("EGC enabled"); return;
            case 0x6C: case 0x6E: case 0x5F: case 0x37: case 0x35: case 0x70: case 0x72: case 0x74: case 0x76: case 0x78: case 0x7A: return;
            case 0x71: case 0x3FD9: PitOut(0, v); return;
            case 0x73: case 0x3FDB: PitOut(1, v); return;
            case 0x75: case 0x3FDD: PitOut(2, v); return;
            case 0x77: case 0x3FDF: PitCtrl(v); return;
            case 0x7C: GrcgMode = v; tileIdx = 0; return;
            case 0x7E: tile[tileIdx] = v; tileIdx = (tileIdx + 1) & 3; return;
            case 0xA1: cgCode = (cgCode & 0xFF) | (v << 8); return;
            case 0xA3: cgCode = (cgCode & 0xFF00) | v; return;
            case 0xA5: cgLine = v; return;
            case 0xA4: DisplayPage = v & 1; return;
            case 0xA6: AccessPage = v & 1; return;
            case 0xA8: if (Analog) palIdx = v & 0xF; else digital[0] = v; return;
            case 0xAA: if (Analog) Pal[palIdx] = (Pal[palIdx] & 0xFF00FF) | (Ex(v & 0xF) << 8); else digital[1] = v; return;
            case 0xAC: if (Analog) Pal[palIdx] = (Pal[palIdx] & 0x00FFFF) | (Ex(v & 0xF) << 16); else digital[2] = v; return;
            case 0xAE: if (Analog) Pal[palIdx] = (Pal[palIdx] & 0xFFFF00) | Ex(v & 0xF); else digital[3] = v; return;
            case 0x188: case 0x18A: case 0x18C: case 0x18E: Opn.Out(port, v); return;
            case 0xA460: return;
            case 0xE0D0: case 0xE0D2: Mpu.Out(port, v); return;
        }
        Log($"OUT {port:X4},{v:X2} at {Cpu.S[1]:X4}:{Cpu.StartIP:X4}");
    }

    // ---------------- timing / run loop ----------------
    long lastDev;
    double frameTicks = Ips / FrameHz;
    double framePos;
    public bool InVsync => framePos > frameTicks * 0.91;
    public event Action<int[]> Frame;

    public void Init()
    {
        InitPalette();
        Opn = new Opn(this); Mpu = new Mpu(this); Xms = new Xms(this);
        Bios = new Bios(this); Dos = new Dos(this);
        Bios.Init();
    }

    void Devices()
    {
        long now = Cpu.Ticks; long dt = now - lastDev; lastDev = now;
        if (dt <= 0) return;
        PitAdvance(dt * (PitHz / Ips));
        Opn.Advance(dt);
        Mpu.Advance(dt);
        bool was = InVsync;
        framePos += dt;
        if (framePos >= frameTicks) framePos -= frameTicks;
        if (!was && InVsync)
        {
            if (vsyncArmed) { vsyncArmed = false; Irq(2); }
            Frame?.Invoke(VideoOut.Render(this));
        }
        if (!kbReady && now >= kbNext && KeyQueue.TryDequeue(out int k))
        {
            kbData = k; kbReady = true; Irq(1); kbNext = now + Ips / 500;
        }
    }

    bool returned; long nextMouse;
    public void Trap(Cpu c, int id)
    {
        if (id == 0xFFFF) { returned = true; return; }
        if (id == 0x100) { Xms.Call(); return; } // far-called entry: no interrupt frame
        if (id == 0x101) { Bios.MouseCallbackEnter(); return; }
        if (id == 0x102) { Bios.MouseCallbackLeave(); return; }
        ushort cs = c.S[Cpu.CS], ip = c.IP;
        if (TraceOn) { string k = $"TRAP {id:X2} AH={c.AH:X2}"; PortStats[k] = PortStats.GetValueOrDefault(k) + 1; }
        Bios.Handle(id);
        // Service calls return results in flags: copy them into the frame the stub's IRET pops.
        // Hardware IRQ vectors (08h-17h) must give back the interrupted code's flags untouched.
        if (c.S[Cpu.CS] == cs && c.IP == ip && (id < 0x08 || id > 0x17))
        {
            int f = c.Rd16(Cpu.SS, c.SP + 4);
            c.Wr16(Cpu.SS, c.SP + 4, (f & ~0x8D5) | (c.Flags & 0x8D5));
        }
    }

    // Run until predicate is true or instruction budget is used.
    public void Run(long budget, Func<bool> done = null)
    {
        long end = Cpu.Ticks + budget;
        while (Cpu.Ticks < end && !Stop)
        {
            if (Cpu.Halted) Cpu.Ticks += 16; else Cpu.Step();
            if (breakAt != 0 && ((Cpu.S[1] << 16) | Cpu.IP) == breakAt && Cpu.Ticks > breakAfter && breakHits++ < 20) OnBreak();
            if (Cpu.Ticks - lastDev >= 64) Devices();
            if (Cpu.CanInterrupt)
            {
                if (Cpu.Ticks >= nextMouse)
                {
                    nextMouse = Cpu.Ticks + Ips / 200; // poll like a 200Hz mouse interrupt
                    if (Bios.MouseEventPending(out int cond))
                    {
                        Bios.BeginMouseEvent(cond);
                        Cpu.Push(Cpu.PushFlags); Cpu.Push(Cpu.S[1]); Cpu.Push(Cpu.IP); Cpu.Flags &= ~(Cpu.IF | Cpu.TF);
                        Cpu.S[1] = Bios.StubSeg; Cpu.IP = Bios.MouseStub; Cpu.Halted = false;
                        continue;
                    }
                }
                int v = PendingVector();
                if (v >= 0) { if (TraceOn && v != 8) Trace($"IRQ vec {v:X2} at {Cpu.S[1]:X4}:{Cpu.IP:X4}"); Cpu.Interrupt(v); }
            }
            if (done != null && done()) return;
        }
    }

    readonly int breakAt = Environment.GetEnvironmentVariable("PC98_BREAK") is string bs ? Convert.ToInt32(bs.Replace(":", ""), 16) : 0;
    int breakHits; readonly long breakAfter = (long)(double.Parse(Environment.GetEnvironmentVariable("PC98_BREAKAFTER") ?? "0") * Ips);
    void OnBreak()
    {
        var c = Cpu;
        Trace($"BREAK {c.S[1]:X4}:{c.IP:X4} AX={c.AX:X4} BX={c.BX:X4} CX={c.CX:X4} DX={c.DX:X4} SI={c.SI:X4} DI={c.DI:X4} BP={c.BP:X4} SP={c.SP:X4} DS={c.S[3]:X4} ES={c.S[0]:X4} SS={c.S[2]:X4}");
        var sb = new System.Text.StringBuilder("frame:");
        for (int i = -0x20; i < 0x10; i += 2) sb.Append($" [{i:X}]={c.Rd16(Cpu.SS, c.BP + i):X4}");
        Trace(sb.ToString());
        // walk BP chain (far frames: [bp+2]=ip [bp+4]=cs)
        sb.Clear(); sb.Append("callers:");
        for (int bp = c.BP, i = 0; i < 12 && bp != 0; i++, bp = c.Rd16(Cpu.SS, bp)) sb.Append($" {c.Rd16(Cpu.SS, bp + 4):X4}:{c.Rd16(Cpu.SS, bp + 2):X4}");
        Trace(sb.ToString());
        if (c.History != null) Trace("history: " + c.DumpHistory(3000));
        if (Environment.GetEnvironmentVariable("PC98_DUMPSEG") is string ds)
        {
            int seg = Convert.ToInt32(ds, 16);
            File.WriteAllBytes(Environment.GetEnvironmentVariable("PC98_DUMPFILE"), Mem.AsSpan(seg << 4, Math.Min(0x10000, 0x100000 - (seg << 4))).ToArray());
        }
    }

    public void CallFar(int seg, int off)
    {
        ushort cs = Cpu.S[Cpu.CS], ip = Cpu.IP;
        Cpu.Push(Bios.StubSeg); Cpu.Push(Bios.RetStub);
        Cpu.S[Cpu.CS] = (ushort)seg; Cpu.IP = (ushort)off; returned = false;
        Run(long.MaxValue / 2, () => returned || Fatal != null);
        Cpu.S[Cpu.CS] = cs; Cpu.IP = ip;
    }
}
