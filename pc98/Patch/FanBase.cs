using System.Text.RegularExpressions;

namespace Pc98.Patch;

// Uses the fan translation (base.bps) as the base and fills its gaps with ours.
sealed class Merged
{
    public Dictionary<string, string> Scripts = new(), Exe = new(), MapNames = new(), Places = new();
    public string QolJson;
    public int Unfilled;
}

static class FanBase
{
    static readonly Regex Jp = new(@"[぀-ヿ一-鿿ｦ-ﾟ]", RegexOptions.Compiled);
    static readonly Regex Tag = new(@"\{[^{}]*\}", RegexOptions.Compiled);
    public static bool Japanese(string s) => Jp.IsMatch(Tag.Replace(s, ""));

    static bool TextOp(int op) => Script.IsDict(op) || Script.TextTags.ContainsKey(op);

    static int? JumpDefects(byte[] ch)
    {
        try
        {
            var recs = Script.ParseChunk(ch);
            var starts = new HashSet<int>(); var jl = new List<int>();
            foreach (var r in recs)
            {
                var (items, js) = Script.ItemsOf(r);
                foreach (var it in items) starts.Add(r.Off + it.A);
                starts.Add(r.Off + r.Len);
                jl.AddRange(js.Select(j => r.Off + j.t));
            }
            return jl.Count(T => !starts.Contains(T) && T != ch.Length);
        }
        catch (Exception) { return null; }
    }

    // chunks the base patch broke (jump integrity worse than the original)
    static SortedSet<(string stem, int ci)> BrokenChunks(string orig, string baseDir)
    {
        var bad = new SortedSet<(string, int)>();
        foreach (var path in Script.ScriptFiles(baseDir))
        {
            string stem = Path.GetFileNameWithoutExtension(path).ToUpperInvariant();
            var (pre, fid) = Script.ParseName(path);
            var oc = Gmt.Load(Path.Combine(orig, stem + ".BIN"), pre, fid);
            var bc = Gmt.Load(path, pre, fid);
            for (int ci = 0; ci < Math.Min(oc.Count, bc.Count); ci++)
                if (!oc[ci].AsSpan().SequenceEqual(bc[ci]) && JumpDefects(oc[ci]) != JumpDefects(bc[ci])) bad.Add((stem, ci));
        }
        return bad;
    }

    // jump anchor: (index of the next real op, mode) where mode 0 = on the op, 1 = start of the text run before it,
    // 2 = on the Back-th last format tag (Op) of that run, 3 = record end
    record struct Key(int J, int Mode, int Back = 0, int Op = 0);

    sealed class Anchors
    {
        readonly List<Item> items; readonly bool[] isText; readonly List<int> real; readonly List<int> pos; readonly int len;
        public readonly List<string> Ops; public readonly List<(int w0, int t)> Jumps;
        public Anchors(Rec rec)
        {
            (items, Jumps) = Script.ItemsOf(rec); len = rec.Len;
            isText = items.Select(it => it.Kind == Kind.Text || (it.Kind == Kind.Op && TextOp(it.Op))).ToArray();
            real = Enumerable.Range(0, items.Count).Where(i => !isText[i]).ToList();
            Ops = real.Select(i => items[i].Kind == Kind.Op ? "op" + items[i].Op : items[i].Kind.ToString()).ToList();
            pos = items.Select(it => it.A).ToList();
        }
        (List<int> tags, int start) TagsBefore(int j)
        {
            int i = j < real.Count ? real[j] : items.Count, k = i;
            while (k > 0 && isText[k - 1]) k--;
            return (Enumerable.Range(k, i - k).Where(m => items[m].Kind == Kind.Op && Script.TextTags.ContainsKey(items[m].Op)).ToList(), k);
        }
        public Key? KeyOf(int off)
        {
            if (off == len) return new Key(0, 3);
            int i = pos.IndexOf(off);
            if (i < 0) return null;
            int j = real.FindIndex(r => r >= i); if (j < 0) j = real.Count;
            if (!isText[i]) return new Key(j, 0);
            var (tags, start) = TagsBefore(j);
            if (i == start) return new Key(j, 1);
            int ti = tags.IndexOf(i);
            if (ti >= 0) return new Key(j, 2, tags.Count - ti, items[i].Op);
            return null;
        }
        public int Resolve(Key key)
        {
            if (key.Mode == 3) return len;
            int i = key.J < real.Count ? real[key.J] : items.Count;
            if (key.Mode == 0) return pos[i]; // IndexOutOfRange when the op is gone: caught by the caller
            var (tags, start) = TagsBefore(key.J);
            if (key.Mode == 2)
            {
                if (key.Back > tags.Count || items[tags[^key.Back]].Op != key.Op) throw new DecodeException("format tag sequence changed");
                return pos[tags[^key.Back]];
            }
            return start < items.Count ? pos[start] : len;
        }
    }

    // recompute the base chunk's jumps from the original's targets (only text changed) -> bytes or null
    static byte[] RepairJumps(byte[] och, byte[] bch)
    {
        List<Rec> orecs, brecs; Dictionary<int, Anchors> oa, ba;
        try
        {
            orecs = Script.ParseChunk(och); brecs = Script.ParseChunk(bch);
            if (!orecs.Select(r => r.Rid).SequenceEqual(brecs.Select(r => r.Rid))) return null;
            oa = new(); foreach (var r in orecs) oa[r.Rid] = new Anchors(r);
            ba = new(); foreach (var r in brecs) ba[r.Rid] = new Anchors(r);
        }
        catch (Exception) { return null; }
        var o = (byte[])bch.Clone();
        var bmap = new Dictionary<int, Rec>(); foreach (var r in brecs) bmap[r.Rid] = r;
        foreach (var orec in orecs)
        {
            var (oj, bj) = (oa[orec.Rid], ba[orec.Rid]);
            if (!oj.Ops.SequenceEqual(bj.Ops) || oj.Jumps.Count != bj.Jumps.Count) return null;
            for (int n = 0; n < oj.Jumps.Count; n++)
            {
                int T = orec.Off + oj.Jumps[n].t;
                var dst = orecs.FirstOrDefault(r => r.Off <= T && T <= r.Off + r.Len);
                if (dst == null) return null;
                var key = oa[dst.Rid].KeyOf(T - dst.Off);
                if (key == null) return null;
                int newT;
                try { newT = bmap[dst.Rid].Off + ba[dst.Rid].Resolve(key.Value); } catch (Exception) { return null; }
                int word = bmap[orec.Rid].Off + bj.Jumps[n].w0, disp = (newT - (word + 2)) & 0xFFFF;
                o[word] = (byte)disp; o[word + 1] = (byte)(disp >> 8);
            }
        }
        return o;
    }

    // repair the base chunk's jumps, or put the original chunk back; returns the restored "STEM:cCC" keys
    static HashSet<string> RestoreBroken(string orig, string baseDir, SortedSet<(string stem, int ci)> bad, Action<string> log)
    {
        int repaired = 0; var restored = new HashSet<string>();
        foreach (var stem in bad.Select(b => b.stem).Distinct())
        {
            var path = Path.Combine(baseDir, stem + ".BIN");
            var (pre, fid) = Script.ParseName(path);
            var oc = Gmt.Load(Path.Combine(orig, stem + ".BIN"), pre, fid);
            var bc = Gmt.Load(path, pre, fid);
            foreach (var (_, ci) in bad.Where(b => b.stem == stem))
            {
                var fixedCh = RepairJumps(oc[ci], bc[ci]);
                if (fixedCh != null && JumpDefects(fixedCh) == JumpDefects(oc[ci])) { bc[ci] = fixedCh; repaired++; }
                else { bc[ci] = oc[ci]; restored.Add($"{stem}:c{ci:x2}"); }
            }
            File.WriteAllBytes(path, Gmt.Encode(bc, pre, fid));
        }
        log($"fan patch: {bad.Count} script chunks with broken jumps; repaired {repaired}, rebuilt from original {restored.Count}");
        return restored;
    }

    static string Prefix2(string k) { var p = k.Split(':'); return p[0] + ":" + p[1]; }

    // re-align a translation's tags with the source's tag sequence
    static readonly Regex Tok = new(@"\{([^{}]*)\}", RegexOptions.Compiled);
    public static string TagFix(string src, string dst)
    {
        var srcTags = Tok.Matches(src).Select(m => m.Groups[1].Value).Where(t => t is not ("n" or "page")).ToList();
        var o = new System.Text.StringBuilder(); int si = 0, p = 0;
        foreach (Match m in Tok.Matches(dst))
        {
            if (m.Index > p) o.Append(dst, p, m.Index - p);
            p = m.Index + m.Length;
            string val = m.Groups[1].Value;
            if (val is "n" or "page") o.Append('{').Append(val).Append('}');
            else if (si < srcTags.Count && val == srcTags[si]) { o.Append('{').Append(val).Append('}'); si++; }
        }
        if (p < dst.Length) o.Append(dst, p, dst.Length - p);
        for (; si < srcTags.Count; si++) o.Append('{').Append(srcTags[si]).Append('}');
        return o.ToString();
    }

    public static Merged Prepare(string orig, string baseDir, string lang, Action<string> log)
    {
        var m = new Merged();
        var bad = BrokenChunks(orig, baseDir);
        var salvage = new Dictionary<string, string>();
        Dictionary<string, string> before = null;
        if (bad.Count > 0)
        {
            before = Script.Extract(baseDir);
            var keep = RestoreBroken(orig, baseDir, bad, log);
            foreach (var (k, v) in before) if (keep.Contains(Prefix2(k)) && !Japanese(v)) salvage[k] = v;
        }
        var ml = Json.Load(Path.Combine(lang, "scripts.json"));
        var uOrig = Script.Extract(orig);
        var uBase = Script.Extract(baseDir);
        var byText = new Dictionary<string, List<string>>();
        foreach (var k in uOrig.Keys.OrderBy(k => k, StringComparer.Ordinal))
            (byText.TryGetValue(uOrig[k], out var l) ? l : byText[uOrig[k]] = new()).Add(k);
        var fill = new Dictionary<string, string>(); var miss = new Dictionary<string, string>();
        if (salvage.Count > 0)
        {
            static Dictionary<string, List<string>> PerRec(IEnumerable<string> keys) => keys
                .Select(k => { var p = k.Split(':'); var o = p[3].Split('#'); return (rec: $"{p[0]}:{p[1]}:{p[2]}", off: Convert.ToInt32(o[0], 16), dup: o.Length > 1 ? int.Parse(o[1]) : 0, k); })
                .GroupBy(x => x.rec).ToDictionary(g => g.Key, g => g.OrderBy(x => x.off).ThenBy(x => x.dup).ThenBy(x => x.k, StringComparer.Ordinal).Select(x => x.k).ToList());
            var fanG = PerRec(before.Keys);
            var salvPre = salvage.Keys.Select(Prefix2).ToHashSet();
            var baseG = PerRec(uBase.Keys.Where(k => salvPre.Contains(Prefix2(k))));
            int got = 0;
            foreach (var (rec, bkeys) in baseG)
            {
                var fkeys = fanG.GetValueOrDefault(rec) ?? new();
                if (fkeys.Count != bkeys.Count) continue;
                for (int i = 0; i < bkeys.Count; i++)
                    if (!Japanese(before[fkeys[i]])) { fill[bkeys[i]] = before[fkeys[i]]; got++; }
            }
            log($"salvaged fan lines placed: {got}");
        }
        foreach (var (k, s) in uBase)
        {
            if (!Japanese(s) || fill.ContainsKey(k)) continue;
            var cands = byText.GetValueOrDefault(s) ?? new();
            string file = k.Split(':')[0];
            var same = cands.Where(c => c.Split(':')[0] == file).ToList();
            if (same.Count == 0) same = cands;
            var hit = same.FirstOrDefault(ml.ContainsKey);
            if (hit != null) fill[k] = ml[hit]; else miss[k] = s;
        }
        var fixes = Path.Combine(lang, "base_fixes.json");
        if (File.Exists(fixes))
            foreach (var (k, v) in Json.Load(fixes))
                if (miss.Remove(k)) fill[k] = v;
        foreach (var k in fill.Keys.ToList())
            if (uBase.TryGetValue(k, out var src)) fill[k] = TagFix(src, fill[k]);
        m.Scripts = fill; m.Unfilled = miss.Count;

        // EXE strings: keep the fan translation, fill slots still Japanese
        var exe = Json.Load(Path.Combine(lang, "exe.json"));
        var img = ExeFile.Image(baseDir).img;
        foreach (var (k, v) in exe)
        {
            int off = Convert.ToInt32(k.Split(':')[1], 16), end = Array.IndexOf(img, (byte)0, off);
            if (img[off..end].Any(b => b >= 0x80)) m.Exe[k] = v;
        }
        // map and place names: only where the base is still Japanese
        var leftMaps = MapName.Extract(baseDir).Where(kv => Japanese(kv.Value)).Select(kv => kv.Key).ToHashSet();
        var leftPlaces = EtPlace.Extract(baseDir).Where(kv => Japanese(kv.Value)).Select(kv => kv.Key).ToHashSet();
        if (File.Exists(Path.Combine(lang, "mapnames.json")))
            m.MapNames = Json.Load(Path.Combine(lang, "mapnames.json")).Where(kv => leftMaps.Contains(kv.Key)).ToDictionary();
        if (File.Exists(Path.Combine(lang, "places.json")))
            m.Places = Json.Load(Path.Combine(lang, "places.json")).Where(kv => leftPlaces.Contains(kv.Key)).ToDictionary();
        var qol = Path.Combine(lang, "qol.json");
        if (File.Exists(qol)) m.QolJson = File.ReadAllText(qol);
        log($"fan text still Japanese: {fill.Count + miss.Count} lines -> translation found for {fill.Count}, none for {miss.Count}; exe fills {m.Exe.Count}");
        return m;
    }
}
