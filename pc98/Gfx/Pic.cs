using System.IO.Compression;

namespace Pc98.Gfx;

/// <summary>Decoded picture: Bpp 3 (RGB) or 4 (RGBA), rows top-down.</summary>
public sealed class Pic(int w, int h, int bpp)
{
    public readonly int W = w, H = h, Bpp = bpp;
    public readonly byte[] Data = new byte[w * h * bpp];

    /// <summary>Fixed layout: filter 0 on every row, one IDAT.</summary>
    public void SavePng(string path)
    {
        var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Optimal, true))
            for (int y = 0; y < H; y++) { z.WriteByte(0); z.Write(Data, y * W * Bpp, W * Bpp); }
        using var f = File.Create(path);
        f.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BE(ihdr, 0, W); BE(ihdr, 4, H); ihdr[8] = 8; ihdr[9] = (byte)(Bpp == 4 ? 6 : 2);
        Chunk(f, "IHDR", ihdr); Chunk(f, "IDAT", raw.ToArray()); Chunk(f, "IEND", []);
    }

    static void BE(byte[] b, int o, int v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }

    static void Chunk(Stream f, string type, byte[] data)
    {
        var b = new byte[12 + data.Length];
        BE(b, 0, data.Length);
        for (int i = 0; i < 4; i++) b[4 + i] = (byte)type[i];
        data.CopyTo(b, 8);
        BE(b, 8 + data.Length, (int)Crc(b, 4, 4 + data.Length));
        f.Write(b);
    }

    static uint Crc(byte[] b, int o, int n)
    {
        uint c = 0xFFFFFFFF;
        for (int i = o; i < o + n; i++)
        {
            c ^= b[i];
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }
        return ~c;
    }
}
