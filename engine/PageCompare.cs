using System.Globalization;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics.Colors;

namespace RdlcStudio.Engine;

/// <summary>
/// Puts a page of the PDF a client sent next to a page of a layout and says what differs: text placed elsewhere, text
/// only on one side, text styles, and fills, rules or pictures only on one side, in cm and with the layout's item ids.
/// Both are drawn by the same renderer (PDFium) at the same resolution, so that what differs is the design, not the
/// drawing.
/// </summary>
public static class PageCompare
{
    /// <summary>cm from the top-left corner of the paper.</summary>
    public sealed record Box(double Left, double Top, double Right, double Bottom)
    {
        public double Width => Right - Left;
        public double Height => Bottom - Top;
        public double Cx => (Left + Right) / 2;
        public double Cy => (Top + Bottom) / 2;
        public Box Union(Box o) => new(Math.Min(Left, o.Left), Math.Min(Top, o.Top), Math.Max(Right, o.Right), Math.Max(Bottom, o.Bottom));
        public Box Inflate(double d) => new(Left - d, Top - d, Right + d, Bottom + d);
        public bool Intersects(Box o) => Left < o.Right && o.Left < Right && Top < o.Bottom && o.Top < Bottom;
        public bool Contains(double x, double y) => x >= Left && x <= Right && y >= Top && y <= Bottom;
    }

    public sealed record Options
    {
        public int Dpi { get; init; } = 75;
        /// <summary>Only this part of the page, drawn larger.</summary>
        public Box? Region { get; init; }
        public bool Side { get; init; } = true;
        public bool Overlay { get; init; } = true;
        public int MaxEntries { get; init; } = 30;
    }

    /// <param name="TextDiffers">Texts at the same place with another value: data values, mostly.</param>
    public sealed record Result(byte[]? Side, byte[]? Overlay, string Report, double Match, int Differences, int TextDiffers);

    private sealed record Word(string Text, Box Box, double Size, string Font, string Weight, bool Italic, (int R, int G, int B) Color, string? Item);

    private sealed record Entry(string Kind, Box Box, string Text);

    private const double Tolerance = 0.06; // cm: closer than that counts as the same place
    private static double Cm(double pt) => pt / 72 * 2.54;
    private static string F(double v) => (Math.Abs(v) < 0.005 ? 0 : v).ToString("0.00", CultureInfo.InvariantCulture);
    private static string F1(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);

    public static Result Compare(byte[] design, int designPage, byte[] layout, int layoutPage, Options? options = null)
    {
        var o = options ?? new Options();
        var dpi = o.Dpi;
        var a = PdfRaster.Render(design, designPage, dpi);
        var b = PdfRaster.Render(layout, layoutPage, dpi);
        var (aw, ah, aWords) = ReadText(design, designPage, items: false);
        var (bw, bh, bWords) = ReadText(layout, layoutPage, items: true);

        int Px(double cm) => (int)Math.Round(cm / 2.54 * dpi);
        double CmOf(int px) => px * 2.54 / dpi;
        var view = o.Region ?? new Box(0, 0, Math.Max(aw, bw), Math.Max(ah, bh));
        int x0 = Px(view.Left), y0 = Px(view.Top), W = Math.Max(1, Px(view.Right) - x0), H = Math.Max(1, Px(view.Bottom) - y0);
        a = a.Crop(x0, y0, W, H);
        b = b.Crop(x0, y0, W, H);

        // ---- pixels: what is drawn on one side with nothing as dark near it on the other ----
        var la = a.Luminance();
        var lb = b.Luminance();
        var r = Math.Max(1, (int)Math.Round(Tolerance / 2.54 * dpi));
        var minA = MinFilter(la, W, H, r);
        var minB = MinFilter(lb, W, H, r);
        const int T = 60;
        var red = new bool[W * H];  // only in the PDF
        var cyan = new bool[W * H]; // only in the layout
        long inked = 0, wrong = 0;
        for (var i = 0; i < red.Length; i++)
        {
            red[i] = la[i] + T < minB[i];
            cyan[i] = lb[i] + T < minA[i];
            if (la[i] < 230 || lb[i] < 230) inked++;
            if (red[i] || cyan[i]) wrong++;
        }
        var match = inked == 0 ? 1 : 1 - (double)wrong / inked;

        // ---- text ----
        var entries = new List<Entry>();
        var styleNotes = new List<string>();
        // Matched on the whole page (a text's counterpart may lie outside the region), listed within it.
        var (moved, differs, onlyA, onlyB, style) = TextDiff(aWords, bWords, styleNotes);
        if (o.Region != null)
        {
            List<Entry> In(List<Entry> l) => l.Where(e => e.Box.Intersects(view)).ToList();
            (moved, differs, onlyA, onlyB, style) = (In(moved), In(differs), In(onlyA), In(onlyB), In(style));
        }
        entries.AddRange(moved);
        entries.AddRange(differs);
        entries.AddRange(onlyA);
        entries.AddRange(onlyB);
        entries.AddRange(style);

        // ---- graphics: differences away from any text ----
        var textMask = new bool[W * H];
        foreach (var w in aWords.Concat(bWords))
        {
            var bx = w.Box.Inflate(0.05);
            int l = Math.Max(0, Px(bx.Left) - x0), t = Math.Max(0, Px(bx.Top) - y0), rr = Math.Min(W, Px(bx.Right) - x0), bb = Math.Min(H, Px(bx.Bottom) - y0);
            for (var y = t; y < bb; y++)
                for (var x = l; x < rr; x++) textMask[y * W + x] = true;
        }
        var graphics = Graphics(a, b, red, cyan, textMask, W, H, dpi, (px, py) => new Box(CmOf(px + x0), CmOf(py + y0), CmOf(px + x0), CmOf(py + y0)));
        entries.AddRange(graphics);

        // ---- report ----
        var listed = new List<Entry>();
        var sb = new StringBuilder();
        sb.AppendLine($"PDF page {designPage} ({F1(aw)} × {F1(ah)} cm) and layout page {layoutPage} ({F1(bw)} × {F1(bh)} cm), {dpi} dpi{(o.Region != null ? $", region x {F(view.Left)}-{F(view.Right)} y {F(view.Top)}-{F(view.Bottom)} cm" : "")}.");
        if (Math.Abs(aw - bw) > 0.05 || Math.Abs(ah - bh) > 0.05) sb.AppendLine("The paper sizes differ: set the layout's PageWidth and PageHeight (rdlc_edit page) to the PDF's.");
        sb.AppendLine($"Match: {(match * 100).ToString("0", CultureInfo.InvariantCulture)}% of the drawn area lines up within {(Tolerance * 10).ToString("0.#", CultureInfo.InvariantCulture)} mm.");
        var images = new List<string>();
        if (o.Side) images.Add($"image {images.Count + 1}: the PDF (left) and the layout (right)");
        if (o.Overlay) images.Add($"image {images.Count + 1}: both overlaid, grey = the same, red = only in the PDF, cyan = only in the layout, numbered frames = the differences below");
        if (images.Count > 0) sb.AppendLine(char.ToUpperInvariant(images[0][0]) + string.Join("; ", images)[1..] + ".");
        sb.AppendLine("x across and y down, in cm from the top-left corner of the paper; (Textbox3) = the layout's item.");
        var n = 0;
        foreach (var group in new[]
                 {
                     ("Text placed differently", moved), ("Text that differs (data values differ unless the data has the PDF's values)", differs),
                     ("Only in the PDF", onlyA), ("Only in the layout", onlyB), ("Text style", style), ("Fills, rules, borders, pictures", graphics),
                 })
        {
            if (group.Item2.Count == 0 && !(group.Item1 == "Text style" && styleNotes.Count > 0)) continue;
            sb.AppendLine(group.Item1 + ":");
            if (group.Item1 == "Text style")
                foreach (var s in styleNotes) sb.AppendLine("  - " + s);
            var room = Math.Max(3, o.MaxEntries - n);
            foreach (var e in group.Item2.Take(room))
            {
                listed.Add(e);
                sb.AppendLine($"  {++n}. {e.Text}");
            }
            if (group.Item2.Count > room) sb.AppendLine($"  and {group.Item2.Count - room} more (ask a region to see them all)");
        }
        if (entries.Count == 0 && styleNotes.Count == 0) sb.AppendLine("No difference found.");

        byte[]? side = null, overlay = null;
        if (o.Side)
        {
            const int gap = 12;
            var s = new Raster(W * 2 + gap, H);
            for (var y = 0; y < H; y++)
                for (var x = W; x < W + gap; x++) s.Set(x, y, 190, 190, 190);
            s.Paste(a, 0, 0);
            s.Paste(b, W + gap, 0);
            side = s.ToPng();
        }
        if (o.Overlay)
        {
            var ov = new Raster(W, H);
            for (var i = 0; i < W * H; i++)
            {
                byte cr, cg, cb;
                if (red[i]) (cr, cg, cb) = Tint(la[i], 225, 20, 20);
                else if (cyan[i]) (cr, cg, cb) = Tint(lb[i], 0, 150, 220);
                else
                {
                    var m = Math.Min(la[i], lb[i]);
                    cr = cg = cb = (byte)(255 - (255 - m) * 0.5);
                }
                ov.Rgb[i * 3] = cr; ov.Rgb[i * 3 + 1] = cg; ov.Rgb[i * 3 + 2] = cb;
            }
            var k = 0;
            foreach (var e in listed)
            {
                k++;
                var bx = e.Box.Inflate(0.08);
                Frame(ov, Px(bx.Left) - x0, Px(bx.Top) - y0, Px(bx.Right) - x0, Px(bx.Bottom) - y0, k, Math.Max(2, dpi / 45));
            }
            overlay = ov.ToPng();
        }
        return new Result(side, overlay, sb.ToString().TrimEnd(), match, entries.Count, differs.Count);
    }

    private static (byte, byte, byte) Tint(byte lum, int r, int g, int b)
    {
        // Light fills stay visible: anything drawn gets at least a third of the colour.
        var k = Math.Min(1.0, (255 - lum) / 255.0 * 1.6 + 0.3);
        return ((byte)(255 - (255 - r) * k), (byte)(255 - (255 - g) * k), (byte)(255 - (255 - b) * k));
    }

    private static byte[] MinFilter(byte[] l, int w, int h, int r)
    {
        var tmp = new byte[l.Length];
        var res = new byte[l.Length];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                byte m = 255;
                for (int xx = Math.Max(0, x - r), e = Math.Min(w - 1, x + r); xx <= e; xx++) m = Math.Min(m, l[y * w + xx]);
                tmp[y * w + x] = m;
            }
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                byte m = 255;
                for (int yy = Math.Max(0, y - r), e = Math.Min(h - 1, y + r); yy <= e; yy++) m = Math.Min(m, tmp[yy * w + x]);
                res[y * w + x] = m;
            }
        return res;
    }

    // ---- text ----------------------------------------------------------------------------------------------

    private static (double W, double H, List<Word> Words) ReadText(byte[] pdf, int pageNumber, bool items)
    {
        using var doc = PdfDocument.Open(pdf);
        var p = doc.GetPage(pageNumber);
        var h = p.Height;
        Box B(PdfRectangle r) => new(Cm(r.Left), Cm(h - r.Top), Cm(r.Right), Cm(h - r.Bottom));
        var links = items
            ? p.GetHyperlinks().Where(l => l.Uri?.StartsWith(Renderer.ItemLink, StringComparison.Ordinal) == true)
                .Select(l => (Name: Uri.UnescapeDataString(l.Uri![Renderer.ItemLink.Length..]), Box: B(l.Bounds))).ToList()
            : [];
        var words = new List<Word>();
        var seen = new HashSet<(string, int, int)>();
        foreach (var w in p.GetWords())
        {
            if (string.IsNullOrWhiteSpace(w.Text) || w.Letters.Count == 0) continue;
            var box = B(w.BoundingBox);
            // Some PDFs print a text twice (a bold made by overprinting): once is enough.
            if (!seen.Add((w.Text, (int)Math.Round(box.Left * 20), (int)Math.Round(box.Bottom * 20)))) continue;
            var l = w.Letters[0];
            var (font, weight, italic) = FontOf(l.FontName ?? "");
            var item = links.Where(k => k.Box.Inflate(0.02).Contains(box.Cx, box.Cy)).OrderBy(k => k.Box.Width * k.Box.Height).Select(k => k.Name).FirstOrDefault();
            words.Add(new Word(w.Text.Trim(), box, Math.Round(l.PointSize * 2) / 2, font, weight, italic, Rgb(l.Color), item));
        }
        return (Cm(p.Width), Cm(h), words);
    }

    private static (int, int, int) Rgb(IColor? c)
    {
        if (c == null) return (0, 0, 0);
        try
        {
            var (r, g, b) = c.ToRGBValues();
            return ((int)Math.Round(r * 255), (int)Math.Round(g * 255), (int)Math.Round(b * 255));
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or NotImplementedException)
        {
            return (0, 0, 0);
        }
    }

    private static string Hex((int R, int G, int B) c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static readonly string[] WeightWords = ["ExtraLight", "UltraLight", "Semilight", "SemiLight", "Light", "Thin", "Medium", "Semibold", "SemiBold", "Demibold", "DemiBold", "Demi", "ExtraBold", "UltraBold", "Bold", "Black", "Heavy", "Regular", "Normal", "Book", "Roman"];

    /// <summary>"AAAAAA+SegoeUI-Semibold", "Segoe UI Semibold", "Segoe UI,Bold" → ("Segoe UI", "Semibold", false).</summary>
    private static (string Font, string Weight, bool Italic) FontOf(string name)
    {
        var n = name.Contains('+') ? name[(name.IndexOf('+') + 1)..] : name;
        n = n.Replace("#20", " ");
        var italic = n.Contains("Italic", StringComparison.OrdinalIgnoreCase) || n.Contains("Oblique", StringComparison.OrdinalIgnoreCase);
        n = n.Replace("Italic", " ", StringComparison.OrdinalIgnoreCase).Replace("Oblique", " ", StringComparison.OrdinalIgnoreCase);
        var weight = "Regular";
        foreach (var w in WeightWords)
        {
            var at = n.IndexOf(w, StringComparison.OrdinalIgnoreCase);
            // A weight word ends the name, after a space, a dash, a comma or a lower-case letter ("SegoeUISemibold").
            if (at <= 0 || n[at - 1] is not (' ' or '-' or ',' or (>= 'a' and <= 'z') or 'I')) continue;
            weight = w switch
            {
                "SemiLight" or "Semilight" => "Semilight",
                "ExtraLight" or "UltraLight" or "Thin" => "Light",
                "SemiBold" or "Demibold" or "DemiBold" or "Demi" => "Semibold",
                "ExtraBold" or "UltraBold" or "Heavy" => "Black",
                "Normal" or "Book" or "Roman" => "Regular",
                _ => w,
            };
            n = n[..at] + " " + n[(at + w.Length)..];
            break;
        }
        var family = n.Replace('-', ' ').Replace(',', ' ').Trim();
        foreach (var suffix in new[] { "PSMT", "MT", "PS" })
            if (family.EndsWith(suffix, StringComparison.Ordinal) && family.Length > suffix.Length + 2) { family = family[..^suffix.Length].Trim(); break; }
        // "SegoeUI" → "Segoe UI": the name a layout uses.
        var sb = new StringBuilder();
        for (var i = 0; i < family.Length; i++)
        {
            if (i > 0 && char.IsUpper(family[i]) && char.IsLower(family[i - 1])) sb.Append(' ');
            sb.Append(family[i]);
        }
        return (string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)), weight, italic);
    }

    /// <summary>How RDLC gets that weight: GDI knows regular and bold (FontWeight SemiBold prints bold, Medium regular);
    /// other weights are families of their own.</summary>
    private static string WeightHint(Word w) => w.Weight switch
    {
        "Regular" => $"set FontFamily \"{w.Font}\" and FontWeight Normal",
        "Bold" => $"set FontFamily \"{w.Font}\" and FontWeight Bold",
        _ => $"set FontFamily \"{w.Font} {w.Weight}\" and FontWeight Normal; FontWeight {w.Weight} would print {(w.Weight is "Light" or "Semilight" or "Medium" ? "regular" : "bold")}",
    };

    private static string Quote(string s) => "\"" + (s.Length > 50 ? s[..47] + "..." : s) + "\"";

    /// <summary>Words on one line, close to each other, and in the same layout item when known.</summary>
    private static List<List<Word>> Phrases(IEnumerable<Word> words)
    {
        var phrases = new List<List<Word>>();
        foreach (var w in words.OrderBy(w => w.Box.Left))
        {
            var p = phrases.FirstOrDefault(p =>
            {
                var last = p[^1];
                var gap = w.Box.Left - last.Box.Right;
                return last.Item == w.Item && Math.Abs(last.Box.Cy - w.Box.Cy) < Math.Max(0.1, 0.4 * w.Box.Height) && gap > -0.05 && gap < (w.Item != null ? 3 : 0.45);
            });
            if (p != null) p.Add(w);
            else phrases.Add([w]);
        }
        return phrases.OrderBy(p => p[0].Box.Top).ThenBy(p => p[0].Box.Left).ToList();
    }

    private static Box BoxOf(IEnumerable<Word> ws) => ws.Select(w => w.Box).Aggregate((x, y) => x.Union(y));
    private static string TextOf(IEnumerable<Word> ws) => string.Join(" ", ws.Select(w => w.Text));
    private static string ItemOf(IEnumerable<Word> ws) => ws.Select(w => w.Item).FirstOrDefault(i => i != null) is { } i ? $" ({i})" : "";
    private static string At(Box b) => $"x {F(b.Left)} y {F(b.Top)}";

    private sealed record Shift(string? Item, string Text, Box Pdf, Box Layout, double Dx, double Dy)
    {
        public double Size => Math.Max(Math.Abs(Dx), Math.Abs(Dy)) * Math.Sqrt(Text.Length);
    }

    private static string Fix(double dx, double dy) => "move " + string.Join(", ", new[]
    {
        Math.Abs(dx) > Tolerance ? $"{F(Math.Abs(dx))} cm {(dx > 0 ? "left" : "right")}" : null,
        Math.Abs(dy) > Tolerance ? $"{F(Math.Abs(dy))} cm {(dy > 0 ? "up" : "down")}" : null,
    }.Where(s => s != null));

    /// <summary>One line per item printed several times (a table cell), per block of texts off by the same amount, or per text.</summary>
    private static List<Entry> Shifts(List<Shift> shifts)
    {
        var res = new List<(double Score, Entry E)>();
        var repeated = shifts.Where(s => s.Item != null).GroupBy(s => s.Item!).Where(g => g.Count() >= 2).ToList();
        foreach (var g in repeated)
        {
            var l = g.OrderBy(s => s.Pdf.Top).ToList();
            var parts = new List<string>();
            double xlo = l.Min(s => s.Dx), xhi = l.Max(s => s.Dx), ylo = l.Min(s => s.Dy), yhi = l.Max(s => s.Dy);
            if (Math.Max(Math.Abs(xlo), Math.Abs(xhi)) > Tolerance)
                parts.Add(xhi - xlo > 0.1 ? $"off across by {F(xlo)} to {F(xhi)} cm" : Math.Abs(l.Average(s => s.Dx)) > Tolerance ? Fix(l.Average(s => s.Dx), 0) : "");
            if (Math.Max(Math.Abs(ylo), Math.Abs(yhi)) > Tolerance)
            {
                if (yhi - ylo <= 0.1) parts.Add(Math.Abs(l.Average(s => s.Dy)) > Tolerance ? Fix(0, l.Average(s => s.Dy)) : "");
                else
                {
                    var third = Math.Max(1, l.Count / 3);
                    double first = l.Take(third).Average(s => s.Dy), last = l.TakeLast(third).Average(s => s.Dy);
                    var where = ylo < 0 && yhi <= Tolerance ? $"{F(-yhi < 0 ? 0 : -yhi)} to {F(-ylo)} cm higher than in the PDF"
                        : ylo >= -Tolerance && yhi > 0 ? $"{F(Math.Max(0, ylo))} to {F(yhi)} cm lower than in the PDF"
                        : $"from {F(-ylo)} cm higher to {F(yhi)} cm lower than in the PDF";
                    if (Math.Abs(last) - Math.Abs(first) > 0.1)
                        where += $", more and more down the page: the rows or lines above are {(last < 0 ? "shorter" : "taller")} than in the PDF (row heights, lines missing or extra)";
                    parts.Add(where);
                }
            }
            var box = l.Select(s => s.Pdf.Union(s.Layout)).Aggregate((x, y) => x.Union(y));
            var examples = string.Join(", ", l.Select(s => Quote(s.Text)).Distinct().Take(2));
            parts.RemoveAll(x => x.Length == 0);
            if (parts.Count == 0) continue;
            res.Add((l.Sum(s => s.Size), new Entry("moved", box, $"{g.Key}, {l.Count} times ({examples}{(l.Count > 2 ? ", ..." : "")}): {string.Join("; ", parts)}")));
        }

        var rest = shifts.Where(s => s.Item == null || repeated.All(g => g.Key != s.Item)).OrderBy(s => s.Pdf.Top).ThenBy(s => s.Pdf.Left).ToList();
        var clusters = new List<List<Shift>>();
        foreach (var s in rest)
        {
            var c = clusters.FirstOrDefault(c => Math.Abs(c[0].Dx - s.Dx) <= 0.08 && Math.Abs(c[0].Dy - s.Dy) <= 0.08 && s.Pdf.Top - c.Max(x => x.Pdf.Bottom) < 2.5);
            if (c != null) c.Add(s);
            else clusters.Add([s]);
        }
        foreach (var c in clusters)
        {
            var box = c.Select(s => s.Pdf.Union(s.Layout)).Aggregate((x, y) => x.Union(y));
            var fix = Fix(c.Average(s => s.Dx), c.Average(s => s.Dy));
            if (c.Count == 1)
            {
                var s = c[0];
                res.Add((s.Size, new Entry("moved", box, $"{Quote(s.Text)}{(s.Item != null ? $" ({s.Item})" : "")}: {fix} (PDF: {At(s.Pdf)})")));
                continue;
            }
            var pdf = c.Select(s => s.Pdf).Aggregate((x, y) => x.Union(y));
            var names = string.Join(", ", c.Take(4).Select(s => Quote(s.Text) + (s.Item != null ? $" ({s.Item})" : "")));
            res.Add((c.Sum(s => s.Size), new Entry("moved", box, $"{c.Count} texts in x {F(pdf.Left)}-{F(pdf.Right)} y {F(pdf.Top)}-{F(pdf.Bottom)} of the PDF ({names}{(c.Count > 4 ? ", ..." : "")}): {fix}")));
        }
        return res.OrderByDescending(r => r.Score).Select(r => r.E).ToList();
    }

    private static string Key(string s) => new(s.Where(c => !char.IsWhiteSpace(c)).ToArray());

    private static double Distance(Box x, Box y) => Math.Sqrt(Math.Pow(x.Left - y.Left, 2) + Math.Pow(x.Bottom - y.Bottom, 2));

    private static (List<Entry> Moved, List<Entry> Differs, List<Entry> OnlyA, List<Entry> OnlyB, List<Entry> Style) TextDiff(List<Word> aWords, List<Word> bWords, List<string> styleNotes)
    {
        var aTaken = new HashSet<Word>(ReferenceEqualityComparer.Instance);
        var bTaken = new HashSet<Word>(ReferenceEqualityComparer.Instance);
        var matched = new List<(List<Word> A, List<Word> B)>();

        // Whole lines first ("Total TTC" with "Total TTC", not with the "Total" of "Total TVA" nearby), nearest first.
        var phA = Phrases(aWords);
        var phB = Phrases(bWords);
        var pc = new List<(double D, List<Word> A, List<Word> B)>();
        foreach (var pa in phA)
            foreach (var pb in phB)
                if (Key(TextOf(pa)) == Key(TextOf(pb)) && Distance(BoxOf(pa), BoxOf(pb)) is var d && d < 3) pc.Add((d, pa, pb));
        foreach (var (_, pa, pb) in pc.OrderBy(c => c.D))
        {
            if (pa.Any(aTaken.Contains) || pb.Any(bTaken.Contains)) continue;
            matched.Add((pa, pb));
            aTaken.UnionWith(pa);
            bTaken.UnionWith(pb);
        }

        // Then word by word.
        var restWordsB = bWords.Where(w => !bTaken.Contains(w)).ToList();
        var byText = restWordsB.GroupBy(w => w.Text).ToDictionary(g => g.Key, g => g.ToList());
        var cands = new List<(double D, Word A, Word B)>();
        static bool Telling(Word w) => w.Text.Length >= 3 && w.Text.Any(char.IsLetter);
        foreach (var wa in aWords.Where(w => !aTaken.Contains(w) && Telling(w)))
            if (byText.TryGetValue(wa.Text, out var list))
                foreach (var wb in list)
                    if (Distance(wa.Box, wb.Box) is var d && d < 2.5) cands.Add((d, wa, wb));
        // A short number matches only at the very same place ("12" of "12 pce" with the quantity cell).
        foreach (var wa in aWords.Where(w => !aTaken.Contains(w) && !Telling(w)))
            if (byText.TryGetValue(wa.Text, out var list))
                foreach (var wb in list)
                    if (Distance(wa.Box, wb.Box) is var d && d < 0.3) cands.Add((d, wa, wb));
        var pairOf = new Dictionary<Word, Word>(ReferenceEqualityComparer.Instance);
        foreach (var (_, wa, wb) in cands.OrderBy(c => c.D))
        {
            if (aTaken.Contains(wa) || bTaken.Contains(wb)) continue;
            aTaken.Add(wa);
            bTaken.Add(wb);
            pairOf[wb] = wa;
        }
        foreach (var ph in Phrases(pairOf.Keys)) matched.Add((ph.Select(w => pairOf[w]).ToList(), ph));

        var shifts = new List<Shift>();
        var style = new List<Entry>();
        var styleCounts = new Dictionary<string, List<string>>();
        var perPhrase = new List<(List<Word> A, List<Word> B, List<string> Diffs)>();
        foreach (var (pa, ph) in matched)
        {
            double dx = ph[0].Box.Left - pa[0].Box.Left, dy = ph[0].Box.Bottom - pa[0].Box.Bottom;
            var text = TextOf(pa);
            if (Math.Abs(dx) > Tolerance || Math.Abs(dy) > Tolerance)
                shifts.Add(new Shift(ph[0].Item, text, BoxOf(pa), BoxOf(ph), dx, dy));

            var diffs = new List<string>();
            Word wa = pa[0], wb = ph[0];
            // Width: letter spacing, font or size; read from the first to the last letter.
            double widthA = BoxOf(pa).Width, widthB = BoxOf(ph).Width;
            if (Math.Abs(widthB - widthA) > Math.Max(0.15, 0.08 * widthA))
            {
                var sameFont = Math.Abs(wa.Size - wb.Size) < 0.5 && wa.Weight == wb.Weight && string.Equals(wa.Font.Replace(" ", ""), wb.Font.Replace(" ", ""), StringComparison.OrdinalIgnoreCase);
                diffs.Add(sameFont && widthB < widthA
                    ? $"{F(widthA - widthB)} cm narrower in the layout: the PDF spaces its letters, which RDLC cannot do (leave it, or put spaces between the letters)"
                    : $"{F(Math.Abs(widthB - widthA))} cm {(widthB > widthA ? "wider" : "narrower")} in the layout ({F(widthA)} cm in the PDF: letter spacing, font or size)");
            }
            if (Math.Abs(wa.Size - wb.Size) >= 0.5) diffs.Add($"size {F1(wa.Size)} pt in the PDF, {F1(wb.Size)} pt in the layout");
            if (wa.Weight != wb.Weight) diffs.Add($"weight {wa.Weight} in the PDF, {wb.Weight} in the layout ({WeightHint(wa)})");
            if (wa.Italic != wb.Italic) diffs.Add(wa.Italic ? "italic in the PDF, not in the layout" : "italic in the layout, not in the PDF");
            if (!string.Equals(wa.Font.Replace(" ", ""), wb.Font.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)) diffs.Add($"font {wa.Font} in the PDF, {wb.Font} in the layout");
            if (Math.Abs(wa.Color.R - wb.Color.R) + Math.Abs(wa.Color.G - wb.Color.G) + Math.Abs(wa.Color.B - wb.Color.B) > 60) diffs.Add($"colour {Hex(wa.Color)} in the PDF, {Hex(wb.Color)} in the layout");
            foreach (var d in diffs.Where(d => !d.Contains(" cm ")))
            {
                if (!styleCounts.TryGetValue(d, out var l)) styleCounts[d] = l = [];
                l.Add(text);
            }
            perPhrase.Add((pa, ph, diffs));
        }
        // A difference found in many texts is said once.
        var common = styleCounts.Where(kv => kv.Value.Count >= 4).Select(kv => kv.Key).ToHashSet();
        foreach (var kv in styleCounts.Where(kv => common.Contains(kv.Key)).OrderByDescending(kv => kv.Value.Count))
            styleNotes.Add($"In {kv.Value.Count} texts: {kv.Key} (e.g. {string.Join(", ", kv.Value.Distinct().Take(3).Select(Quote))}).");
        foreach (var (pa, ph, diffs) in perPhrase)
        {
            var own = diffs.Where(d => !common.Contains(d)).ToList();
            if (own.Count > 0) style.Add(new Entry("style", BoxOf(pa).Union(BoxOf(ph)), $"{Quote(TextOf(pa))}{ItemOf(ph)}: {string.Join("; ", own)}"));
        }

        // Unmatched text: the same place on both sides means a different text; the same text elsewhere means moved far.
        var restA = Phrases(aWords.Where(w => !aTaken.Contains(w)));
        var restB = Phrases(bWords.Where(w => !bTaken.Contains(w)));
        var differs = new List<Entry>();
        var onlyA = new List<Entry>();
        var usedB = new HashSet<List<Word>>();
        foreach (var pa in restA)
        {
            var ba = BoxOf(pa);
            var key = Key(TextOf(pa));
            var same = key.Length >= 3 && restA.Count(x => Key(TextOf(x)) == key) == 1 && restB.Count(x => Key(TextOf(x)) == key) == 1
                ? restB.FirstOrDefault(pb => !usedB.Contains(pb) && Key(TextOf(pb)) == key) : null;
            if (same != null)
            {
                usedB.Add(same);
                var bb = BoxOf(same);
                shifts.Add(new Shift(same[0].Item, TextOf(pa), ba, bb, bb.Left - ba.Left, bb.Bottom - ba.Bottom));
                continue;
            }
            var over = restB.Where(pb => !usedB.Contains(pb) && BoxOf(pb).Inflate(0.05).Intersects(ba)).ToList();
            // "150 m" in one text of the PDF, "150" and "m" in two cells of the layout: the same text.
            if (over.Count > 0 && Key(string.Concat(over.OrderBy(pb => BoxOf(pb).Left).Select(TextOf))) == key)
            {
                foreach (var pb in over) usedB.Add(pb);
                continue;
            }
            if (over.Count > 0)
            {
                foreach (var pb in over) usedB.Add(pb);
                var lt = string.Join(" / ", over.Select(pb => Quote(TextOf(pb)) + ItemOf(pb)));
                differs.Add(new Entry("differs", over.Select(BoxOf).Aggregate(ba, (x, y) => x.Union(y)), $"{At(ba)}: PDF {Quote(TextOf(pa))}, layout {lt}"));
            }
            else onlyA.Add(new Entry("onlyA", ba, $"{At(ba)}: {Quote(TextOf(pa))} ({F1(pa[0].Size)} pt {pa[0].Font}{(pa[0].Weight != "Regular" ? " " + pa[0].Weight : "")}{(pa[0].Italic ? " italic" : "")}{(Hex(pa[0].Color) != "#000000" ? " " + Hex(pa[0].Color) : "")})"));
        }
        var onlyB = restB.Where(pb => !usedB.Contains(pb)).Select(pb => new Entry("onlyB", BoxOf(pb), $"{At(BoxOf(pb))}: {Quote(TextOf(pb))}{ItemOf(pb)}")).ToList();

        return (Shifts(shifts), differs, onlyA.OrderByDescending(e => e.Text.Length).ToList(), onlyB, style);
    }

    // ---- graphics --------------------------------------------------------------------------------------------

    private static List<Entry> Graphics(Raster a, Raster b, bool[] red, bool[] cyan, bool[] textMask, int W, int H, int dpi, Func<int, int, Box> cmAt)
    {
        var cell = Math.Max(3, (int)Math.Round(0.2 / 2.54 * dpi));
        int gw = (W + cell - 1) / cell, gh = (H + cell - 1) / cell;
        var rc = new int[gw * gh];
        var cc = new int[gw * gh];
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                var i = y * W + x;
                if (textMask[i]) continue;
                if (red[i]) rc[y / cell * gw + x / cell]++;
                else if (cyan[i]) cc[y / cell * gw + x / cell]++;
            }
        var min = Math.Max(3, cell * cell / 20);
        var seen = new bool[gw * gh];
        var found = new List<(int Px, int R, int C, int X0, int Y0, int X1, int Y1)>();
        for (var start = 0; start < gw * gh; start++)
        {
            if (seen[start] || rc[start] + cc[start] < min) continue;
            int r = 0, c = 0, X0 = int.MaxValue, Y0 = int.MaxValue, X1 = 0, Y1 = 0;
            var q = new Queue<int>();
            q.Enqueue(start);
            seen[start] = true;
            while (q.Count > 0)
            {
                var k = q.Dequeue();
                int kx = k % gw, ky = k / gw;
                r += rc[k]; c += cc[k];
                X0 = Math.Min(X0, kx); Y0 = Math.Min(Y0, ky); X1 = Math.Max(X1, kx); Y1 = Math.Max(Y1, ky);
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -2; dx <= 2; dx++)
                    {
                        int nx = kx + dx, ny = ky + dy;
                        if (nx < 0 || ny < 0 || nx >= gw || ny >= gh) continue;
                        var nk = ny * gw + nx;
                        if (seen[nk] || rc[nk] + cc[nk] < min) continue;
                        seen[nk] = true;
                        q.Enqueue(nk);
                    }
            }
            found.Add((r + c, r, c, X0, Y0, X1, Y1));
        }
        var raw = new List<(Box Box, string Shape, bool OnlyA, bool OnlyB, (int R, int G, int B)? ColA, (int R, int G, int B)? ColB, int Px, int Cx, int Cy)>();
        foreach (var f in found.OrderByDescending(f => f.Px))
        {
            int px0 = f.X0 * cell, py0 = f.Y0 * cell, px1 = Math.Min(W, (f.X1 + 1) * cell), py1 = Math.Min(H, (f.Y1 + 1) * cell);
            // The drawn pixels' own extent, tighter than the cells.
            int tx0 = px1, ty0 = py1, tx1 = px0, ty1 = py0;
            var colA = new List<int>();
            var colB = new List<int>();
            for (var y = py0; y < py1; y++)
                for (var x = px0; x < px1; x++)
                {
                    var i = y * W + x;
                    if (textMask[i] || !(red[i] || cyan[i])) continue;
                    tx0 = Math.Min(tx0, x); ty0 = Math.Min(ty0, y); tx1 = Math.Max(tx1, x + 1); ty1 = Math.Max(ty1, y + 1);
                    if (red[i]) colA.Add(i); else colB.Add(i);
                }
            var lt = cmAt(tx0, ty0);
            var rb = cmAt(tx1, ty1);
            var box = new Box(lt.Left, lt.Top, rb.Left, rb.Top);
            string shape = box.Height < 0.12 && box.Width > 0.3 ? "horizontal rule" : box.Width < 0.12 && box.Height > 0.3 ? "vertical rule"
                : (double)f.Px * Math.Pow(2.54 / dpi, 2) > box.Width * box.Height * 0.5 ? "filled area" : "lines or picture";
            raw.Add((box, shape, f.C < f.Px * 0.15, f.R < f.Px * 0.15, colA.Count > 0 ? Median(a, colA) : null, colB.Count > 0 ? Median(b, colB) : null, f.Px, (tx0 + tx1) / 2, (ty0 + ty1) / 2));
        }
        static int Dist((int R, int G, int B) x, (int R, int G, int B) y) => Math.Abs(x.R - y.R) + Math.Abs(x.G - y.G) + Math.Abs(x.B - y.B);
        var list = new List<Entry>();
        var paired = new HashSet<int>();
        var fills = new HashSet<string>();
        var reach = (int)Math.Round(1.5 / 2.54 * dpi);
        var gap = Math.Max(2, dpi / 30);
        Box ToBox((int X0, int Y0, int X1, int Y1) p)
        {
            var lt = cmAt(p.X0, p.Y0);
            var rb = cmAt(p.X1, p.Y1);
            return new Box(lt.Left, lt.Top, rb.Left, rb.Top);
        }
        for (var i = 0; i < raw.Count; i++)
        {
            if (paired.Contains(i)) continue;
            var g = raw[i];
            string Where(Box bx) => $"x {F(bx.Left)}-{F(bx.Right)} y {F(bx.Top)}-{F(bx.Bottom)}";
            // A fill on both sides, not quite at the same place or size: measure its edges on each side.
            if (g.Shape == "filled area" && (g.OnlyB ? g.ColB : g.ColA ?? g.ColB) is { } col
                && FillBox(a, g.Cx, g.Cy, col, reach, gap) is { } fa && FillBox(b, g.Cx, g.Cy, col, reach, gap) is { } fb)
            {
                Box ba = ToBox(fa), bb = ToBox(fb);
                if (!fills.Add(Where(ba) + Where(bb))) continue; // the other edge of the same fill
                double dl = bb.Left - ba.Left, dt = bb.Top - ba.Top, dr = bb.Right - ba.Right, db = bb.Bottom - ba.Bottom;
                if (new[] { dl, dt, dr, db }.All(d => Math.Abs(d) <= Tolerance)) continue;
                string fix;
                if (Math.Abs(dl - dr) <= 0.05 && Math.Abs(dt - db) <= 0.05) fix = Fix((dl + dr) / 2, (dt + db) / 2);
                else
                {
                    var parts = new List<string>();
                    if (Math.Abs(dt) > Tolerance) parts.Add($"its top {F(Math.Abs(dt))} cm {(dt > 0 ? "up" : "down")}");
                    if (Math.Abs(db) > Tolerance) parts.Add($"its bottom {F(Math.Abs(db))} cm {(db > 0 ? "up" : "down")}");
                    if (Math.Abs(dl) > Tolerance) parts.Add($"its left edge {F(Math.Abs(dl))} cm {(dl > 0 ? "left" : "right")}");
                    if (Math.Abs(dr) > Tolerance) parts.Add($"its right edge {F(Math.Abs(dr))} cm {(dr > 0 ? "left" : "right")}");
                    fix = "move " + string.Join(", ", parts);
                }
                list.Add(new Entry("graphics", ba.Union(bb), $"filled area {Hex(col)}: {Where(ba)} in the PDF, {Where(bb)} in the layout: {fix}"));
                continue;
            }
            // The same shape only in the PDF here and only in the layout there: it was moved.
            if (g.OnlyA || g.OnlyB)
            {
                var j = Enumerable.Range(0, raw.Count).Where(j => j != i && !paired.Contains(j)).FirstOrDefault(j =>
                {
                    var h = raw[j];
                    if (!(g.OnlyA && h.OnlyB || g.OnlyB && h.OnlyA) || h.Shape != g.Shape) return false;
                    if (Math.Abs(h.Box.Width - g.Box.Width) > 0.2 || Math.Abs(h.Box.Height - g.Box.Height) > 0.2 || h.Box.Inflate(0.05).Intersects(g.Box)) return false;
                    var ca = g.OnlyA ? g.ColA : h.ColA;
                    var cb = g.OnlyA ? h.ColB : g.ColB;
                    return ca != null && cb != null && Dist(ca.Value, cb.Value) <= 60;
                }, -1);
                if (j >= 0)
                {
                    paired.Add(j);
                    var (pa, pb) = g.OnlyA ? (g, raw[j]) : (raw[j], g);
                    list.Add(new Entry("graphics", pa.Box.Union(pb.Box), $"{pa.Shape} {Hex(pa.ColA!.Value)} at {Where(pa.Box)} in the PDF: the layout's is elsewhere, {Fix(pb.Box.Left - pa.Box.Left, pb.Box.Top - pa.Box.Top)}"));
                    continue;
                }
            }
            var kind = g.OnlyA ? "only in the PDF" : g.OnlyB ? "only in the layout" : "drawn differently (red: the PDF's, cyan: the layout's)";
            var colours = new List<string>();
            if (g.ColA != null) colours.Add("PDF " + Hex(g.ColA.Value));
            if (g.ColB != null) colours.Add("layout " + Hex(g.ColB.Value));
            list.Add(new Entry("graphics", g.Box, $"{Where(g.Box)}: {g.Shape} {kind} ({string.Join(", ", colours)})"));
        }
        return list;
    }

    private static bool Is(Raster r, int x, int y, (int R, int G, int B) c, int tol)
    {
        if (x < 0 || y < 0 || x >= r.Width || y >= r.Height) return false;
        var i = (y * r.Width + x) * 3;
        return Math.Abs(r.Rgb[i] - c.R) + Math.Abs(r.Rgb[i + 1] - c.G) + Math.Abs(r.Rgb[i + 2] - c.B) <= tol;
    }

    /// <summary>The run of colour c through (x, y) along one axis; gaps of a few pixels (text on a bar) are crossed.</summary>
    private static (int Lo, int Hi) RunAt(Raster r, int x, int y, (int R, int G, int B) c, int tol, bool vertical, int gap)
    {
        int lo = vertical ? y : x, hi = lo, miss = 0;
        for (var k = lo - 1; k >= 0; k--)
        {
            if (vertical ? Is(r, x, k, c, tol) : Is(r, k, y, c, tol)) { lo = k; miss = 0; }
            else if (++miss > gap) break;
        }
        miss = 0;
        var lim = vertical ? r.Height : r.Width;
        for (var k = hi + 1; k < lim; k++)
        {
            if (vertical ? Is(r, x, k, c, tol) : Is(r, k, y, c, tol)) { hi = k; miss = 0; }
            else if (++miss > gap) break;
        }
        return (lo, hi + 1);
    }

    /// <summary>The box of the fill of colour c nearest to (sx, sy), within reach pixels; null when there is none.</summary>
    private static (int X0, int Y0, int X1, int Y1)? FillBox(Raster r, int sx, int sy, (int R, int G, int B) c, int reach, int gap)
    {
        // A light fill is told from the paper with a tighter tolerance.
        var tol = Math.Clamp((765 - (c.R + c.G + c.B)) / 2, 12, 60);
        (int X, int Y)? seed = null;
        for (var d = 0; d <= reach && seed == null; d++)
            foreach (var (x, y) in new[] { (sx, sy - d), (sx, sy + d), (sx - d, sy), (sx + d, sy) })
                if (Is(r, x, y, c, tol)) { seed = (x, y); break; }
        if (seed is not { } s) return null;
        var (y0, y1) = RunAt(r, s.X, s.Y, c, tol, true, gap);
        int x0 = s.X, x1 = s.X + 1;
        foreach (var f in new[] { 0.25, 0.5, 0.75 })
        {
            var yy = y0 + (int)((y1 - y0) * f);
            if (!Is(r, s.X, yy, c, tol)) continue;
            var (h0, h1) = RunAt(r, s.X, yy, c, tol, false, gap);
            if (h1 - h0 > x1 - x0) (x0, x1) = (h0, h1);
        }
        foreach (var f in new[] { 0.1, 0.3, 0.5, 0.7, 0.9 })
        {
            var xx = x0 + (int)((x1 - x0) * f);
            var yy = Enumerable.Range(y0, y1 - y0).FirstOrDefault(y => Is(r, xx, y, c, tol), -1);
            if (yy < 0) continue;
            var (v0, v1) = RunAt(r, xx, yy, c, tol, true, gap);
            if (v1 - v0 > y1 - y0) (y0, y1) = (v0, v1);
        }
        // Lines of the colour (a border, a rule) are not fills.
        if (x1 - x0 < 4 || y1 - y0 < 4) return null;
        return (x0, y0, x1, y1);
    }

    private static (int, int, int) Median(Raster r, List<int> pixels)
    {
        // The darkest half tells the ink of a rule better than its anti-aliased edges.
        var sorted = pixels.Select(i => (L: r.Rgb[i * 3] * 299 + r.Rgb[i * 3 + 1] * 587 + r.Rgb[i * 3 + 2] * 114, I: i)).OrderBy(p => p.L).ToList();
        var i = sorted[sorted.Count / 4].I;
        return (r.Rgb[i * 3], r.Rgb[i * 3 + 1], r.Rgb[i * 3 + 2]);
    }

    // ---- drawing ---------------------------------------------------------------------------------------------

    private static readonly string[] Digits = ["111101101101111", "010110010010111", "111001111100111", "111001111001111", "101101111001001", "111100111001111", "111100111101111", "111001001001001", "111101111101111", "111101111001111"];

    private static void Frame(Raster img, int x0, int y0, int x1, int y1, int number, int scale)
    {
        const byte R = 120, G = 40, B = 200;
        for (var x = x0; x <= x1; x++) { img.Set(x, y0, R, G, B); img.Set(x, y1, R, G, B); }
        for (var y = y0; y <= y1; y++) { img.Set(x0, y, R, G, B); img.Set(x1, y, R, G, B); }
        var label = number.ToString(CultureInfo.InvariantCulture);
        int w = label.Length * 4 * scale + scale, h = 7 * scale;
        int lx = Math.Max(0, Math.Min(img.Width - w, x0)), ly = y0 - h >= 0 ? y0 - h : Math.Min(img.Height - h, y1 + 1);
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++) img.Set(lx + x, ly + y, R, G, B);
        for (var c = 0; c < label.Length; c++)
        {
            var bits = Digits[label[c] - '0'];
            for (var k = 0; k < 15; k++)
            {
                if (bits[k] != '1') continue;
                int px = lx + scale + c * 4 * scale + k % 3 * scale, py = ly + scale + k / 3 * scale;
                for (var sy = 0; sy < scale; sy++)
                    for (var sx = 0; sx < scale; sx++) img.Set(px + sx, py + sy, 255, 255, 255);
            }
        }
    }
}
