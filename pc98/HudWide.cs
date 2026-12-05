namespace Pc98;

// 16:9 side panels for the main game screen, built from the HUD's own pixels. The HUD background is a metal plate
// (a checker of two colours) crossed by seam lines and studded with rivets; panel frames reach the screen edge.
// The side panels get: the plate checker in its global phase, every seam row continued outward with its 2-pixel
// pattern (so the join is invisible), and the rivets cut by the screen edge completed by mirroring and repeated
// further out. Frames simply end at the picture edge, with plate beyond.
public static class HudWide
{
    public const int W = 854, Off = (W - 640) / 2; // 107-pixel panel on each side of the 640-pixel picture
    const int RivetSpan = 6, RivetMinRows = 4, RivetMaxRows = 10, RivetRepeat = 60, MinPlateRows = 60;

    static int Px(int[] fb, int x, int y) => fb[y * 640 + x];
    static bool Periodic(int[] fb, int edge, int dir, int y) =>
        Px(fb, edge, y) == Px(fb, edge + 2 * dir, y) && Px(fb, edge + dir, y) == Px(fb, edge + 3 * dir, y);

    // plate colour at (x, y): even = colour where x+y is even
    static int Plate((int even, int odd) p, int x, int y) => ((x + y) & 1) == 0 ? p.even : p.odd;

    // plate rows at an edge: periodic two-colour rows whose colours swap on the next row
    static IEnumerable<(int even, int odd)> PlateRows(int[] fb, int edge, int dir)
    {
        for (int y = 0; y < 399; y++)
        {
            int a = Px(fb, edge, y), b = Px(fb, edge + dir, y);
            if (a != b && Periodic(fb, edge, dir, y) && Px(fb, edge, y + 1) == b)
                yield return ((edge + y) & 1) == 0 ? (a, b) : (b, a);
        }
    }

    // fb 640x400 -> wide 854x400; false (wide untouched) when the frame does not show the HUD plate at both edges
    public static bool Extend(int[] fb, int[] wide)
    {
        var rows = PlateRows(fb, 0, 1).Concat(PlateRows(fb, 639, -1)).ToList();
        if (rows.Count == 0) return false;
        var plate = rows.GroupBy(r => r).OrderByDescending(g => g.Count()).First();
        if (PlateRows(fb, 0, 1).Count(r => r == plate.Key) < MinPlateRows || PlateRows(fb, 639, -1).Count(r => r == plate.Key) < MinPlateRows) return false;
        for (int y = 0; y < 400; y++) Array.Copy(fb, y * 640, wide, y * W + Off, 640);
        var rivets = Side(fb, wide, plate.Key, 0, 1).Concat(Side(fb, wide, plate.Key, 639, -1)).ToList();
        // the bolt sprite: the most common one among the edge rivets (some are half hidden under frame lines)
        var sprite = rivets.GroupBy(r => r.key).Where(g => g.Count() >= 2).OrderByDescending(g => g.Count()).FirstOrDefault()?.First();
        if (sprite != null)
            foreach (var r in rivets.Where(r => r.h >= sprite.Value.h))
                foreach (var (dx, dy, c) in sprite.Value.px)
                {
                    // left: sprite starts RivetRepeat pixels left of the picture; right: ends RivetRepeat pixels past it.
                    // Bottom-aligned: a run can include an extra broken row above the bolt.
                    int x = r.left ? -RivetRepeat + dx : 639 + RivetRepeat - (RivetSpan - 1) + dx;
                    wide[(r.y0 + r.h - sprite.Value.h + dy) * W + x + Off] = c;
                }
        return true;
    }

    // fills one side panel with plate and seam rows; returns the rivets found at the edge, as left-to-right sprites
    static List<(bool left, int y0, int h, string key, List<(int dx, int dy, int c)> px)> Side(int[] fb, int[] wide, (int even, int odd) plate, int edge, int dir)
    {
        int X(int d) => edge - dir * d;               // picture x of the pixel d steps outward (negative / >= 640)
        // plate rows: the outer 4 pixels are plain plate. A rivet is a run of RivetMinRows..RivetMaxRows non-plate rows
        // with plate above and below; seams are shorter runs and frames longer ones.
        var isPlate = new bool[400];
        for (int y = 0; y < 400; y++)
        {
            isPlate[y] = true;
            for (int k = 0; k < 4; k++) isPlate[y] &= Px(fb, edge + k * dir, y) == Plate(plate, edge + k * dir, y);
        }
        var rivetRow = new bool[400];
        var runs = new List<(int y0, int h)>();
        for (int y0 = 1; y0 < 400;)
        {
            if (isPlate[y0]) { y0++; continue; }
            int y1 = y0; while (y1 + 1 < 400 && !isPlate[y1 + 1]) y1++;
            int h = y1 - y0 + 1;
            if (h >= RivetMinRows && h <= RivetMaxRows && isPlate[y0 - 1] && (y1 == 399 || isPlate[y1 + 1]))
            {
                runs.Add((y0, h));
                for (int y = y0; y <= y1; y++) rivetRow[y] = true;
            }
            y0 = y1 + 1;
        }
        for (int y = 0; y < 400; y++)
        {
            int a = Px(fb, edge, y), b = Px(fb, edge + dir, y);
            bool seam = !isPlate[y] && !rivetRow[y] && Periodic(fb, edge, dir, y);
            for (int d = 1; d <= Off; d++)
                wide[y * W + X(d) + Off] = seam ? (d % 2 == 0 ? a : b) : Plate(plate, X(d), y); // seam row or plate
        }
        var o = new List<(bool, int, int, string, List<(int, int, int)>)>();
        int x0 = dir > 0 ? edge : edge - (RivetSpan - 1);
        foreach (var (y0, h) in runs)
        {
            {
                var px = new List<(int, int, int)>();
                for (int dy = 0; dy < h; dy++)
                    for (int dx = 0; dx < RivetSpan; dx++)
                    {
                        int p = Px(fb, x0 + dx, y0 + dy);
                        if (p != Plate(plate, x0 + dx, y0 + dy)) px.Add((dx, dy, p));
                    }
                // key in colour-independent form, so palette fades don't split the vote
                o.Add((dir > 0, y0, h, $"{h}:" + string.Join(",", px.Select(t => $"{t.Item1}{t.Item2}")), px));
            }
        }
        return o;
    }
}
