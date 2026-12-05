namespace Pc98;

// 80286 real-mode interpreter. Opcode F1 xx xx is our host trap (HLE BIOS/DOS).
public sealed class Cpu
{
    public const int CF = 1, PF = 4, AF = 0x10, ZF = 0x40, SF = 0x80, TF = 0x100, IF = 0x200, DF = 0x400, OF = 0x800;
    public const int ES = 0, CS = 1, SS = 2, DS = 3;
    public readonly ushort[] R = new ushort[8];  // AX CX DX BX SP BP SI DI
    public readonly ushort[] S = new ushort[4];  // ES CS SS DS
    public ushort IP;
    public int Flags = 2;
    public long Ticks;     // executed instructions
    public bool Halted;
    public ushort StartIP; // IP of current instruction (for faults / trace)
    int inhibit, segOvr, rep;
    int mod, reg, rm, eaSeg, eaOff;
    readonly Machine m;
    static readonly bool[] parity = new bool[256];

    static Cpu() { for (int i = 0; i < 256; i++) { int c = 0; for (int b = 0; b < 8; b++) c += (i >> b) & 1; parity[i] = (c & 1) == 0; } }
    public Cpu(Machine machine) => m = machine;

    public ushort AX { get => R[0]; set => R[0] = value; }
    public ushort CX { get => R[1]; set => R[1] = value; }
    public ushort DX { get => R[2]; set => R[2] = value; }
    public ushort BX { get => R[3]; set => R[3] = value; }
    public ushort SP { get => R[4]; set => R[4] = value; }
    public ushort BP { get => R[5]; set => R[5] = value; }
    public ushort SI { get => R[6]; set => R[6] = value; }
    public ushort DI { get => R[7]; set => R[7] = value; }
    public int AL { get => R[0] & 0xFF; set => SetR8(0, value); }
    public int AH { get => R[0] >> 8; set => SetR8(4, value); }
    public int BL { get => R[3] & 0xFF; set => SetR8(3, value); }
    public int BH { get => R[3] >> 8; set => SetR8(7, value); }
    public int CL { get => R[1] & 0xFF; set => SetR8(1, value); }
    public int CH { get => R[1] >> 8; set => SetR8(5, value); }
    public int DL { get => R[2] & 0xFF; set => SetR8(2, value); }
    public int DH { get => R[2] >> 8; set => SetR8(6, value); }
    public bool GetF(int f) => (Flags & f) != 0;
    public void SetF(int f, bool v) { if (v) Flags |= f; else Flags &= ~f; }

    int GetR8(int i) => i < 4 ? R[i] & 0xFF : R[i - 4] >> 8;
    void SetR8(int i, int v) { if (i < 4) R[i] = (ushort)((R[i] & 0xFF00) | (v & 0xFF)); else R[i - 4] = (ushort)((R[i - 4] & 0xFF) | ((v & 0xFF) << 8)); }

    public int Lin(int seg, int off) => ((S[seg] << 4) + (off & 0xFFFF)) & 0xFFFFF;
    public int Rd8(int seg, int off) => m.Rd8(Lin(seg, off));
    public int Rd16(int seg, int off) => m.Rd8(Lin(seg, off)) | (m.Rd8(Lin(seg, off + 1)) << 8);
    public void Wr8(int seg, int off, int v) => m.Wr8(Lin(seg, off), v);
    public void Wr16(int seg, int off, int v) { m.Wr8(Lin(seg, off), v); m.Wr8(Lin(seg, off + 1), v >> 8); }
    int Fetch8() { int v = m.Rd8(((S[CS] << 4) + IP) & 0xFFFFF); IP++; fetchEnd = IP; return v; }
    int Fetch16() { int v = Fetch8(); return v | (Fetch8() << 8); }
    public int[] History; public int histPos; ushort fetchEnd;
    public readonly Dictionary<int, HashSet<int>> SegEntries = new();
    public string DumpHistory(int n)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = Math.Max(0, histPos - n * 2) & ~1; i < histPos; i += 2) sb.Append($"{History[i & 0xFFFFF] >> 16:X4}:{History[i & 0xFFFFF] & 0xFFFF:X4}>{History[(i + 1) & 0xFFFFF] >> 16:X4}:{History[(i + 1) & 0xFFFFF] & 0xFFFF:X4}\n");
        return sb.ToString();
    }
    public void Push(int v) { SP -= 2; Wr16(SS, SP, v); }
    public int Pop() { int v = Rd16(SS, SP); SP += 2; return v; }
    public int PushFlags => (Flags & 0x0FD5) | 2; // 286 real mode: bits 12-15 read as 0

    public void Interrupt(int n)
    {
        Push(PushFlags); Push(S[CS]); Push(IP);
        Flags &= ~(IF | TF);
        IP = (ushort)m.Rd16(n * 4); S[CS] = (ushort)m.Rd16(n * 4 + 2);
        Halted = false;
    }
    public bool CanInterrupt => (Flags & IF) != 0 && inhibit == 0;

    void ModRM()
    {
        int b = Fetch8(); mod = b >> 6; reg = (b >> 3) & 7; rm = b & 7;
        if (mod == 3) return;
        int off, seg = DS;
        switch (rm)
        {
            case 0: off = BX + SI; break;
            case 1: off = BX + DI; break;
            case 2: off = BP + SI; seg = SS; break;
            case 3: off = BP + DI; seg = SS; break;
            case 4: off = SI; break;
            case 5: off = DI; break;
            case 6: if (mod == 0) off = Fetch16(); else { off = BP; seg = SS; } break;
            default: off = BX; break;
        }
        if (mod == 1) off += (sbyte)Fetch8(); else if (mod == 2) off += Fetch16();
        eaOff = off & 0xFFFF; eaSeg = segOvr >= 0 ? segOvr : seg;
    }
    int E8 { get => mod == 3 ? GetR8(rm) : Rd8(eaSeg, eaOff); set { if (mod == 3) SetR8(rm, value); else Wr8(eaSeg, eaOff, value); } }
    int E16 { get => mod == 3 ? R[rm] : Rd16(eaSeg, eaOff); set { if (mod == 3) R[rm] = (ushort)value; else Wr16(eaSeg, eaOff, value); } }
    int DSeg => segOvr >= 0 ? segOvr : DS;

    void SZP(int r, bool w)
    {
        Flags &= ~(ZF | SF | PF);
        if ((r & (w ? 0xFFFF : 0xFF)) == 0) Flags |= ZF;
        if ((r & (w ? 0x8000 : 0x80)) != 0) Flags |= SF;
        if (parity[r & 0xFF]) Flags |= PF;
    }
    int Alu(int op, int a, int b, bool w)
    {
        int mask = w ? 0xFFFF : 0xFF, sign = w ? 0x8000 : 0x80, r, c = Flags & CF;
        switch (op)
        {
            case 0: r = a + b; AddF(a, b, r, mask, sign); return r & mask;
            case 2: r = a + b + c; AddF(a, b, r, mask, sign); return r & mask;
            case 3: r = a - b - c; SubF(a, b, r, mask, sign); return r & mask;
            case 5: case 7: r = a - b; SubF(a, b, r, mask, sign); return op == 7 ? a : r & mask;
            case 1: r = a | b; break;
            case 4: r = a & b; break;
            default: r = a ^ b; break;
        }
        Flags &= ~(CF | OF | AF); SZP(r, w); return r & mask;
    }
    void AddF(int a, int b, int r, int mask, int sign)
    {
        Flags &= ~(CF | OF | AF);
        if ((r & ~mask) != 0) Flags |= CF;
        if (((a ^ b ^ r) & 0x10) != 0) Flags |= AF;
        if (((r ^ a) & (r ^ b) & sign) != 0) Flags |= OF;
        SZP(r, mask == 0xFFFF);
    }
    void SubF(int a, int b, int r, int mask, int sign)
    {
        Flags &= ~(CF | OF | AF);
        if ((r & ~mask) != 0) Flags |= CF;
        if (((a ^ b ^ r) & 0x10) != 0) Flags |= AF;
        if (((a ^ b) & (a ^ r) & sign) != 0) Flags |= OF;
        SZP(r, mask == 0xFFFF);
    }
    int Inc(int v, bool w, int d)
    {
        int c = Flags & CF, mask = w ? 0xFFFF : 0xFF, sign = w ? 0x8000 : 0x80, r = v + d;
        if (d > 0) AddF(v, 1, r, mask, sign); else SubF(v, 1, r, mask, sign);
        Flags = (Flags & ~CF) | c; return r & mask;
    }
    int Shift(int op, int v, int cnt, bool w)
    {
        cnt &= 0x1F; if (cnt == 0) return v;
        int bits = w ? 16 : 8, mask = w ? 0xFFFF : 0xFF, msb = bits - 1;
        int cf = Flags & CF;
        switch (op)
        {
            case 0: for (int i = 0; i < cnt; i++) { cf = v >> msb; v = ((v << 1) | cf) & mask; } SetF(CF, cf != 0); SetF(OF, ((v >> msb) ^ cf) != 0); return v;
            case 1: for (int i = 0; i < cnt; i++) { cf = v & 1; v = (v >> 1) | (cf << msb); } SetF(CF, cf != 0); SetF(OF, (((v >> msb) ^ (v >> (msb - 1))) & 1) != 0); return v;
            case 2: for (int i = 0; i < cnt; i++) { int n = v >> msb; v = ((v << 1) | cf) & mask; cf = n; } SetF(CF, cf != 0); SetF(OF, ((v >> msb) ^ cf) != 0); return v;
            case 3: for (int i = 0; i < cnt; i++) { int n = v & 1; v = (v >> 1) | (cf << msb); cf = n; } SetF(CF, cf != 0); SetF(OF, (((v >> msb) ^ (v >> (msb - 1))) & 1) != 0); return v;
            case 4: case 6:
                { long r = (long)v << cnt; SetF(CF, ((r >> bits) & 1) != 0); v = (int)(r & mask); SetF(OF, ((v >> msb) & 1) != (Flags & CF)); SZP(v, w); Flags &= ~AF; return v; }
            case 5:
                { SetF(CF, cnt <= bits && ((v >> (cnt - 1)) & 1) != 0); SetF(OF, (v >> msb) != 0); v = cnt >= bits ? 0 : v >> cnt; SZP(v, w); return v; }
            default:
                { int sv = w ? (short)v : (sbyte)v; SetF(CF, ((sv >> Math.Min(cnt - 1, 31)) & 1) != 0); Flags &= ~OF; v = (sv >> cnt) & mask; SZP(v, w); return v; }
        }
    }
    bool Cond(int c)
    {
        bool r = (c >> 1) switch
        {
            0 => GetF(OF), 1 => GetF(CF), 2 => GetF(ZF), 3 => GetF(CF) || GetF(ZF),
            4 => GetF(SF), 5 => GetF(PF), 6 => GetF(SF) != GetF(OF), _ => GetF(ZF) || GetF(SF) != GetF(OF)
        };
        return (c & 1) != 0 ? !r : r;
    }
    void DivFault() { IP = StartIP; Interrupt(0); }

    public void Step()
    {
        ushort cs0 = S[CS];
        StepInner();
        if (History != null && S[CS] != cs0) { var set = SegEntries.TryGetValue(S[CS], out var l) ? l : SegEntries[S[CS]] = new HashSet<int>(); if (set.Count < 400) set.Add(IP); }
        if (History != null && (IP != fetchEnd || S[CS] != cs0)) { History[histPos++ & 0xFFFFF] = (cs0 << 16) | StartIP; History[histPos++ & 0xFFFFF] = (S[CS] << 16) | IP; }
    }
    void StepInner()
    {
        if (inhibit > 0) inhibit--;
        StartIP = IP; segOvr = -1; rep = 0; Ticks++;
        int op;
        for (;;)
        {
            op = Fetch8();
            switch (op)
            {
                case 0x26: segOvr = ES; continue;
                case 0x2E: segOvr = CS; continue;
                case 0x36: segOvr = SS; continue;
                case 0x3E: segOvr = DS; continue;
                case 0xF0: continue;
                case 0xF2: rep = 2; continue;
                case 0xF3: rep = 3; continue;
            }
            break;
        }
        if (op < 0x40 && (op & 7) < 6)
        {
            int a = op >> 3;
            switch (op & 7)
            {
                case 0: ModRM(); { int r = Alu(a, E8, GetR8(reg), false); if (a != 7) E8 = r; } break;
                case 1: ModRM(); { int r = Alu(a, E16, R[reg], true); if (a != 7) E16 = r; } break;
                case 2: ModRM(); { int r = Alu(a, GetR8(reg), E8, false); if (a != 7) SetR8(reg, r); } break;
                case 3: ModRM(); { int r = Alu(a, R[reg], E16, true); if (a != 7) R[reg] = (ushort)r; } break;
                case 4: { int r = Alu(a, AL, Fetch8(), false); if (a != 7) AL = r; } break;
                case 5: { int r = Alu(a, AX, Fetch16(), true); if (a != 7) AX = (ushort)r; } break;
            }
            return;
        }
        switch (op)
        {
            case 0x06: case 0x0E: case 0x16: case 0x1E: Push(S[op >> 3]); break;
            case 0x07: case 0x17: case 0x1F: S[op >> 3] = (ushort)Pop(); if (op == 0x17) inhibit = 1; break;
            case 0x0F: Op0F(); break;
            case 0x27: // DAA
                {
                    int al = AL; bool cf = GetF(CF);
                    if ((al & 0xF) > 9 || GetF(AF)) { al += 6; Flags |= AF; } else Flags &= ~AF;
                    if (AL > 0x99 || cf) { al += 0x60; Flags |= CF; } else Flags &= ~CF;
                    AL = al; SZP(al & 0xFF, false); break;
                }
            case 0x2F: // DAS
                {
                    int al = AL; bool cf = GetF(CF);
                    if ((al & 0xF) > 9 || GetF(AF)) { al -= 6; Flags |= AF; } else Flags &= ~AF;
                    if (AL > 0x99 || cf) { al -= 0x60; Flags |= CF; } else Flags &= ~CF;
                    AL = al; SZP(al & 0xFF, false); break;
                }
            case 0x37: case 0x3F: // AAA / AAS
                if ((AL & 0xF) > 9 || GetF(AF))
                {
                    if (op == 0x37) { AX = (ushort)(AX + 0x106); } else { AL = AL - 6; AH = AH - 1; }
                    Flags |= AF | CF;
                }
                else Flags &= ~(AF | CF);
                AL &= 0xF; break;
            case >= 0x40 and <= 0x47: R[op & 7] = (ushort)Inc(R[op & 7], true, 1); break;
            case >= 0x48 and <= 0x4F: R[op & 7] = (ushort)Inc(R[op & 7], true, -1); break;
            case >= 0x50 and <= 0x57: { int v = op == 0x54 ? SP : R[op & 7]; Push(v); } break; // 286 pushes original SP
            case >= 0x58 and <= 0x5F: { int v = Pop(); R[op & 7] = (ushort)v; } break;
            case 0x60: { int sp = SP; Push(AX); Push(CX); Push(DX); Push(BX); Push(sp); Push(BP); Push(SI); Push(DI); } break;
            case 0x61: DI = (ushort)Pop(); SI = (ushort)Pop(); BP = (ushort)Pop(); Pop(); BX = (ushort)Pop(); DX = (ushort)Pop(); CX = (ushort)Pop(); AX = (ushort)Pop(); break;
            case 0x62: ModRM(); { short v = (short)R[reg]; if (v < (short)Rd16(eaSeg, eaOff) || v > (short)Rd16(eaSeg, eaOff + 2)) { IP = StartIP; Interrupt(5); } } break;
            case 0x68: Push(Fetch16()); break;
            case 0x6A: Push((sbyte)Fetch8()); break;
            case 0x69: case 0x6B:
                {
                    ModRM(); int a = (short)E16; int b = op == 0x69 ? (short)Fetch16() : (sbyte)Fetch8();
                    int r = a * b; R[reg] = (ushort)r; SetF(CF | OF, r != (short)r); break;
                }
            case 0x6C: case 0x6D: case 0x6E: case 0x6F: StringOp(op); break;
            case >= 0x70 and <= 0x7F: { int d = (sbyte)Fetch8(); if (Cond(op & 0xF)) IP = (ushort)(IP + d); } break;
            case 0x80: case 0x82: ModRM(); { int r = Alu(reg, E8, Fetch8(), false); if (reg != 7) E8 = r; } break;
            case 0x81: ModRM(); { int r = Alu(reg, E16, Fetch16(), true); if (reg != 7) E16 = r; } break;
            case 0x83: ModRM(); { int r = Alu(reg, E16, (sbyte)Fetch8() & 0xFFFF, true); if (reg != 7) E16 = r; } break;
            case 0x84: ModRM(); Alu(4, E8, GetR8(reg), false); break;
            case 0x85: ModRM(); Alu(4, E16, R[reg], true); break;
            case 0x86: ModRM(); { int t = E8; E8 = GetR8(reg); SetR8(reg, t); } break;
            case 0x87: ModRM(); { int t = E16; E16 = R[reg]; R[reg] = (ushort)t; } break;
            case 0x88: ModRM(); E8 = GetR8(reg); break;
            case 0x89: ModRM(); E16 = R[reg]; break;
            case 0x8A: ModRM(); SetR8(reg, E8); break;
            case 0x8B: ModRM(); R[reg] = (ushort)E16; break;
            case 0x8C: ModRM(); E16 = S[reg & 3]; break;
            case 0x8D: ModRM(); R[reg] = (ushort)eaOff; break;
            case 0x8E: ModRM(); S[reg & 3] = (ushort)E16; if ((reg & 3) == SS) inhibit = 1; break;
            case 0x8F: ModRM(); { int v = Pop(); E16 = v; } break;
            case 0x90: break;
            case >= 0x91 and <= 0x97: { ushort t = AX; AX = R[op & 7]; R[op & 7] = t; } break;
            case 0x98: AX = (ushort)(sbyte)AL; break;
            case 0x99: DX = (ushort)((AX & 0x8000) != 0 ? 0xFFFF : 0); break;
            case 0x9A: { int o = Fetch16(), s = Fetch16(); Push(S[CS]); Push(IP); IP = (ushort)o; S[CS] = (ushort)s; } break;
            case 0x9B: break;
            case 0x9C: Push(PushFlags); break;
            case 0x9D: Flags = (Pop() & 0x0FD5) | 2; break;
            case 0x9E: Flags = (Flags & ~0xD5) | (AH & 0xD5); break;
            case 0x9F: AH = PushFlags & 0xFF; break;
            case 0xA0: AL = Rd8(DSeg, Fetch16()); break;
            case 0xA1: AX = (ushort)Rd16(DSeg, Fetch16()); break;
            case 0xA2: Wr8(DSeg, Fetch16(), AL); break;
            case 0xA3: Wr16(DSeg, Fetch16(), AX); break;
            case >= 0xA4 and <= 0xA7: case >= 0xAA and <= 0xAF: StringOp(op); break;
            case 0xA8: Alu(4, AL, Fetch8(), false); break;
            case 0xA9: Alu(4, AX, Fetch16(), true); break;
            case >= 0xB0 and <= 0xB7: SetR8(op & 7, Fetch8()); break;
            case >= 0xB8 and <= 0xBF: R[op & 7] = (ushort)Fetch16(); break;
            case 0xC0: ModRM(); { int c = Fetch8(); E8 = Shift(reg, E8, c, false); } break;
            case 0xC1: ModRM(); { int c = Fetch8(); E16 = Shift(reg, E16, c, true); } break;
            case 0xC2: { int n = Fetch16(); IP = (ushort)Pop(); SP = (ushort)(SP + n); } break;
            case 0xC3: IP = (ushort)Pop(); break;
            case 0xC4: case 0xC5: ModRM(); R[reg] = (ushort)Rd16(eaSeg, eaOff); S[op == 0xC4 ? ES : DS] = (ushort)Rd16(eaSeg, eaOff + 2); break;
            case 0xC6: ModRM(); E8 = Fetch8(); break;
            case 0xC7: ModRM(); E16 = Fetch16(); break;
            case 0xC8:
                {
                    int size = Fetch16(), level = Fetch8() & 31; Push(BP); int frame = SP;
                    if (level > 0) { for (int i = 1; i < level; i++) { BP -= 2; Push(Rd16(SS, BP)); } Push(frame); }
                    BP = (ushort)frame; SP = (ushort)(SP - size); break;
                }
            case 0xC9: SP = BP; BP = (ushort)Pop(); break;
            case 0xCA: { int n = Fetch16(); IP = (ushort)Pop(); S[CS] = (ushort)Pop(); SP = (ushort)(SP + n); } break;
            case 0xCB: IP = (ushort)Pop(); S[CS] = (ushort)Pop(); break;
            case 0xCC: Interrupt(3); break;
            case 0xCD: Interrupt(Fetch8()); break;
            case 0xCE: if (GetF(OF)) Interrupt(4); break;
            case 0xCF: IP = (ushort)Pop(); S[CS] = (ushort)Pop(); Flags = (Pop() & 0x0FD5) | 2; break;
            case 0xD0: ModRM(); E8 = Shift(reg, E8, 1, false); break;
            case 0xD1: ModRM(); E16 = Shift(reg, E16, 1, true); break;
            case 0xD2: ModRM(); E8 = Shift(reg, E8, CL, false); break;
            case 0xD3: ModRM(); E16 = Shift(reg, E16, CL, true); break;
            case 0xD4: { int b = Fetch8(); if (b == 0) { DivFault(); break; } int al = AL; AH = al / b; AL = al % b; SZP(AL, false); } break;
            case 0xD5: { int b = Fetch8(); AX = (ushort)((AL + AH * b) & 0xFF); SZP(AL, false); } break;
            case 0xD6: AL = GetF(CF) ? 0xFF : 0; break;
            case 0xD7: AL = Rd8(DSeg, BX + AL); break;
            case >= 0xD8 and <= 0xDF: ModRM(); break; // no FPU present
            case 0xE0: case 0xE1: case 0xE2:
                {
                    int d = (sbyte)Fetch8(); CX--;
                    bool j = CX != 0 && (op == 0xE2 || (op == 0xE1) == GetF(ZF));
                    if (j) IP = (ushort)(IP + d); break;
                }
            case 0xE3: { int d = (sbyte)Fetch8(); if (CX == 0) IP = (ushort)(IP + d); } break;
            case 0xE4: AL = m.In8(Fetch8()); break;
            case 0xE5: AX = (ushort)m.In16(Fetch8()); break;
            case 0xE6: m.Out8(Fetch8(), AL); break;
            case 0xE7: m.Out16(Fetch8(), AX); break;
            case 0xE8: { int d = Fetch16(); Push(IP); IP = (ushort)(IP + d); } break;
            case 0xE9: { int d = Fetch16(); IP = (ushort)(IP + d); } break;
            case 0xEA: { int o = Fetch16(), s = Fetch16(); IP = (ushort)o; S[CS] = (ushort)s; } break;
            case 0xEB: { int d = (sbyte)Fetch8(); IP = (ushort)(IP + d); } break;
            case 0xEC: AL = m.In8(DX); break;
            case 0xED: AX = (ushort)m.In16(DX); break;
            case 0xEE: m.Out8(DX, AL); break;
            case 0xEF: m.Out16(DX, AX); break;
            case 0xF1: m.Trap(this, Fetch16()); break;
            case 0xF4: Halted = true; break;
            case 0xF5: Flags ^= CF; break;
            case 0xF6: Grp3(false); break;
            case 0xF7: Grp3(true); break;
            case 0xF8: Flags &= ~CF; break;
            case 0xF9: Flags |= CF; break;
            case 0xFA: Flags &= ~IF; break;
            case 0xFB: if (!GetF(IF)) inhibit = 1; Flags |= IF; break;
            case 0xFC: Flags &= ~DF; break;
            case 0xFD: Flags |= DF; break;
            case 0xFE:
                ModRM();
                if (reg == 0) E8 = Inc(E8, false, 1); else if (reg == 1) E8 = Inc(E8, false, -1); else Bad(op);
                break;
            case 0xFF:
                ModRM();
                switch (reg)
                {
                    case 0: E16 = Inc(E16, true, 1); break;
                    case 1: E16 = Inc(E16, true, -1); break;
                    case 2: { int t = E16; Push(IP); IP = (ushort)t; } break;
                    case 3: { int o = Rd16(eaSeg, eaOff), s = Rd16(eaSeg, eaOff + 2); Push(S[CS]); Push(IP); IP = (ushort)o; S[CS] = (ushort)s; } break;
                    case 4: IP = (ushort)E16; break;
                    case 5: IP = (ushort)Rd16(eaSeg, eaOff); S[CS] = (ushort)Rd16(eaSeg, eaOff + 2); break;
                    case 6: Push(E16); break;
                    default: Bad(op); break;
                }
                break;
            default: Bad(op); break;
        }
    }

    void Op0F()
    {
        int op = Fetch8();
        switch (op)
        {
            case 0x01: ModRM(); if (reg == 4) E16 = 0xFFF0; else Bad(0x0F00 | op); break; // SMSW: real mode
            default: Bad(0x0F00 | op); break;
        }
    }

    void Bad(int op)
    {
        m.Log($"invalid opcode {op:X2} at {S[CS]:X4}:{StartIP:X4}");
        IP = StartIP; Interrupt(6);
    }

    void Grp3(bool w)
    {
        ModRM();
        switch (reg)
        {
            case 0: case 1: Alu(4, w ? E16 : E8, w ? Fetch16() : Fetch8(), w); break;
            case 2: if (w) E16 = ~E16 & 0xFFFF; else E8 = ~E8 & 0xFF; break;
            case 3: if (w) E16 = Alu(5, 0, E16, true); else E8 = Alu(5, 0, E8, false); break;
            case 4:
                if (w) { uint r = (uint)AX * (uint)E16; AX = (ushort)r; DX = (ushort)(r >> 16); SetF(CF | OF, DX != 0); }
                else { int r = AL * E8; AX = (ushort)r; SetF(CF | OF, AH != 0); }
                break;
            case 5:
                if (w) { int r = (short)AX * (short)E16; AX = (ushort)r; DX = (ushort)(r >> 16); SetF(CF | OF, r != (short)r); }
                else { int r = (sbyte)AL * (sbyte)E8; AX = (ushort)r; SetF(CF | OF, r != (sbyte)r); }
                break;
            case 6:
                if (w)
                {
                    uint d = (uint)E16, n = ((uint)DX << 16) | AX;
                    if (d == 0 || n / d > 0xFFFF) { DivFault(); break; }
                    AX = (ushort)(n / d); DX = (ushort)(n % d);
                }
                else
                {
                    int d = E8; if (d == 0 || AX / d > 0xFF) { DivFault(); break; }
                    int n = AX; AL = n / d; AH = n % d;
                }
                break;
            case 7:
                if (w)
                {
                    long d = (short)E16, n = (int)(((uint)DX << 16) | AX);
                    if (d == 0) { DivFault(); break; }
                    long q = n / d; if (q > 32767 || q < -32768) { DivFault(); break; }
                    AX = (ushort)q; DX = (ushort)(n % d);
                }
                else
                {
                    int d = (sbyte)E8, n = (short)AX;
                    if (d == 0) { DivFault(); break; }
                    int q = n / d; if (q > 127 || q < -128) { DivFault(); break; }
                    AL = q; AH = n % d;
                }
                break;
        }
    }

    void StringOp(int op)
    {
        bool w = (op & 1) != 0; int step = (GetF(DF) ? -1 : 1) * (w ? 2 : 1);
        int src = DSeg;
        if (rep != 0 && CX == 0) return;
        for (;;)
        {
            switch (op)
            {
                case 0x6C: Wr8(ES, DI, m.In8(DX)); DI = (ushort)(DI + step); break;
                case 0x6D: Wr16(ES, DI, m.In16(DX)); DI = (ushort)(DI + step); break;
                case 0x6E: m.Out8(DX, Rd8(src, SI)); SI = (ushort)(SI + step); break;
                case 0x6F: m.Out16(DX, Rd16(src, SI)); SI = (ushort)(SI + step); break;
                case 0xA4: Wr8(ES, DI, Rd8(src, SI)); SI = (ushort)(SI + step); DI = (ushort)(DI + step); break;
                case 0xA5: Wr16(ES, DI, Rd16(src, SI)); SI = (ushort)(SI + step); DI = (ushort)(DI + step); break;
                case 0xA6: Alu(7, Rd8(src, SI), Rd8(ES, DI), false); SI = (ushort)(SI + step); DI = (ushort)(DI + step); break;
                case 0xA7: Alu(7, Rd16(src, SI), Rd16(ES, DI), true); SI = (ushort)(SI + step); DI = (ushort)(DI + step); break;
                case 0xAA: Wr8(ES, DI, AL); DI = (ushort)(DI + step); break;
                case 0xAB: Wr16(ES, DI, AX); DI = (ushort)(DI + step); break;
                case 0xAC: AL = Rd8(src, SI); SI = (ushort)(SI + step); break;
                case 0xAD: AX = (ushort)Rd16(src, SI); SI = (ushort)(SI + step); break;
                case 0xAE: Alu(7, AL, Rd8(ES, DI), false); DI = (ushort)(DI + step); break;
                case 0xAF: Alu(7, AX, Rd16(ES, DI), true); DI = (ushort)(DI + step); break;
            }
            if (rep == 0) return;
            CX--; Ticks++;
            if (CX == 0) return;
            if ((op & 0xF6) == 0xA6 && GetF(ZF) != (rep == 3)) return; // CMPS/SCAS termination
        }
    }
}
