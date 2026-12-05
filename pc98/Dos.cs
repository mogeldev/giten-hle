using System.Text;

namespace Pc98;

// High-level MS-DOS 6.2 (NEC): INT 21h file/memory/process services mapped onto a host folder per drive.
public sealed class Dos
{
    const int DataSeg = 0x0060;          // our DOS data: LoL, DBCS table, driver request header, init stack
    const int LoL = 0x0010, Dbcs = 0x0080, Req = 0x0100, CmdLine = 0x0140, InitStack = 0x0800;
    const int FirstDriverSeg = 0x0100;
    readonly Machine m; readonly Cpu c;
    readonly Dictionary<char, string> drives = new();
    readonly Dictionary<char, string> cwd = new();
    char curDrive = 'C';
    readonly Dictionary<int, FileH> handles = new();
    readonly Dictionary<int, (List<string> list, int idx)> searches = new();
    int dta, psp, lastError, firstMcb;
    int nextDriverSeg = FirstDriverSeg, lastDriverHdr;
    readonly List<(string name, int seg)> devices = new();
    static readonly Encoding Sjis;
    static Dos() { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); Sjis = Encoding.GetEncoding(932); }

    sealed class FileH { public FileStream Fs; public string Device; public int Refs = 1; public int DevSeg; }

    public Dos(Machine machine)
    {
        m = machine; c = machine.Cpu; Con = new Console98(machine);
        for (int i = 0; i < 5; i++) handles[i] = new FileH { Device = i == 3 ? "AUX" : i == 4 ? "PRN" : "CON" };
        int d = DataSeg << 4;
        // List of lists: NUL device header at +22h, device chain starts there
        m.Wr16(d + LoL + 0x22, 0xFFFF); m.Wr16(d + LoL + 0x24, 0xFFFF); m.Wr16(d + LoL + 0x26, 0x8004);
        Encoding.ASCII.GetBytes("NUL     ").CopyTo(m.Mem, d + LoL + 0x2C);
        lastDriverHdr = d + LoL + 0x22;
        byte[] dbcs = { 0x81, 0x9F, 0xE0, 0xFC, 0, 0 };
        dbcs.CopyTo(m.Mem, d + Dbcs);
    }

    public void Mount(char drive, string hostDir) { drives[drive] = hostDir; cwd[drive] = ""; }
    public void SetCwd(string dosDir) { string f = FullDos(dosDir); curDrive = f[0]; cwd[f[0]] = f[3..]; }

    // ---------------- loading ----------------
    public bool LoadDriver(string dosPath, string args)
    {
        string host = HostPath(dosPath);
        if (host == null || !File.Exists(host)) { m.Log($"driver not found {dosPath}"); return false; }
        byte[] img = File.ReadAllBytes(host);
        int seg = nextDriverSeg, a = seg << 4;
        img.CopyTo(m.Mem, a);
        int d = DataSeg << 4;
        string line = dosPath + " " + args + "\r\n";
        var lb = Encoding.ASCII.GetBytes(line); lb.CopyTo(m.Mem, d + CmdLine); m.Mem[d + CmdLine + lb.Length] = 0;
        Array.Clear(m.Mem, d + Req, 0x20);
        m.Mem[d + Req] = 0x17; m.Mem[d + Req + 2] = 0;
        m.Wr16(d + Req + 0x0E, 0); m.Wr16(d + Req + 0x10, 0xA000);
        m.Wr16(d + Req + 0x12, CmdLine); m.Wr16(d + Req + 0x14, DataSeg);
        m.Mem[d + Req + 0x16] = 2;
        c.S[Cpu.SS] = DataSeg; c.SP = InitStack;
        c.S[Cpu.ES] = DataSeg; c.BX = Req; c.S[Cpu.DS] = (ushort)seg;
        m.CallFar(seg, m.Rd16(a + 6));
        c.S[Cpu.ES] = DataSeg; c.BX = Req;
        m.CallFar(seg, m.Rd16(a + 8));
        int status = m.Rd16(d + Req + 3);
        int end = (m.Rd16(d + Req + 0x10) << 4) + m.Rd16(d + Req + 0x0E);
        m.Log($"driver {dosPath}: status {status:X4} end {m.Rd16(d + Req + 0x10):X4}:{m.Rd16(d + Req + 0x0E):X4}");
        if ((status & 0x8000) != 0 || end <= a) return false;
        // link into device chain
        m.Wr16(a, 0xFFFF); m.Wr16(a + 2, 0xFFFF);
        m.Wr16(lastDriverHdr, 0); m.Wr16(lastDriverHdr + 2, seg); lastDriverHdr = a;
        devices.Add((Encoding.ASCII.GetString(m.Mem, a + 10, 8).Trim().ToUpperInvariant(), seg));
        nextDriverSeg = (end + 15) >> 4;
        return true;
    }

    public void Exec(string dosPath, string tail)
    {
        string host = HostPath(dosPath);
        byte[] f = File.ReadAllBytes(host);
        firstMcb = nextDriverSeg;
        WriteMcb(firstMcb, 'Z', 0, 0xA000 - firstMcb - 1);
        m.Wr16((DataSeg << 4) + LoL - 2, firstMcb);
        // environment
        string env = "PATH=A:\\\0PROMPT=$p$g\0COMSPEC=A:\\COMMAND.COM\0\0";
        var eb = new List<byte>(Sjis.GetBytes(env)); eb.Add(1); eb.Add(0); eb.AddRange(Sjis.GetBytes(dosPath.ToUpperInvariant())); eb.Add(0);
        int envSeg = Alloc((eb.Count + 15) >> 4, out _);
        eb.ToArray().CopyTo(m.Mem, envSeg << 4);
        int hdr = f[8] | (f[9] << 8), pages = f[4] | (f[5] << 8), last = f[2] | (f[3] << 8);
        int imageLen = (last == 0 ? pages * 512 : (pages - 1) * 512 + last) - hdr * 16;
        int minAlloc = f[0x0A] | (f[0x0B] << 8);
        int need = 0x10 + ((imageLen + 15) >> 4) + minAlloc;
        psp = Alloc(0xFFFF, out int largest);
        psp = Alloc(largest, out _);
        if (psp < 0 || largest < need) throw new Exception("not enough memory for program");
        m.Wr16(((psp - 1) << 4) + 1, psp); m.Wr16(((envSeg - 1) << 4) + 1, psp);
        int load = psp + 0x10;
        Array.Copy(f, hdr * 16, m.Mem, load << 4, Math.Min(imageLen, f.Length - hdr * 16));
        int nrel = f[6] | (f[7] << 8), relOff = f[0x18] | (f[0x19] << 8);
        for (int i = 0; i < nrel; i++)
        {
            int o = relOff + i * 4, ro = f[o] | (f[o + 1] << 8), rs = f[o + 2] | (f[o + 3] << 8);
            int a = ((load + rs) << 4) + ro;
            m.Wr16(a, m.Rd16(a) + load);
        }
        BuildPsp(psp, envSeg, psp + largest, tail);
        dta = (psp << 4) + 0x80;
        c.S[Cpu.SS] = (ushort)(load + (f[0x0E] | (f[0x0F] << 8))); c.SP = (ushort)(f[0x10] | (f[0x11] << 8));
        c.S[Cpu.CS] = (ushort)(load + (f[0x16] | (f[0x17] << 8))); c.IP = (ushort)(f[0x14] | (f[0x15] << 8));
        c.S[Cpu.DS] = c.S[Cpu.ES] = (ushort)psp;
        c.AX = 0; c.BX = 0; c.CX = 0xFF; c.DX = (ushort)psp; c.SI = c.IP; c.DI = c.SP; c.BP = 0x91C;
        c.Flags = 0x202;
    }

    void BuildPsp(int seg, int envSeg, int top, string tail)
    {
        int a = seg << 4;
        Array.Clear(m.Mem, a, 256);
        m.Mem[a] = 0xCD; m.Mem[a + 1] = 0x20;
        m.Wr16(a + 2, top);
        for (int i = 0; i < 3; i++) { m.Wr16(a + 0x0A + i * 4, m.Rd16((0x22 + i) * 4)); m.Wr16(a + 0x0C + i * 4, m.Rd16((0x22 + i) * 4 + 2)); }
        m.Wr16(a + 0x16, seg);
        for (int i = 0; i < 20; i++) m.Mem[a + 0x18 + i] = (byte)(i < 5 ? i : 0xFF);
        m.Wr16(a + 0x2C, envSeg);
        m.Wr16(a + 0x32, 20); m.Wr16(a + 0x34, 0x18); m.Wr16(a + 0x36, seg);
        m.Mem[a + 0x50] = 0xCD; m.Mem[a + 0x51] = 0x21; m.Mem[a + 0x52] = 0xCB;
        for (int i = 0; i < 11; i++) { m.Mem[a + 0x5D + i] = 0x20; m.Mem[a + 0x6D + i] = 0x20; }
        var tb = Sjis.GetBytes(tail);
        m.Mem[a + 0x80] = (byte)tb.Length; tb.CopyTo(m.Mem, a + 0x81); m.Mem[a + 0x81 + tb.Length] = 0x0D;
    }

    // ---------------- memory (real MCB chain) ----------------
    void WriteMcb(int seg, char type, int owner, int size)
    {
        int a = seg << 4; m.Mem[a] = (byte)type; m.Wr16(a + 1, owner); m.Wr16(a + 3, size);
        if (owner == 0) Array.Clear(m.Mem, a + 8, 8);
    }
    void Coalesce()
    {
        for (int s = firstMcb; ;)
        {
            int a = s << 4; if (m.Mem[a] == 'Z') break;
            int nx = s + m.Rd16(a + 3) + 1, na = nx << 4;
            if (m.Rd16(a + 1) == 0 && m.Rd16(na + 1) == 0) { m.Wr16(a + 3, m.Rd16(a + 3) + m.Rd16(na + 3) + 1); m.Mem[a] = m.Mem[na]; continue; }
            s = nx;
        }
    }
    int Alloc(int paras, out int largest)
    {
        Coalesce(); largest = 0;
        for (int s = firstMcb; ;)
        {
            int a = s << 4; int size = m.Rd16(a + 3); char t = (char)m.Mem[a];
            if (t != 'M' && t != 'Z') { m.Log("MCB chain corrupted"); return -1; }
            if (m.Rd16(a + 1) == 0)
            {
                if (size >= paras)
                {
                    if (size > paras) { WriteMcb(s + paras + 1, t, 0, size - paras - 1); m.Mem[a] = (byte)'M'; }
                    m.Wr16(a + 1, psp == 0 ? 8 : psp); m.Wr16(a + 3, paras);
                    return s + 1;
                }
                largest = Math.Max(largest, size);
            }
            if (t == 'Z') return -1;
            s += size + 1;
        }
    }
    bool Resize(int seg, int paras, out int max)
    {
        Coalesce();
        int s = seg - 1, a = s << 4, size = m.Rd16(a + 3); char t = (char)m.Mem[a];
        max = size;
        if (t == 'M') { int na = (s + size + 1) << 4; if (m.Rd16(na + 1) == 0) max = size + m.Rd16(na + 3) + 1; }
        // DOS 2.1-6.x: a failed grow still enlarges the block as far as possible (C runtimes rely on this)
        if (paras > max) { if (max > size) Resize(seg, max, out _); return false; }
        if (paras == size) return true;
        if (max > size) { t = (char)m.Mem[(s + size + 1) << 4]; }
        m.Wr16(a + 3, paras);
        if (paras < max) { WriteMcb(s + paras + 1, t, 0, max - paras - 1); m.Mem[a] = (byte)'M'; }
        else m.Mem[a] = (byte)t;
        return true;
    }

    // ---------------- paths ----------------
    string ReadStr(int seg, int off)
    {
        var b = new List<byte>();
        for (int i = 0; i < 128; i++) { int v = m.Rd8((seg << 4) + ((off + i) & 0xFFFF)); if (v == 0) break; b.Add((byte)v); }
        return Sjis.GetString(b.ToArray());
    }
    string FullDos(string p)
    {
        p = p.Trim().Replace('/', '\\');
        char drv = curDrive;
        if (p.Length >= 2 && p[1] == ':') { drv = char.ToUpperInvariant(p[0]); p = p[2..]; }
        string baseDir = p.StartsWith('\\') ? "" : (cwd.TryGetValue(drv, out var cd) ? cd : "");
        var parts = new List<string>(baseDir.Split('\\', StringSplitOptions.RemoveEmptyEntries));
        foreach (var part in p.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); continue; }
            parts.Add(part.ToUpperInvariant());
        }
        return drv + ":\\" + string.Join('\\', parts);
    }
    string HostPath(string dosPath)
    {
        string f = FullDos(dosPath);
        if (!drives.TryGetValue(f[0], out var root)) return null;
        // Build the host path part by part (Linux uses '/'); DOS names ignore case, Linux file names don't.
        string h = root;
        foreach (var part in f[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            string next = Path.Combine(h, part);
            if (!OperatingSystem.IsWindows() && !Path.Exists(next) && Directory.Exists(h))
                next = Directory.EnumerateFileSystemEntries(h).FirstOrDefault(e => string.Equals(Path.GetFileName(e), part, StringComparison.OrdinalIgnoreCase)) ?? next;
            h = next;
        }
        return h;
    }
    static string DevName(string p)
    {
        // DOS ignores trailing blanks and any extension when matching device names
        return Path.GetFileNameWithoutExtension(p.Replace('\\', '/').Split('/')[^1].Trim()).Trim().ToUpperInvariant();
    }

    // ---------------- INT dispatch ----------------
    void Ok() => c.SetF(Cpu.CF, false);
    void Err(int code) { lastError = code; c.AX = (ushort)code; c.SetF(Cpu.CF, true); }

    public void Handle(int n)
    {
        switch (n)
        {
            case 0x20: Exit(0); return;
            case 0x27: Exit(0); return;
            case 0x29: Con.Put(c.AL); return;
            case 0x2F:
                if (c.AX == 0x4300) { c.AL = 0x80; return; } // XMS present
                if (c.AX == 0x4310) { c.S[Cpu.ES] = Bios.StubSeg; c.BX = Bios.XmsEntry; return; }
                if (c.AX == 0x1600 || c.AH == 0x11) { c.AL = 0; return; }
                m.Log($"INT 2F AX={c.AX:X4}"); return;
            case 0xDC: IntDC(); return;
        }
        if (!trace) { Int21(); return; }
        string before = $"21 AH={c.AH:X2} AL={c.AL:X2} BX={c.BX:X4} CX={c.CX:X4} DX={c.DX:X4} DS={c.S[Cpu.DS]:X4}";
        if (c.AH is 0x3C or 0x3D or 0x41 or 0x43 or 0x4E or 0x5A or 0x3B or 0x39) before += " '" + ReadStr(c.S[Cpu.DS], c.DX) + "'";
        Int21();
        m.Trace(before + $" -> AX={c.AX:X4} BX={c.BX:X4} DX={c.DX:X4} CF={(c.GetF(Cpu.CF) ? 1 : 0)}");
    }

    void Exit(int code)
    {
        m.Fatal = $"program exited with code {code}"; m.Stop = true;
        if (trace)
        {
            var sb = new StringBuilder("stack:");
            for (int i = 0; i < 48; i++) sb.Append($" {c.Rd16(Cpu.SS, c.SP + i * 2):X4}");
            m.Trace(sb.ToString()); m.Trace($"BP={c.BP:X4} SS={c.S[Cpu.SS]:X4} SP={c.SP:X4}");
            if (c.History != null) m.Trace("history: " + c.DumpHistory(200000));
        }
    }

    public readonly Console98 Con;
    readonly bool trace = Environment.GetEnvironmentVariable("PC98_TRACE") != null;

    void Int21()
    {
        int ah = c.AH;
        switch (ah)
        {
            case 0x00: Exit(0); return;
            case 0x01: case 0x07: case 0x08:
                if (!m.Bios.KeyAvailable) { m.Bios.Retry(); return; }
                c.AL = m.Bios.GetKey() & 0xFF; if (ah == 0x01) Con.Put(c.AL); return;
            case 0x02: Con.Put(c.DL); return;
            case 0x06:
                if (c.DL != 0xFF) { Con.Put(c.DL); return; }
                if (m.Bios.KeyAvailable) { c.AL = m.Bios.GetKey() & 0xFF; c.SetF(Cpu.ZF, false); } else { c.AL = 0; c.SetF(Cpu.ZF, true); }
                return;
            case 0x09: for (int i = 0; i < 4096; i++) { int ch = c.Rd8(Cpu.DS, c.DX + i); if (ch == '$') break; Con.Put(ch); } return;
            case 0x0B: c.AL = m.Bios.KeyAvailable ? 0xFF : 0; return;
            case 0x0C:
                while (m.Bios.KeyAvailable) m.Bios.GetKey();
                if (c.AL is 1 or 6 or 7 or 8) { c.AH = c.AL; Int21(); }
                return;
            case 0x0D: return;
            case 0x0E: if (drives.ContainsKey((char)('A' + c.DL))) curDrive = (char)('A' + c.DL); c.AL = 26; return;
            case 0x19: c.AL = curDrive - 'A'; return;
            case 0x1A: dta = c.Lin(Cpu.DS, c.DX); return;
            case 0x25: m.Wr16(c.AL * 4, c.DX); m.Wr16(c.AL * 4 + 2, c.S[Cpu.DS]); return;
            case 0x2A: { var t = DateTime.Now; c.CX = (ushort)t.Year; c.DH = t.Month; c.DL = t.Day; c.AL = (int)t.DayOfWeek; return; }
            case 0x2B: case 0x2D: c.AL = 0; return;
            case 0x2C: { var t = DateTime.Now; c.CH = t.Hour; c.CL = t.Minute; c.DH = t.Second; c.DL = t.Millisecond / 10; return; }
            case 0x2F: c.S[Cpu.ES] = (ushort)(dta >> 4); c.BX = (ushort)(dta & 0xF); return;
            case 0x30: c.AX = 0x1406; c.BX = 0; c.CX = 0; return;
            case 0x33:
                if (c.AL == 0) c.DL = 0; else if (c.AL == 5) c.DL = 3;
                else if (c.AL == 6) { c.BX = 0x1406; c.DX = 0x1000; }
                return;
            case 0x35: c.BX = (ushort)m.Rd16(c.AL * 4); c.S[Cpu.ES] = (ushort)m.Rd16(c.AL * 4 + 2); return;
            case 0x36: c.AX = 8; c.BX = 0x2000; c.CX = 1024; c.DX = 0x3B00; return;
            case 0x37: c.DL = '/'; c.AL = 0; return;
            case 0x38: for (int i = 0; i < 34; i++) c.Wr8(Cpu.DS, c.DX + i, 0); c.BX = 81; Ok(); return;
            case 0x39: { var h = HostPath(ReadStr(c.S[Cpu.DS], c.DX)); if (h == null) { Err(3); return; } Directory.CreateDirectory(h); Ok(); return; }
            case 0x3A: Err(5); return;
            case 0x3B:
                {
                    string f = FullDos(ReadStr(c.S[Cpu.DS], c.DX)); var h = HostPath(f);
                    if (h == null || !Directory.Exists(h)) { Err(3); return; }
                    cwd[f[0]] = f[3..]; Ok(); return;
                }
            case 0x3C: case 0x5B: Open(ReadStr(c.S[Cpu.DS], c.DX), 2, true, ah == 0x5B); return;
            case 0x3D: Open(ReadStr(c.S[Cpu.DS], c.DX), c.AL & 7, false, false); return;
            case 0x3E:
                if (!handles.TryGetValue(c.BX, out var hc)) { Err(6); return; }
                handles.Remove(c.BX); if (--hc.Refs == 0) hc.Fs?.Dispose(); Ok(); return;
            case 0x3F: Read(); return;
            case 0x40: Write(); return;
            case 0x41: { var h = HostPath(ReadStr(c.S[Cpu.DS], c.DX)); if (h == null || !File.Exists(h)) { Err(2); return; } File.Delete(h); Ok(); return; }
            case 0x42:
                {
                    if (!handles.TryGetValue(c.BX, out var h)) { Err(6); return; }
                    if (h.Fs == null) { c.AX = 0; c.DX = 0; Ok(); return; }
                    long off = (int)((c.CX << 16) | c.DX);
                    long p = c.AL switch { 0 => off, 1 => h.Fs.Position + off, _ => h.Fs.Length + off };
                    if (p < 0) { Err(0x19); return; }
                    h.Fs.Position = p; c.AX = (ushort)p; c.DX = (ushort)(p >> 16); Ok(); return;
                }
            case 0x43:
                {
                    var h = HostPath(ReadStr(c.S[Cpu.DS], c.DX));
                    if (h == null) { Err(3); return; }
                    if (Directory.Exists(h)) { c.CX = 0x10; Ok(); return; }
                    if (!File.Exists(h)) { Err(2); return; }
                    c.CX = 0x20; Ok(); return;
                }
            case 0x44: Ioctl(); return;
            case 0x45: case 0x46:
                {
                    if (!handles.TryGetValue(c.BX, out var h)) { Err(6); return; }
                    int nh = ah == 0x46 ? c.CX : FreeHandle();
                    if (nh < 0) { Err(4); return; }
                    if (ah == 0x46 && handles.TryGetValue(nh, out var old)) { if (--old.Refs == 0) old.Fs?.Dispose(); }
                    h.Refs++; handles[nh] = h; c.AX = (ushort)nh; Ok(); return;
                }
            case 0x47:
                {
                    char drv = c.DL == 0 ? curDrive : (char)('A' + c.DL - 1);
                    var b = Sjis.GetBytes((cwd.TryGetValue(drv, out var cd) ? cd : "") + "\0");
                    for (int i = 0; i < b.Length; i++) c.Wr8(Cpu.DS, c.SI + i, b[i]);
                    c.AX = 0x0100; Ok(); return;
                }
            case 0x48: { int s = Alloc(c.BX, out int lg); if (s < 0) { Err(8); c.BX = (ushort)lg; } else { c.AX = (ushort)s; Ok(); } return; }
            case 0x49:
                {
                    int a = (c.S[Cpu.ES] - 1) << 4;
                    if (m.Mem[a] != 'M' && m.Mem[a] != 'Z') { Err(9); return; }
                    m.Wr16(a + 1, 0); Ok(); return;
                }
            case 0x4A: { if (Resize(c.S[Cpu.ES], c.BX, out int max)) Ok(); else { Err(8); c.BX = (ushort)max; } return; }
            case 0x4B: m.Log($"EXEC {ReadStr(c.S[Cpu.DS], c.DX)} AL={c.AL}"); Err(2); return;
            case 0x4C: Exit(c.AL); return;
            case 0x4D: c.AX = 0; return;
            case 0x4E: FindFirst(); return;
            case 0x4F: FindNext(); return;
            case 0x50: psp = c.BX; return;
            case 0x51: case 0x62: c.BX = (ushort)psp; return;
            case 0x52: c.S[Cpu.ES] = DataSeg; c.BX = LoL; return; // ES:[BX-2] = first MCB, ES:BX+22h = NUL device
            case 0x54: c.AL = 0; return;
            case 0x56:
                {
                    var a = HostPath(ReadStr(c.S[Cpu.DS], c.DX)); var b = HostPath(ReadStr(c.S[Cpu.ES], c.DI));
                    if (a == null || b == null || !File.Exists(a)) { Err(2); return; }
                    File.Move(a, b); Ok(); return;
                }
            case 0x57:
                {
                    if (!handles.TryGetValue(c.BX, out var h)) { Err(6); return; }
                    if (c.AL == 0) { var t = h.Fs != null ? File.GetLastWriteTime(h.Fs.Name) : DateTime.Now; c.CX = (ushort)((t.Hour << 11) | (t.Minute << 5) | (t.Second / 2)); c.DX = (ushort)(((t.Year - 1980) << 9) | (t.Month << 5) | t.Day); }
                    Ok(); return;
                }
            case 0x58: if (c.AL == 0 || c.AL == 2) c.AX = 0; Ok(); return;
            case 0x59: c.AX = (ushort)lastError; c.BX = 0x0101; c.CH = 1; return;
            case 0x5A:
                {
                    string dir = ReadStr(c.S[Cpu.DS], c.DX), name;
                    var hd = HostPath(dir.EndsWith('\\') || dir.Length == 0 ? dir : dir + "\\");
                    if (hd == null || !Directory.Exists(hd)) { Err(3); return; }
                    int k = 0; do name = $"TMP{k++:X5}"; while (File.Exists(Path.Combine(hd, name)));
                    string full = (dir.Length == 0 || dir.EndsWith('\\') ? dir : dir + "\\") + name;
                    var nb = Sjis.GetBytes(full + "\0");
                    for (int i = 0; i < nb.Length; i++) c.Wr8(Cpu.DS, c.DX + i, nb[i]);
                    Open(full, 2, true, false); return;
                }
            case 0x5C: Ok(); return;
            case 0x63: if (c.AL == 0) { c.S[Cpu.DS] = DataSeg; c.SI = Dbcs; c.AL = 0; Ok(); } else Err(1); return;
            case 0x66: c.BX = 932; c.DX = 932; Ok(); return;
            case 0x67: case 0x68: Ok(); return;
            case 0x6C:
                {
                    int mode = c.BX & 7, act = c.DX; string name = ReadStr(c.S[Cpu.DS], c.SI);
                    var h = HostPath(name); bool exists = h != null && File.Exists(h);
                    if (exists && (act & 0x0F) == 1) { Open(name, mode, false, false); c.CX = 1; }
                    else if (exists && (act & 0x0F) == 2) { Open(name, 2, true, false); c.CX = 3; }
                    else if (!exists && (act & 0xF0) == 0x10) { Open(name, 2, true, false); c.CX = 2; }
                    else Err(exists ? 0x50 : 2);
                    return;
                }
        }
        m.Log($"INT 21 AH={ah:X2} AL={c.AL:X2} at {c.Rd16(Cpu.SS, c.SP + 2):X4}:{c.Rd16(Cpu.SS, c.SP):X4}");
        Err(1);
    }

    // Character device read (4) / write (8) through the driver's strategy + interrupt entry points.
    int DevIo(int seg, int cmd, int bufSeg, int bufOff, int count)
    {
        int d = DataSeg << 4, a = seg << 4;
        var saved = (ushort[])c.R.Clone(); var savedS = (ushort[])c.S.Clone(); int flags = c.Flags;
        Array.Clear(m.Mem, d + Req, 0x20);
        m.Mem[d + Req] = 0x16; m.Mem[d + Req + 2] = (byte)cmd;
        m.Wr16(d + Req + 0x0E, bufOff); m.Wr16(d + Req + 0x10, bufSeg); m.Wr16(d + Req + 0x12, count);
        // NMUSE's strategy routine stores ES:BX through DS without a CS override, so enter with DS = driver segment
        c.S[Cpu.ES] = DataSeg; c.BX = Req; c.S[Cpu.DS] = (ushort)seg;
        m.CallFar(seg, m.Rd16(a + 6));
        c.S[Cpu.ES] = DataSeg; c.BX = Req; c.S[Cpu.DS] = (ushort)seg;
        m.CallFar(seg, m.Rd16(a + 8));
        int done = m.Rd16(d + Req + 0x12), status = m.Rd16(d + Req + 3);
        Array.Copy(saved, c.R, 8); Array.Copy(savedS, c.S, 4); c.Flags = flags;
        if (m.TraceOn) m.Trace($"DEV {seg:X4} cmd {cmd} count {count} -> {done} status {status:X4} data " + Convert.ToHexString(m.Mem, (bufSeg << 4) + bufOff, Math.Min(count, 16)));
        return (status & 0x8000) != 0 ? 0 : done;
    }

    int FreeHandle() { for (int i = 5; i < 255; i++) if (!handles.ContainsKey(i)) return i; return -1; }

    void Open(string name, int mode, bool create, bool mustBeNew)
    {
        string dev = DevName(name);
        int nh = FreeHandle(); if (nh < 0) { Err(4); return; }
        if (dev is "CON" or "NUL" or "AUX" or "PRN" or "CLOCK$") { handles[nh] = new FileH { Device = dev }; c.AX = (ushort)nh; Ok(); return; }
        foreach (var (dn, seg) in devices)
            if (dn == dev) { handles[nh] = new FileH { Device = dn, DevSeg = seg }; c.AX = (ushort)nh; Ok(); return; }
        var h = HostPath(name);
        if (h == null) { Err(3); return; }
        if (!Directory.Exists(Path.GetDirectoryName(h))) { Err(3); return; }
        try
        {
            FileStream fs;
            if (create)
            {
                if (mustBeNew && File.Exists(h)) { Err(0x50); return; }
                fs = new FileStream(h, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite);
            }
            else
            {
                if (!File.Exists(h)) { Err(2); return; }
                fs = new FileStream(h, FileMode.Open, mode == 0 ? FileAccess.Read : FileAccess.ReadWrite, FileShare.ReadWrite);
            }
            handles[nh] = new FileH { Fs = fs }; c.AX = (ushort)nh; Ok();
        }
        catch (Exception e) { m.Log($"open {name}: {e.Message}"); Err(5); }
    }

    void Read()
    {
        if (!handles.TryGetValue(c.BX, out var h)) { Err(6); return; }
        int n = c.CX, a = c.Lin(Cpu.DS, c.DX);
        if (h.DevSeg != 0) { c.AX = (ushort)DevIo(h.DevSeg, 4, c.S[Cpu.DS], c.DX, n); Ok(); return; }
        if (h.Fs == null)
        {
            if (h.Device == "CON" && n > 0)
            {
                if (!m.Bios.KeyAvailable) { m.Bios.Retry(); return; }
                m.Wr8(a, m.Bios.GetKey() & 0xFF); c.AX = 1; Ok(); return;
            }
            c.AX = 0; Ok(); return;
        }
        var buf = new byte[n]; int got = 0, r;
        while (got < n && (r = h.Fs.Read(buf, got, n - got)) > 0) got += r;
        for (int i = 0; i < got; i++) m.Wr8(c.Lin(Cpu.DS, c.DX + i), buf[i]);
        c.AX = (ushort)got; Ok();
    }

    void Write()
    {
        if (!handles.TryGetValue(c.BX, out var h)) { Err(6); return; }
        int n = c.CX;
        if (h.DevSeg != 0) { c.AX = (ushort)DevIo(h.DevSeg, 8, c.S[Cpu.DS], c.DX, n); Ok(); return; }
        if (h.Fs == null)
        {
            if (h.Device == "CON") for (int i = 0; i < n; i++) Con.Put(c.Rd8(Cpu.DS, c.DX + i));
            c.AX = (ushort)n; Ok(); return;
        }
        if (n == 0) { h.Fs.SetLength(h.Fs.Position); c.AX = 0; Ok(); return; }
        var buf = new byte[n];
        for (int i = 0; i < n; i++) buf[i] = (byte)c.Rd8(Cpu.DS, c.DX + i);
        h.Fs.Write(buf); h.Fs.Flush(); c.AX = (ushort)n; Ok();
    }

    void Ioctl()
    {
        handles.TryGetValue(c.BX, out var h);
        switch (c.AL)
        {
            case 0x00:
                if (h == null) { Err(6); return; }
                c.DX = (ushort)(h.Fs != null ? 2 : h.DevSeg != 0 ? 0x80 | (m.Rd16((h.DevSeg << 4) + 4) & 0xFF00) : h.Device == "CON" ? 0x80D3 : 0x80C0);
                Ok(); return;
            case 0x01: Ok(); return;
            case 0x06: c.AL = h?.Fs != null ? (h.Fs.Position < h.Fs.Length ? 0xFF : 0) : (m.Bios.KeyAvailable ? 0xFF : 0); Ok(); return;
            case 0x07: c.AL = 0xFF; Ok(); return;
            case 0x08: c.AX = 1; Ok(); return;
            case 0x09: c.DX = 0; Ok(); return;
            case 0x0E: c.AL = 0; Ok(); return;
        }
        m.Log($"IOCTL AL={c.AL:X2} BX={c.BX}");
        Err(1);
    }

    // ---------------- find first / next ----------------
    static bool Match(string pat, string name)
    {
        static (string, string) Split(string s) { int i = s.LastIndexOf('.'); return i < 0 ? (s, "") : (s[..i], s[(i + 1)..]); }
        static bool M(string p, string n, int len)
        {
            p = p.PadRight(len); n = n.PadRight(len);
            for (int i = 0; i < len; i++) { if (p[i] == '*') return true; if (p[i] != '?' && p[i] != n[i]) return false; }
            return true;
        }
        var (pb, pe) = Split(pat.ToUpperInvariant()); var (nb, ne) = Split(name.ToUpperInvariant());
        if (pat == "*.*" || pat == "*") return true;
        return M(pb, nb, 8) && M(pe, ne, 3);
    }
    void FindFirst()
    {
        string spec = FullDos(ReadStr(c.S[Cpu.DS], c.DX));
        int slash = spec.LastIndexOf('\\');
        string dir = HostPath(spec[..(slash + 1)]), pat = spec[(slash + 1)..];
        if (dir == null || !Directory.Exists(dir)) { Err(3); return; }
        int attr = c.CX;
        var list = new List<string>();
        foreach (var e in Directory.EnumerateFileSystemEntries(dir))
        {
            bool isDir = Directory.Exists(e);
            if (isDir && (attr & 0x10) == 0) continue;
            string n = Path.GetFileName(e);
            if (Match(pat, n)) list.Add(e);
        }
        searches[dta] = (list, 0);
        FindNext();
    }
    void FindNext()
    {
        if (!searches.TryGetValue(dta, out var s) || s.idx >= s.list.Count) { Err(0x12); return; }
        string e = s.list[s.idx]; searches[dta] = (s.list, s.idx + 1);
        bool isDir = Directory.Exists(e);
        var t = isDir ? Directory.GetLastWriteTime(e) : File.GetLastWriteTime(e);
        m.Wr8(dta + 0x15, isDir ? 0x10 : 0x20);
        m.Wr16(dta + 0x16, (t.Hour << 11) | (t.Minute << 5) | (t.Second / 2));
        m.Wr16(dta + 0x18, ((t.Year - 1980) << 9) | (t.Month << 5) | t.Day);
        long len = isDir ? 0 : new FileInfo(e).Length;
        m.Wr16(dta + 0x1A, (int)len); m.Wr16(dta + 0x1C, (int)(len >> 16));
        var nb = Sjis.GetBytes(Path.GetFileName(e).ToUpperInvariant());
        for (int i = 0; i < 13; i++) m.Wr8(dta + 0x1E + i, i < nb.Length ? nb[i] : 0);
        Ok();
    }

    // ---------------- INT DCh (NEC DOS extensions) ----------------
    void IntDC()
    {
        if (c.CL == 0x10)
        {
            switch (c.AH)
            {
                case 0x00: Con.Put(c.DL); return;
                case 0x01: for (int i = 0; i < 4096; i++) { int ch = c.Rd8(Cpu.DS, c.DX + i); if (ch == '$') break; Con.Put(ch); } return;
                case 0x02: Con.Attr = c.DL; return;
                case 0x03: Con.X = c.DL; Con.Y = c.DH; return;
                case 0x0A: Con.Clear(); return;
            }
        }
        if (c.CL == 0x0C || c.CL == 0x0D || c.CL == 0x0E) return; // function key labels / display
        m.Log($"INT DC CL={c.CL:X2} AX={c.AX:X4}");
    }
}
