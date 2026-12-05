namespace Pc98;

// YM2608 / OPNA (PC-9801-86 board at 0x188/0x18C, INT5 = IRQ12): timers, 6 FM channels with pan + LFO,
// 3 SSG channels and the 6-drum rhythm section (synthesized; the real chip plays samples from an internal ROM).
// Samples are generated on the emulation thread from emulated time and handed to Sink as interleaved stereo.
public sealed class Opn
{
    public const int Rate = 44100;
    const double Clock = 3993600;          // effective clock: OPNA's 7.9872 MHz with its doubled internal dividers
    readonly Machine m;
    public readonly byte[] Regs = new byte[0x200]; // 0x000-0x0FF bank 0, 0x100-0x1FF bank 1
    public Action<float[], int> Sink;      // interleaved L,R in [-1,1]; count is frames
    int addr0, addr1, status;
    double timerA, timerB, sampleDebt;
    readonly float[] buf = new float[2048];
    static readonly double[] AttAmp = new double[1024];
    static Opn() { for (int i = 0; i < 1024; i++) AttAmp[i] = Math.Pow(2, -i / 64.2); }

    public Opn(Machine machine)
    {
        m = machine; Regs[7] = 0xFF;
        for (int c = 0; c < 6; c++) { ch[c] = new Ch(); for (int s = 0; s < 4; s++) ch[c].Op[s].Reg = (c < 3 ? 0 : 0x100) + c % 3 + s * 4; }
        for (int i = 0; i < 3; i++) { Regs[0xB4 + i] = 0xC0; Regs[0x1B4 + i] = 0xC0; } // chip reset: both speakers on
    }

    public int In(int port)
    {
        switch (port)
        {
            case 0x188: return status;
            case 0x18A:
                if (addr0 == 0x0E) return 0xFF;      // bits 7-6 = 11: INT5 jumper; joystick lines idle high
                if (addr0 == 0xFF) return 0x01;      // YM2608 ID
                return addr0 < 0x10 ? Regs[addr0] : 0xFF;
            case 0x18C: return status | 0x08;        // extended status: ADPCM ready (BRDY) always set
            default: return 0x00;
        }
    }

    public void Out(int port, int v)
    {
        switch (port)
        {
            case 0x188: addr0 = v; return;
            case 0x18A: Write(addr0, v); return;
            case 0x18C: addr1 = v; return;
            case 0x18E: Write(0x100 | addr1, v); return;
        }
    }

    void Write(int r, int v)
    {
        if (m.TraceOn) m.Trace($"OPN {r:X3}={v:X2}");
        Regs[r] = (byte)v;
        if (r < 0x10) { SsgWrite(r, v); return; }
        if (r >= 0x100 && r <= 0x110) { if (m.TraceOn) m.Log("ADPCM-B register used"); return; }
        switch (r)
        {
            case 0x10: RhythmKey(v); return;
            case 0x27:
                if ((v & 0x10) != 0) status &= ~1;
                if ((v & 0x20) != 0) status &= ~2;
                if ((v & 1) != 0 && timerA <= 0) timerA = PeriodA;
                if ((v & 1) == 0) timerA = 0;
                if ((v & 2) != 0 && timerB <= 0) timerB = PeriodB;
                if ((v & 2) == 0) timerB = 0;
                return;
            case 0x28:
                {
                    int c = v & 3; if (c == 3) return;
                    if ((v & 4) != 0) c += 3;
                    // key-on bits 4..7 = op1, op2, op3, op4; slot index follows register order (op1, op3, op2, op4)
                    ch[c].Op[0].Key((v & 0x10) != 0); ch[c].Op[2].Key((v & 0x20) != 0);
                    ch[c].Op[1].Key((v & 0x40) != 0); ch[c].Op[3].Key((v & 0x80) != 0);
                    return;
                }
        }
    }

    double PeriodA => 72.0 * (1024 - ((Regs[0x24] << 2) | (Regs[0x25] & 3))) / Clock;
    double PeriodB => 1152.0 * (256 - Regs[0x26]) / Clock;

    public void Advance(long instr)
    {
        double dt = (double)instr / Machine.Ips;
        if (timerA > 0 && (timerA -= dt) <= 0)
        {
            timerA += PeriodA; if (timerA <= 0) timerA = PeriodA;
            if ((Regs[0x27] & 4) != 0) { status |= 1; m.Irq(12); }
        }
        if (timerB > 0 && (timerB -= dt) <= 0)
        {
            timerB += PeriodB; if (timerB <= 0) timerB = PeriodB;
            if ((Regs[0x27] & 8) != 0) { status |= 2; m.Irq(12); }
        }
        if (Sink == null) return;
        sampleDebt += dt * Rate;
        while (sampleDebt >= 1)
        {
            int n = Math.Min((int)sampleDebt, buf.Length / 2);
            for (int i = 0; i < n; i++) Sample(out buf[i * 2], out buf[i * 2 + 1]);
            sampleDebt -= n;
            Sink(buf, n);
        }
    }

    // ---------------- FM ----------------
    const double EgPerSample = Clock / 72 / 3 / Rate;   // envelope generator ticks per output sample
    static readonly int[,] Dt = {
        { 0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0 },
        { 0,0,0,0,1,1,1,1,1,1,1,1,2,2,2,2,2,3,3,3,4,4,4,5,5,6,6,7,8,8,8,8 },
        { 1,1,1,1,2,2,2,2,2,3,3,3,4,4,4,5,5,6,6,7,8,8,9,10,11,12,13,14,16,16,16,16 },
        { 2,2,2,2,2,3,3,3,4,4,4,5,5,6,6,7,8,8,9,10,11,12,13,14,16,17,19,20,22,22,22,22 } };
    static readonly double[] LfoHz = { 3.98, 5.56, 6.02, 6.37, 6.88, 9.63, 48.1, 72.2 };
    static readonly double[] AmsUnits = { 0, 15, 63, 126 };                 // 0 / 1.4 / 5.9 / 11.8 dB in 0.09375 dB steps
    static readonly double[] PmsCents = { 0, 3.4, 6.7, 10, 14, 20, 40, 80 };

    sealed class Op
    {
        public double Phase, Att = 1023, Out, Prev; public int Reg;
        public int Stage = 3; // 0 attack, 1 decay, 2 sustain, 3 release
        public bool On;
        public void Key(bool on)
        {
            if (on && !On) { Phase = 0; Stage = 0; }
            else if (!on && On) Stage = 3;
            On = on;
        }
    }
    sealed class Ch { public readonly Op[] Op = { new(), new(), new(), new() }; }
    // slot s (register order op1, op3, op2, op4) of channel c uses register offset bank + c%3 + s*4
    readonly Ch[] ch = new Ch[6];
    double lfoPhase, lfoAm, pmFactor = 1;

    static double RateInc(int r) => r <= 0 ? 0 : (4 + (r & 3)) * Math.Pow(2, Math.Min(r, 63) >> 2) / 16384.0;

    void Sample(out float left, out float right)
    {
        double l = 0, r = 0;
        bool lfoOn = (Regs[0x22] & 8) != 0;
        if (lfoOn) { lfoPhase += LfoHz[Regs[0x22] & 7] / Rate; lfoPhase -= Math.Floor(lfoPhase); }
        double tri = lfoPhase < 0.5 ? lfoPhase * 2 : 2 - lfoPhase * 2;      // 0..1
        bool special = (Regs[0x27] & 0xC0) != 0;
        int channels = (Regs[0x29] & 0x80) != 0 ? 6 : 3;
        for (int c = 0; c < channels; c++)
        {
            int bank = c < 3 ? 0 : 0x100, cc = c % 3;
            int fb = (Regs[bank + 0xB0 + cc] >> 3) & 7, alg = Regs[bank + 0xB0 + cc] & 7, pan = Regs[bank + 0xB4 + cc];
            lfoAm = lfoOn ? AmsUnits[(pan >> 4) & 3] * tri : 0;
            pmFactor = lfoOn ? Math.Pow(2, PmsCents[pan & 7] * (tri * 2 - 1) / 1200) : 1;
            var ops = ch[c].Op;
            for (int s = 0; s < 4; s++)
            {
                int fnum, block;
                if (c == 2 && special && s != 3)
                {
                    int hiReg = s switch { 0 => 0xAD, 1 => 0xAC, _ => 0xAE }; // slot order op1, op3, op2
                    fnum = Regs[hiReg - 4] | ((Regs[hiReg] & 7) << 8); block = (Regs[hiReg] >> 3) & 7;
                }
                else { fnum = Regs[bank + 0xA0 + cc] | ((Regs[bank + 0xA4 + cc] & 7) << 8); block = (Regs[bank + 0xA4 + cc] >> 3) & 7; }
                Tick(ops[s], fnum, block);
            }
            // modulation: operator output in [-1,1] shifts phase by up to 4 cycles (feedback: 2^(fb-7) per summed sample)
            var o1 = ops[0]; var o3 = ops[1]; var o2 = ops[2]; var o4 = ops[3];
            double fbMod = fb == 0 ? 0 : (o1.Out + o1.Prev) * Math.Pow(2, fb - 7);
            double a = Calc(o1, fbMod); o1.Prev = o1.Out; o1.Out = a;
            double b, d, outp;
            switch (alg)
            {
                case 0: b = Calc(o2, a * 4); d = Calc(o3, b * 4); outp = Calc(o4, d * 4); break;
                case 1: d = Calc(o3, (a + Calc(o2, 0)) * 4); outp = Calc(o4, d * 4); break;
                case 2: b = Calc(o2, 0); d = Calc(o3, b * 4); outp = Calc(o4, (a + d) * 4); break;
                case 3: b = Calc(o2, a * 4); d = Calc(o3, 0); outp = Calc(o4, (b + d) * 4); break;
                case 4: b = Calc(o2, a * 4); d = Calc(o3, 0); outp = b + Calc(o4, d * 4); break;
                case 5: outp = Calc(o2, a * 4) + Calc(o3, a * 4) + Calc(o4, a * 4); break;
                case 6: outp = Calc(o2, a * 4) + Calc(o3, 0) + Calc(o4, 0); break;
                default: outp = a + Calc(o2, 0) + Calc(o3, 0) + Calc(o4, 0); break;
            }
            outp = Math.Clamp(outp, -1, 1);
            if ((pan & 0x80) != 0) l += outp;
            if ((pan & 0x40) != 0) r += outp;
        }
        double ssg = SsgSample();
        Rhythm(out double rl, out double rr);
        left = (float)Math.Tanh(l * 0.7 + ssg * 0.5 + rl * 0.9); // soft-saturate instead of hard clipping
        right = (float)Math.Tanh(r * 0.7 + ssg * 0.5 + rr * 0.9);
    }

    void Tick(Op o, int fnum, int block)
    {
        int b = 0x30 + o.Reg;
        int dt = (Regs[b] >> 4) & 7, mul = Regs[b] & 15;
        int kc = (block << 2) | ((fnum >> 9) & 2) | (((fnum & 0x400) != 0 && (fnum & 0x380) != 0) || ((fnum & 0x400) == 0 && (fnum & 0x380) == 0x380) ? 1 : 0);
        double f = ((fnum << block) >> 1);
        if (dt != 0) f += (dt < 4 ? 1 : -1) * Dt[dt & 3, Math.Min(kc, 31)];
        f *= mul == 0 ? 0.5 : mul;
        o.Phase += f * pmFactor * Clock / 72 / 1048576 / Rate;
        o.Phase -= Math.Floor(o.Phase);

        int ks = Regs[0x50 + o.Reg] >> 6, ksr = kc >> (3 - ks);
        int ar = Regs[0x50 + o.Reg] & 31, dr = Regs[0x60 + o.Reg] & 31, sr = Regs[0x70 + o.Reg] & 31;
        int sl = Regs[0x80 + o.Reg] >> 4, rr = Regs[0x80 + o.Reg] & 15;
        double slAtt = sl == 15 ? 992 : sl * 32;
        double steps = EgPerSample;
        switch (o.Stage)
        {
            case 0:
                {
                    int r = ar == 0 ? 0 : Math.Min(63, ar * 2 + ksr);
                    if (r >= 62) o.Att = 0;
                    else o.Att += (-o.Att - 1) * RateInc(r) * steps / 16;
                    if (o.Att <= 0) { o.Att = 0; o.Stage = 1; }
                    break;
                }
            case 1:
                o.Att += RateInc(dr == 0 ? 0 : Math.Min(63, dr * 2 + ksr)) * steps;
                if (o.Att >= slAtt) { o.Att = slAtt; o.Stage = 2; }
                break;
            case 2: o.Att += RateInc(sr == 0 ? 0 : Math.Min(63, sr * 2 + ksr)) * steps; break;
            default: o.Att += RateInc(Math.Min(63, rr * 4 + 2 + ksr)) * steps; break;
        }
        if (o.Att > 1023) o.Att = 1023;
    }

    double Calc(Op o, double mod)
    {
        double att = o.Att + (Regs[0x40 + o.Reg] & 127) * 8;
        if ((Regs[0x60 + o.Reg] & 0x80) != 0) att += lfoAm;   // AM enable bit
        if (att >= 1023) return 0;
        return Math.Sin(2 * Math.PI * (o.Phase + mod)) * AttAmp[(int)att];
    }

    // ---------------- rhythm: BD SD TOP HH TOM RIM, synthesized to approximate the chip's ROM drums ----------------
    // length (s), start / end pitch (Hz, 0 = none), noise mix, noise high-pass
    static readonly (double len, double f0, double f1, double noise, bool hp)[] Kit = {
        (0.06, 130, 50, 0.0, false),   // bass drum
        (0.07, 190, 160, 0.7, false),  // snare
        (0.64, 0, 0, 1.0, true),       // top cymbal
        (0.04, 0, 0, 1.0, true),       // hi-hat
        (0.07, 220, 140, 0.1, false),  // tom
        (0.015, 1700, 1700, 0.0, false) // rim shot
    };
    sealed class Drum { public bool On; public double T, Phase, Prev; }
    readonly Drum[] drums = { new(), new(), new(), new(), new(), new() };
    readonly Random noise = new(1);

    void RhythmKey(int v)
    {
        for (int i = 0; i < 6; i++)
        {
            if ((v & (1 << i)) == 0) continue;
            var d = drums[i];
            if ((v & 0x80) != 0) { d.On = false; continue; }   // dump
            d.On = true; d.T = 0; d.Phase = 0;
        }
    }

    void Rhythm(out double l, out double r)
    {
        l = r = 0;
        int tl = 63 - (Regs[0x11] & 63);
        for (int i = 0; i < 6; i++)
        {
            var d = drums[i];
            if (!d.On) continue;
            var k = Kit[i];
            double env = Math.Exp(-d.T / (k.len / 3));
            double f = k.f0 * Math.Pow(k.f1 / Math.Max(k.f0, 1), Math.Min(d.T / k.len, 1));
            d.Phase += f / Rate;
            double n = noise.NextDouble() * 2 - 1;
            if (k.hp) { double h = n - d.Prev; d.Prev = n; n = h * 0.5; }
            double s = (k.f0 > 0 ? Math.Sin(2 * Math.PI * d.Phase) * (1 - k.noise) : 0) + n * k.noise;
            d.T += 1.0 / Rate;
            if (d.T >= k.len) d.On = false;
            int reg = Regs[0x18 + i];
            double att = (tl + (31 - (reg & 31))) * 0.75;        // dB, same level registers as the chip
            double v = s * env * 0.8 * Math.Pow(10, -att / 20);
            if ((reg & 0x80) != 0) l += v;
            if ((reg & 0x40) != 0) r += v;
        }
    }

    // ---------------- SSG (AY-3-8910 compatible) ----------------
    readonly double[] tonePos = new double[3]; readonly bool[] toneOut = new bool[3];
    double noisePos, envPos; int noiseLfsr = 1; bool noiseOut; int envStep; bool envHold, envAttack;
    void SsgWrite(int r, int v)
    {
        if (r == 0x0D) { envStep = 0; envPos = 0; envHold = false; envAttack = (v & 4) != 0; }
    }
    int EnvLevel() => envAttack ? envStep : 15 - envStep;
    void EnvAdvance()
    {
        if (envHold) return;
        if (++envStep < 16) return;
        int shape = Regs[0x0D] & 15;
        if ((shape & 8) == 0) { envHold = true; envStep = 15; envAttack = false; return; }        // single shot then 0
        if ((shape & 1) != 0) { envHold = true; envStep = 15; if ((shape & 2) != 0) envAttack = !envAttack; return; } // hold
        envStep = 0; if ((shape & 2) != 0) envAttack = !envAttack;                                 // repeat / alternate
    }
    double SsgSample()
    {
        double step = Clock / 64 / Rate; // SSG tone/noise/envelope counters run at fM/64
        int mixer = Regs[7];
        noisePos += step;
        int np = Math.Max(1, Regs[6] & 31);
        while (noisePos >= np) { noisePos -= np; noiseLfsr = (noiseLfsr >> 1) | (((noiseLfsr ^ (noiseLfsr >> 3)) & 1) << 16); noiseOut = (noiseLfsr & 1) != 0; }
        int ep = Math.Max(1, Regs[0x0B] | (Regs[0x0C] << 8));
        envPos += step;
        while (envPos >= ep) { envPos -= ep; EnvAdvance(); }
        double sum = 0;
        for (int c = 0; c < 3; c++)
        {
            int tp = Math.Max(1, Regs[c * 2] | ((Regs[c * 2 + 1] & 15) << 8));
            tonePos[c] += step;
            while (tonePos[c] >= tp / 2.0) { tonePos[c] -= tp / 2.0; toneOut[c] = !toneOut[c]; }
            bool tone = toneOut[c] || (mixer & (1 << c)) != 0, noise = noiseOut || (mixer & (8 << c)) != 0;
            int vr = Regs[8 + c], lvl = (vr & 0x10) != 0 ? EnvLevel() : vr & 15;
            if (lvl == 0) continue;
            double amp = Math.Pow(2, (lvl - 15) / 2.0);
            sum += (tone && noise ? amp : -amp) * 0.5;
        }
        return sum;
    }
}
