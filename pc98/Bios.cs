namespace Pc98;

// High-level PC-98 BIOS: every interrupt vector points at a stub "F1 nn 00 / IRET" in ROM that traps here.
public sealed class Bios
{
    public const int StubSeg = 0xF800, RetStub = 0x0800, XmsEntry = 0x0810;
    readonly Machine m;
    readonly Cpu c;
    public volatile int MouseX, MouseY, MouseButtons;
    int mouseMinX = 0, mouseMaxX = 639, mouseMinY = 0, mouseMaxY = 399;
    int tmCount; int tmSeg, tmOff;

    public Bios(Machine machine) { m = machine; c = machine.Cpu; }

    public void Init()
    {
        int b = StubSeg << 4;
        for (int n = 0; n < 256; n++)
        {
            int a = b + n * 8;
            m.Mem[a] = 0xF1; m.Mem[a + 1] = (byte)n; m.Mem[a + 2] = 0; m.Mem[a + 3] = 0xCF; // trap; IRET
            m.Wr16(n * 4, n * 8); m.Wr16(n * 4 + 2, StubSeg);
        }
        m.Mem[b + RetStub] = 0xF1; m.Mem[b + RetStub + 1] = 0xFF; m.Mem[b + RetStub + 2] = 0xFF;
        // XMS entry: short jump header (hook chain convention) then trap + RETF
        byte[] xms = { 0xEB, 0x03, 0x90, 0x90, 0x90, 0xF1, 0x00, 0x01, 0xCB };
        xms.CopyTo(m.Mem, b + XmsEntry);
        byte[] mouse = { 0xF1, 0x01, 0x01, 0xF1, 0x02, 0x01, 0xCF }; // enter (redirects to user routine) / leave; IRET
        mouse.CopyTo(m.Mem, b + MouseStub);
        m.Mem[0x501] = 0x04;          // 640KB, normal resolution, 2.4576MHz PIT clock
        m.Mem[0x54C] = 0x07;          // GRCG + 16-colour board present
        m.Wr16(0x524, 0x502); m.Wr16(0x526, 0x502); // key buffer head/tail
        for (int i = 0; i < 0x2000; i += 2) { m.Wr16(0xA0000 + i, 0x20); m.Wr16(0xA2000 + i, 0xE1); }
    }

    public void Handle(int n)
    {
        switch (n)
        {
            case 0x00: m.Fatal = $"divide error at {c.Rd16(Cpu.SS, c.SP + 2):X4}:{c.Rd16(Cpu.SS, c.SP):X4}"; m.Stop = true; return;
            case 0x06: m.Fatal = $"invalid opcode at {c.Rd16(Cpu.SS, c.SP + 2):X4}:{c.Rd16(Cpu.SS, c.SP):X4}"; m.Stop = true; return;
            case 0x08: Timer(); return;
            case 0x09: Keyboard(); return;
            case 0x18: Int18(); return;
            case 0x1A: c.AH = 0x00; return;                       // printer: ok, nothing attached
            case 0x1B: c.AH = 0x60; c.SetF(Cpu.CF, true); m.Log($"INT 1B disk BIOS AX={c.AX:X4}"); return;
            case 0x1C: Int1C(); return;
            case 0x33: Mouse(); return;
            case 0x20: case 0x21: case 0x27: case 0x29: case 0x2F: case 0xDC: m.Dos.Handle(n); return;
        }
        if (n >= 0x0A && n <= 0x17) { m.Eoi(n - 0x08); return; }
    }

    // ---------------- timer ----------------
    void Timer()
    {
        m.Eoi(0);
        if (tmCount <= 0) return;
        if (--tmCount > 0) { m.PitOneShot(24576); return; }
        // interval expired: jump to the user routine, which ends with IRET back to the interrupted code
        c.S[Cpu.CS] = (ushort)tmSeg; c.IP = (ushort)tmOff;
        c.Flags &= ~Cpu.IF;
    }

    void Int1C()
    {
        switch (c.AH)
        {
            case 0x00:
                {
                    var t = DateTime.Now; int a = c.Lin(Cpu.ES, c.BX);
                    static int Bcd(int v) => ((v / 10) << 4) | (v % 10);
                    m.Wr8(a, Bcd(t.Year % 100)); m.Wr8(a + 1, (t.Month << 4) | (int)t.DayOfWeek); m.Wr8(a + 2, Bcd(t.Day));
                    m.Wr8(a + 3, Bcd(t.Hour)); m.Wr8(a + 4, Bcd(t.Minute)); m.Wr8(a + 5, Bcd(t.Second));
                    return;
                }
            case 0x01: return;
            case 0x02: tmCount = c.CX; tmSeg = c.S[Cpu.ES]; tmOff = c.BX; m.PitOneShot(24576); return;
        }
        m.Log($"INT 1C AH={c.AH:X2}");
    }

    // ---------------- keyboard ----------------
    static readonly string Plain = "\x1b" + "1234567890-^\\\b\tqwertyuiop@[\rasdfghjkl;:]zxcvbnm,./_ ";
    static readonly string Shifted = "\x1b" + "!\"#$%&'()0=`|\b\tQWERTYUIOP~{\rASDFGHJKL+*}ZXCVBNM<>?_ ";
    const string Pad = "-/789*456+123=0,.";

    int Ascii(int scan, int shift)
    {
        if (scan < Plain.Length)
        {
            int ch = ((shift & 1) != 0 ? Shifted : Plain)[scan];
            if ((shift & 2) != 0 && ch >= 'a' && ch <= 'z') ch -= 32;          // CAPS
            if ((shift & 0x10) != 0 && char.IsLetter((char)ch)) ch &= 0x1F;     // CTRL
            return ch;
        }
        if (scan >= 0x40 && scan <= 0x50) return Pad[scan - 0x40];
        return scan switch { 0x39 => 0x7F, 0x3A => 0x0B, 0x3B => 0x08, 0x3C => 0x0C, 0x3D => 0x0A, 0x3E => 0x1A, _ => 0 };
    }

    void Keyboard()
    {
        int d = m.In8(0x41), scan = d & 0x7F; bool up = (d & 0x80) != 0;
        int sa = 0x52A + (scan >> 3), bit = 1 << (scan & 7);
        m.Mem[sa] = (byte)(up ? m.Mem[sa] & ~bit : m.Mem[sa] | bit);
        if (scan >= 0x70 && scan <= 0x74)
        {
            int sb = 1 << (scan - 0x70);
            if (scan == 0x71 || scan == 0x72) { if (!up) m.Mem[0x53A] ^= (byte)sb; } // CAPS / KANA lock
            else m.Mem[0x53A] = (byte)(up ? m.Mem[0x53A] & ~sb : m.Mem[0x53A] | sb);
        }
        else if (!up) PutKey((scan << 8) | Ascii(scan, m.Mem[0x53A]));
        m.Eoi(1);
    }

    void PutKey(int code)
    {
        int tail = m.Rd16(0x526), next = tail + 2 >= 0x522 ? 0x502 : tail + 2;
        if (m.Mem[0x528] >= 16) return;
        m.Wr16(tail, code); m.Wr16(0x526, next); m.Mem[0x528]++;
    }
    public bool KeyAvailable => m.Mem[0x528] > 0;
    public int PeekKey() => m.Rd16(m.Rd16(0x524));
    public int GetKey()
    {
        int head = m.Rd16(0x524), k = m.Rd16(head);
        m.Wr16(0x524, head + 2 >= 0x522 ? 0x502 : head + 2); m.Mem[0x528]--;
        return k;
    }
    // Re-execute the INT instruction later (blocking BIOS/DOS input) — caller must have used INT xx (2 bytes).
    public void Retry() => c.Wr16(Cpu.SS, c.SP, c.Rd16(Cpu.SS, c.SP) - 2);

    // ---------------- INT 18h: keyboard + CRT + graphics ----------------
    void Int18()
    {
        if (m.TraceOn) m.Trace($"INT18 AX={c.AX:X4} at {c.Rd16(Cpu.SS, c.SP + 2):X4}:{c.Rd16(Cpu.SS, c.SP):X4}");
        switch (c.AH)
        {
            case 0x00: if (KeyAvailable) c.AX = (ushort)GetKey(); else Retry(); return;
            case 0x01: if (KeyAvailable) { c.AX = (ushort)PeekKey(); c.BH = 1; } else c.BH = 0; return;
            case 0x02: c.AL = m.Mem[0x53A]; return;
            case 0x03: m.Wr16(0x524, 0x502); m.Wr16(0x526, 0x502); m.Mem[0x528] = 0; return;
            case 0x04: c.AH = m.Mem[0x52A + (c.AL & 0xF)]; return;
            case 0x05: if (KeyAvailable) { c.AX = (ushort)GetKey(); c.BH = 1; } else c.BH = 0; return;
            case 0x0A: m.Mem[0x53C] = (byte)c.AL; return;
            case 0x0B: c.AL = m.Mem[0x53C]; return;
            case 0x0C: m.Text.On = true; return;
            case 0x0D: m.Text.On = false; return;
            case 0x0E: case 0x0F: case 0x10: case 0x11: case 0x12: case 0x13: case 0x1A: case 0x1B: case 0x44: return;
            case 0x14: FontRead(); return;
            case 0x16:
                for (int i = 0; i < 0x2000; i += 2) { m.Wr16(0xA0000 + i, c.DL); m.Wr16(0xA2000 + i, c.DH); }
                return;
            case 0x40: m.Graph.On = true; return;
            case 0x41: m.Graph.On = false; return;
            case 0x42:
                {
                    int mode = c.CH & 0xC0;
                    m.Lines200 = mode != 0xC0;
                    int sad = mode == 0x40 ? 16000 / 2 : 0;
                    m.Graph.Pram[0] = (byte)sad; m.Graph.Pram[1] = (byte)(sad >> 8); m.Graph.Pram[2] = 0; m.Graph.Pram[3] = 0;
                    return;
                }
            case 0x43:
                {
                    int a = c.Lin(Cpu.DS, c.BX);
                    for (int i = 0; i < 4; i++) m.Out8(0xA8 + i * 2, m.Rd8(a + i));
                    return;
                }
            case 0x4D: m.Out8(0x6A, c.CH == 1 ? 1 : 0); return;
        }
        m.Log($"INT 18 AH={c.AH:X2} AL={c.AL:X2}");
    }

    void FontRead()
    {
        int a = ((c.BX << 4) + c.CX) & 0xFFFFF; // buffer at BX:CX
        int hi = c.DH, lo = c.DL;
        if (hi == 0x00 || hi == 0x80)
        {
            var g = m.Font.Ank(lo);
            m.Wr8(a, 1); m.Wr8(a + 1, hi == 0 ? 2 : 1);
            if (hi == 0) for (int i = 0; i < 16; i++) m.Wr8(a + 2 + i, g[i]);
            else for (int i = 0; i < 8; i++) m.Wr8(a + 2 + i, g[i * 2] | g[i * 2 + 1]);
            return;
        }
        var k = m.Font.Kanji(hi, lo);
        m.Wr8(a, 2); m.Wr8(a + 1, 2);
        for (int i = 0; i < 32; i++) m.Wr8(a + 2 + i, k[i]);
    }

    // ---------------- INT 33h mouse ----------------
    // Event callback (function 0Ch): Machine injects an interrupt-like entry at MouseStub when state changes.
    public const int MouseStub = 0x0820, MouseRet = 0x0823;
    int cbMask, cbSeg, cbOff, lastX = -1, lastY = -1, lastB;
    public bool MouseEventPending(out int cond)
    {
        cond = 0;
        if (cbMask == 0) return false;
        int x = MouseX, y = MouseY, b = MouseButtons;
        if (x != lastX || y != lastY) cond |= 1;
        if ((b & 1) != 0 && (lastB & 1) == 0) cond |= 2;
        if ((b & 1) == 0 && (lastB & 1) != 0) cond |= 4;
        if ((b & 2) != 0 && (lastB & 2) == 0) cond |= 8;
        if ((b & 2) == 0 && (lastB & 2) != 0) cond |= 16;
        lastX = x; lastY = y; lastB = b;
        cond &= cbMask;
        return cond != 0;
    }
    int pendingCond;
    public void BeginMouseEvent(int cond) => pendingCond = cond;
    // trap 0x101: save registers, set callback arguments, far call the user routine returning to MouseRet
    public void MouseCallbackEnter()
    {
        foreach (var r in new[] { c.AX, c.BX, c.CX, c.DX, c.SI, c.DI, c.BP, c.S[Cpu.DS], c.S[Cpu.ES] }) c.Push(r);
        c.AX = (ushort)pendingCond;
        c.BX = (ushort)(((MouseButtons & 1) != 0 ? 1 : 0) | ((MouseButtons & 2) != 0 ? 2 : 0));
        c.CX = (ushort)Math.Clamp(MouseX, mouseMinX, mouseMaxX); c.DX = (ushort)Math.Clamp(MouseY, mouseMinY, mouseMaxY);
        c.SI = c.CX; c.DI = c.DX;
        c.Push(StubSeg); c.Push(MouseRet);
        c.S[Cpu.CS] = (ushort)cbSeg; c.IP = (ushort)cbOff;
    }
    // trap 0x102: restore registers; the stub's IRET follows
    public void MouseCallbackLeave()
    {
        c.S[Cpu.ES] = (ushort)c.Pop(); c.S[Cpu.DS] = (ushort)c.Pop(); c.BP = (ushort)c.Pop(); c.DI = (ushort)c.Pop(); c.SI = (ushort)c.Pop();
        c.DX = (ushort)c.Pop(); c.CX = (ushort)c.Pop(); c.BX = (ushort)c.Pop(); c.AX = (ushort)c.Pop();
    }
    void Mouse()
    {
        if (m.TraceOn) m.Trace($"INT33 AX={c.AX:X4} BX={c.BX:X4} CX={c.CX:X4} DX={c.DX:X4} ES={c.S[0]:X4}");
        switch (c.AX)
        {
            case 0x00: c.AX = 0xFFFF; c.BX = 2; return;
            case 0x01: case 0x02: case 0x09: case 0x0F: case 0x10: case 0x13: return;
            case 0x03:
                c.CX = (ushort)Math.Clamp(MouseX, mouseMinX, mouseMaxX); c.DX = (ushort)Math.Clamp(MouseY, mouseMinY, mouseMaxY);
                // NEC MOUSE.COM style: AX = left, BX = right as -1/0
                c.AX = (ushort)((MouseButtons & 1) != 0 ? 0xFFFF : 0); c.BX = (ushort)((MouseButtons & 2) != 0 ? 0xFFFF : 0);
                return;
            case 0x04: MouseX = c.CX; MouseY = c.DX; return;
            case 0x0C: cbMask = c.CX; cbSeg = c.S[Cpu.ES]; cbOff = c.DX; return;
            case 0x07: mouseMinX = (short)c.CX; mouseMaxX = (short)c.DX; return;
            case 0x08: mouseMinY = (short)c.CX; mouseMaxY = (short)c.DX; return;
        }
        m.Log($"INT 33 AX={c.AX:X4}");
    }
}
