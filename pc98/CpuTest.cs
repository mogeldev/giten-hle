using System.Runtime.InteropServices;

namespace Pc98;

// Differential self-test: runs each 8/16-bit ALU instruction natively on the host CPU (x64, 0x66 operand prefix)
// and on our Cpu with random operands, comparing results and the flags the instruction defines.
public static unsafe class CpuTest
{
    [DllImport("kernel32")] static extern IntPtr VirtualAlloc(IntPtr a, nuint size, uint type, uint prot);

    // Fires the synthesized bass drum on the OPNA rhythm section: it must sound and stop by itself.
    static int RhythmCheck()
    {
        var m = new Machine(Path.Combine(Path.GetTempPath(), "pc98rhythm.log"));
        m.Init();
        double peak = 0; int lastLoud = 0, frame = 0;
        m.Opn.Sink = (b, n) => { for (int i = 0; i < n; i++, frame++) { double v = Math.Abs(b[i * 2]); if (v > 0.01) lastLoud = frame; peak = Math.Max(peak, v); } };
        void W(int r, int v) { m.Opn.Out(0x188, r); m.Opn.Out(0x18A, v); }
        W(0x11, 0x3F); W(0x18, 0xDF); W(0x10, 0x01);
        m.Opn.Advance(Machine.Ips / 4); // 250 ms
        double ms = lastLoud * 1000.0 / Opn.Rate;
        bool ok = peak > 0.05 && ms > 10 && ms < 100; // about as long as the chip's own ~48 ms bass drum
        Console.WriteLine(ok ? $"rhythm check passed (peak {peak:F2}, {ms:F0} ms)" : $"rhythm check FAILED (peak {peak:F2}, {ms:F0} ms)");
        return ok ? 0 : 1;
    }

    struct Case { public byte[] Code; public int FlagMask; public bool Div; public string Name; }

    public static int Run()
    {
        // The reference runs the instructions natively, which needs Windows on x64.
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) { Console.WriteLine("CPU self-test skipped (needs Windows x64)"); return RhythmCheck(); }
        var cases = new List<Case>();
        void Add(string n, int mask, params byte[] code) => cases.Add(new Case { Name = n, Code = code, FlagMask = mask });
        const int All = 0x8D5, NoAF = 0x8C5, CO = 0x801, OSZPC = 0x8C5;
        string[] alu = { "add", "or", "adc", "sbb", "and", "sub", "xor", "cmp" };
        for (int a = 0; a < 8; a++)
        {
            int fm = a is 1 or 4 or 6 ? NoAF : All;
            Add(alu[a] + " al,bl", fm, (byte)(a * 8 + 0), 0xD8);
            Add(alu[a] + " ax,bx", fm, (byte)(a * 8 + 1), 0xD8);
            Add(alu[a] + " ah,cl", fm, (byte)(a * 8 + 2), 0xE1);
            Add(alu[a] + " bx,dx", fm, (byte)(a * 8 + 3), 0xDA);
            Add(alu[a] + " ax,-3", fm, 0x83, (byte)(0xC0 | (a << 3)), 0xFD);
        }
        Add("inc ax", 0x8D4, 0xFF, 0xC0); Add("dec cx", 0x8D4, 0xFF, 0xC9);
        Add("inc bl", 0x8D4, 0xFE, 0xC3); Add("dec dh", 0x8D4, 0xFE, 0xCE);
        Add("neg ax", All, 0xF7, 0xD8); Add("neg bl", All, 0xF6, 0xDB); Add("not dx", 0, 0xF7, 0xD2);
        Add("test ax,bx", NoAF, 0x85, 0xD8); Add("test cl,dl", NoAF, 0x84, 0xD1);
        Add("cbw", 0, 0x98); Add("cwd", 0, 0x99);
        Add("mul bl", CO, 0xF6, 0xE3); Add("mul bx", CO, 0xF7, 0xE3);
        Add("imul bl", CO, 0xF6, 0xEB); Add("imul bx", CO, 0xF7, 0xEB);
        Add("imul ax,bx,7", CO, 0x69, 0xC3, 7, 0); Add("imul dx,cx,-5", CO, 0x6B, 0xD1, 0xFB);
        cases.Add(new Case { Name = "div bl", Code = new byte[] { 0xF6, 0xF3 }, Div = true });
        cases.Add(new Case { Name = "div bx", Code = new byte[] { 0xF7, 0xF3 }, Div = true });
        cases.Add(new Case { Name = "idiv bl", Code = new byte[] { 0xF6, 0xFB }, Div = true });
        cases.Add(new Case { Name = "idiv bx", Code = new byte[] { 0xF7, 0xFB }, Div = true });
        string[] sh = { "rol", "ror", "rcl", "rcr", "shl", "shr", "sal", "sar" };
        for (int s = 0; s < 8; s++)
        {
            int m1 = s < 4 ? CO : OSZPC; // count==1: OF defined
            Add(sh[s] + " al,1", m1, 0xD0, (byte)(0xC0 | (s << 3)));
            Add(sh[s] + " ax,1", m1, 0xD1, (byte)(0xC0 | (s << 3)));
            Add(sh[s] + " bl,cl", s < 4 ? 1 : 0xC5, 0xD2, (byte)(0xC3 | (s << 3)));
            Add(sh[s] + " bx,cl", s < 4 ? 1 : 0xC5, 0xD3, (byte)(0xC3 | (s << 3)));
            Add(sh[s] + " dx,5", s < 4 ? 1 : 0xC5, 0xC1, (byte)(0xC2 | (s << 3)), 5);
        }

        // native thunk: rcx -> ushort[8] {ax,bx,cx,dx,si,di,flagsIn,flagsOut}
        byte* mem = (byte*)VirtualAlloc(0, 4096, 0x3000, 0x40);
        var rnd = new Random(1234);
        ushort* st = stackalloc ushort[8];
        int fails = 0;
        var m = new Machine(Path.Combine(Path.GetTempPath(), "pc98test.log"));
        var c = m.Cpu;
        foreach (var t in cases)
        {
            var pre = new List<byte> {
                0x53, 0x56, 0x57, 0x49, 0x89, 0xC8,                  // push rbx/rsi/rdi; mov r8,rcx
                0x66, 0x41, 0x8B, 0x00, 0x66, 0x41, 0x8B, 0x58, 2, 0x66, 0x41, 0x8B, 0x48, 4, 0x66, 0x41, 0x8B, 0x50, 6,
                0x66, 0x41, 0x8B, 0x70, 8, 0x66, 0x41, 0x8B, 0x78, 10, // load ax,bx,cx,dx,si,di
                0x4D, 0x0F, 0xB7, 0x48, 12, 0x41, 0x51, 0x9D };     // movzx r9,[r8+12]; push r9; popfq
            bool byteOp = (t.Code[0] & 1) == 0 && t.Code[0] != 0x98; // CBW is the one even 16-bit opcode here
            if (!byteOp) pre.Add(0x66);
            pre.AddRange(t.Code);
            pre.AddRange(new byte[] { 0x9C, 0x41, 0x59, 0x66, 0x45, 0x89, 0x48, 14,   // pushfq; pop r9; mov [r8+14],r9w
                0x66, 0x41, 0x89, 0x00, 0x66, 0x41, 0x89, 0x58, 2, 0x66, 0x41, 0x89, 0x48, 4, 0x66, 0x41, 0x89, 0x50, 6,
                0x5F, 0x5E, 0x5B, 0xC3 });
            for (int i = 0; i < pre.Count; i++) mem[i] = pre[i];
            var fn = (delegate* unmanaged<ushort*, void>)mem;
            for (int iter = 0; iter < 20000; iter++)
            {

                for (int r = 0; r < 4; r++) st[r] = (ushort)(rnd.Next(4) == 0 ? new[] { 0, 0xFFFF, 0x8000, 0x7FFF, 1, 0x80, 0x7F, 0xFF }[rnd.Next(8)] : rnd.Next(0x10000));
                st[2] = (ushort)((st[2] & 0xFF00) | (rnd.Next(3) == 0 ? rnd.Next(40) : st[2] & 0xFF));
                st[6] = (ushort)(0x202 | (rnd.Next(0x1000) & 0x8D5));
                if (t.Div)
                {
                    bool w = t.Code[0] == 0xF7, signed = t.Name.StartsWith("idiv");
                    long d = w ? (signed ? (short)st[1] : st[1]) : (signed ? (sbyte)(st[1] & 0xFF) : st[1] & 0xFF);
                    long n = w ? (signed ? (int)((uint)st[3] << 16 | st[0]) : ((uint)st[3] << 16 | st[0])) : (signed ? (short)st[0] : st[0]);
                    if (d == 0) continue;
                    long q = n / d;
                    if (w ? (signed ? q < -32768 || q > 32767 : q > 0xFFFF) : (signed ? q < -128 || q > 127 : q > 0xFF)) continue;
                }
                ushort[] input = { st[0], st[1], st[2], st[3], st[6] };
                fn(st);
                c.AX = input[0]; c.BX = input[1]; c.CX = input[2]; c.DX = input[3]; c.Flags = input[4];
                c.S[Cpu.CS] = 0x1000; c.IP = 0; c.S[Cpu.SS] = 0x2000; c.SP = 0x100;
                for (int i = 0; i < t.Code.Length; i++) m.Mem[0x10000 + i] = t.Code[i];
                c.Step();
                bool ok = c.AX == st[0] && c.BX == st[1] && c.CX == st[2] && c.DX == st[3] && ((c.Flags ^ st[7]) & t.FlagMask) == 0;
                if (!ok)
                {
                    if (fails++ < 40)
                        Console.WriteLine($"{t.Name,-14} in AX={input[0]:X4} BX={input[1]:X4} CX={input[2]:X4} DX={input[3]:X4} F={input[4]:X3} | host AX={st[0]:X4} BX={st[1]:X4} CX={st[2]:X4} DX={st[3]:X4} F={st[7] & t.FlagMask:X3} | ours AX={c.AX:X4} BX={c.BX:X4} CX={c.CX:X4} DX={c.DX:X4} F={c.Flags & t.FlagMask:X3}");
                    break;
                }
            }
        }
        Console.WriteLine(fails == 0 ? $"CPU self-test passed ({cases.Count} instructions)" : $"CPU self-test: {fails} instruction(s) failed");
        fails += RhythmCheck();
        return fails == 0 ? 0 : 1;
    }
}
