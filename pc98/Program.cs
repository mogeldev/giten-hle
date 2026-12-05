using System.IO.Compression;
using System.Text;

namespace Pc98;

static class Program
{
    // usage: pc98 [gameRoot] [--fm] [--headless seconds --shot out.png --keys "sec:scanhex,..." --wav out.wav]
    static int Main(string[] args)
    {
        if (args.Contains("--selftest")) return CpuTest.Run();
        if (args.Length == 3 && args[0] == "--dump-gfx") return Gfx.Dump.Run(args[1], args[2]);
        if (args.Length == 2 && args[0] == "--script-selftest") return Patch.Patcher.SelfTest(args[1]) == 0 ? 0 : 1;
        string root = null, shot = "shot.png", keys = "", wav = null, lang = null; double headless = 0; bool fm = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--headless") headless = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
            else if (args[i] == "--lang") lang = args[++i];
            else if (args[i] == "--shot") shot = args[++i];
            else if (args[i] == "--keys") keys = args[++i];
            else if (args[i] == "--wav") wav = args[++i];
            else if (args[i] == "--fm") fm = true;
            else root = args[i];
        }
        quiet = headless > 0;
        root ??= FindRoot(AppContext.BaseDirectory) ?? FindRoot(Environment.CurrentDirectory);
        // No game folder found: use the program's own folder; the launcher lets the player pick their .hdi there.
        root ??= headless > 0 ? null : AppContext.BaseDirectory;
        if (root == null) { Error("Could not find the game folder (one containing 'Pre-Made Hard Disk and Boot Floppy')."); return 1; }

        // MIDI goes to the Windows GS synth, or elsewhere to a SoundFont synth when a .sf2 is installed.
        string sf2 = OperatingSystem.IsWindows() ? null : SoftSynth.Find(root);
        bool midiOk = OperatingSystem.IsWindows() || sf2 != null;
        string music = fm ? "FM" : "MIDI"; bool fullscreen = false;
        Window win = null;
        if (headless == 0)
        {
            try { win = new Window("Giten Megami Tensei"); }
            catch (Exception e) { Error(e.Message); return 1; }
            var l = new Launcher(win, root, midiOk, OperatingSystem.IsWindows() ? "Windows synth" : "SoundFont");
            if (!l.Run()) { win.Dispose(); return 0; }
            music = l.Music; fullscreen = l.Fullscreen; Machine.Ips = l.Mips * 1_000_000; win.Smooth = l.Filter == "smooth"; win.Crt = l.Filter == "crt"; win.Wide = l.Wide; win.KeyMap = l.KeyMap(); lang = l.Lang;
        }
        // Japanese runs from C\, a translation from its own patched copy C-<code>\ (with its own saves)
        string cdir = Path.Combine(root, lang == null ? "C" : "C-" + lang);
        if (lang != null && !Patch.Patcher.IsCurrent(cdir))
        {
            var hdi = FindHdi(root);
            if (hdi == null) { Error("No .hdi hard disk image found for the translation."); return 1; }
            try { Patch.Patcher.Run(hdi, Path.Combine(AppContext.BaseDirectory, "translations", lang), cdir, Console.WriteLine); }
            catch (Exception e) { Console.Error.WriteLine(e); Error("Translation failed: " + e.Message); return 1; }
        }
        if (!File.Exists(Path.Combine(cdir, "DDS98", "DDS98.EXE")))
        {
            var hdi = Directory.GetFiles(root, "*.hdi", SearchOption.AllDirectories).FirstOrDefault();
            if (hdi == null) { Error("No .hdi hard disk image found."); return 1; }
            DiskImage.ExtractHdi(hdi, cdir);
        }

        var m = new Machine(Path.Combine(root, "pc98.log"));
        m.Init();
        // Without a MIDI synth (or with --fm) the MPU is absent, the game's MIDI driver reports "not found" and the
        // game falls back to FM. Music "Off" keeps the MPU (so the FM chip stays idle) but sends its MIDI nowhere.
        Midi midi = null; SoftSynth soft = null;
        if (headless == 0 && music == "MIDI")
        {
            if (OperatingSystem.IsWindows()) midi = Midi.Open();
            else try { soft = new SoftSynth(sf2); } catch (Exception e) { m.Log("SoundFont: " + e.Message); }
        }
        if (midi != null) { m.Mpu.Short = midi.Short; m.Mpu.Long = midi.Long; }
        if (soft != null) m.Mpu.Short = soft.Short;
        m.Mpu.Enabled = music == "Off" || music == "MIDI" && (midi != null || soft != null || headless > 0);
        m.Dos.Mount('C', cdir);
        try { Boot(m, cdir); }
        catch (Exception e) { Error("Boot failed: " + e.Message); return 1; }
        var hd = HdArt.Load(Path.Combine(cdir, "DDS98"), Path.Combine(AppContext.BaseDirectory, "hd"));
        win?.SetHd(hd);

        // Headless with --wav: a .sf2 next to the game (or installed) renders the MIDI into the WAV too.
        if (headless > 0 && wav != null && (sf2 ??= SoftSynth.Find(root)) != null) soft = new SoftSynth(sf2);
        if (headless > 0) return Headless(m, headless, shot, keys, wav, soft, hd);
        using (var audio = new Audio())
        {
            m.Opn.Sink = (b, n) => { soft?.Mix(b, n); audio.Push(b, n); };
            win.Run(m);
        }
        midi?.Dispose();
        win.Dispose();
        return 0;
    }

    // the HD image: the one picked in the launcher (launcher.ini hdi=), else the first .hdi in the game folder
    public static string FindHdi(string root)
    {
        var ini = Path.Combine(root, "launcher.ini");
        var picked = File.Exists(ini) ? File.ReadLines(ini).FirstOrDefault(l => l.StartsWith("hdi="))?[4..] : null;
        if (picked != null && File.Exists(picked)) return picked;
        return Directory.EnumerateFiles(root, "*.hdi", SearchOption.AllDirectories).FirstOrDefault();
    }

    static string FindRoot(string dir)
    {
        for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "Pre-Made Hard Disk and Boot Floppy")) || Directory.Exists(Path.Combine(d.FullName, "C", "DDS98")))
                return d.FullName;
        return null;
    }

    // Replays CONFIG.SYS device lines and AUTOEXEC.BAT (cd / drive / program) from the game folder.
    static void Boot(Machine m, string cdir)
    {
        var sjis = Encoding.GetEncoding(932);
        string dir = Path.Combine(cdir, "DDS98");
        foreach (var raw in File.ReadAllLines(Path.Combine(dir, "CONFIG.SYS"), sjis))
        {
            var line = raw.Trim(); int eq = line.IndexOf('=');
            if (eq < 0) continue;
            string key = line[..eq].Trim().ToUpperInvariant(), val = line[(eq + 1)..].Trim();
            if (key != "DEVICE" && key != "DEVICEHIGH") continue;
            int sp = val.IndexOf(' ');
            string path = sp < 0 ? val : val[..sp], argStr = sp < 0 ? "" : val[(sp + 1)..];
            if (!path.StartsWith("C:", StringComparison.OrdinalIgnoreCase)) continue; // HIMEM/EMM386 live on the boot floppy; not needed
            m.Dos.LoadDriver(path, argStr);
        }
        string cwd = "C:\\";
        foreach (var raw in File.ReadAllLines(Path.Combine(dir, "AUTOEXEC.BAT"), sjis))
        {
            var line = raw.Trim().TrimStart('@'); var word = line.Split(' ', '=')[0].ToUpperInvariant();
            if (word == "CD") { cwd = line[3..].Trim(); continue; }
            if (word is "" or "ECHO" or "LH" or "LOADHIGH" or "PROMPT" or "PATH" or "REM" or "SET" || word.EndsWith(':')) continue;
            string exe = Path.Combine(cwd, word + ".EXE");
            m.Dos.SetCwd(cwd);
            m.Dos.Exec(exe, line.Length > word.Length ? line[word.Length..] : "");
            return;
        }
        throw new Exception("AUTOEXEC.BAT does not start a program");
    }

    static int Headless(Machine m, double seconds, string shot, string keys, string wav, SoftSynth soft, List<HdArt> hd)
    {
        var pcm = new List<short>(); int clipped = 0;
        if (m.TraceOn) for (int v = 0; v < 256; v++) { int sg = m.Rd16(v * 4 + 2); if (sg != Bios.StubSeg) m.Trace($"IVT {v:X2} = {sg:X4}:{m.Rd16(v * 4):X4}"); }
        if (wav != null) m.Opn.Sink = (b, n) => { soft?.Mix(b, n); for (int i = 0; i < n * 2; i++) { if (Math.Abs(b[i]) > 1) clipped++; pcm.Add((short)(Math.Clamp(b[i], -1f, 1f) * 32000)); } };
        var noteOns = new int[(int)seconds / 5 + 1]; // note-ons per 5 s, to see music start/stop
        var pcs = new List<string>(); m.Mpu.Long = x => pcs.Add("SX " + Convert.ToHexString(x));
        // PC98_MID=file.mid: save the MIDI the game sends as a standard MIDI file (1 tick = 1 ms).
        var midPath = Environment.GetEnvironmentVariable("PC98_MID"); var trk = new List<byte> { 0, 0xFF, 0x51, 3, 0x0F, 0x42, 0x40 }; long lastMs = 0;
        void Delta(long d) { var v = new List<byte> { (byte)(d & 0x7F) }; while ((d >>= 7) > 0) v.Insert(0, (byte)(0x80 | (d & 0x7F))); trk.AddRange(v); }
        m.Mpu.Short = (st, a, b) => { soft?.Short(st, a, b);
            if (midPath != null) { long ms = m.Cpu.Ticks * 1000 / Machine.Ips; Delta(ms - lastMs); lastMs = ms; trk.Add((byte)st); trk.Add((byte)a); if ((st & 0xE0) != 0xC0) trk.Add((byte)b); }
            if (pcs.Count < 400) pcs.Add($"{st:X2} {a:X2} {b:X2}"); if ((st & 0xF0) == 0x90 && b > 0) noteOns[(int)(m.Cpu.Ticks / Machine.Ips / 5)]++; };
        var events = new List<(long at, int code)>();
        foreach (var k in keys.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = k.Split(':'); long at = (long)(double.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture) * Machine.Ips);
            if (p[1] == "M") { int x = int.Parse(p[2]), y = int.Parse(p[3]); events.Add((at, 0x1000000 | (y << 10) | x)); events.Add((at + Machine.Ips / 10, 0x2000000 | (y << 10) | x)); continue; }
            int sc = Convert.ToInt32(p[1], 16);
            events.Add((at, sc)); events.Add((at + Machine.Ips / 10, sc | 0x80));
        }
        int[] last = null; m.Frame += f => last = f;
        // PC98_SHOTS=dir: one screenshot per emulated second
        var shots = Environment.GetEnvironmentVariable("PC98_SHOTS"); long nextShot = Machine.Ips;
        long end = (long)(seconds * Machine.Ips);
        while (m.Cpu.Ticks < end && !m.Stop)
        {
            foreach (var e in events.Where(e => e.at <= m.Cpu.Ticks).ToList())
            {
                events.Remove(e);
                if (e.code >= 0x1000000) { m.Bios.MouseX = e.code & 0x3FF; m.Bios.MouseY = (e.code >> 10) & 0x3FF; m.Bios.MouseButtons = (e.code & 0x1000000) != 0 ? 1 : 0; }
                else m.KeyQueue.Enqueue(e.code);
            }
            m.Run(Machine.Ips / 100);
            if (shots != null && last != null && m.Cpu.Ticks >= nextShot) { Save(last, Path.Combine(shots, $"s{nextShot / Machine.Ips:D3}.png")); nextShot += Machine.Ips; }
        }
        if (last != null) Save(last, shot);
        if (last != null && Environment.GetEnvironmentVariable("PC98_WIDESHOT") is string ws)
        {
            var w = new int[HudWide.W * 400];
            Console.WriteLine(HudWide.Extend(last, w) ? "HUD extended to 16:9" : "no HUD on this frame");
            Save(w, ws, HudWide.W, 400);
        }
        // PC98_HDTEST=overlay.png: which HD picture the last frame shows, its fade, and the overlay
        if (last != null && Environment.GetEnvironmentVariable("PC98_HDTEST") is string ht)
        {
            var ov = new int[640 * 400]; (float, float, float) k = default;
            var a = hd.FirstOrDefault(h => h.Match(last, ov, out k));
            Console.WriteLine(a == null ? "no HD match" : $"HD {Path.GetFileName(a.Png)} k={k} overlay px={ov.Count(v => v != 0)}");
            Save(ov, ht);
        }
        if (last != null && Environment.GetEnvironmentVariable("PC98_SMOOTHSHOT") is string ss) { var big = new int[1920 * 1200]; Window.Scale3x(last, big); Save(big, ss, 1920, 1200); }
        if (midPath != null)
        {
            trk.AddRange(new byte[] { 0, 0xFF, 0x2F, 0 });
            using var f = new BinaryWriter(File.Create(midPath));
            f.Write("MThd"u8); f.Write(BE(6)); f.Write(new byte[] { 0, 0, 0, 1, 0x03, 0xE8 }); f.Write("MTrk"u8); f.Write(BE(trk.Count)); f.Write(trk.ToArray());
        }
        if (Environment.GetEnvironmentVariable("PC98_MIDILOG") != null) Console.WriteLine(string.Join(Environment.NewLine, pcs));
        Console.WriteLine($"midi messages={m.Mpu.Messages} note-ons per 5s: {string.Join(' ', noteOns)}");
        if (wav != null) { Audio.WriteWav(wav, pcm); Console.WriteLine($"wav clipped={clipped} peak={pcm.Select(v => Math.Abs((int)v)).DefaultIfEmpty().Max()} samples={pcm.Count}"); }
        if (Environment.GetEnvironmentVariable("PC98_FIND") is string fx)
        {
            var pat = Convert.FromHexString(fx);
            for (int i = 0; i + pat.Length < 0xA0000; i++) if (m.Mem.AsSpan(i, pat.Length).SequenceEqual(pat)) Console.WriteLine($"found at linear {i:X5}");
        }
        foreach (var kv in m.Cpu.SegEntries.OrderBy(k => k.Key)) m.Trace($"SEG {kv.Key:X4}: " + string.Join(" ", kv.Value.OrderBy(x => x).Select(x => x.ToString("X4"))));
        if (m.Cpu.History != null) m.Trace("endhistory: " + m.Cpu.DumpHistory(20000));
        foreach (var kv in m.PortStats.OrderByDescending(k => k.Value).Take(40)) m.Trace($"PORTSTAT {kv.Value} {kv.Key}");
        Console.WriteLine("palette " + string.Join(" ", m.CurrentPalette().Select(x => x.ToString("X6"))) + $" analog={m.Analog} page={m.DisplayPage} gon={m.Graph.On}");
        Console.WriteLine($"ticks={m.Cpu.Ticks} at {m.Cpu.S[1]:X4}:{m.Cpu.IP:X4} fatal={m.Fatal}");
        return 0;
    }

    // Minimal PNG writer for headless screenshots (no image library needed).
    internal static void Save(int[] fb, string path, int w = 640, int h = 400)
    {
        var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Fastest, true))
            for (int y = 0; y < h; y++)
            {
                z.WriteByte(0);
                for (int x = 0; x < w; x++) { int c = fb[y * w + x]; z.WriteByte((byte)(c >> 16)); z.WriteByte((byte)(c >> 8)); z.WriteByte((byte)c); }
            }
        using var f = new BinaryWriter(File.Create(path));
        f.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        void Chunk(string type, byte[] data)
        {
            var body = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
            f.Write(BE(data.Length)); f.Write(body); f.Write(BE((int)Crc(body)));
        }
        Chunk("IHDR", BE(w).Concat(BE(h)).Concat(new byte[] { 8, 2, 0, 0, 0 }).ToArray());
        Chunk("IDAT", raw.ToArray());
        Chunk("IEND", Array.Empty<byte>());
    }
    static byte[] BE(int v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };
    static uint Crc(byte[] d)
    {
        uint c = 0xFFFFFFFF;
        foreach (byte b in d) { c ^= b; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; }
        return ~c;
    }
    static bool quiet; // headless runs report errors on the console only
    static void Error(string s) { Console.Error.WriteLine(s); if (!quiet) Window.Message(s); }
}
