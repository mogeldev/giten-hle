namespace Pc98;

// 16:9 replacement art for full-screen pictures (hd/FCxxxx_cc.png = chunk cc of FCxxxx.BIN). A frame shows a
// picture when its pixels are a consistent recolouring of the picture's colour indices (any palette fade); then
// the HD art is drawn across the whole 16:9 screen, dimmed like the fade, and whatever the game drew over the
// picture (title logo, menu, animation strips) is laid on top as an overlay.
public sealed class HdArt
{
    public readonly string Png;
    readonly byte[] idx; readonly int[] rgb;

    HdArt(string png, byte[] idx, int[] rgb) { Png = png; this.idx = idx; this.rgb = rgb; }

    public static List<HdArt> Load(string ddsDir, string hdDir)
    {
        var o = new List<HdArt>();
        if (!Directory.Exists(hdDir)) return o;
        foreach (var png in Directory.GetFiles(hdDir, "FC*_*.png"))
        {
            var n = Path.GetFileNameWithoutExtension(png).Split('_');
            string bin = Path.Combine(ddsDir, n[0] + ".BIN");
            if (!File.Exists(bin)) continue;
            var (w, h, ix, rgb) = Gfx.Gfx.DecodeIndexed(File.ReadAllBytes(bin), int.Parse(n[1]));
            if (w == 640 && h == 400) o.Add(new HdArt(png, ix, rgb));
            else Console.Error.WriteLine($"{Path.GetFileName(png)}: picture is {w}x{h}, not full screen");
        }
        return o;
    }

    // Does fb show this picture? k = per-channel brightness (fade) relative to the picture's own palette;
    // overlay = game pixels that differ from the recoloured picture, grown by 1 px (outlines), else 0 (transparent).
    public bool Match(int[] fb, int[] overlay, out (float r, float g, float b) k)
    {
        k = default;
        var votes = new Dictionary<int, int>[16];
        for (int i = 0; i < 16; i++) votes[i] = new();
        int n = 0;
        for (int p = 0; p < fb.Length; p += 7)
        {
            int c = idx[p];
            if (c > 15) continue;
            votes[c][fb[p]] = votes[c].GetValueOrDefault(fb[p]) + 1; n++;
        }
        var map = new int[16]; int agree = 0, lit = 0;
        long[] got = new long[3], want = new long[3];
        for (int i = 0; i < 16; i++)
        {
            if (votes[i].Count == 0) { map[i] = -1; continue; }
            var best = votes[i].MaxBy(v => v.Value); map[i] = best.Key; agree += best.Value;
            if (best.Key != 0) lit++;
            for (int ch = 0; ch < 3; ch++) { got[ch] += (best.Key >> (16 - 8 * ch)) & 0xFF; want[ch] += (rgb[i] >> (16 - 8 * ch)) & 0xFF; }
        }
        // the picture must explain the frame far better than one flat colour does (a plain screen agrees with any
        // picture); up to half of what is left may be the game's own drawing on top. Near-uniform screens never match.
        var freq = new Dictionary<int, int>();
        for (int p = 0; p < fb.Length; p += 7) if (idx[p] <= 15) freq[fb[p]] = freq.GetValueOrDefault(fb[p]) + 1;
        int flat = n - freq.Values.DefaultIfEmpty().Max();
        if (n == 0 || lit == 0 || flat < n / 50 || n - agree > flat * 0.5) return false;
        float K(int ch) => want[ch] == 0 ? 1 : Math.Clamp((float)got[ch] / want[ch], 0, 1);
        k = (K(0), K(1), K(2));
        var diff = new bool[fb.Length];
        for (int p = 0; p < fb.Length; p++) diff[p] = idx[p] > 15 || fb[p] != map[idx[p]];
        for (int y = 0; y < 400; y++)
            for (int x = 0; x < 640; x++)
            {
                bool d = false;
                for (int dy = -1; dy <= 1 && !d; dy++)
                    for (int dx = -1; dx <= 1 && !d; dx++)
                    {
                        int yy = y + dy, xx = x + dx;
                        d = yy >= 0 && yy < 400 && xx >= 0 && xx < 640 && diff[yy * 640 + xx];
                    }
                int p = y * 640 + x;
                overlay[p] = d ? unchecked((int)0xFF000000) | fb[p] : 0;
            }
        return true;
    }
}
