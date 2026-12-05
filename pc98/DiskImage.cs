namespace Pc98;

// Copies the first FAT partition of an Anex86 .hdi image into a host folder (our C: drive).
public static class DiskImage
{
    public static void ExtractHdi(string hdiPath, string outDir)
    {
        byte[] d = File.ReadAllBytes(hdiPath);
        var f = new Fat(d, FindBoot(d));
        f.Extract(f.RootDir(), outDir);
    }

    // The FAT boot sector, found by its "FAT12/16" type field rather than the image header (whose geometry
    // fields don't match this image's real 1024-byte sectors).
    static int FindBoot(byte[] d)
    {
        int best = -1;
        foreach (var tag in new[] { "FAT12   "u8.ToArray(), "FAT16   "u8.ToArray() })
            for (int m = d.AsSpan().IndexOf(tag); m >= 0; m = NextIndex(d, tag, m + 1))
            {
                int b = m - 54;
                if (b < 0 || BitConverter.ToUInt16(d, b + 11) is not (512 or 1024 or 2048 or 4096)) continue;
                if (d[b + 21] is not (0xF0 or >= 0xF8)) continue; // media byte: a real FAT boot sector
                if (best < 0 || b < best) best = b;
            }
        if (best < 0) throw new InvalidDataException("no FAT partition found in the .hdi image");
        return best;
    }
    static int NextIndex(byte[] d, byte[] tag, int from)
    {
        if (from >= d.Length) return -1;
        int i = d.AsSpan(from).IndexOf(tag);
        return i < 0 ? -1 : from + i;
    }

    sealed class Fat
    {
        readonly byte[] d; readonly int bps, spc, root, nroot, data; readonly bool fat16; readonly int fat;
        public Fat(byte[] d, int bas)
        {
            this.d = d;
            bps = BitConverter.ToUInt16(d, bas + 11); spc = d[bas + 13]; int rsv = BitConverter.ToUInt16(d, bas + 14);
            int nf = d[bas + 16]; nroot = BitConverter.ToUInt16(d, bas + 17); int tot = BitConverter.ToUInt16(d, bas + 19);
            int spf = BitConverter.ToUInt16(d, bas + 22); if (tot == 0) tot = BitConverter.ToInt32(d, bas + 32);
            fat = bas + rsv * bps; root = bas + (rsv + nf * spf) * bps; data = root + nroot * 32;
            fat16 = (tot - rsv - nf * spf - nroot * 32 / bps) / spc > 4084;
        }
        public byte[] RootDir() => d[root..(root + nroot * 32)];
        int Next(int c)
        {
            if (fat16) return BitConverter.ToUInt16(d, fat + c * 2);
            int v = BitConverter.ToUInt16(d, fat + c * 3 / 2);
            return (c & 1) != 0 ? v >> 4 : v & 0xFFF;
        }
        byte[] Chain(int c)
        {
            var r = new List<byte>(); int end = fat16 ? 0xFFF8 : 0xFF8, cl = bps * spc, guard = 0;
            while (c >= 2 && c < end && guard++ < 70000) { r.AddRange(d.AsSpan(data + (c - 2) * cl, cl).ToArray()); c = Next(c); }
            return r.ToArray();
        }
        public void Extract(byte[] dir, string outDir)
        {
            Directory.CreateDirectory(outDir);
            for (int i = 0; i + 32 <= dir.Length; i += 32)
            {
                if (dir[i] == 0) break;
                if (dir[i] == 0xE5 || dir[i + 11] == 0x0F || (dir[i + 11] & 8) != 0) continue;
                string n = System.Text.Encoding.ASCII.GetString(dir, i, 8).Trim(), x = System.Text.Encoding.ASCII.GetString(dir, i + 8, 3).Trim();
                string name = x.Length > 0 ? n + "." + x : n;
                if (name is "." or "..") continue;
                int cl = BitConverter.ToUInt16(dir, i + 26), size = BitConverter.ToInt32(dir, i + 28);
                string p = Path.Combine(outDir, name);
                if ((dir[i + 11] & 0x10) != 0) Extract(Chain(cl), p);
                else File.WriteAllBytes(p, Chain(cl).AsSpan(0, Math.Min(size, Chain(cl).Length)).ToArray());
            }
        }
    }
}
