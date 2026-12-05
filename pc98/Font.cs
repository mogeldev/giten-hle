using System.Reflection;

namespace Pc98;

// Stand-in for the PC-98 character ROM, built from free X11 bitmap fonts embedded in the program:
// Sony 8x16rk (ASCII + half-width kana, JIS X 0201) and jiskan16 (JIS X 0208 kanji). Licenses: fonts/COPYING.*
public sealed class Font
{
    static readonly Dictionary<int, byte[]> ank = Load("8x16rk.bdf", 1), kanji = Load("jiskan16.bdf", 2);
    static readonly byte[] blank16 = new byte[16], blank32 = new byte[32];

    // 8x16, one byte per line
    public byte[] Ank(int code) => ank.GetValueOrDefault(code, blank16);

    // 16x16, two bytes (left, right) per line; j1/j2 are JIS bytes 0x21..0x7E
    public byte[] Kanji(int j1, int j2) => kanji.GetValueOrDefault((j1 << 8) | j2, blank32);

    static Dictionary<int, byte[]> Load(string name, int bytesPerRow)
    {
        var d = new Dictionary<int, byte[]>();
        using var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!);
        int ascent = 14, enc = -1, w = 0, h = 0, xo = 0, yo = 0, row = 0; byte[] g = null;
        for (string l; (l = r.ReadLine()) != null;)
        {
            var p = l.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (p.Length == 0) continue;
            switch (p[0])
            {
                case "FONT_ASCENT": ascent = int.Parse(p[1]); break;
                case "ENCODING": enc = int.Parse(p[1]); break;
                case "BBX": w = int.Parse(p[1]); h = int.Parse(p[2]); xo = int.Parse(p[3]); yo = int.Parse(p[4]); break;
                case "BITMAP": g = new byte[16 * bytesPerRow]; row = ascent - (h + yo); break;
                case "ENDCHAR": if (g != null && enc >= 0) d[enc] = g; g = null; break;
                default:
                    if (g == null) break;
                    if (row >= 0 && row < 16)
                    {
                        ulong bits = Convert.ToUInt64(p[0], 16); int nb = p[0].Length * 4;
                        for (int x = 0; x < w; x++)
                        {
                            int px = x + xo;
                            if (((bits >> (nb - 1 - x)) & 1) != 0 && px >= 0 && px < bytesPerRow * 8) g[row * bytesPerRow + (px >> 3)] |= (byte)(0x80 >> (px & 7));
                        }
                    }
                    row++;
                    break;
            }
        }
        return d;
    }
}
