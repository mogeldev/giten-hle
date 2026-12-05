using System.Text;

namespace Pc98.Patch;

// Container layer of the DDS98 .BIN files: a chain of [u16 length][payload] chunks, some XOR-chained.
static class Gmt
{
    static readonly Dictionary<string, int> Frame = new() { ["FC"] = 4, ["CA"] = 2, ["M"] = 2, ["MS"] = 2, ["P"] = 2, ["ET"] = 2, ["ID"] = 2, ["A"] = 0, ["SM"] = 0, ["SB"] = 0, ["ST"] = 0, ["SE"] = 0 };
    static readonly Dictionary<string, bool> Xor = new() { ["FC"] = false, ["CA"] = false, ["M"] = true, ["MS"] = true, ["P"] = true, ["ID"] = true, ["A"] = false, ["SM"] = false, ["SB"] = false, ["ST"] = false, ["SE"] = false };
    // ET: XOR chosen per file id and chunk (the last flag repeats)
    static readonly Dictionary<int, int[]> EtXor = new()
    {
        [0x0000] = [1], [0x0001] = [1], [0x0002] = [0], [0x0003] = [0], [0x0004] = [1], [0x0005] = [0], [0x0006] = [0],
        [0x0007] = [0], [0x0008] = [0], [0x000A] = [0], [0x000C] = [1], [0x000D] = [1], [0x000F] = [0], [0x0011] = [0],
        [0x0012] = [0], [0x0019] = [0], [0x0020] = [0], [0x0021] = [0], [0x0028] = [0], [0x0030] = [0], [0x0031] = [0],
        [0x0100] = [0], [0x0101] = [1], [0x10FF] = [0], [0x7F00] = [1],
        [0x0009] = [0], [0x000B] = [0], [0x000E] = [0], [0x0010] = [1], [0x0018] = [1], [0x0022] = [0], [0x0040] = [1],
    };

    public static readonly Encoding Sjis;
    static Gmt()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Sjis = Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, new DecoderReplacementFallback("�"));
    }

    public static byte[] Unxor(byte[] c)
    {
        int k = (c.Length & 0xFF) ^ (c.Length >> 8);
        var o = new byte[c.Length];
        for (int i = 0; i < c.Length; i++) { o[i] = (byte)(c[i] ^ k); k = c[i]; }
        return o;
    }

    static byte[] EncXor(byte[] c)
    {
        int k = (c.Length & 0xFF) ^ (c.Length >> 8);
        var o = new byte[c.Length];
        for (int i = 0; i < c.Length; i++) { o[i] = (byte)(c[i] ^ k); k = o[i]; }
        return o;
    }

    public static List<byte[]> Split(byte[] data, int width)
    {
        if (width == 0) return [data];
        var o = new List<byte[]>(); int p = 0;
        while (p < data.Length)
        {
            if (p + width > data.Length) throw new FormatException($"truncated length field at {p}");
            int n = width == 2 ? BitConverter.ToUInt16(data, p) : BitConverter.ToInt32(data, p); p += width;
            if (p + n > data.Length) throw new FormatException($"chunk overruns file at {p}");
            o.Add(data[p..(p + n)]); p += n;
        }
        return o;
    }

    public static bool[] XorFlags(string prefix, int fid, int count)
    {
        var o = new bool[count];
        if (Xor.TryGetValue(prefix, out bool x)) { Array.Fill(o, x); return o; }
        if (prefix == "ET" && EtXor.TryGetValue(fid, out var f))
            for (int i = 0; i < count; i++) o[i] = f[Math.Min(i, f.Length - 1)] != 0;
        return o; // ET 0x1000..0x10FE and unknown ids: raw
    }

    public static List<byte[]> Decode(byte[] data, string prefix, int fid)
    {
        var ch = Split(data, Frame[prefix]);
        var fl = XorFlags(prefix, fid, ch.Count);
        for (int i = 0; i < ch.Count; i++) if (fl[i]) ch[i] = Unxor(ch[i]);
        return ch;
    }

    public static byte[] Encode(List<byte[]> chunks, string prefix, int fid)
    {
        var fl = XorFlags(prefix, fid, chunks.Count);
        var o = new List<byte>();
        for (int i = 0; i < chunks.Count; i++)
        {
            var body = fl[i] ? EncXor(chunks[i]) : chunks[i];
            o.Add((byte)body.Length); o.Add((byte)(body.Length >> 8)); o.AddRange(body);
        }
        return o.ToArray();
    }

    public static List<byte[]> Load(string path, string prefix, int fid) => Decode(File.ReadAllBytes(path), prefix, fid);
}
