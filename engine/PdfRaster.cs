using System.IO.Compression;
using Docnet.Core;
using Docnet.Core.Models;

namespace RdlcStudio.Engine;

/// <summary>An RGB picture, 3 bytes per pixel, rows top to bottom.</summary>
public sealed class Raster(int width, int height, byte[]? rgb = null)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Rgb { get; } = rgb ?? Fill(width * height * 3, 255);

    private static byte[] Fill(int n, byte v)
    {
        var a = new byte[n];
        Array.Fill(a, v);
        return a;
    }

    /// <summary>Luminance per pixel (0 black, 255 white).</summary>
    public byte[] Luminance()
    {
        var l = new byte[Width * Height];
        for (int i = 0, j = 0; i < l.Length; i++, j += 3)
            l[i] = (byte)((Rgb[j] * 299 + Rgb[j + 1] * 587 + Rgb[j + 2] * 114) / 1000);
        return l;
    }

    /// <summary>This picture on a white canvas of the given size (cut or padded), its top-left corner at x, y.</summary>
    public Raster Crop(int x, int y, int w, int h)
    {
        var r = new Raster(w, h);
        for (var row = 0; row < h; row++)
        {
            var sy = y + row;
            if (sy < 0 || sy >= Height) continue;
            var sx0 = Math.Max(0, x);
            var sx1 = Math.Min(Width, x + w);
            if (sx1 <= sx0) continue;
            Buffer.BlockCopy(Rgb, (sy * Width + sx0) * 3, r.Rgb, (row * w + sx0 - x) * 3, (sx1 - sx0) * 3);
        }
        return r;
    }

    public void Set(int x, int y, byte red, byte green, byte blue)
    {
        if (x < 0 || y < 0 || x >= Width || y >= Height) return;
        var i = (y * Width + x) * 3;
        Rgb[i] = red; Rgb[i + 1] = green; Rgb[i + 2] = blue;
    }

    public void Paste(Raster src, int x, int y)
    {
        for (var row = 0; row < src.Height; row++)
        {
            var ty = y + row;
            if (ty < 0 || ty >= Height) continue;
            var n = Math.Min(src.Width, Width - x);
            if (n > 0) Buffer.BlockCopy(src.Rgb, row * src.Width * 3, Rgb, (ty * Width + x) * 3, n * 3);
        }
    }

    public byte[] ToPng()
    {
        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        WriteBe(ihdr, 0, (uint)Width);
        WriteBe(ihdr, 4, (uint)Height);
        ihdr[8] = 8; ihdr[9] = 2; // 8-bit RGB
        Chunk(ms, "IHDR", ihdr);
        using (var raw = new MemoryStream())
        {
            using (var z = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
            {
                var stride = Width * 3;
                var line = new byte[stride + 1];
                for (var y = 0; y < Height; y++)
                {
                    // Filter "Sub": flat areas compress to almost nothing.
                    line[0] = 1;
                    var o = y * stride;
                    for (var i = 0; i < stride; i++) line[i + 1] = (byte)(Rgb[o + i] - (i >= 3 ? Rgb[o + i - 3] : 0));
                    z.Write(line);
                }
            }
            Chunk(ms, "IDAT", raw.ToArray());
        }
        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void WriteBe(byte[] b, int o, uint v)
    {
        b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v;
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var head = new byte[8];
        WriteBe(head, 0, (uint)data.Length);
        for (var i = 0; i < 4; i++) head[4 + i] = (byte)type[i];
        s.Write(head);
        s.Write(data);
        var crc = Crc(Crc(0xFFFFFFFF, head.AsSpan(4)), data) ^ 0xFFFFFFFF;
        var c = new byte[4];
        WriteBe(c, 0, crc);
        s.Write(c);
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private static uint Crc(uint c, ReadOnlySpan<byte> data)
    {
        foreach (var b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c;
    }
}

/// <summary>Draws PDF pages as pictures with PDFium (the renderer of Chrome), so that an agent can see the PDF a client sent.</summary>
public static class PdfRaster
{
    // PDFium is not thread-safe.
    private static readonly object Gate = new();
    private static bool? available;

    /// <summary>False where PDFium is not shipped (Windows x64 and Linux x64 builds carry it).</summary>
    public static bool Available
    {
        get
        {
            lock (Gate)
            {
                if (available == null)
                {
                    try
                    {
                        _ = DocLib.Instance;
                        available = true;
                    }
                    catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or TypeInitializationException or EntryPointNotFoundException)
                    {
                        available = false;
                    }
                }
                return available.Value;
            }
        }
    }

    private static void Require()
    {
        if (!Available) throw new InvalidOperationException("Drawing a PDF needs PDFium, which is not shipped for this platform: rdlc_compare is not available here (rdlc_render and rdlc_check are).");
    }

    public static int PageCount(byte[] pdf)
    {
        Require();
        lock (Gate)
        {
            using var doc = DocLib.Instance.GetDocReader(pdf, new PageDimensions(1.0));
            return doc.GetPageCount();
        }
    }

    /// <summary>Page pageNumber (from 1) at dpi, on white.</summary>
    public static Raster Render(byte[] pdf, int pageNumber, double dpi)
    {
        Require();
        lock (Gate)
        {
            using var doc = DocLib.Instance.GetDocReader(pdf, new PageDimensions(dpi / 72.0));
            var count = doc.GetPageCount();
            if (pageNumber < 1 || pageNumber > count) throw new InvalidOperationException($"The PDF has {count} page(s): there is no page {pageNumber}.");
            using var page = doc.GetPageReader(pageNumber - 1);
            int w = page.GetPageWidth(), h = page.GetPageHeight();
            var bgra = page.GetImage(); // transparent where nothing is drawn
            var rgb = new byte[w * h * 3];
            for (int i = 0, j = 0; j < rgb.Length; i += 4, j += 3)
            {
                var a = bgra[i + 3];
                // Premultiplied or not, transparent means paper.
                rgb[j] = (byte)(bgra[i + 2] * a / 255 + 255 - a);
                rgb[j + 1] = (byte)(bgra[i + 1] * a / 255 + 255 - a);
                rgb[j + 2] = (byte)(bgra[i] * a / 255 + 255 - a);
            }
            return new Raster(w, h, rgb);
        }
    }
}
