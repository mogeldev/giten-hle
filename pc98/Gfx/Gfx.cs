namespace Pc98.Gfx;

/// <summary>FC graphics and A fonts.</summary>
public static class Gfx
{
    public sealed class Chunk
    {
        public int Index;
        public List<(int Pal, Pic Pic)> Images = new();   // one per palette entry (palette 0 first)
        public Pic Pic => Images.Count > 0 ? Images[0].Pic : null;
        public string Error;     // parse error, or missing-cell note
    }

    static readonly byte[] DH = Convert.FromHexString("00ff00ff00ff00ff00ff00ff00ff8888");
    static readonly byte[] DL = Convert.FromHexString("888800ffff00888800ffff0000ff8888");

    static int U16(byte[] b, int o) => b[o] | b[o + 1] << 8;
    static int U32(byte[] b, int o) => BitConverter.ToInt32(b, o);

    static void Copy8(byte[] b, ref int p, byte[] dst)
    {
        if (p + 8 > b.Length) throw new InvalidDataException("char data overruns");
        Array.Copy(b, p, dst, 0, 8); p += 8;
    }

    /// <summary>One char (port of 0871:55f8) into buf[4 planes][8 rows]. Returns new p.</summary>
    static int DecodeChar(byte[] b, int p, byte[][] buf)
    {
        int bl = b[p++], t = bl & 15; byte dh = DH[t], dl = DL[t];
        bool Bit(int i) => ((bl >> (7 - i)) & 1) != 0;
        void RowMask(int pl, int dflt, bool run)  // dflt -1 = leave unset rows alone
        {
            int m = b[p++];
            for (int r = 0; r < 8; r++)
            {
                if ((m & (0x80 >> r)) != 0) buf[pl][r] = b[p++];
                else if (dflt >= 0) buf[pl][r] = (byte)dflt;
                if (run) dflt = buf[pl][r];  // unset rows repeat the row above
            }
        }
        if (t < 2)
        {
            for (int i = 0; i < 4; i++)
                if (Bit(i)) Copy8(b, ref p, buf[i]); else Array.Fill(buf[i], dh);
        }
        else if (t < 6 || (t >= 12 && t < 14))
        {
            for (int i = 0; i < 4; i++)
                if (Bit(i)) RowMask(i, dl, t >= 12); else Array.Fill(buf[i], dh);
        }
        else if (t < 12)
        {
            int cl = b[p++];
            for (int i = 0; i < 4; i++)
            {
                int src = (cl >> (6 - 2 * i)) & 3;
                if (src == 3)
                {
                    if (Bit(i)) { if (t < 8) Copy8(b, ref p, buf[i]); else RowMask(i, dl, false); }
                    else Array.Fill(buf[i], dh);
                }
                else
                {
                    Array.Copy(buf[src], buf[i], 8);
                    if (t >= 8 && Bit(i)) RowMask(i, -1, false);
                }
            }
        }
        // t14,15: nothing, char repeats the previous one
        if (p > b.Length) throw new InvalidDataException("char data overruns");
        return p;
    }

    /// <summary>cg[g][idx] = (planes[4][8], mask[8]); b8 = first header byte (1 = no load-time colour remap).</summary>
    static int DecodeFont(byte[] b, int p, out List<(byte[][] Pl, byte[] Mask)>[] cg, out int b8)
    {
        b8 = b[p];
        int b7 = b[p + 1];
        var counts = new int[4];
        for (int i = 0; i < 4; i++) counts[i] = U16(b, p + 2 + 2 * i) & 0x0fff;
        p += 10;
        var buf = new byte[4][];
        for (int i = 0; i < 4; i++) buf[i] = new byte[8];
        cg = new List<(byte[][], byte[])>[4];
        for (int g = 0; g < 4; g++)  // g=0: 4-plane ... 3: 1-plane
        {
            int k = 4 - g;  // planes kept; plane k holds the mask for g>0
            var cells = cg[g] = new();
            for (int n = 0; n < counts[g]; n++)
            {
                p = DecodeChar(b, p, buf);
                var pl = buf.Select(r => (byte[])r.Clone()).ToArray();
                var mask = new byte[8];
                if (b7 != 0) for (int r = 0; r < 8; r++) mask[r] = (byte)(pl[0][r] | pl[1][r] | pl[2][r] | pl[3][r]);
                else if (g == 0) Copy8(b, ref p, mask);
                else Array.Copy(pl[k], mask, 8);
                for (int j = k; j < 4; j++) pl[j] = new byte[8];  // missing planes are written as 0
                cells.Add((pl, mask));
            }
        }
        return p;
    }

    record Frame(int Off, int W, int H, int[] Map);

    static (List<Frame> Frames, List<int[]> Pals, int PalX, int B8, List<(byte[][] Pl, byte[] Mask)>[] Cg)
        ParseChunk(byte[] b, int s, int e)
    {
        int t = s + 2, te = t + U16(b, s);
        int count = U16(b, t + 2);
        var frames = new List<Frame>();
        for (int i = 0; i < count; i++)
        {
            int o = U16(b, t + 4 + 2 * i);
            int w = U16(b, t + o + 4), h = U16(b, t + o + 6);
            if (t + o + 8 + 2 * w * h > te) throw new InvalidDataException("frame outside table");
            var m = new int[w * h];
            for (int j = 0; j < m.Length; j++) m[j] = U16(b, t + o + 8 + 2 * j);
            frames.Add(new Frame(o, w, h, m));
        }
        int p = te, psz = U16(b, p);
        int npal = psz >= 4 ? U16(b, p + 2) : 0;
        int palX = psz >= 4 ? U16(b, p + 4) : 0;   // colour claims (bit 15 = colour 0, 0871:8f4a)
        var pals = new List<int[]>();
        for (int i = 0; i < npal; i++)
        {
            var pal = new int[16];
            for (int j = 0; j < 16; j++) pal[j] = U16(b, p + 6 + 32 * i + 2 * j);
            pals.Add(pal);
        }
        if (4 + 32 * npal != psz) throw new InvalidDataException("palette block size");
        p += 2 + psz;
        int fsz = U32(b, p); p += 4;
        int q = DecodeFont(b, p, out var cg, out int b8);
        if (q != p + fsz) throw new InvalidDataException($"font decode under/over: {q - p - fsz}");
        if (p + fsz != e) throw new InvalidDataException("chunk size");
        return (frames, pals, palX, b8, cg);
    }

    /// <summary>All distinct frames side by side, 8px gap, as colour indices (255 = transparent).</summary>
    static (int W, int H, byte[] Idx, int Missing)? IndexImage(List<Frame> frames, List<(byte[][] Pl, byte[] Mask)>[] cg)
    {
        var seen = new HashSet<int>();
        var fr = frames.Where(f => seen.Add(f.Off) && f.W != 0 && f.H != 0).ToList();
        if (fr.Count == 0) return null;
        int W = fr.Sum(f => f.W * 8 + 8) - 8, H = fr.Max(f => f.H * 8), x0 = 0, missing = 0;
        var idx = new byte[W * H];
        Array.Fill(idx, (byte)255);
        foreach (var f in fr)
        {
            for (int i = 0; i < f.Map.Length; i++)
            {
                int v = f.Map[i];
                if ((v & 0x3fff) == 0) continue;  // cell 0 of cgen 0 is transparent
                int g = (v >> 12) & 3, n = v & 0x0fff;
                if (n >= cg[g].Count) { missing++; continue; }
                // map is column-major
                DrawCell(idx, W, x0 + i / f.H * 8, i % f.H * 8, cg[g][n], v);
            }
            x0 += f.W * 8 + 8;
        }
        return (W, H, idx, missing);
    }

    static void DrawCell(byte[] idx, int W, int cx, int cy, (byte[][] Pl, byte[] Mask) cell, int flags)
    {
        for (int r = 0; r < 8; r++)
        {
            int rr = (flags & 0x4000) != 0 ? 7 - r : r;
            for (int c = 0; c < 8; c++)
            {
                int cc = (flags & 0x8000) != 0 ? 7 - c : c, bitm = 0x80 >> cc;
                if ((cell.Mask[rr] & bitm) == 0) continue;
                int ci = 0;
                for (int j = 0; j < 4; j++) if ((cell.Pl[j][rr] & bitm) != 0) ci |= 1 << j;
                idx[(cy + r) * W + cx + c] = (byte)ci;
            }
        }
    }

    // Slot colours set at start-up by ov09:0036 (0871:687c/8b6c); slots 1-3 and 8-15 boot black.
    static readonly Dictionary<int, int> SysSlots = new() { [0] = 0x000, [4] = 0xfff, [5] = 0x5f4, [6] = 0xc35, [7] = 0xad1 };

    /// <summary>The 16 colours a chunk's pixel indices show (boot part: system slots,
    /// then the chunk's own claims from palette word X; unclaimed slots keep the chunk's palette entry).</summary>
    static int[] SlotColours(List<int[]> pals, int sel, int palX)
    {
        var pal = pals[sel];
        var slots = new int[16];
        for (int i = 0; i < 16; i++) slots[i] = SysSlots.TryGetValue(i, out int v) ? v : pal[i];
        for (int i = 0; i < 16; i++) if ((palX & 0x8000 >> i) != 0) slots[i] = pal[i];
        return slots;
    }

    /// <summary>Colour indices -> RGBA (255 stays transparent). <paramref name="slots"/> is the palette word per index.</summary>
    static Pic Colourise(int W, int H, byte[] idx, int[] slots)
    {
        var img = new Pic(W, H, 4);
        for (int p = 0; p < idx.Length; p++)
        {
            int v = idx[p], o = p * 4;
            if (v < 16)   // indices 16..255 have no colour (left transparent)
            {
                int w = slots[v];
                img.Data[o] = (byte)(((w >> 4) & 15) * 17);      // PC-98 palette word 0x0GRB -> R
                img.Data[o + 1] = (byte)(((w >> 8) & 15) * 17);  // G
                img.Data[o + 2] = (byte)((w & 15) * 17);         // B
                img.Data[o + 3] = 255;
            }
        }
        return img;
    }

    /// <summary>Chunk boundaries ([u32 length][body]). Throws on a bad length, like the reference.</summary>
    public static IEnumerable<(int S, int E)> Chunks(byte[] b)
    {
        int p = 0;
        while (p < b.Length)
        {
            if (p + 4 > b.Length) throw new InvalidDataException($"truncated chunk length at {p:x}");
            long n = (uint)U32(b, p);
            if (n < 2 || p + 4 + n > b.Length) throw new InvalidDataException($"bad chunk length at {p:x}");
            yield return (p + 4, p + 4 + (int)n);
            p += 4 + (int)n;
        }
    }

    /// <summary>One chunk as colour indices (255 = transparent) plus its first palette as RGB.</summary>
    public static (int W, int H, byte[] Idx, int[] Rgb) DecodeIndexed(byte[] b, int chunk)
    {
        var (s, e) = Chunks(b).ElementAt(chunk);
        var (frames, pals, palX, _, cg) = ParseChunk(b, s, e);
        var (W, H, idx, _) = IndexImage(frames, cg) ?? throw new InvalidDataException("empty chunk");
        var slots = SlotColours(pals, 0, palX);
        return (W, H, idx, slots.Select(w => ((w >> 4) & 15) * 0x110000 | ((w >> 8) & 15) * 0x1100 | (w & 15) * 0x11).ToArray());
    }

    /// <summary>Decode a whole FC file. fileError is set when the chunk chain breaks (chunks before it are kept).</summary>
    public static List<Chunk> DecodeFile(byte[] b, out string fileError)
    {
        var res = new List<Chunk>(); fileError = null; int ci = 0;
        try
        {
            foreach (var (s, e) in Chunks(b))
            {
                var c = new Chunk { Index = ci++ };
                res.Add(c);
                try
                {
                    var (frames, pals, palX, b8, cg) = ParseChunk(b, s, e);
                    var r = IndexImage(frames, cg);
                    if (r == null) continue;
                    var (W, H, idx, miss) = r.Value;
                    var notes = new List<string>();
                    if (miss > 0) notes.Add($"{miss} cells reference missing chars");
                    if (pals.Count == 0) { notes.Add("frames but no palette"); c.Error = string.Join("; ", notes); continue; }
                    // b8=0 chunks are remapped through X at load (0871:a66a); a pixel outside X shows a random slot
                    if (b8 == 0 && idx.Any(v => v < 16 && (palX & 0x8000 >> v) == 0))
                        notes.Add("b8=0 but pixels use colours outside X");
                    if (notes.Count > 0) c.Error = string.Join("; ", notes);
                    for (int k = 0; k < pals.Count; k++) c.Images.Add((k, Colourise(W, H, idx, SlotColours(pals, k, palX))));
                }
                catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentException)
                {
                    c.Error = ex is InvalidDataException ? ex.Message : "data truncated (" + ex.GetType().Name + ")";
                }
            }
        }
        catch (InvalidDataException ex) { fileError = ex.Message; }
        return res;
    }

    /// <summary>A0000 = 256 glyphs 8x8, A0001 = 256 glyphs 8x16, 1bpp; 16x16 glyph sheet.</summary>
    public static Pic DecodeAFont(byte[] b)
    {
        int gh = b.Length / 256;
        if (gh == 0) throw new InvalidDataException("font too small");
        var img = new Pic(128, 16 * gh, 4);
        for (int g = 0; g < 256; g++)
            for (int r = 0; r < gh; r++)
            {
                int v = b[g * gh + r];
                for (int c = 0; c < 8; c++)
                {
                    int o = (((g / 16) * gh + r) * 128 + (g % 16) * 8 + c) * 4;
                    byte x = (v & (0x80 >> c)) != 0 ? (byte)255 : (byte)0;
                    img.Data[o] = img.Data[o + 1] = img.Data[o + 2] = x; img.Data[o + 3] = 255;
                }
            }
        return img;
    }
}
