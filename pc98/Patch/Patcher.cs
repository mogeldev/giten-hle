using System.Text.Json;

namespace Pc98.Patch;

static class Json
{
    public static Dictionary<string, string> Load(string path) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? new();
}

// BPS (beat) patch, used for the fan translation's base.bps.
static class Bps
{
    static long Num(byte[] d, ref int i)
    {
        long v = 0, s = 1;
        while (true)
        {
            int x = d[i++];
            v += (x & 0x7F) * s;
            if ((x & 0x80) != 0) return v;
            s <<= 7; v += s;
        }
    }

    public static byte[] Apply(byte[] patch, byte[] source)
    {
        if (patch.Length < 16 || patch[0] != 'B' || patch[1] != 'P' || patch[2] != 'S' || patch[3] != '1') throw new InvalidDataException("not a BPS patch");
        uint sc = BitConverter.ToUInt32(patch, patch.Length - 12), tc = BitConverter.ToUInt32(patch, patch.Length - 8), pc = BitConverter.ToUInt32(patch, patch.Length - 4);
        if (Crc32(patch.AsSpan(0, patch.Length - 4)) != pc) throw new InvalidDataException("patch file is corrupt");
        if (Crc32(source) != sc) throw new InvalidDataException($"your HD image does not match the fan patch (CRC32 {sc:X8} expected)");
        int i = 4;
        Num(patch, ref i);
        long tsize = Num(patch, ref i), meta = Num(patch, ref i);
        i += (int)meta;
        var o = new byte[tsize]; int n = 0, sofs = 0, tofs = 0, end = patch.Length - 12;
        while (i < end)
        {
            long x = Num(patch, ref i); int cmd = (int)(x & 3), length = (int)(x >> 2) + 1;
            if (cmd == 0) { Array.Copy(source, n, o, n, length); n += length; }
            else if (cmd == 1) { Array.Copy(patch, i, o, n, length); i += length; n += length; }
            else
            {
                long off = Num(patch, ref i); int d = (int)((off & 1) != 0 ? -(off >> 1) : off >> 1);
                if (cmd == 2) { sofs += d; Array.Copy(source, sofs, o, n, length); sofs += length; n += length; }
                else { tofs += d; for (int k = 0; k < length; k++) o[n++] = o[tofs++]; } // may overlap
            }
        }
        if (n != tsize || Crc32(o) != tc) throw new InvalidDataException("patched result failed the CRC check");
        return o;
    }

    static readonly uint[] table = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();
    public static uint Crc32(ReadOnlySpan<byte> d)
    {
        uint c = 0xFFFFFFFF;
        foreach (byte b in d) c = table[(c ^ b) & 0xFF] ^ (c >> 8);
        return ~c;
    }
}

// DDS98.EXE UI strings and the fixed status labels
static class ExeFile
{
    public static (byte[] raw, int hdr, byte[] img) Image(string d)
    {
        var raw = File.ReadAllBytes(Path.Combine(d, "DDS98.EXE"));
        int hdr = BitConverter.ToUInt16(raw, 8) * 16;
        return (raw, hdr, raw[hdr..]);
    }

    static int Slot(byte[] img, int off)
    {
        int end = Array.IndexOf(img, (byte)0, off), slot = end;
        while (slot < img.Length && img[slot] == 0) slot++;
        return slot - off - 1;
    }

    public static void Apply(string d, Dictionary<string, string> tr, string outDir)
    {
        var (raw, hdr, img) = Image(d);
        foreach (var k in tr.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            int off = Convert.ToInt32(k.Split(':')[1], 16), slot = Slot(img, off);
            var b = Ascii(tr[k], k);
            if (b.Length > slot) throw new InvalidDataException($"{k}: {b.Length} > {slot} bytes");
            Array.Clear(raw, hdr + off, slot + 1);
            b.CopyTo(raw, hdr + off);
        }
        Directory.CreateDirectory(outDir);
        File.WriteAllBytes(Path.Combine(outDir, "DDS98.EXE"), raw);
    }

    static readonly (string jp, string en)[] Form =
    [
        ("直  感", "INTUIT"), ("魔  力", "MAGIC"), ("知  力", "INTEL"), ("加  護", "GUARD"), ("強  さ", "POWER"),
        ("体  力", "STAMIN"), ("魅  力", "CHARM"), ("命  運", "LUCK"), ("所持アイテム %1d/8", "Items %1d/8"),
        ("最高レベルです", "Max level"), ("仲魔 %5d／%2d", "Allies %5d/%d"), (" HP  %4d／%4d", " HP  %4d/%4d"),
    ];

    public static void ApplyForm(string exe)
    {
        var data = File.ReadAllBytes(exe);
        var plan = new List<(int off, int width, string en)>();
        foreach (var (jp, en) in Form)
        {
            var b = Gmt.Sjis.GetBytes(jp);
            bool guard = b.Length <= 6;
            int i = data.AsSpan().IndexOf(b);
            while (i >= 0 && guard && data[i - 1] >= 0x30)
            {
                int n = data.AsSpan(i + 1).IndexOf(b);
                i = n < 0 ? -1 : i + 1 + n;
            }
            if (i < 0) continue; // already converted
            int end = i + b.Length;
            while (end < data.Length && data[end] == 0) end++;
            if (en.Length >= end - i) throw new InvalidDataException($"'{en}' does not fit '{jp}' (width {end - i})");
            plan.Add((i, end - i, en));
        }
        foreach (var (off, width, en) in plan) { Array.Clear(data, off, width); Ascii(en, en).CopyTo(data, off); }
        File.WriteAllBytes(exe, data);
    }

    public static byte[] Ascii(string s, string key)
    {
        if (s.Any(c => c > 0x7F)) throw new InvalidDataException($"{key}: non-ASCII text '{s}'");
        return s.Select(c => (byte)c).ToArray();
    }
}

// area names inside M*.BIN: replaced in place, NUL padded
static class MapName
{
    static IEnumerable<string> Files(string d) => Directory.EnumerateFiles(d)
        .Where(f => { var s = Path.GetFileNameWithoutExtension(f).ToUpperInvariant(); return f.EndsWith(".BIN", StringComparison.OrdinalIgnoreCase) && s.Length == 5 && s[0] == 'M' && s[1..].All(Uri.IsHexDigit); })
        .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal);
    static int Fid(string f) => Convert.ToInt32(Path.GetFileNameWithoutExtension(f)[1..5], 16);

    static (int off, int len)? Span(byte[] ch)
    {
        if (ch.Length < 4) return null;
        int off = BitConverter.ToUInt16(ch, 2);
        if (!(4 <= off && off < ch.Length)) return null;
        int end = Array.IndexOf(ch, (byte)0, off);
        if (end < 0 || end == off) return null;
        return (off, end - off);
    }

    public static Dictionary<string, string> Extract(string d)
    {
        var o = new Dictionary<string, string>();
        foreach (var f in Files(d))
        {
            var ch = Gmt.Load(f, "M", Fid(f))[0];
            if (Span(ch) is not { } sp) continue;
            var t = Gmt.Sjis.GetString(ch, sp.off, sp.len);
            if (t.Contains('�') || !t.Any(c => c > 0x7F)) continue;
            o[Path.GetFileNameWithoutExtension(f).ToUpperInvariant()] = t;
        }
        return o;
    }

    public static void Apply(string d, Dictionary<string, string> tr, string outDir)
    {
        Directory.CreateDirectory(outDir);
        foreach (var f in Files(d))
        {
            var chunks = Gmt.Load(f, "M", Fid(f));
            var ch = chunks[0];
            if (tr.TryGetValue(Path.GetFileNameWithoutExtension(f).ToUpperInvariant(), out var en))
            {
                if (Span(ch) is not { } sp) continue;
                var b = ExeFile.Ascii(en, f);
                if (b.Length > sp.len) throw new InvalidDataException($"{f}: {b.Length} > {sp.len} bytes");
                Array.Clear(ch, sp.off, sp.len); b.CopyTo(ch, sp.off);
            }
            File.WriteAllBytes(Path.Combine(outDir, Path.GetFileName(f)), Gmt.Encode(chunks, "M", Fid(f)));
        }
    }
}

// Tokyo place names, ET000D chunk 1: offsets rebuilt, so names may grow
static class EtPlace
{
    static List<byte[]> Load(string d) => Gmt.Load(Path.Combine(d, "ET000D.BIN"), "ET", 0x0D);

    static List<byte[]> Entries(byte[] ch)
    {
        int cnt = BitConverter.ToUInt16(ch, 0);
        var offs = Enumerable.Range(0, cnt).Select(i => (int)BitConverter.ToUInt16(ch, 2 + 2 * i)).ToList();
        return Enumerable.Range(0, cnt).Select(i => ch[offs[i]..(i + 1 < cnt ? offs[i + 1] : ch.Length)]).ToList();
    }

    public static Dictionary<string, string> Extract(string d)
    {
        var o = new Dictionary<string, string>(); var e = Entries(Load(d)[1]);
        for (int i = 0; i < e.Count; i++)
        {
            int z = Array.IndexOf(e[i], (byte)0);
            var t = Gmt.Sjis.GetString(e[i], 0, z < 0 ? e[i].Length : z);
            if (t.Contains('�') || t.Trim(' ', '　').Length == 0) continue;
            o[$"ET000D:{i:000}"] = t;
        }
        return o;
    }

    public static void Apply(string d, Dictionary<string, string> tr, string outDir)
    {
        var chunks = Load(d); var e = Entries(chunks[1]);
        var strings = e.Select((raw, i) => tr.TryGetValue($"ET000D:{i:000}", out var en) ? [.. ExeFile.Ascii(en, en), 0] : raw).ToList();
        var o = new List<byte> { (byte)e.Count, (byte)(e.Count >> 8) }; int at = 2 + 2 * e.Count;
        foreach (var s in strings) { o.Add((byte)at); o.Add((byte)(at >> 8)); at += s.Length; }
        if (at > 0xFFF0) throw new InvalidDataException("ET000D: place names overflow the chunk");
        foreach (var s in strings) o.AddRange(s);
        chunks[1] = o.ToArray();
        Directory.CreateDirectory(outDir);
        File.WriteAllBytes(Path.Combine(outDir, "ET000D.BIN"), Gmt.Encode(chunks, "ET", 0x0D));
    }
}

// raw byte insertions into script records, applied to the rebuilt scripts
static class Qol
{
    public static void Apply(string d, string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("patches", out var ps)) return;
        foreach (var g in ps.EnumerateArray().GroupBy(p => (file: p.GetProperty("file").GetString(), chunk: p.GetProperty("chunk").GetInt32())))
        {
            var path = Path.Combine(d, g.Key.file + ".BIN");
            var (pre, fid) = Script.ParseName(path);
            var chunks = Gmt.Load(path, pre, fid);
            var recs = Script.ParseChunk(chunks[g.Key.chunk]);
            var want = new Dictionary<int, JsonElement>(); foreach (var p in g) want[p.GetProperty("record").GetInt32()] = p;
            var o = new List<byte> { (byte)recs.Count, (byte)(recs.Count >> 8) };
            foreach (var rec in recs)
            {
                var payload = rec.Payload;
                if (want.TryGetValue(rec.Rid, out var p))
                {
                    int at = p.TryGetProperty("at", out var a) ? a.GetInt32() : 0;
                    payload = [.. payload[..at], .. Convert.FromHexString(p.GetProperty("insert").GetString()), .. payload[at..]];
                }
                o.Add((byte)rec.Rid);
                if (rec.Cond is { } c) o.AddRange([0xFF, 0xFF, (byte)c.g, (byte)c.b]);
                o.Add((byte)payload.Length); o.Add((byte)(payload.Length >> 8));
                o.AddRange(payload);
            }
            chunks[g.Key.chunk] = o.ToArray();
            File.WriteAllBytes(path, Gmt.Encode(chunks, pre, fid));
        }
    }
}

// MIDE.DRV fix: silence with Sustain Off + All Sound Off + All Notes Off on every channel
static class Mide
{
    const int SendCmd = 0x47B, SendData = 0x48E, LoopLen = 29, BreakAt = 0x5A0;
    static readonly int[] Hooks = [0x2F1, 0x407];

    static byte[] Call(int at, int target) { short r = (short)(target - (at + 3)); return [0xE8, (byte)r, (byte)(r >> 8)]; }

    public static byte[] Patch(byte[] src)
    {
        var d = new List<byte>(src);
        foreach (int at in Hooks)
            if (d[at] != 0xB7 || d[at + 1] != 0xB0 || d[at + LoopLen - 2] != 0xE2) throw new InvalidDataException($"unexpected MIDE.DRV at {at:x}");
        if (!d.Skip(BreakAt).Take(6).SequenceEqual(Convert.FromHexString("26c7470e1f05"))) throw new InvalidDataException("unexpected MIDE.DRV init code");
        int @base = (d.Count + 15) & ~15;
        while (d.Count < @base) d.Add(0);
        var o = new List<byte> { 0x53, 0x51, 0xB7, 0xB0, 0xB9, 0x10, 0x00 };   // push bx/cx; bh=B0; cx=16
        int loop = @base + o.Count;
        foreach (int cc in new[] { 0x40, 0x78, 0x7B })
            foreach (var (op, arg) in new (int, int?)[] { (SendCmd, 0xD0), (SendData, null), (SendData, cc), (SendData, 0) })
            {
                o.AddRange(arg == null ? [0x8A, 0xE7] : [0xB4, (byte)arg]);   // mov ah,bh | mov ah,imm
                o.AddRange(Call(@base + o.Count, op));
            }
        o.AddRange([0xFE, 0xC7]);                                           // inc bh
        o.AddRange([0xE2, (byte)((loop - (@base + o.Count + 2)) & 0xFF)]);  // loop
        o.AddRange([0x59, 0x5B, 0xC3]);                                     // pop cx; pop bx; ret
        d.AddRange(o);
        foreach (int at in Hooks)
        {
            var c = Call(at, @base);
            for (int k = 0; k < LoopLen; k++) d[at + k] = k < 3 ? c[k] : (byte)0x90;
        }
        d[BreakAt + 4] = (byte)d.Count; d[BreakAt + 5] = (byte)(d.Count >> 8);
        return d.ToArray();
    }
}

// Applies a translation folder (translations/<code>) to the user's HD image, producing a game folder.
public static class Patcher
{
    public const int Version = 1; // bump when the patcher output changes, so existing folders are rebuilt

    public static string Name(string langDir)
    {
        var meta = Path.Combine(langDir, "meta.json");
        return File.Exists(meta) ? JsonDocument.Parse(File.ReadAllText(meta)).RootElement.GetProperty("name").GetString() : Path.GetFileName(langDir);
    }

    // meta.json "base": the folder whose base.bps is used; "over": the translation whose finished game this one is keyed on
    static string Meta(string langDir, string key)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(langDir, "meta.json")));
        return doc.RootElement.TryGetProperty(key, out var v) ? Path.Combine(langDir, "..", v.GetString()) : null;
    }

    // hdi + translation -> outDir (a complete C: drive). Throws on any check failure; outDir is only created on success.
    public static void Run(string hdi, string langDir, string outDir, Action<string> log)
    {
        string work = outDir + ".work", tmp = outDir + ".tmp", over = Meta(langDir, "over");
        foreach (var dir in new[] { work, tmp }) if (Directory.Exists(dir)) Directory.Delete(dir, true);
        try
        {
            Build(hdi, over ?? langDir, work, tmp, log);
            if (over != null) Layer(langDir, work, tmp, log);
            File.WriteAllText(Path.Combine(tmp, ".patched"), $"{Version}\n{Name(langDir)}\n");
            // swap folders without a moment where the player's files exist nowhere; a leftover .old is an interrupted swap
            string old = outDir + ".old";
            if (!Directory.Exists(outDir) && Directory.Exists(old)) Directory.Move(old, outDir);
            if (Directory.Exists(old)) Directory.Delete(old, true);
            if (Directory.Exists(outDir)) { KeepPlayerFiles(outDir, tmp, log); Directory.Move(outDir, old); }
            Directory.Move(tmp, outDir);
            if (Directory.Exists(old)) Directory.Delete(old, true);
        }
        finally
        {
            if (Directory.Exists(work)) Directory.Delete(work, true);
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        }
    }

    // the fan patch + gap fills of a fan-based translation, into tmp
    static void Build(string hdi, string langDir, string work, string tmp, Action<string> log)
    {
        var bps = Path.Combine(Meta(langDir, "base") ?? langDir, "base.bps");
        // shortcut: only fan-patch based languages (both shipped ones); tables.json is unused there
        if (!File.Exists(bps)) throw new InvalidDataException("this language needs the fan patch base.bps");
        log("Reading your HD image");
        var hd = File.ReadAllBytes(hdi);
        DiskImage.ExtractHdi(hdi, Path.Combine(work, "orig"));
        log("Applying the fan translation");
        var baseHdi = Path.Combine(work, "base.hdi");
        File.WriteAllBytes(baseHdi, Bps.Apply(File.ReadAllBytes(bps), hd));
        DiskImage.ExtractHdi(baseHdi, tmp);
        string orig = Path.Combine(work, "orig", "DDS98"), disc = Path.Combine(tmp, "DDS98");
        log("Merging translations");
        var m = FanBase.Prepare(orig, disc, langDir, log);

        log("Checking menus");
        int longMenus = Checks.Menus(disc, m.Scripts);
        if (longMenus > 0) throw new InvalidDataException($"{longMenus} menu entries are too long for the choice window");

        log("Rebuilding game files");
        string ms = Path.Combine(work, "ms"), et = Path.Combine(work, "et"), exe = Path.Combine(work, "exe");
        Script.Apply(disc, m.Scripts, ms);
        if (m.QolJson != null) Qol.Apply(ms, m.QolJson);
        ExeFile.Apply(disc, m.Exe, exe);
        ExeFile.ApplyForm(Path.Combine(exe, "DDS98.EXE"));
        MapName.Apply(disc, m.MapNames, et);
        EtPlace.Apply(disc, m.Places, et);
        File.WriteAllBytes(Path.Combine(exe, "MIDE.DRV"), Mide.Patch(File.ReadAllBytes(Path.Combine(disc, "MIDE.DRV"))));

        log("Checking rebuilt scripts");
        var problems = Checks.Scripts(disc, ms, m.Scripts);
        if (problems.Count > 0) throw new InvalidDataException("script structure check failed: " + problems[0]);
        log(Checks.LeftJapanese(ms));

        log("Writing the patched game");
        log($"{CopyChanged(disc, ms, et, exe)} game files changed");
    }

    // A translation of another translation's finished game (de over en-haiku): its keys are that game's script lines
    // (scripts.json keys), so the rebuilt scripts are rebuilt once more. EXE strings, map and place names stay as they are.
    static void Layer(string langDir, string work, string tmp, Action<string> log)
    {
        string disc = Path.Combine(tmp, "DDS98"), ms = Path.Combine(work, "layer");
        log($"Applying {Name(langDir)}");
        var tr = Json.Load(Path.Combine(langDir, "scripts.json"));
        int longMenus = Checks.Menus(disc, tr, Script.Extract(disc));
        if (longMenus > 0) throw new InvalidDataException($"{longMenus} menu entries are too long for the choice window");
        Script.Apply(disc, tr, ms);
        var problems = Checks.Scripts(disc, ms, tr);
        if (problems.Count > 0) throw new InvalidDataException("script structure check failed: " + problems[0]);
        log(Checks.LeftJapanese(ms));
        log($"{CopyChanged(disc, ms)} game files changed");
    }

    // copies the rebuilt files that differ over the game folder
    static int CopyChanged(string disc, params string[] dirs)
    {
        int changed = 0;
        foreach (var sub in dirs)
            foreach (var f in Directory.EnumerateFiles(sub).OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal))
            {
                var target = Path.Combine(disc, Path.GetFileName(f));
                var data = File.ReadAllBytes(f);
                if (File.Exists(target) && File.ReadAllBytes(target).AsSpan().SequenceEqual(data)) continue;
                File.WriteAllBytes(target, data); changed++;
            }
        return changed;
    }

    // Saves (DDS98.EXE writes save%.4x.dds) and the game's other runtime files are not in the image, so a rebuild
    // carries over every file the new build lacks. shortcut: a file the game rewrote in place would get the new build's
    // copy; none is known (no save name exists in the image), revisit if one turns up.
    static void KeepPlayerFiles(string oldDir, string newDir, Action<string> log)
    {
        var have = Directory.EnumerateFiles(newDir, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(newDir, f)).ToHashSet(StringComparer.OrdinalIgnoreCase); // DOS names ignore case
        int n = 0;
        foreach (var f in Directory.EnumerateFiles(oldDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(oldDir, f);
            if (have.Contains(rel)) continue;
            var dst = Path.Combine(newDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst));
            File.Copy(f, dst); n++;
        }
        if (n > 0) log($"Kept {n} files from your previous copy (saves)");
    }

    // self-test: rebuilding every script with no translations must reproduce the files byte for byte
    public static int SelfTest(string disc)
    {
        var w = new Script.World(disc); int bad = 0, n = 0;
        foreach (var path in Script.ScriptFiles(disc))
        {
            var (pre, fid) = Script.ParseName(path);
            var raw = File.ReadAllBytes(path);
            var o = Gmt.Encode(Gmt.Decode(raw, pre, fid).Select(ch => Script.RebuildChunk(w, ch, new())).ToList(), pre, fid);
            n++;
            if (!o.AsSpan().SequenceEqual(raw)) { bad++; Console.WriteLine($"MISMATCH {Path.GetFileName(path)}: {o.Length} vs {raw.Length} bytes"); }
        }
        Console.WriteLine($"script round trip: {n} files, {bad} mismatches");
        return bad;
    }

    public static bool IsCurrent(string outDir) =>
        File.Exists(Path.Combine(outDir, ".patched")) && File.ReadLines(Path.Combine(outDir, ".patched")).FirstOrDefault() == Version.ToString();
}

// checks on the patcher output
static class Checks
{
    // What the rebuilt scripts really contain: lines still Japanese, per chunk. The merge's "filled" count is only
    // what was asked for; Script.RebuildChunk keeps chunks (and records) byte-exact when it cannot move their jumps.
    // Full-width kana/kanji only: a lone half-width kana is a control byte (e.g. 1f d2's d2 after a jump label), not text.
    static readonly System.Text.RegularExpressions.Regex FullWidthJp = new(@"[぀-ヿ一-鿿]");
    static readonly System.Text.RegularExpressions.Regex Tags = new(@"\{[^{}]*\}");
    public static string LeftJapanese(string ms)
    {
        var left = Script.Extract(ms).Where(kv => FullWidthJp.IsMatch(Tags.Replace(kv.Value, "")))
            .GroupBy(kv => kv.Key[..kv.Key.IndexOf(":r")]).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        return left.Count == 0 ? "All script lines are translated"
            : $"Still Japanese after rebuilding: {left.Sum(g => g.Count())} lines in {left.Count} script chunks ("
              + string.Join(", ", left.Select(g => $"{g.Key} {g.Count()}")) + ")";
    }

    // menu entries (text right after menu_add 0x1b2) that would wrap in the choice window; length counts tags.
    // was: the text the game shows there now (a layer language); an entry no longer than it, adding no line break, passes
    public static int Menus(string d, Dictionary<string, string> tr, Dictionary<string, string> was = null)
    {
        var stems = tr.Keys.Select(k => k.Split(':')[0]).ToHashSet();
        int bad = 0;
        foreach (var path in Script.ScriptFiles(d))
        {
            string stem = Path.GetFileNameWithoutExtension(path).ToUpperInvariant();
            if (!stems.Contains(stem)) continue;
            var (pre, fid) = Script.ParseName(path);
            var chunks = Gmt.Load(path, pre, fid);
            for (int ci = 0; ci < chunks.Count; ci++)
                foreach (var rec in Script.ParseChunk(chunks[ci]))
                {
                    List<Item> items;
                    try { items = Script.ItemsOf(rec).items; } catch (Exception) { continue; }
                    for (int i = 0; i + 1 < items.Count; i++)
                    {
                        if (items[i].Kind != Kind.Op || items[i].Op != 0x1b2 || items[i + 1].Kind != Kind.Text) continue;
                        var k = $"{stem}:c{ci:x2}:r{rec.Rid:x2}:{items[i + 1].A:x4}";
                        if (!tr.TryGetValue(k, out var v) || (v.Length <= 23 && !v.Contains("{n}"))) continue;
                        if (was == null || !was.TryGetValue(k, out var w) || v.Length > Math.Max(23, w.Length) || (v.Contains("{n}") && !w.Contains("{n}"))) bad++;
                    }
                }
        }
        return bad;
    }

    // every jump of a rebuilt (translated) file must land on an instruction boundary
    public static List<string> Scripts(string d, string rebuiltDir, Dictionary<string, string> tr)
    {
        var stems = tr.Keys.Select(k => k.Split(':')[0]).ToHashSet();
        var problems = new List<string>();
        foreach (var path in Script.ScriptFiles(d))
        {
            string stem = Path.GetFileNameWithoutExtension(path).ToUpperInvariant();
            if (!stems.Contains(stem)) continue;
            var (pre, fid) = Script.ParseName(path);
            var cin = Gmt.Load(path, pre, fid);
            var cout = Gmt.Load(Path.Combine(rebuiltDir, Path.GetFileName(path)), pre, fid);
            if (cin.Count != cout.Count) { problems.Add($"{stem}: chunk count {cin.Count} -> {cout.Count}"); continue; }
            for (int ci = 0; ci < cin.Count; ci++)
            {
                var ri = Script.ParseChunk(cin[ci]); var ro = Script.ParseChunk(cout[ci]);
                if (ri.Count != ro.Count) { problems.Add($"{stem} c{ci}: record count {ri.Count} -> {ro.Count}"); continue; }
                for (int n = 0; n < ri.Count; n++)
                {
                    Rec a = ri[n], b = ro[n];
                    if (a.Rid != b.Rid) problems.Add($"{stem} c{ci} r{a.Rid:x2}: id changed to {b.Rid:x2}");
                    try
                    {
                        var (oi, oj) = Script.ItemsOf(a);
                        var s0 = oi.Select(it => it.A).ToHashSet(); s0.Add(a.Len);
                        if (oj.Any(j => !(0 <= a.Off + j.t && a.Off + j.t <= cin[ci].Length) || (j.t < a.Len && !s0.Contains(j.t)))) continue;
                    }
                    catch (Exception) { continue; }
                    List<Item> items; List<(int w0, int t)> jumps;
                    try { (items, jumps) = Script.ItemsOf(b); }
                    catch (Exception e) { problems.Add($"{stem} c{ci} r{b.Rid:x2}: rebuild does not decode: {e.Message}"); continue; }
                    var starts = items.Select(it => it.A).ToHashSet(); starts.Add(b.Len);
                    foreach (var (_, tgt) in jumps)
                    {
                        int t = b.Off + tgt;
                        if (t < 0 || t > cout[ci].Length) problems.Add($"{stem} c{ci} r{b.Rid:x2}: jump target {t} outside chunk");
                        else if (b.Off <= t && t < b.Off + b.Len && !starts.Contains(t - b.Off)) problems.Add($"{stem} c{ci} r{b.Rid:x2}: jump lands mid-instruction at +{t - b.Off:x}");
                    }
                }
            }
        }
        return problems;
    }
}
