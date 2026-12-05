namespace Pc98.Gfx;

// pc98 --dump-gfx <DDS98 folder> <out folder>: every FC graphics chunk (one PNG per palette) and the A000x fonts.
public static class Dump
{
    public static int Run(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        int png = 0, bad = 0;
        foreach (var path in Directory.GetFiles(src, "FC*.BIN").Order())
        {
            string name = Path.GetFileNameWithoutExtension(path).ToUpperInvariant();
            var chunks = Gfx.DecodeFile(File.ReadAllBytes(path), out string err);
            if (err != null) { Console.Error.WriteLine($"{name}: {err}"); bad++; }
            foreach (var c in chunks)
            {
                if (c.Error != null) Console.Error.WriteLine($"{name}:{c.Index}: {c.Error}");
                foreach (var (pal, pic) in c.Images)
                {
                    pic.SavePng(Path.Combine(dst, $"{name}_{c.Index:D2}{(pal > 0 ? $"_p{pal}" : "")}.png"));
                    png++;
                }
            }
        }
        foreach (var path in Directory.GetFiles(src, "A000?.BIN"))
        {
            Gfx.DecodeAFont(File.ReadAllBytes(path)).SavePng(Path.Combine(dst, Path.GetFileNameWithoutExtension(path).ToUpperInvariant() + ".png"));
            png++;
        }
        Console.WriteLine($"{png} PNGs written to {dst}" + (bad > 0 ? $", {bad} files with errors" : ""));
        return bad == 0 && png > 0 ? 0 : 1;
    }
}
