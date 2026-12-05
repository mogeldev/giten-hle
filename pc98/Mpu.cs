namespace Pc98;

// Roland MPU-401 as the PC-98 MPU-PC98 (data E0D0h, status/command E0D2h, IRQ6). Implements the slice of
// "intelligent mode" MIDE.DRV uses: command ACKs, want-to-send-data passthrough, tempo/timebase and
// clock-to-host ticks (FDh). UART mode (3Fh) is accepted too.
public sealed class Mpu
{
    readonly Machine m;
    readonly Queue<int> rx = new();
    public bool Enabled = true;
    public Action<int, int, int> Short;   // status, data1, data2
    public Action<byte[]> Long;           // complete F0..F7 sysex
    public int Messages;                  // count of MIDI messages sent (for headless checks)
    int param, tempo, timebase, cthRate, cthCount; bool cth, uart, wsd; // wsd: one message after D0-D7/DF
    double tickPos;
    // MIDI byte-stream parser state
    int status, need, n, d0; List<byte> sysex;

    public Mpu(Machine machine) { m = machine; Reset(); }

    void Reset() { rx.Clear(); m.IrqOff(6); param = 0; tempo = 100; timebase = 120; cthRate = 15; cth = false; uart = wsd = false; status = 0; sysex = null; }

    void Push(int b) { if (rx.Count < 64) rx.Enqueue(b); m.Irq(6); }

    public int In(int port)
    {
        if (!Enabled) return 0xFF;
        if (port == 0xE0D2) return rx.Count > 0 ? 0x00 : 0x80; // bit7 = no data for host, bit6 = busy (never)
        if (rx.Count == 0) return 0xFF;
        int b = rx.Dequeue();
        if (rx.Count > 0) m.Irq(6); else m.IrqOff(6); // level-like: IRQ stays up while data is pending
        return b;
    }

    public void Out(int port, int v)
    {
        if (!Enabled) return;
        if (port == 0xE0D0) { if (param != 0) Param(v); else if (uart || wsd) MidiByte(v); return; } // other stray data is dropped, as on the real MPU
        switch (v)
        {
            case 0xFF: Reset(); break;
            case 0x3F: uart = true; break;
            case >= 0xD0 and <= 0xD7: case 0xDF: wsd = true; n = 0; break;
            case 0x94: cth = false; break;
            case 0x95: cth = true; cthCount = 0; break;
            case >= 0xC2 and <= 0xC8: timebase = 48 + (v - 0xC2) * 24; break;
            case 0xE0: case 0xE7: param = v; break;
        }
        Push(0xFE); // ACK
    }

    void Param(int v)
    {
        if (param == 0xE0) tempo = Math.Max(v, 8);
        else cthRate = Math.Max(v >> 2, 1); // E7: rate in quarter-clocks
        param = 0;
    }

    public void Advance(long instr)
    {
        if (!Enabled || !cth) return;
        tickPos += instr * (tempo * timebase / 60.0) / Machine.Ips;
        for (; tickPos >= 1; tickPos--)
            if (++cthCount >= cthRate) { cthCount = 0; Push(0xFD); }
    }

    void MidiByte(int b)
    {
        if (sysex != null) { sysex.Add((byte)b); if (b == 0xF7) { Long?.Invoke(sysex.ToArray()); sysex = null; Messages++; wsd = false; } return; }
        if (b == 0xF0) { sysex = new() { 0xF0 }; return; }
        if (b >= 0xF8) return;                                    // realtime: ignore
        if (b >= 0x80) { status = b < 0xF0 ? b : 0; n = 0; need = (b & 0xE0) == 0xC0 ? 1 : 2; return; }
        if (status == 0) return;
        if (n == 0) d0 = b;
        if (++n < need) return;
        n = 0; Messages++; wsd = false;
        Send(status, d0, need == 2 ? b : 0);
    }

    void Send(int st, int a, int b)
    {
        Short?.Invoke(st, a, b);
        // MIDE.DRV silences with Omni Off / All Notes Off, which a Roland SC-55 treats as "everything off" but
        // the Windows GS synth does not (notes held by the sustain pedal keep ringing). Do what the SC-55 does.
        if ((st & 0xF0) == 0xB0 && a >= 0x7B) { Short?.Invoke(st, 0x40, 0); Short?.Invoke(st, 0x78, 0); }
    }
}
