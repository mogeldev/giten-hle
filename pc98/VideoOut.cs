namespace Pc98;

// Composes graphics planes + text VRAM into a 640x400 RGB frame.
public static class VideoOut
{
    public static int[] Render(Machine m)
    {
        var fb = new int[640 * 400];
        var pal = m.CurrentPalette();
        if (m.Graph.On)
        {
            var v = m.Vram[m.DisplayPage];
            int sad1 = m.Graph.Sad(0) * 2, len1 = m.Graph.Len(0), sad2 = m.Graph.Sad(1) * 2;
            if (len1 == 0) len1 = 400;
            for (int y = 0; y < 400; y++)
            {
                int line = m.Lines200 ? y >> 1 : y;
                int src = line < len1 ? sad1 + line * 80 : sad2 + (line - len1) * 80;
                for (int bx = 0; bx < 80; bx++)
                {
                    int o = (src + bx) & 0x7FFF;
                    int b = v[o], r = v[0x8000 + o], g = v[0x10000 + o], i = v[0x18000 + o];
                    int d = y * 640 + bx * 8;
                    for (int k = 7; k >= 0; k--)
                        fb[d++] = pal[((b >> k) & 1) | (((r >> k) & 1) << 1) | (((g >> k) & 1) << 2) | (((i >> k) & 1) << 3)];
                }
            }
        }
        if (m.Text.On) DrawText(m, fb);
        return fb;
    }

    static readonly int[] TextColor = { 0x000000, 0x0000FF, 0xFF0000, 0xFF00FF, 0x00FF00, 0x00FFFF, 0xFFFF00, 0xFFFFFF };

    static void DrawText(Machine m, int[] fb)
    {
        for (int row = 0; row < 25; row++)
            for (int col = 0; col < 80; col++)
            {
                int o = (row * 80 + col) * 2;
                int code = m.Mem[0xA0000 + o] | (m.Mem[0xA0001 + o] << 8), attr = m.Mem[0xA2000 + o];
                if ((attr & 1) == 0) continue; // secret
                bool rev = (attr & 4) != 0;
                if (code == 0x20 && !rev) continue;
                int color = TextColor[attr >> 5];
                for (int y = 0; y < 16; y++)
                {
                    int bits;
                    if ((code & 0xFF00) == 0) bits = m.Font.Ank(code & 0xFF)[y];
                    else
                    {
                        int lo = code & 0xFF;
                        bits = m.Font.Kanji((lo & 0x7F) + 0x20, code >> 8)[y * 2 + ((lo & 0x80) != 0 ? 1 : 0)];
                    }
                    if (y == 15 && (attr & 8) != 0) bits = 0xFF;
                    if (rev) bits ^= 0xFF;
                    int d = (row * 16 + y) * 640 + col * 8;
                    for (int k = 0; k < 8; k++) if ((bits & (0x80 >> k)) != 0) fb[d + k] = color;
                }
            }
    }
}
