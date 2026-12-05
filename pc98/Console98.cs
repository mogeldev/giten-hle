namespace Pc98;

// DOS console on PC-98 text VRAM: Shift-JIS output plus the common ESC sequences.
public sealed class Console98
{
    readonly Machine m;
    public int X, Y, Attr = 0xE1;
    int lead;               // pending Shift-JIS lead byte
    string esc;             // collected escape sequence, null when idle
    int savedX, savedY;

    public Console98(Machine machine) => m = machine;

    void Cell(int x, int y, int code) { int o = (y * 80 + x) * 2; m.Wr16(0xA0000 + o, code); m.Wr16(0xA2000 + o, Attr); }
    public void Clear() { for (int i = 0; i < 80 * 25; i++) { m.Wr16(0xA0000 + i * 2, 0x20); m.Wr16(0xA2000 + i * 2, Attr); } X = Y = 0; }
    void Scroll()
    {
        Array.Copy(m.Mem, 0xA0000 + 160, m.Mem, 0xA0000, 160 * 24);
        Array.Copy(m.Mem, 0xA2000 + 160, m.Mem, 0xA2000, 160 * 24);
        for (int x = 0; x < 80; x++) Cell(x, 24, 0x20);
        Y = 24;
    }
    void NewLine() { X = 0; if (++Y >= 25) Scroll(); }

    readonly List<byte> line = new();
    public void Put(int ch)
    {
        ch &= 0xFF;
        if (m.TraceOn) { if (ch == 0x0A) { m.Trace("CON: " + System.Text.Encoding.GetEncoding(932).GetString(line.ToArray())); line.Clear(); } else if (ch != 0x0D) line.Add((byte)ch); }
        if (esc != null) { Escape(ch); return; }
        if (lead != 0)
        {
            int s1 = lead, s2 = ch; lead = 0;
            if (s1 >= 0xE0) s1 -= 0x40;
            int j1 = (s1 - 0x81) * 2 + 0x21, j2;
            if (s2 >= 0x9F) { j1++; j2 = s2 - 0x7E; } else j2 = s2 - (s2 >= 0x80 ? 0x20 : 0x1F);
            if (X >= 79) NewLine();
            int code = (j1 - 0x20) | (j2 << 8);
            Cell(X, Y, code); Cell(X + 1, Y, code | 0x80); X += 2;
            if (X >= 80) NewLine();
            return;
        }
        if ((ch >= 0x81 && ch <= 0x9F) || (ch >= 0xE0 && ch <= 0xFC)) { lead = ch; return; }
        switch (ch)
        {
            case 0x1B: esc = ""; return;
            case 0x0D: X = 0; return;
            case 0x0A: if (++Y >= 25) Scroll(); return;
            case 0x08: if (X > 0) X--; return;
            case 0x07: return;
            case 0x09: X = Math.Min(79, (X + 8) & ~7); return;
            case 0x1A: Clear(); return;
            case 0x1E: X = Y = 0; return;
        }
        Cell(X, Y, ch);
        if (++X >= 80) NewLine();
    }

    void Escape(int ch)
    {
        esc += (char)ch;
        if (esc.Length == 1 && ch != '[')
        {
            if (ch == '*') Clear();
            if (ch == '=' || ch == ')' || ch == '(') return; // wait for parameters
            esc = null; return;
        }
        if (esc[0] == '=') { if (esc.Length == 3) { Y = Math.Clamp(esc[1] - 0x20, 0, 24); X = Math.Clamp(esc[2] - 0x20, 0, 79); esc = null; } return; }
        if (esc[0] == ')' || esc[0] == '(') { esc = null; return; }
        if (!(ch >= 'A' && ch <= 'Z' || ch >= 'a' && ch <= 'z')) { if (esc.Length > 32) esc = null; return; }
        string body = esc[1..^1]; esc = null;
        if (body.StartsWith('>') || body.StartsWith('?')) return; // ESC[>1h etc: function key line / cursor
        var p = body.Split(';').Select(s => int.TryParse(s, out int v) ? v : -1).ToArray();
        int P(int i, int d) => i < p.Length && p[i] >= 0 ? p[i] : d;
        switch ((char)ch)
        {
            case 'H': case 'f': Y = Math.Clamp(P(0, 1) - 1, 0, 24); X = Math.Clamp(P(1, 1) - 1, 0, 79); break;
            case 'A': Y = Math.Max(0, Y - P(0, 1)); break;
            case 'B': Y = Math.Min(24, Y + P(0, 1)); break;
            case 'C': X = Math.Min(79, X + P(0, 1)); break;
            case 'D': X = Math.Max(0, X - P(0, 1)); break;
            case 'J': if (P(0, 0) == 2) Clear(); else { int sx = X, sy = Y; for (int i = Y * 80 + X; i < 2000; i++) Cell(i % 80, i / 80, 0x20); X = sx; Y = sy; } break;
            case 'K': for (int x = X; x < 80; x++) Cell(x, Y, 0x20); break;
            case 's': savedX = X; savedY = Y; break;
            case 'u': X = savedX; Y = savedY; break;
            case 'm':
                foreach (int v in p.Length == 0 ? new[] { 0 } : p)
                {
                    int a = Math.Max(v, 0);
                    if (a == 0) Attr = 0xE1;
                    else if (a == 7) Attr |= 0x04;
                    else if (a == 5) Attr |= 0x02;
                    else if (a == 4) Attr |= 0x08;
                    else if (a == 8 || a == 16) Attr &= ~1;
                    else if (a >= 30 && a <= 37 || a >= 17 && a <= 23)
                    {
                        int ansi = a >= 30 ? a - 30 : a - 16; // bit0 R, bit1 G, bit2 B
                        int grb = ((ansi & 4) != 0 ? 0x20 : 0) | ((ansi & 1) != 0 ? 0x40 : 0) | ((ansi & 2) != 0 ? 0x80 : 0);
                        Attr = (Attr & 0x1F) | grb;
                    }
                }
                break;
        }
    }
}
