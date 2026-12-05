using System.Text;
using System.Text.RegularExpressions;

namespace Pc98.Patch;

// Event-script (MS/ID) decoding and translated rebuild. Values are ints or Tup; rendering (Fv) must stay exactly
// as it is, because translation files carry the rendered tags ({wait:1,1}, {str:str0(0,#-17)} ...).
sealed record Tup(string K, params object[] V);
sealed record LPair(int Key, Tup T);

enum Kind { Text, Gaiji, Data, Op }

sealed class Item
{
    public int A, B;            // byte span in the record payload (B may run past the payload end)
    public Kind Kind;
    public string Text;         // Text
    public int B1, B2;          // Gaiji bytes, Data byte (B1)
    public int Op; public List<object> Args;
}

sealed class Rec
{
    public int Rid; public (int g, int b)? Cond; public int Off, Len, HdrOff, HdrLen; public byte[] Chunk;
    public byte[] Payload => Chunk[Off..(Off + Len)];
}

sealed class DecodeException(string m) : Exception(m);

static class Script
{
    // ---------------------------------------------------------------- opcode operand formats
    static readonly (string fmt, string ops)[] FmtGroups =
    [
        ("", "000 00a 01b 01c 110 121 122 123 124 125 126 127 128 129 12a 12b 12c 12d 12e 132 133 134 135 136 137 138 139 13a 13b 157 159 15a 15b 162 163 164 165 166 167 168 169 16a 16b 16c 16d 16e 1b2 1b7 1ba 1d0 1d1 1d2 1d3 1de 1df 1e1 1e2 1e3 1e4 1e5 1e7 1f6 1f7 1f8 1fa 1fb 1fd 1fe 200 201 202 203 208 20a 20b 20c 20d 211 221 222 22e 22f 230 233 234 267 269 26a 26c 272 274 27e 27f 280 283 29c 29f 2a7 2c9 2d2 2d6 2e4 2fe"),
        ("B", "001 002 003 004 005 006 007 008 26f"),
        ("J F", "009 00b 179 17a 17b 17c 17d 17e 2a8"),
        ("R", "00c 00d 2cb"),
        ("L", "00e 00f 111 112 117 118 11b 11c 11d 11e"),
        ("J V", "010 011 012 013 014 015 016 017 105 106 107 108 109 10a 10b 10c 1a5 1a6 212 213 214 215 2ce 2cf 2e1 17f 180 181 182 183 184"),
        ("J V V", "185 186 187 188 189 18a"),
        ("J", "018 158 18b 18c 18d 18e 18f 190 191 192 193 194 195 196 197 198 199 19a 19d 19e 1ab 1ac 1ad 1ae 1af 1b0 218 219 21a 21b 21c 21d 244 245 246 247 248 249 24a 24b 24c 24d 24e 24f 250 251 25e 25f 275 276 277 278 294 295 296 297 2f8 2f9"),
        ("F", "019 01a 156"),
        ("S", "101"),
        ("V", "102 10d 10e 10f 11f 120 12f 130 131 13c 13d 15c 15d 15e 15f 160 161 172 1b1 1bb 1bd 1bf 1c1 1c4 1c5 1d6 1d7 1d8 1d9 1da 1db 1dc 1dd 1f9 1fc 1ff 207 209 23e 273 285 286 287 2b7 2ba 2bc 2bf 2da 2dd 2e2 2e9 2eb 2ed 2f3 2f7 2fa"),
        ("U L", "113 114 115 116"), ("V L", "119 11a 2b0 2b1"), ("U", "13e 13f 140 141 1cf"),
        ("V V V", "170 205 2b3 2b6 2c7 2e0 2ec 2ee 2ef"), ("V V V V V", "171 173 204 29d 2ea"),
        ("V V", "177 178 1c3 1cd 1ce 21f 220 262 263 264 26d 26e 270 271 2ae 2bb 2c5 2c8 2de 2e5 2e6 2fd"),
        ("J U", "19b 19c 19f 1a0 1a1 1a2 1a3 1a4 1a9 1aa 25c 25d"),
        ("B B", "1bc 1be 1c0 1eb 1ec 1ed 1ee 1ef 1f0 1f5 20e 20f 231 232 243 279 27a 27b 27c 27d 281 282 29a 2a2 2aa 2ad 2b4 2c1 2c2 2e3 2e7 23d"),
        ("B B B B", "1c2 1e9 1ea"), ("U V", "1c7 1c8 1c9 1ca 1cb 1cc 1d4 1d5 240 241 242"),
        ("B B V", "1e8 1f1 1f2 2a1 2a5 2a6 2d4 2d7 2fc 14c 14d 14e 14f 150 151 152 153 154 155 2c4 23c"),
        ("B B V V", "1f3 223 224 225 226 227 228 229 22a 22b 22c 265 2a4 2d5 142 143 144 145 146 147 148 149 14a 14b 2c3"),
        ("B B V V V", "1f4 22d"), ("J U V", "216 217"), ("W W", "236"), ("U B V", "23a"), ("W B W", "23b"),
        ("V V V V", "266 268 29b 29e 2db"), ("V W", "26b"), ("B B V V V V R V V V V V", "298"),
        ("V B B", "299 2a0 2af 2b8 2c0 2ca 2cc 2df 2f2 2fb"), ("B B V B B", "2a3"), ("B B V V V V", "2a9"),
        ("B B V V V B B", "2ab"), ("B B V V B B", "2ac"), ("B B B B B B B B B B", "2b2"), ("J V V V", "2b9"),
        ("V V V V V V", "2bd"), ("V V B B V", "2c6"), ("V B B B B", "2cd 2f4"), ("B B U V", "2d0"), ("U V V V", "2d1"),
        ("B B U", "2d3"), ("V V V B B V", "2d8"), ("B B B B B B V V V", "2d9"), ("B B V V V V V", "2dc"), ("V R", "2e8"),
        ("V V B B", "2f0"), ("B B B B V V", "2f1"), ("U F V", "2f5"), ("U F B B", "2f6"),
        ("J FL", "103 104"), ("J VL", "1a7 1a8"), ("BL", "21e"), ("WAIT", "210"), ("BOSS", "2be"),
    ];
    static readonly Dictionary<int, string[]> Fmt = FmtGroups
        .SelectMany(g => g.ops.Split(' ').Select(op => (op: Convert.ToInt32(op, 16), f: g.fmt.Split(' ', StringSplitOptions.RemoveEmptyEntries))))
        .ToDictionary(x => x.op, x => x.f);

    public static readonly Dictionary<int, string> TextTags = new()
    {
        [0x00a] = "n", [0x1ba] = "page", [0x1d0] = "narr", [0x1d1] = "/narr", [0x1d2] = "name", [0x1d3] = "/name", [0x01b] = "chr",
        [0x01c] = "/chr", [0x12c] = "rev", [0x12d] = "/rev", [0x12e] = "revrev", [0x132] = "opaque", [0x133] = "transp",
        [0x134] = "shadow", [0x135] = "/shadow", [0x136] = "half", [0x137] = "small", [0x138] = "sup", [0x139] = "sub",
        [0x13a] = "attr_save", [0x13b] = "attr_load", [0x12f] = "color", [0x130] = "bgcolor", [0x131] = "shcolor",
        [0x13c] = "narr_attr", [0x13d] = "name_attr", [0x101] = "str", [0x102] = "num", [0x210] = "wait", [0x1f9] = "chartime",
        [0x1fa] = "chartime_on", [0x1fb] = "chartime_off", [0x1fc] = "chartime_add", [0x1fd] = "noskip", [0x1fe] = "skip",
        [0x1ff] = "pagetime", [0x200] = "pagekey", [0x201] = "pagewait", [0x202] = "pagescroll", [0x203] = "pageclear",
    };
    public static bool IsDict(int op) => op >= 1 && op <= 8;

    static bool IsLead(int b) => (b >= 0x81 && b <= 0x9f) || (b >= 0xe0 && b <= 0xfc);
    static bool IsTrail(int b) => (b >= 0x40 && b <= 0x7e) || (b >= 0x80 && b <= 0xfc);
    static bool IsText1(int b) => (b >= 0x20 && b <= 0x7e) || (b >= 0xa1 && b <= 0xdf);

    static readonly string[] dbcs = new string[65536];
    static string Dbcs(int b, int c)
    {
        int k = (b << 8) | c;
        return dbcs[k] ??= Gmt.Sjis.GetString([(byte)b, (byte)c]);
    }
    static readonly string[] sbcs = Enumerable.Range(0, 256).Select(b => Gmt.Sjis.GetString([(byte)b])).ToArray();

    // ---------------------------------------------------------------- decoder (Dec / ReDec)
    sealed class Dec
    {
        readonly byte[] chunk; readonly int off, len, contOff;
        public int P, Pad;
        public readonly List<(int w0, int t)> Jumps = new();
        public Dec(Rec r) { chunk = r.Chunk; off = r.Off; len = r.Len; contOff = r.Off + r.Len; }
        int ContLen => chunk.Length - contOff;
        public int Byte()
        {
            if (P < len) return chunk[off + P++];
            int q = P - len;
            if (q < ContLen) { P++; return chunk[contOff + q]; }
            if (Pad < 32) { P++; Pad++; return 0; }
            throw new DecodeException("operand more than 32 bytes past the end of the chunk");
        }
        public int Peek(int i = 0)
        {
            if (P + i < len) return chunk[off + P + i];
            int q = P + i - len;
            return q < ContLen ? chunk[contOff + q] : 0;
        }
        public int Word() { int a = Byte(); return a | Byte() << 8; }
        public Tup Val()
        {
            int t = Byte();
            if (t == 0) return new("c", Byte());
            if (t == 1 || (0x0d <= t && t <= 0x18)) return new("c", Word());
            if (t == 2) { int lo = Word(); long v = (long)lo | (long)Word() << 16; return new("c", v); }
            if (t == 3) return new("var", Byte());
            if (t == 4) { int b = Byte(); return new("c", b > 127 ? b - 256 : b); }
            if (t == 5) { int w = Word(); return new("c", w > 32767 ? w - 65536 : w); }
            string k = $"v{t:x2}";
            if (t is 6 or 7 or 0x4b or 0x4c or 0x4d or 0x4e or 0x4f) return new(k, Val());
            if (t is 9 or 0x0b or 0x2a) return new(k, Word());
            if (t is 0x28 or 0x29) return new(k, Byte());
            if (t == 0x0a || t == 0x0c || (0x19 <= t && t <= 0x27) || (0x2b <= t && t <= 0x30) || (0x38 <= t && t <= 0x4a) || (0x50 <= t && t <= 0x5d))
                return new(k, Unit());
            return new(k);
        }
        Tup Unit() { int k = Byte(); return new("unit", k, Val()); }
        Tup Str()
        {
            int t = Byte();
            if (t is 0 or 1 or 2 or 3 or 7 or 8 or 9 or 10 or 11 or 16 or 18) { int b = Byte(); return new($"str{t}", b, Val()); }
            return new($"str{t}", Val());
        }
        Tup Jump()
        {
            int w0 = P, w = Word();
            int t = (P + (w < 0x8000 ? w : w - 0x10000)) & 0xffff;
            Jumps.Add((w0, t));
            return new("J", t);
        }
        Tup Flag() { int g = Byte(); return new("F", g, Byte()); }
        Tup RecRef() { int f = Byte(); return new("R", f, Byte()); }

        List<object> Operands(int op)
        {
            var o = new List<object>();
            if (!Fmt.TryGetValue(op, out var fmt)) return o;
            foreach (var t in fmt)
                switch (t)
                {
                    case "B": o.Add(Byte()); break;
                    case "W": o.Add(Word()); break;
                    case "V": o.Add(Val()); break;
                    case "U": o.Add(Unit()); break;
                    case "S": o.Add(Str()); break;
                    case "J": o.Add(Jump()); break;
                    case "F": o.Add(Flag()); break;
                    case "R": o.Add(RecRef()); break;
                    case "L":
                        {
                            var l = new List<LPair>();
                            while (true)
                            {
                                int k = Byte();
                                if (k == 0xff) break;
                                l.Add(new LPair(k, Byte() != 0 ? Jump() : RecRef()));
                            }
                            o.Add(new Tup("L", l.ToArray()));
                            break;
                        }
                    case "FL":
                        {
                            var l = new List<object>();
                            while (true) { var f = Flag(); if ((int)f.V[1] == 0xff) break; l.Add(f); }
                            o.Add(new Tup("FL", l));
                            break;
                        }
                    case "BL":
                        {
                            var l = new List<object>();
                            while (true) { int b = Byte(); if (b == 0xff) break; l.Add(b); }
                            o.Add(new Tup("BL", l));
                            break;
                        }
                    case "VL":
                        {
                            var l = new List<object>();
                            while (true)
                            {
                                var v = Val();
                                if (v.K == "c" && Convert.ToInt64(v.V[0]) is -1 or 0xffff or 0xffffffff) break;
                                l.Add(v);
                            }
                            o.Add(new Tup("VL", l));
                            break;
                        }
                    case "WAIT":
                        {
                            int a = Byte(), m = Byte(); o.Add(a); o.Add(m);
                            if (m is 0 or 2) o.Add(Byte());
                            break;
                        }
                    case "BOSS":
                        {
                            int m = Byte(); o.Add(m);
                            if (m != 0) { o.Add(Byte()); o.Add(Byte()); }
                            else for (int i = 0; i < 6; i++) o.Add(Val());
                            break;
                        }
                }
            return o;
        }

        // the inline ID-record table after op 0x011's operands
        List<(int, int, int)> IdTable(out int n)
        {
            var ent = new List<(int, int, int)>(); int q = 0; n = 0;
            while (ent.Count < 40)
            {
                int f = Peek(q), r = Peek(q + 1), k = Peek(q + 2);
                if (f < 0x80) return null;
                ent.Add((f, r, k)); q += 3;
                if (k == 0xff) { n = q; return ent; }
                if (Peek(q) != 0x00) return null;
                q += 1;
            }
            return null;
        }

        public Item Next()
        {
            var it = new Item { A = P };
            int b = Byte();
            if (b >= 0x20)
            {
                if (IsLead(b))
                {
                    int c = Peek();
                    if (IsTrail(c))
                    {
                        c = Byte();
                        string t = Dbcs(b, c);
                        if (t.Contains('�')) { it.Kind = Kind.Gaiji; it.B1 = b; it.B2 = c; }
                        else { it.Kind = Kind.Text; it.Text = t; }
                    }
                    else { it.Kind = Kind.Data; it.B1 = b; }
                }
                else if (IsText1(b)) { it.Kind = Kind.Text; it.Text = sbcs[b]; }
                else { it.Kind = Kind.Op; it.Op = 0x400 | b; it.Args = new(); }
                it.B = P; return it;
            }
            int op = b;
            if (b is 0x1d or 0x1e or 0x1f) op = (b == 0x1d ? 0x300 : b == 0x1e ? 0x200 : 0x100) + Byte();
            it.Kind = Kind.Op; it.Op = op;
            if (op > 0x2fe) { it.Args = new(); it.B = P; return it; }
            it.Args = Operands(op == 0x162 ? 0x1de : op);
            if (op == 0x011)
            {
                var ent = IdTable(out int n);
                if (ent != null) { P += n; it.Args.Add(new Tup("T", ent)); }
            }
            it.B = P; return it;
        }
    }

    // -> (items, jumps); throws on undecodable records
    public static (List<Item> items, List<(int w0, int t)> jumps) ItemsOf(Rec r)
    {
        var d = new Dec(r); var o = new List<Item>();
        while (d.P < r.Len) o.Add(d.Next());
        return (o, d.Jumps);
    }

    // ---------------------------------------------------------------- rendering
    public static string Fv(object v)
    {
        switch (v)
        {
            case int i: return i.ToString();
            case long l: return l.ToString();
            case Tup t:
                switch (t.K)
                {
                    case "c": return "#" + Fv(t.V[0]);
                    case "var": return $"var[{t.V[0]}]";
                    case "unit": return $"unit({t.V[0]},{Fv(t.V[1])})";
                    case "J": return $"L_{(int)t.V[0]:x4}";
                    case "F": { int g = (int)t.V[0]; return $"{((g & 0x80) != 0 ? "!" : "")}flag({g & 0x7f:x2}:{(int)t.V[1]:x2})"; }
                    case "R": return $"rec({FnameOf((int)t.V[0])}:{(int)t.V[1]:x2})";
                    case "L": return "{" + string.Join(", ", t.V.Cast<LPair>().Select(p => $"{p.Key}:{Fv(p.T)}")) + "}";
                    case "T": return "{" + string.Join(", ", ((List<(int f, int r, int x)>)t.V[0]).Select(e => $"{FnameOf(e.f)}:{e.r:x2}/{e.x:x2}")) + "}";
                    case "FL" or "BL" or "VL": return "[" + string.Join(", ", ((List<object>)t.V[0]).Select(Fv)) + "]";
                    default: return t.K + "(" + string.Join(",", t.V.Select(Fv)) + ")";
                }
        }
        throw new ArgumentException("bad operand " + v);
    }
    static string FnameOf(int f) => f < 0xe0 ? $"MS{f:X4}" : $"id{f:X2}";

    public static string TagText(int op, List<object> args) =>
        "{" + TextTags[op] + (args.Count > 0 ? ":" + string.Join(",", args.Select(Fv)) : "") + "}" + (op == 0x00a ? "\n" : "");
    static string TagStr(int op, List<object> args) { var t = TagText(op, args); return t.EndsWith('\n') ? t[..^1] : t; }

    public static IEnumerable<object> Walk(IEnumerable<object> args)
    {
        foreach (var a in args)
        {
            yield return a;
            if (a is Tup t)
            {
                if (t.K == "L") foreach (var p in t.V.Cast<LPair>()) yield return p.T;
                else foreach (var y in Walk(t.V.Where(y => y is Tup))) yield return y;
            }
        }
    }

    // ---------------------------------------------------------------- records
    // walks to the chunk end (the fan patch stores wrong counts)
    public static List<Rec> ParseChunk(byte[] ch)
    {
        int p = 2; var recs = new List<Rec>();
        while (p < ch.Length)
        {
            int hdr = p, rid = ch[p], ln = U16(ch, p + 1); p += 3;
            (int, int)? cond = null;
            if (ln == 0xFFFF) { cond = (ch[p], ch[p + 1]); ln = U16(ch, p + 2); p += 4; }
            recs.Add(new Rec { Rid = rid, Cond = cond, Off = p, Len = ln, HdrOff = hdr, HdrLen = p - hdr, Chunk = ch });
            p += ln;
        }
        if (p != ch.Length) throw new DecodeException($"record table ends at {p} of {ch.Length}");
        return recs;
    }
    static int U16(byte[] b, int p)
    {
        if (p + 2 > b.Length) throw new DecodeException("short record header");
        return b[p] | b[p + 1] << 8;
    }

    // trusts the record count
    static List<Rec> ParseRecords(byte[] ch)
    {
        int n = U16(ch, 0), p = 2; var o = new List<Rec>();
        for (int i = 0; i < n; i++)
        {
            int rid = ch[p], ln = U16(ch, p + 1); p += 3; (int, int)? cond = null;
            if (ln == 0xffff) { cond = (ch[p], ch[p + 1]); ln = U16(ch, p + 2); p += 4; }
            o.Add(new Rec { Rid = rid, Cond = cond, Off = p, Len = ln, Chunk = ch }); p += ln;
        }
        if (p != ch.Length) throw new DecodeException($"record table ends at {p} of {ch.Length}");
        return o;
    }

    public static (string pre, int fid) ParseName(string fn)
    {
        var stem = Path.GetFileNameWithoutExtension(fn).ToUpperInvariant();
        return stem.StartsWith("MS") || stem.StartsWith("ID") ? (stem[..2], Convert.ToInt32(stem[2..], 16)) : (null, 0);
    }

    public static List<string> ScriptFiles(string d) =>
        Directory.EnumerateFiles(d).Where(f => f.EndsWith(".BIN", StringComparison.OrdinalIgnoreCase) && ParseName(f).pre != null)
            .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal).ToList();

    // ---------------------------------------------------------------- dictionary records (World)
    public sealed class World(string d)
    {
        readonly Dictionary<int, List<List<Rec>>> files = new();
        readonly Dictionary<(int, int), string> cache = new();

        List<List<Rec>> ScriptOf(int fileno)
        {
            if (files.TryGetValue(fileno, out var s)) return s;
            var path = Path.Combine(d, $"MS{fileno:X4}.BIN");
            if (!File.Exists(path)) return files[fileno] = null;
            var chunks = Gmt.Load(path, "MS", fileno);
            return files[fileno] = chunks.Where(c => c.Length > 2 || (c.Length == 2 && (c[0] | c[1]) != 0)).Select(ParseRecords).ToList();
        }

        Rec Record(int fileno, int rid) => ScriptOf(fileno)?.SelectMany(c => c).FirstOrDefault(r => r.Rid == rid);

        // text of dictionary record rid of MS(7F00+n-1); bytecode records become {dictN:RR!}
        public string DictText(int n, int rid, int depth = 0)
        {
            if (cache.TryGetValue((n, rid), out var c)) return c;
            var rec = Record(0x7eff + n, rid);
            if (rec == null || depth >= 8) return $"{{dict{n}:{rid:x2}?}}";
            var (items, _) = ItemsOf(rec);
            foreach (var it in items)
            {
                if (it.Kind != Kind.Op) continue;
                if (IsDict(it.Op) || TextTags.ContainsKey(it.Op) || it.Op == 0) continue;
                return cache[(n, rid)] = $"{{dict{n}:{rid:x2}!}}";
            }
            var sb = new StringBuilder();
            foreach (var it in items)
            {
                if (it.Kind == Kind.Text) sb.Append(it.Text);
                else if (it.Kind == Kind.Gaiji) sb.Append($"{{gaiji:{it.B1:x2}{it.B2:x2}}}");
                else if (it.Kind == Kind.Op && IsDict(it.Op)) sb.Append(DictText(it.Op, (int)it.Args[0], depth + 1));
                else if (it.Kind == Kind.Op && it.Op == 0) break;
                else if (it.Kind == Kind.Op && TextTags.ContainsKey(it.Op)) sb.Append(TagText(it.Op, it.Args));
                else if (it.Kind == Kind.Op) sb.Append($"{{{it.Op:x3}}}");
            }
            return cache[(n, rid)] = sb.ToString();
        }
    }

    // ---------------------------------------------------------------- text runs
    static readonly Regex Exp = new(@"\{(?!n\}|page\}|gaiji:|dict)[^{}]*\}", RegexOptions.Compiled);
    static readonly Regex Token = new(@"\{([^{}]*)\}", RegexOptions.Compiled);

    public enum RunKind { Plain, Frag, Skip }

    static (string text, int next, RunKind kind) RenderRun(World w, List<Item> items, int i, HashSet<int> labels)
    {
        var sb = new StringBuilder(); var kind = RunKind.Plain; int i0 = i;
        for (; i < items.Count; i++)
        {
            var it = items[i];
            if (i > i0 && labels.Contains(it.A)) break;
            if (it.Kind == Kind.Text) sb.Append(it.Text);
            else if (it.Kind == Kind.Gaiji) sb.Append($"{{gaiji:{it.B1:x2}{it.B2:x2}}}");
            else if (it.Kind == Kind.Op && IsDict(it.Op))
            {
                var t = w.DictText(it.Op, (int)it.Args[0]);
                if (t.StartsWith("{dict")) { kind = RunKind.Frag; sb.Append($"{{dict{it.Op}:{(int)it.Args[0]:x2}!}}"); }
                else
                {
                    t = Exp.Replace(t, "").Replace("\n", "");
                    if (t.Contains('{')) kind = RunKind.Skip;
                    sb.Append(t);
                }
            }
            else if (it.Kind == Kind.Op && TextTags.ContainsKey(it.Op)) sb.Append(TagStr(it.Op, it.Args));
            else break;
        }
        return (sb.ToString(), i, kind);
    }

    public static List<(int i0, int i1, string text, RunKind kind)> RunsOf(World w, List<Item> items, HashSet<int> labels)
    {
        var o = new List<(int, int, string, RunKind)>();
        int i = 0;
        while (i < items.Count)
        {
            var it = items[i];
            if (it.Kind is Kind.Text or Kind.Gaiji || (it.Kind == Kind.Op && (IsDict(it.Op) || TextTags.ContainsKey(it.Op))))
            {
                var (t, j, kind) = RenderRun(w, items, i, labels);
                o.Add((i, j, t, kind)); i = j;
            }
            else i++;
        }
        return o;
    }

    public static HashSet<int> LabelsOf(List<Item> items) =>
        items.Where(it => it.Kind == Kind.Op).SelectMany(it => Walk(it.Args)).OfType<Tup>().Where(t => t.K == "J").Select(t => (int)t.V[0]).ToHashSet();

    static byte[] Slice(Rec r, int a, int b) { b = Math.Min(b, r.Len); a = Math.Min(a, b); return r.Chunk[(r.Off + a)..(r.Off + b)]; }

    static byte[] EmitRun(Rec r, World w, List<Item> items, int i0, int i1, string text, string key)
    {
        var own = new List<(string val, byte[] bytes)>();
        for (int i = i0; i < i1; i++)
        {
            var it = items[i];
            if (it.Kind == Kind.Op && IsDict(it.Op))
            {
                if (w.DictText(it.Op, (int)it.Args[0]).StartsWith("{dict")) own.Add(($"dict{it.Op}:{(int)it.Args[0]:x2}!", Slice(r, it.A, it.B)));
            }
            else if (it.Kind == Kind.Op && TextTags.ContainsKey(it.Op) && it.Op is not (0x00A or 0x1BA))
                own.Add((TagStr(it.Op, it.Args)[1..^1], Slice(r, it.A, it.B)));
        }
        var o = new List<byte>(); int ti = 0, p = 0;
        void Txt(string s)
        {
            foreach (char ch in s)
            {
                if (ch <= 0x7F) { o.Add((byte)ch); continue; }
                // the game's own symbols (ＭＡＧ, ◆) come back in translations: full-width characters that read back as themselves.
                // Not half-width kana: a lone one in extracted text is a control byte after a jump label (MS0011's ﾒ)
                byte[] b;
                try { b = Gmt.Sjis.GetBytes(ch.ToString()); } catch (EncoderFallbackException) { b = []; }
                if (b.Length != 2 || Gmt.Sjis.GetString(b) != ch.ToString())
                    throw new DecodeException($"{key}: character '{ch}' is not in the game's character set in '{s}'");
                o.AddRange(b);
            }
        }
        foreach (Match m in Token.Matches(text))
        {
            if (m.Index > p) Txt(text[p..m.Index]);
            p = m.Index + m.Length;
            string val = m.Groups[1].Value;
            if (val == "n") o.Add(0x0A);
            else if (val == "page") { o.Add(0x1f); o.Add(0xba); }
            else if (val.StartsWith("gaiji:")) o.AddRange(Convert.FromHexString(val[6..]));
            else
            {
                if (ti >= own.Count || own[ti].val != val) throw new DecodeException($"{key}: expected {(ti < own.Count ? own[ti].val : "<end>")}, got {val}");
                o.AddRange(own[ti].bytes); ti++;
            }
        }
        if (p < text.Length) Txt(text[p..]);
        if (ti != own.Count) throw new DecodeException($"{key}: missing tag {own[ti].val}");
        return o.ToArray();
    }

    // ---------------------------------------------------------------- rebuild
    static (byte[] payload, List<(int a, int b, int n)> segs, List<(int w0, int t)> jumps, Dictionary<int, int?> wordNew)
        RebuildRecord(World w, Rec rec, Dictionary<string, string> tr, HashSet<int> incoming)
    {
        var (items, jumps) = ItemsOf(rec);
        var labels = LabelsOf(items); labels.UnionWith(incoming);
        var edits = new Dictionary<int, (int i1, byte[] nb)>();
        foreach (var (i0, i1, t, kind) in RunsOf(w, items, labels))
        {
            string key = $"r{rec.Rid:x2}:{items[i0].A:x4}";
            if (!tr.TryGetValue(key, out var val) || kind == RunKind.Skip) continue;
            int end = i1 < items.Count ? items[i1].A : rec.Len;
            if (labels.Any(lab => items[i0].A < lab && lab < end)) continue;
            edits[i0] = (i1, EmitRun(rec, w, items, i0, i1, val, key));
        }
        var o = new List<byte>(); var segs = new List<(int, int, int)>();
        for (int i = 0; i < items.Count;)
        {
            if (edits.TryGetValue(i, out var e))
            {
                int oa = items[i].A, ob = e.i1 < items.Count ? items[e.i1].A : rec.Len;
                segs.Add((oa, ob, o.Count)); o.AddRange(e.nb); i = e.i1;
            }
            else
            {
                int a = items[i].A, b = items[i].B;
                segs.Add((a, b, o.Count)); o.AddRange(Slice(rec, a, b)); i++;
            }
        }
        var wordNew = new Dictionary<int, int?>();
        foreach (var (w0, _) in jumps)
        {
            var hit = segs.FirstOrDefault(s => s.Item1 <= w0 && w0 < s.Item2, (-1, -1, -1));
            wordNew[w0] = hit.Item1 < 0 ? null : hit.Item3 + (w0 - hit.Item1);
        }
        return (o.ToArray(), segs, jumps, wordNew);
    }

    // true if a jump in the untouched chunk lands mid-instruction or outside it: such chunks must stay byte-exact
    static bool DataDriven(byte[] chunk)
    {
        var recs = ParseChunk(chunk);
        var starts = new HashSet<int>(); var jl = new List<int>();
        foreach (var r in recs)
        {
            List<Item> items; List<(int, int t)> js;
            try { (items, js) = ItemsOf(r); } catch (Exception) { return true; }
            foreach (var it in items) starts.Add(r.Off + it.A);
            starts.Add(r.Off + r.Len);
            jl.AddRange(js.Select(j => r.Off + j.t));
        }
        return jl.Any(T => !starts.Contains(T) && T != chunk.Length);
    }

    public static byte[] RebuildChunk(World w, byte[] chunk, Dictionary<string, string> tr)
    {
        if (DataDriven(chunk)) return chunk;
        var skip = new HashSet<int>();
        while (true)
        {
            var (o, failed) = RebuildOnce(w, chunk, tr, skip);
            failed.ExceptWith(skip);
            if (failed.Count == 0) return o;
            skip.UnionWith(failed);
        }
    }

    static (byte[], HashSet<int>) RebuildOnce(World w, byte[] chunk, Dictionary<string, string> tr, HashSet<int> skip)
    {
        var failed = new HashSet<int>();
        var recs = ParseChunk(chunk);
        var incoming = recs.ToDictionary(r => r, _ => new HashSet<int>());
        foreach (var src in recs)
        {
            List<(int w0, int t)> js;
            try { js = ItemsOf(src).jumps; } catch (Exception) { continue; }
            foreach (var (_, tgt) in js)
            {
                int T = src.Off + tgt;
                var r = recs.FirstOrDefault(x => x.Off <= T && T < x.Off + x.Len);
                if (r == null) continue;
                if (r != src) incoming[r].Add(T - r.Off);
                HashSet<int> starts;
                try { starts = ItemsOf(r).items.Select(it => it.A).ToHashSet(); } catch (Exception) { starts = new(); }
                if (!starts.Contains(T - r.Off)) { skip.Add(r.Rid); skip.Add(src.Rid); }
            }
        }
        var built = new List<(Rec rec, byte[] payload, List<(int a, int b, int n)> segs, List<(int w0, int t)> jumps, Dictionary<int, int?> wordNew)>();
        foreach (var rec in recs)
        {
            try
            {
                if (skip.Contains(rec.Rid)) throw new DecodeException("jump remap failed earlier");
                var (p, s, j, wn) = RebuildRecord(w, rec, tr, incoming[rec]);
                built.Add((rec, p, s, j, wn));
            }
            catch (Exception)
            {
                List<(int w0, int t)> jumps;
                try { jumps = ItemsOf(rec).jumps; } catch (Exception) { jumps = new(); }
                var wn = new Dictionary<int, int?>();
                foreach (var (w0, _) in jumps) wn[w0] = w0;
                built.Add((rec, rec.Payload, [(0, rec.Len, 0)], jumps, wn));
            }
        }
        var nc = new List<byte> { (byte)recs.Count, (byte)(recs.Count >> 8) };
        var maps = new List<(int a, int b, int n)>();
        var recNewOff = new Dictionary<Rec, int>();
        foreach (var (rec, payload, segs, _, _) in built)
        {
            int newHdr = nc.Count;
            nc.Add((byte)rec.Rid);
            if (rec.Cond is { } c) { nc.AddRange([0xFF, 0xFF, (byte)c.g, (byte)c.b]); }
            nc.Add((byte)payload.Length); nc.Add((byte)(payload.Length >> 8));
            int newOff = nc.Count; recNewOff[rec] = newOff;
            maps.Add((rec.HdrOff, rec.HdrOff + rec.HdrLen, newHdr));
            foreach (var (a, b, n) in segs) maps.Add((rec.Off + a, rec.Off + b, newOff + n));
            nc.AddRange(payload);
        }
        maps.Sort();
        maps.Add((chunk.Length, chunk.Length + 1, nc.Count));
        int M(int x)
        {
            int lo = 0, hi = maps.Count;
            while (lo < hi) { int mid = (lo + hi) / 2; if (maps[mid].a <= x) lo = mid + 1; else hi = mid; }
            if (lo == 0) throw new DecodeException($"offset {x} below the first segment");
            var (a, b, nb) = maps[lo - 1];
            if (!(a <= x && x < b)) throw new DecodeException($"offset {x} is inside a translated span");
            return nb + (x - a);
        }
        var arr = nc.ToArray();
        foreach (var (rec, _, _, jumps, wordNew) in built)
            foreach (var (w0, tgt) in jumps)
            {
                if (!wordNew.TryGetValue(w0, out var wn) || wn == null) continue;
                int newWord = recNewOff[rec] + wn.Value, newT;
                try { newT = M(rec.Off + tgt); } catch (DecodeException) { failed.Add(rec.Rid); continue; }
                int disp = (newT - (newWord + 2)) & 0xFFFF;
                arr[newWord] = (byte)disp; arr[newWord + 1] = (byte)(disp >> 8);
            }
        List<Rec> check;
        try { check = ParseChunk(arr); }
        catch (Exception) { failed.UnionWith(built.Select(b => b.rec.Rid)); return (arr, failed); }
        foreach (var crec in check)
        {
            if (skip.Contains(crec.Rid)) continue;
            List<Item> ci; List<(int, int t)> cj;
            try { (ci, cj) = ItemsOf(crec); } catch (Exception) { failed.Add(crec.Rid); continue; }
            var cs = ci.Select(it => it.A).ToHashSet(); cs.Add(crec.Len);
            if (cj.Any(j => 0 <= j.t && j.t < crec.Len && !cs.Contains(j.t))) failed.Add(crec.Rid);
        }
        return (arr, failed);
    }

    // ---------------------------------------------------------------- whole files
    static readonly Regex TagRx = new(@"\{[^}]*\}", RegexOptions.Compiled);
    static bool IsAlnum(char c) => char.IsLetterOrDigit(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.OtherNumber or System.Globalization.UnicodeCategory.LetterNumber;

    // every translatable text run, key "FILE:cCC:rRR:OOOO" -> text
    public static Dictionary<string, string> Extract(string d)
    {
        var w = new World(d); var units = new Dictionary<string, string>();
        foreach (var path in ScriptFiles(d))
        {
            var (pre, fid) = ParseName(path);
            string stem = Path.GetFileNameWithoutExtension(path).ToUpperInvariant();
            List<byte[]> chunks;
            try { chunks = Gmt.Load(path, pre, fid); } catch (Exception) { continue; }
            for (int ci = 0; ci < chunks.Count; ci++)
            {
                List<Rec> recs;
                try { recs = ParseChunk(chunks[ci]); } catch (Exception) { continue; }
                foreach (var rec in recs)
                {
                    List<Item> items;
                    try { items = ItemsOf(rec).items; } catch (Exception) { continue; }
                    var labels = LabelsOf(items);
                    foreach (var (i0, i1, t, kind) in RunsOf(w, items, labels))
                    {
                        if (!TagRx.Replace(t, "").Any(IsAlnum)) continue;
                        string key = $"{stem}:c{ci:x2}:r{rec.Rid:x2}:{items[i0].A:x4}";
                        int end = i1 < items.Count ? items[i1].A : rec.Len;
                        if (kind == RunKind.Skip || labels.Any(lab => items[i0].A < lab && lab < end)) continue;
                        if (units.ContainsKey(key)) key += "#2";
                        units[key] = t;
                    }
                }
            }
        }
        return units;
    }

    // per-chunk translation subsets: "FILE:cCC:" prefix stripped
    public static Dictionary<int, Dictionary<string, string>> ByChunk(Dictionary<string, string> tr, string stem)
    {
        var o = new Dictionary<int, Dictionary<string, string>>();
        foreach (var (k, v) in tr)
        {
            if (!k.StartsWith(stem + ":c") || k.Length < stem.Length + 6 || k[stem.Length + 4] != ':') continue;
            int ci = Convert.ToInt32(k.Substring(stem.Length + 2, 2), 16);
            (o.TryGetValue(ci, out var d) ? d : o[ci] = new())[k[(stem.Length + 5)..]] = v;
        }
        return o;
    }

    // rebuild every script file of d with tr, written to outDir
    public static void Apply(string d, Dictionary<string, string> tr, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var w = new World(d);
        var byStem = tr.Keys.Select(k => k.Split(':')[0]).Distinct().ToHashSet();
        foreach (var path in ScriptFiles(d))
        {
            var (pre, fid) = ParseName(path);
            string stem = Path.GetFileNameWithoutExtension(path).ToUpperInvariant();
            var chunks = Gmt.Load(path, pre, fid);
            var sub = byStem.Contains(stem) ? ByChunk(tr, stem) : new();
            var nc = chunks.Select((ch, ci) => RebuildChunk(w, ch, sub.GetValueOrDefault(ci) ?? new())).ToList();
            File.WriteAllBytes(Path.Combine(outDir, Path.GetFileName(path)), Gmt.Encode(nc, pre, fid));
        }
    }
}
