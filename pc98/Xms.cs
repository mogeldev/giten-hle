namespace Pc98;

// XMS 2.0 driver (what HIMEM.SYS provided): extended memory blocks kept in host arrays, copied with function 0Bh.
public sealed class Xms
{
    const int TotalKb = 8192;
    readonly Machine m; readonly Cpu c;
    readonly Dictionary<int, byte[]> blocks = new();
    readonly Dictionary<int, int> locks = new();
    int nextHandle = 1;
    public Xms(Machine machine) { m = machine; c = machine.Cpu; }

    int FreeKb => TotalKb - blocks.Values.Sum(b => b.Length / 1024);

    public void Call()
    {
        if (!m.TraceOn) { Dispatch(); return; }
        string before = $"XMS AH={c.AH:X2} BX={c.BX:X4} DX={c.DX:X4}";
        if (c.AH == 0x0B) { int a = c.Lin(Cpu.DS, c.SI); before += $" len={m.Rd16(a + 2):X4}{m.Rd16(a):X4} src={m.Rd16(a + 4)}:{m.Rd16(a + 8):X4}{m.Rd16(a + 6):X4} dst={m.Rd16(a + 10)}:{m.Rd16(a + 14):X4}{m.Rd16(a + 12):X4}"; }
        Dispatch();
        m.Trace(before + $" -> AX={c.AX:X4} BX={c.BX:X4} DX={c.DX:X4}");
    }
    void Dispatch()
    {
        switch (c.AH)
        {
            case 0x00: c.AX = 0x0200; c.BX = 0x0206; c.DX = 0; return;
            case 0x01: c.AX = 0; c.BL = 0x91; return;            // HMA already used by DOS
            case 0x02: c.AX = 0; c.BL = 0x93; return;
            case 0x03: case 0x04: case 0x05: case 0x06: case 0x07: c.AX = 1; return;
            case 0x08: c.AX = (ushort)FreeKb; c.DX = (ushort)FreeKb; c.BL = 0; return;
            case 0x09:
                if (c.DX > FreeKb) { c.AX = 0; c.BL = 0xA0; return; }
                blocks[nextHandle] = new byte[c.DX * 1024]; locks[nextHandle] = 0;
                c.DX = (ushort)nextHandle++; c.AX = 1; return;
            case 0x0A: if (blocks.Remove(c.DX)) c.AX = 1; else { c.AX = 0; c.BL = 0xA2; } return;
            case 0x0B: Move(); return;
            case 0x0C:
                if (!blocks.ContainsKey(c.DX)) { c.AX = 0; c.BL = 0xA2; return; }
                // shortcut: lock returns a fake linear address; nothing in real mode can dereference it directly.
                locks[c.DX]++; c.BX = 0; c.DX = (ushort)(0x10 + c.DX * 0x80); c.AX = 1; return;
            case 0x0D: if (locks.ContainsKey(c.DX)) { locks[c.DX] = Math.Max(0, locks[c.DX] - 1); c.AX = 1; } else { c.AX = 0; c.BL = 0xA2; } return;
            case 0x0E:
                if (!blocks.TryGetValue(c.DX, out var b)) { c.AX = 0; c.BL = 0xA2; return; }
                c.BH = locks[c.DX]; c.BL = 32; c.DX = (ushort)(b.Length / 1024); c.AX = 1; return;
            case 0x0F:
                {
                    if (!blocks.TryGetValue(c.DX, out var ob)) { c.AX = 0; c.BL = 0xA2; return; }
                    if (c.BX * 1024 - ob.Length > FreeKb * 1024) { c.AX = 0; c.BL = 0xA0; return; }
                    var nb = new byte[c.BX * 1024]; Array.Copy(ob, nb, Math.Min(ob.Length, nb.Length)); blocks[c.DX] = nb; c.AX = 1; return;
                }
            case 0x10: c.AX = 0; c.BL = 0xB1; c.DX = 0; return;     // no UMBs
            case 0x11: case 0x12: c.AX = 0; c.BL = 0xB2; return;
        }
        m.Log($"XMS AH={c.AH:X2}");
        c.AX = 0; c.BL = 0x80;
    }

    void Move()
    {
        int a = c.Lin(Cpu.DS, c.SI);
        uint len = (uint)(m.Rd16(a) | (m.Rd16(a + 2) << 16));
        int sh = m.Rd16(a + 4), dh = m.Rd16(a + 10);
        uint so = (uint)(m.Rd16(a + 6) | (m.Rd16(a + 8) << 16)), dof = (uint)(m.Rd16(a + 12) | (m.Rd16(a + 14) << 16));
        byte[] sb = null, db = null;
        if (sh != 0 && !blocks.TryGetValue(sh, out sb)) { c.AX = 0; c.BL = 0xA3; return; }
        if (dh != 0 && !blocks.TryGetValue(dh, out db)) { c.AX = 0; c.BL = 0xA5; return; }
        if ((sb != null && so + len > sb.Length) || (db != null && dof + len > db.Length)) { c.AX = 0; c.BL = 0xA7; return; }
        int sLin = sh == 0 ? (int)(((so >> 16) << 4) + (so & 0xFFFF)) : 0, dLin = dh == 0 ? (int)(((dof >> 16) << 4) + (dof & 0xFFFF)) : 0;
        for (uint i = 0; i < len; i++)
        {
            int v = sb != null ? sb[so + i] : m.Rd8(sLin + (int)i);
            if (db != null) db[dof + i] = (byte)v; else m.Wr8(dLin + (int)i, v);
        }
        c.AX = 1;
    }
}
