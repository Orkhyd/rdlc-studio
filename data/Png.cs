using System.IO.Compression;

namespace RdlcStudio.Data;

/// <summary>Tiny BCL-only PNG writer + placeholder images (logo, QR/barcode square).</summary>
internal static class Png
{
    static readonly uint[] CrcTable = BuildCrc();
    static uint[] BuildCrc()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    static uint Crc(byte[] buf, int off, int len, uint crc = 0xFFFFFFFFu)
    {
        for (int i = 0; i < len; i++) crc = CrcTable[(crc ^ buf[off + i]) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4];
        len[0] = (byte)(data.Length >> 24); len[1] = (byte)(data.Length >> 16); len[2] = (byte)(data.Length >> 8); len[3] = (byte)data.Length;
        s.Write(len);
        var body = new byte[4 + data.Length];
        for (int i = 0; i < 4; i++) body[i] = (byte)type[i];
        Buffer.BlockCopy(data, 0, body, 4, data.Length);
        s.Write(body);
        var crc = Crc(body, 0, body.Length) ^ 0xFFFFFFFFu;
        s.Write(new[] { (byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc });
    }

    /// <summary>Encode an RGB (8 bit) raster as PNG.</summary>
    public static byte[] Encode(int w, int h, Func<int, int, (byte R, byte G, byte B)> pixel)
    {
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        var ihdr = new byte[13];
        ihdr[0] = (byte)(w >> 24); ihdr[1] = (byte)(w >> 16); ihdr[2] = (byte)(w >> 8); ihdr[3] = (byte)w;
        ihdr[4] = (byte)(h >> 24); ihdr[5] = (byte)(h >> 16); ihdr[6] = (byte)(h >> 8); ihdr[7] = (byte)h;
        ihdr[8] = 8; ihdr[9] = 2; ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
        Chunk(ms, "IHDR", ihdr);
        var raw = new byte[h * (1 + w * 3)];
        int p = 0;
        for (int y = 0; y < h; y++)
        {
            raw[p++] = 0;
            for (int x = 0; x < w; x++)
            {
                var (r, g, b) = pixel(x, y);
                raw[p++] = r; raw[p++] = g; raw[p++] = b;
            }
        }
        using (var z = new MemoryStream())
        {
            using (var zs = new ZLibStream(z, CompressionLevel.Optimal, true)) zs.Write(raw, 0, raw.Length);
            Chunk(ms, "IDAT", z.ToArray());
        }
        Chunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    // 5x7 glyphs for the placeholder logo text
    static readonly Dictionary<char, string[]> Glyphs = new()
    {
        ['C'] = new[] { "01110", "10001", "10000", "10000", "10000", "10001", "01110" },
        ['R'] = new[] { "11110", "10001", "10001", "11110", "10100", "10010", "10001" },
        ['O'] = new[] { "01110", "10001", "10001", "10001", "10001", "10001", "01110" },
        ['N'] = new[] { "10001", "11001", "10101", "10011", "10001", "10001", "10001" },
        ['U'] = new[] { "10001", "10001", "10001", "10001", "10001", "10001", "01110" },
        ['S'] = new[] { "01111", "10000", "10000", "01110", "00001", "00001", "11110" },
        [' '] = new[] { "00000", "00000", "00000", "00000", "00000", "00000", "00000" },
    };

    static byte[]? _logo, _qr;

    /// <summary>Readable 360x120 placeholder logo (blue badge + "CRONUS" in block letters).</summary>
    public static byte[] Logo()
    {
        if (_logo != null) return _logo;
        const int W = 360, H = 120, Scale = 6, Gap = 6;
        const string text = "CRONUS";
        int textW = text.Length * (5 * Scale + Gap) - Gap;
        int x0 = 112, y0 = (H - 7 * Scale) / 2;
        _logo = Encode(W, H, (x, y) =>
        {
            // rounded badge on the left
            if (x >= 12 && x < 100 && y >= 14 && y < H - 14)
            {
                int cx = x - 12, cy = y - 14, bw = 88, bh = H - 28, r = 18;
                bool inside = true;
                int dx = cx < r ? r - cx : cx >= bw - r ? cx - (bw - r - 1) : 0;
                int dy = cy < r ? r - cy : cy >= bh - r ? cy - (bh - r - 1) : 0;
                if (dx > 0 && dy > 0 && dx * dx + dy * dy > r * r) inside = false;
                if (inside)
                {
                    // white "C" ring
                    int ex = x - 56, ey = y - H / 2;
                    int d2 = ex * ex + ey * ey;
                    if (d2 >= 22 * 22 && d2 <= 34 * 34 && !(ex > 8 && Math.Abs(ey) < 16)) return (255, 255, 255);
                    return (0x1F, 0x4E, 0x9C);
                }
            }
            if (x >= x0 && x < x0 + textW && y >= y0 && y < y0 + 7 * Scale)
            {
                int gx = (x - x0) / (5 * Scale + Gap), within = (x - x0) % (5 * Scale + Gap);
                if (gx < text.Length && within < 5 * Scale)
                {
                    var g = Glyphs[text[gx]];
                    if (g[(y - y0) / Scale][within / Scale] == '1') return (0x1F, 0x2F, 0x5C);
                }
            }
            // light gradient background with a thin border
            if (x == 0 || y == 0 || x == W - 1 || y == H - 1) return (0xC9, 0xD3, 0xE6);
            int v = 0xF7 - y / 12;
            return ((byte)v, (byte)(v + 2 > 255 ? 255 : v + 2), 0xFF);
        });
        return _logo;
    }

    /// <summary>Square 200x200 deterministic QR-style placeholder (finder patterns + pseudo random modules).</summary>
    public static byte[] Qr()
    {
        if (_qr != null) return _qr;
        const int N = 25, M = 8, Q = 2, S = (N + 2 * Q) * M;
        var mod = new bool[N, N];
        uint seed = 0x9E3779B9;
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++) { seed = seed * 1664525 + 1013904223; mod[x, y] = (seed >> 24) % 2 == 0; }
        void Finder(int ox, int oy)
        {
            for (int y = -1; y <= 7; y++)
                for (int x = -1; x <= 7; x++)
                {
                    int px = ox + x, py = oy + y;
                    if (px < 0 || py < 0 || px >= N || py >= N) continue;
                    bool on = x >= 0 && x <= 6 && y >= 0 && y <= 6 && (x == 0 || x == 6 || y == 0 || y == 6 || (x >= 2 && x <= 4 && y >= 2 && y <= 4));
                    mod[px, py] = on;
                }
        }
        Finder(0, 0); Finder(N - 7, 0); Finder(0, N - 7);
        _qr = Encode(S, S, (x, y) =>
        {
            int mx = x / M - Q, my = y / M - Q;
            bool on = mx >= 0 && my >= 0 && mx < N && my < N && mod[mx, my];
            return on ? ((byte)0, (byte)0, (byte)0) : ((byte)255, (byte)255, (byte)255);
        });
        return _qr;
    }
}
