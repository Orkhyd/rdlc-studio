using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics.Colors;

namespace RdlcStudio.Engine;

/// <summary>
/// Turns a printed page (a PDF a client sends) into a first RDLC layout: every text, fill, rule and picture where the PDF
/// has it, with its font, size and colour. The text is static; binding it to fields and turning repeated lines into a table
/// is the next step, for a person or an AI agent.
/// </summary>
public static partial class PdfTrace
{
    public sealed record Result(string Xml, List<string> Notes, int Texts, int Boxes, int Rules, int Images, int Pages);

    private static readonly XNamespace R = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";
    private static readonly XNamespace Rd = "http://schemas.microsoft.com/SQLServer/reporting/reportdesigner";
    private const double PtPerCm = 72 / 2.54;
    private const double BodySlack = 0.06 * PtPerCm;

    // GDI places a line's baseline at usWinAscent from its top; the line is usWinAscent + usWinDescent high.
    private static readonly Dictionary<string, (double Ascent, double Height)> Metrics = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Segoe UI"] = (1.079, 1.330), ["Arial"] = (0.905, 1.117), ["Georgia"] = (0.917, 1.136), ["Calibri"] = (0.952, 1.221),
        ["Cambria"] = (0.950, 1.172), ["Times New Roman"] = (0.891, 1.107), ["Tahoma"] = (1.000, 1.207), ["Verdana"] = (1.005, 1.215),
        ["Courier New"] = (0.833, 1.133), ["Consolas"] = (0.743, 0.976), ["Trebuchet MS"] = (0.939, 1.160),
        ["Segoe UI Semibold"] = (1.079, 1.330), ["Segoe UI Light"] = (1.079, 1.330), ["Segoe UI Black"] = (1.079, 1.330),
    };

    private static readonly Dictionary<string, string> Families = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SegoeUI"] = "Segoe UI", ["ArialMT"] = "Arial", ["Arial"] = "Arial", ["Helvetica"] = "Arial", ["Georgia"] = "Georgia",
        ["TimesNewRomanPSMT"] = "Times New Roman", ["TimesNewRoman"] = "Times New Roman", ["Times"] = "Times New Roman",
        ["Calibri"] = "Calibri", ["Cambria"] = "Cambria", ["Tahoma"] = "Tahoma", ["Verdana"] = "Verdana",
        ["CourierNewPSMT"] = "Courier New", ["CourierNew"] = "Courier New", ["Consolas"] = "Consolas", ["TrebuchetMS"] = "Trebuchet MS",
    };

    private sealed record FontStyle(string Family, string? Weight, bool Italic, double Size, string? Color);

    private sealed class Seg
    {
        public double MinLeft;      // how far a right-aligned text may extend to the left
        public required List<Letter> Letters;
        public double Left, Right, Baseline; // points, from the top-left corner of the page
        public double Size;
        public FontStyle First = null!;
        public bool AlignRight;
        public double MaxRight = double.MaxValue;
        public string Text = "";
    }

    /// <param name="header">Items lying entirely within this many points from the top of the paper go to the page
    /// header; 0 for none; null to detect it (bars drawn above every text).</param>
    /// <param name="footer">Same from the bottom of the paper; null to detect it (what lies below the last wide gap
    /// near the bottom, when it holds text).</param>
    public static Result Trace(byte[] pdf, int pageNumber = 1, string? likeXml = null, double? header = null, double? footer = null)
    {
        var notes = new List<string>();
        using var doc = PdfDocument.Open(pdf);
        if (doc.NumberOfPages == 0) throw new EditException("This PDF has no page.");
        var pages = doc.NumberOfPages;
        pageNumber = Math.Clamp(pageNumber, 1, pages);
        if (pages > 1) notes.Add($"The PDF has {pages} pages: page {pageNumber} was traced.");
        var page = doc.GetPage(pageNumber);
        double W = page.Width, H = page.Height;

        // Bands as high as the page (a sidebar) become the page background, repeated down every page; the rest of the
        // content then tells the margins, so that a table running onto page 2 keeps the same space at the top.
        bool IsBand(PdfRectangle r) => r.Height >= H * 0.98 && r.Width < W * 0.5;
        double contentTop = H, contentBottom = 0, contentLeft = W, contentRight = 0;
        var hasBands = false;
        void Extend(double left, double top, double right, double bottom)
        {
            contentTop = Math.Min(contentTop, top); contentBottom = Math.Max(contentBottom, bottom);
            contentLeft = Math.Min(contentLeft, left); contentRight = Math.Max(contentRight, right);
        }
        foreach (var l in page.Letters) Extend(l.GlyphRectangle.Left, H - l.GlyphRectangle.Top, l.GlyphRectangle.Right, H - l.GlyphRectangle.Bottom);
        foreach (var path in page.Paths)
            if (!path.IsClipping)
                foreach (var sub in path)
                    if (sub.GetBoundingRectangle() is { } r && !(r.Width > W * 0.9 && r.Height > H * 0.9))
                    {
                        if (IsBand(r)) hasBands |= path.IsFilled;
                        else Extend(r.Left, H - r.Top, r.Right, H - r.Bottom);
                    }
        foreach (var img in page.GetImages()) Extend(img.Bounds.Left, H - img.Bounds.Top, img.Bounds.Right, H - img.Bounds.Bottom);
        double Margin(double room) => Math.Clamp(Math.Floor((room - 0.3 * PtPerCm) / (0.1 * PtPerCm)) * 0.1 * PtPerCm, 0, 2.5 * PtPerCm);
        var topMargin = contentTop < H ? Margin(contentTop) : 0;
        var bottomMargin = contentBottom > 0 ? Margin(H - contentBottom) : 0;
        // Side margins too, so that positions are from the margin like in a layout made by hand. A band as high as the
        // page becomes the page background, which only covers what lies inside the margins: then they stay at 0.
        var leftMargin = hasBands || contentLeft >= W ? 0 : Margin(contentLeft);
        var rightMargin = hasBands || contentRight <= 0 ? 0 : Margin(W - contentRight);
        _dy = topMargin;
        _dx = leftMargin;
        _floor = H - topMargin - bottomMargin - BodySlack;
        var bands = new List<(double L, double R, string Color)>();

        _right = W - leftMargin - rightMargin - BodySlack;
        var items = new List<XElement>();
        var rulesFound = new List<RuleSeg>();
        var fills = new List<(double L, double T, double R, double B)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var images = new List<XElement>();
        int boxes = 0, rules = 0, pics = 0, z = 0;

        // ---- fills and rules, in painting order -----------------------------------------------------------------
        var seen = new HashSet<string>();
        // Where each item lies on the paper (points from the top-left corner): a table found later names what it covers.
        var placed = new List<(XElement E, double L, double T, double R, double B)>();
        var pieces = new List<(double L, double T, double R, double B, string Fill, int Z)>();
        foreach (var path in page.Paths)
        {
            if (path.IsClipping) continue;
            foreach (var sub in path)
            {
                if (sub.GetBoundingRectangle() is not { } r || r.Width < 0.05 && r.Height < 0.05) continue;
                var key = $"{r.Left:0.0}|{r.Top:0.0}|{r.Width:0.0}|{r.Height:0.0}|{path.IsFilled}|{path.IsStroked}";
                if (!seen.Add(key)) continue;
                var fill = path.IsFilled ? Hex(path.FillColor) : null;
                var stroke = path.IsStroked ? Hex(path.StrokeColor) : null;
                var thin = Math.Min(r.Width, r.Height);
                if (fill != null && (fill == "#ffffff" || fill == "White") && r.Width > W * 0.9 && r.Height > H * 0.9) continue; // the paper
                if (fill != null && IsBand(r)) { bands.Add((r.Left, r.Right, fill)); continue; }
                if (fill != null && thin <= 1.6)
                    rulesFound.Add(RuleSeg.Of(r, H, thin, fill, z++));
                else if (fill != null && stroke == null)
                    pieces.Add((r.Left, H - r.Top, r.Right, H - r.Bottom, fill, z++)); // joined with its neighbours below
                else if (fill != null)
                {
                    if (r.Width < W * 0.9 || r.Height < H * 0.9) fills.Add((r.Left, H - r.Top, r.Right, H - r.Bottom));
                    var box = Box(Name(names, "Box"), r, H, fill, stroke, path.IsStroked ? Math.Max(0.25, path.LineWidth) : 0, z++);
                    items.Add(box);
                    placed.Add((box, r.Left, H - r.Top, r.Right, H - r.Bottom));
                    boxes++;
                }
                else if (stroke != null && thin <= 1.6)
                    rulesFound.Add(RuleSeg.Of(r, H, Math.Max(0.25, path.LineWidth), stroke, z++));
                else if (stroke != null)
                {
                    var frame = Box(Name(names, "Frame"), r, H, null, stroke, Math.Max(0.25, path.LineWidth), z++);
                    items.Add(frame);
                    placed.Add((frame, r.Left, H - r.Top, r.Right, H - r.Bottom));
                    boxes++;
                }
            }
        }

        // A fill drawn cell by cell (a table's header bar) becomes one box: same colour, touching, on one row or column.
        var joined = JoinFills(pieces);
        if (joined.Count < pieces.Count) notes.Add($"{pieces.Count} fill pieces were joined into {joined.Count} box(es).");
        foreach (var f in joined)
        {
            if (f.R - f.L < W * 0.9 || f.B - f.T < H * 0.9) fills.Add((f.L, f.T, f.R, f.B));
            var box = Box(Name(names, "Box"), new PdfRectangle(f.L, H - f.B, f.R, H - f.T), H, f.Fill, null, 0, f.Z);
            items.Add(box);
            placed.Add((box, f.L, f.T, f.R, f.B));
            boxes++;
        }

        // A rule drawn as many pieces (table borders cell by cell, a dashed line dash by dash) becomes one line.
        var merged = MergeRules(rulesFound);
        foreach (var m in merged)
        {
            var line = RuleLine(Name(names, "Rule"), m);
            items.Add(line);
            placed.Add(m.Horizontal ? (line, m.From, m.At - m.Thick / 2, m.To, m.At + m.Thick / 2) : (line, m.At - m.Thick / 2, m.From, m.At + m.Thick / 2, m.To));
        }
        rules = merged.Count;
        if (rulesFound.Count > merged.Count) notes.Add($"{rulesFound.Count} rule pieces were joined into {merged.Count} line(s){(merged.Any(m => m.Style != "Solid") ? ", dashed ones included" : "")}.");

        // ---- pictures -------------------------------------------------------------------------------------------
        foreach (var img in page.GetImages())
        {
            if (!img.TryGetPng(out var png) || png == null)
            {
                notes.Add($"A picture at {Cm(img.Bounds.Left)}, {Cm(H - img.Bounds.Top)} could not be read: add it by hand.");
                continue;
            }
            var name = Name(names, "Picture");
            images.Add(new XElement(R + "EmbeddedImage", new XAttribute("Name", name),
                new XElement(R + "MIMEType", "image/png"), new XElement(R + "ImageData", Convert.ToBase64String(png))));
            items.Add(new XElement(R + "Image", new XAttribute("Name", name),
                new XElement(R + "Source", "Embedded"), new XElement(R + "Value", name), new XElement(R + "Sizing", "Fit"),
                Place(img.Bounds.Left, H - img.Bounds.Top, img.Bounds.Width, img.Bounds.Height),
                new XElement(R + "ZIndex", z++), new XElement(R + "Style", Border())));
            pics++;
        }

        // ---- text -----------------------------------------------------------------------------------------------
        var letters = page.Letters.Where(l => l.TextOrientation == TextOrientation.Horizontal).ToList();
        var rotated = page.Letters.Count - letters.Count;
        if (rotated > 0) notes.Add($"{rotated} rotated character(s) were left out: vertical text needs WritingMode, add it by hand.");
        var segs = Segments(letters, H);
        MarkAlignment(segs);
        Room(segs, fills);
        // In a table, a quantity and its unit printed close together ("12 pce") are two columns: split them where the
        // header has two, then look again.
        var split = SplitAtColumns(segs, FindTables(segs, fills), H);
        if (split > 0)
        {
            MarkAlignment(segs);
            Room(segs, fills);
            notes.Add($"{split} text(s) running over two columns of a table were split at the column edge.");
        }
        var textOf = new Dictionary<Seg, XElement>();
        foreach (var s in segs)
        {
            var tb = TextBox(s, names, z++);
            items.Add(tb);
            textOf[s] = tb;
        }
        var tables = FindTables(segs, fills);

        string? background = null;
        if (bands.Count > 0)
        {
            // One pixel high, 96 dpi: repeated vertically it draws the bands behind every band of every page, without seams.
            var px = (int)Math.Ceiling(bands.Max(b => b.R) / 72 * 96);
            (byte, byte, byte) Rgb(string hex) => (Convert.ToByte(hex[1..3], 16), Convert.ToByte(hex[3..5], 16), Convert.ToByte(hex[5..7], 16));
            var png = RdlcStudio.Data.Png.Encode(px, 1, (x, _) =>
            {
                var xpt = (x + 0.5) / 96 * 72;
                var band = bands.LastOrDefault(b => xpt >= b.L && xpt < b.R);
                return band.Color == null ? ((byte)255, (byte)255, (byte)255) : Rgb(band.Color);
            });
            background = "PageBands";
            images.Add(new XElement(R + "EmbeddedImage", new XAttribute("Name", background),
                new XElement(R + "MIMEType", "image/png"), new XElement(R + "ImageData", Convert.ToBase64String(png))));
            notes.Add($"{bands.Count} band(s) as high as the page became the page background (repeated on every page).");
        }
        var zones = Zones(items, W - leftMargin - rightMargin, H, topMargin, bottomMargin, background != null, header, footer, notes);
        foreach (var t in tables) TableNote(t, placed, textOf, zones, leftMargin, names, notes);
        var report = BuildReport(zones, images, W, H, topMargin, bottomMargin, leftMargin, rightMargin, background, likeXml, notes);
        if (segs.Count == 0) notes.Add("No text was found: a scanned PDF holds a picture of the page, not its text. Trace it by eye instead.");
        return new Result(report, notes, segs.Count, boxes, rules, pics, pages);
    }

    // =================================================================== page header and footer

    private sealed record Zone(List<XElement> Items, double Height);
    private sealed record Split(Zone? Header, Zone Body, Zone? Footer);

    private const double FooterGap = 0.6 * PtPerCm;  // white space that separates a footer from the content above
    private const double FooterMax = 3 * PtPerCm;    // taller than this, it is content, not a footer
    private const double HeaderMax = 2.5 * PtPerCm;

    private static double Pt(XElement e, string child) =>
        e.Element(R + child) is { } c ? double.Parse(c.Value.Replace("cm", ""), CultureInfo.InvariantCulture) * PtPerCm : 0;

    /// <summary>
    /// What repeats on every page goes to the page header and footer: in a body, a top bar or a footer line would
    /// print once and leave the next pages bare. The body then is as tall as its content, so that it fits between them.
    /// </summary>
    private static Split Zones(List<XElement> items, double w, double h, double topMargin, double bottomMargin, bool background, double? header, double? footer, List<string> notes)
    {
        // Positions are from the top of the body so far (paper - top margin); work on paper positions.
        double Top(XElement e) => Pt(e, "Top") + topMargin;
        double Bottom(XElement e) => Top(e) + Math.Max(0, Pt(e, "Height"));
        bool IsText(XElement e) => e.Name.LocalName == "Textbox";

        var foot = new List<XElement>();
        if (footer is { } fz) foot = fz <= 0 ? [] : items.Where(e => Top(e) >= h - fz - 0.5).ToList();
        else if (items.Count > 1)
        {
            // The lowest wide gap near the bottom: below it, a strip of text such as "Company SAS · RCS ... Page 1 / 1".
            var spans = items.Select(e => (T: Top(e), B: Bottom(e))).OrderBy(s => s.T).ToList();
            var contentBottom = spans.Max(s => s.B);
            double? cut = null;
            var reach = spans[0].B;
            for (var i = 1; i < spans.Count; i++)
            {
                if (spans[i].T - reach >= FooterGap && contentBottom - spans[i].T <= FooterMax) cut = spans[i].T;
                reach = Math.Max(reach, spans[i].B);
            }
            if (cut is { } c)
            {
                foot = items.Where(e => Top(e) >= c - 0.01).ToList();
                if (!foot.Any(IsText)) foot = [];
            }
        }
        var head = new List<XElement>();
        if (header is { } hz) head = hz <= 0 ? [] : items.Where(e => !foot.Contains(e) && Bottom(e) <= hz + 0.5).ToList();
        else
        {
            // Bars and rules drawn above every text: page decoration.
            var firstText = items.Where(IsText).Select(Top).DefaultIfEmpty(double.MaxValue).Min();
            head = items.Where(e => !IsText(e) && e.Name.LocalName != "Image" && Bottom(e) <= Math.Min(firstText - 0.5, HeaderMax)).ToList();
        }
        var body = items.Where(e => !head.Contains(e) && !foot.Contains(e)).ToList();
        if (body.Count == 0 && (head.Count > 0 || foot.Count > 0))
        {
            notes.Add("Everything would have gone to the page header or footer: all of it stays in the body.");
            (head, foot, body) = ([], [], items);
        }

        // Band edges on the paper. With a page background the margins are 0 and the bands keep the space instead.
        var headerTop = background ? 0 : topMargin;
        var footerBottom = background ? h : h - bottomMargin;
        var bodyTop = head.Count == 0 ? topMargin : Math.Max(head.Max(Bottom), body.Count > 0 ? body.Min(Top) : 0);
        var footerTop = foot.Count == 0 ? h - bottomMargin : foot.Min(Top);
        void Shift(List<XElement> list, double from)
        {
            foreach (var e in list) e.Element(R + "Top")!.Value = Cm(Math.Max(0, Top(e) - from));
        }
        var bodyHeight = body.Count == 0 ? 0 : body.Max(Bottom) - bodyTop;
        Shift(head, headerTop);
        Shift(foot, footerTop);
        Shift(body, bodyTop);

        foreach (var e in head.Concat(foot)) PageNumber(e, w, notes);
        if (head.Count > 0) notes.Add($"Page header: {head.Count} item(s) drawn above every text ({Cm(bodyTop - headerTop)}). Pass header (a length from the top of the paper, 0 for none) to choose.");
        if (foot.Count > 0) notes.Add($"Page footer: {foot.Count} item(s) below the content ({Cm(footerBottom - footerTop)}). Pass footer (a length from the bottom of the paper, 0 for none) to choose.");
        var room = footerTop - bodyTop - BodySlack;
        return new Split(
            head.Count > 0 || background ? new Zone(head, bodyTop - headerTop) : null,
            new Zone(body, Math.Clamp(bodyHeight + 0.5, 1, Math.Max(1, room))),
            foot.Count > 0 || background ? new Zone(foot, footerBottom - footerTop) : null);
    }

    /// <summary>"Page 1 / 3" printed in the PDF becomes the page number of the report.</summary>
    private static void PageNumber(XElement box, double pageWidth, List<string> notes)
    {
        if (box.Name.LocalName != "Textbox") return;
        var runs = box.Descendants(R + "TextRun").ToList();
        var text = string.Concat(runs.Select(r => r.Element(R + "Value")?.Value ?? ""));
        var m = Regex.Match(text, @"^(?<pre>\s*(page|p\.|pg\.?|seite|pagina|página)\s*)(?<n>\d+)(?:(?<mid>\s*(/|sur|of|de|von|di|van)\s*)(?<t>\d+))?(?<post>\s*)$", RegexOptions.IgnoreCase);
        if (!m.Success || runs.Count == 0) return;
        string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var expr = "=" + Q(m.Groups["pre"].Value) + " & Globals!PageNumber"
            + (m.Groups["t"].Success ? " & " + Q(m.Groups["mid"].Value) + " & Globals!TotalPages" : "");
        runs[0].Element(R + "Value")!.Value = expr;
        foreach (var extra in runs.Skip(1)) extra.Remove();
        // "Page 12 / 14" is longer than the "Page 1 / 1" that was measured: room to grow, away from the page edge.
        double left = Pt(box, "Left"), width = Pt(box, "Width"), room = 1.2 * PtPerCm;
        if (left + width / 2 > pageWidth / 2)
        {
            var newLeft = Math.Max(0, left - room);
            box.Element(R + "Left")!.Value = Cm(newLeft);
            box.Element(R + "Width")!.Value = Cm(width + left - newLeft);
            var style = box.Descendants(R + "Paragraph").First().Element(R + "Style");
            if (style == null) box.Descendants(R + "Paragraph").First().Add(style = new XElement(R + "Style"));
            style.SetElementValue(R + "TextAlign", "Right");
        }
        else box.Element(R + "Width")!.Value = Cm(Math.Min(width + room, pageWidth - BodySlack - left));
        notes.Add($"\"{text.Trim()}\" became the page number ({expr}).");
    }

    // =================================================================== text grouping

    private static List<Seg> Segments(List<Letter> letters, double pageHeight)
    {
        // Lines: letters sharing a baseline.
        var lines = new List<List<Letter>>();
        foreach (var l in letters.OrderByDescending(l => Math.Round(l.StartBaseLine.Y, 1)).ThenBy(l => l.StartBaseLine.X))
        {
            var line = lines.LastOrDefault(x => Math.Abs(x[0].StartBaseLine.Y - l.StartBaseLine.Y) < Math.Max(1.0, 0.3 * Size(l)));
            if (line == null) lines.Add([l]); else line.Add(l);
        }

        var segs = new List<Seg>();
        foreach (var raw in lines)
        {
            var line = raw.OrderBy(l => l.StartBaseLine.X).ToList();
            var ink = line.Where(l => !string.IsNullOrWhiteSpace(l.Value)).ToList();
            if (ink.Count == 0) continue;
            // Letter spacing shows as a steady gap; a word space is clearly more, a column gap much more.
            var gaps = new List<double>();
            for (var i = 1; i < ink.Count; i++) gaps.Add(ink[i].StartBaseLine.X - ink[i - 1].EndBaseLine.X);
            var steady = gaps.Count == 0 ? 0 : Math.Max(0, gaps.OrderBy(g => g).ElementAt(gaps.Count / 2));
            var cur = new List<Letter> { line[0] };
            for (var i = 1; i < line.Count; i++)
            {
                var prev = cur.LastOrDefault(l => !string.IsNullOrWhiteSpace(l.Value)) ?? cur[^1];
                var gap = line[i].StartBaseLine.X - prev.EndBaseLine.X;
                if (!string.IsNullOrWhiteSpace(line[i].Value) && gap > steady + 1.1 * Size(line[i]) + 2)
                {
                    segs.Add(Make(cur, pageHeight, steady));
                    cur = [];
                }
                cur.Add(line[i]);
            }
            segs.Add(Make(cur, pageHeight, steady));
        }
        segs.RemoveAll(s => string.IsNullOrWhiteSpace(s.Text));
        return segs;
    }

    private static Seg Make(List<Letter> letters, double pageHeight, double steady)
    {
        var ink = letters.Where(l => !string.IsNullOrWhiteSpace(l.Value)).ToList();
        if (ink.Count == 0) return new Seg { Letters = letters };
        var first = ink[0];
        var s = new Seg
        {
            Letters = letters,
            Left = first.StartBaseLine.X,
            Right = ink.Max(l => l.EndBaseLine.X),
            Baseline = pageHeight - first.StartBaseLine.Y,
            Size = ink.Max(Size),
            First = StyleOf(first),
        };
        var sb = new StringBuilder();
        Letter? prev = null;
        foreach (var l in letters)
        {
            if (string.IsNullOrWhiteSpace(l.Value)) { if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' '); continue; }
            if (prev != null && sb.Length > 0 && sb[^1] != ' ' && l.StartBaseLine.X - prev.EndBaseLine.X > steady + 0.15 * Size(l)) sb.Append(' ');
            sb.Append(l.Value);
            prev = l;
        }
        s.Text = sb.ToString().Trim();
        return s;
    }

    /// <summary>
    /// The width a value may take once it comes from data: the whole coloured block around it, else up to the next text
    /// on its line (or the right edge of the content). Right-aligned values extend to the left up to their label.
    /// </summary>
    private static void Room(List<Seg> segs, List<(double L, double T, double R, double B)> fills)
    {
        var contentLeft = segs.Count == 0 ? 0 : segs.Min(x => x.Left);
        var contentRight = segs.Count == 0 ? 0 : segs.Max(x => x.Right);
        static bool SameLine(Seg a, Seg b) => a != b && Math.Abs(a.Baseline - b.Baseline) < a.Size;
        foreach (var s in segs)
        {
            var top = s.Baseline - s.Size;
            // Neighbours on the line share the gap between them: they meet halfway.
            var next = segs.Where(o => SameLine(s, o) && o.Left > s.Right - 0.5).OrderBy(o => o.Left).FirstOrDefault();
            var prevSeg = segs.Where(o => SameLine(s, o) && o.Right < s.Left + 0.5).OrderByDescending(o => o.Right).FirstOrDefault();
            if (next != null) s.MaxRight = (s.Right + next.Left) / 2;
            var block = fills.Where(f => f.L <= s.Left + 0.5 && f.R >= s.Right - 0.5 && f.T <= top + 0.5 && f.B >= s.Baseline - 0.5)
                             .OrderBy(f => (f.R - f.L) * (f.B - f.T)).Cast<(double L, double T, double R, double B)?>().FirstOrDefault();
            var prev = prevSeg == null ? double.MinValue : (prevSeg.Right + s.Left) / 2 - 2;
            if (block is { } b)
            {
                // An amount closer to the right edge of its box is right-aligned there (a tile: "Total due  4 585,00").
                if (!s.AlignRight && Amount().IsMatch(s.Text) && b.R - s.Right < s.Left - b.L) s.AlignRight = true;
                var pad = Math.Max(0, s.Left - b.L);
                s.MaxRight = Math.Min(s.MaxRight, b.R - (s.AlignRight ? 0 : Math.Min(pad, 12)) + 1);
                s.MinLeft = Math.Max(b.L + Math.Min(Math.Max(0, b.R - s.Right), 12), prev + 2);
            }
            else
            {
                s.MaxRight = Math.Min(s.MaxRight, contentRight + 1);
                s.MinLeft = Math.Max(contentLeft, prev + 2);
            }
        }
    }

    /// <summary>A column of texts sharing their right edge (amounts, totals) is right-aligned: it must stay so with other values.</summary>
    private static void MarkAlignment(List<Seg> segs)
    {
        // Lines of a left-aligned paragraph share their left edge: that wins over a right edge shared by chance.
        // Texts sharing both edges (amounts of the same width) tell nothing; amounts lean right, as in every ledger.
        static bool Other(Seg a, Seg b) => a != b && Math.Abs(a.Baseline - b.Baseline) > a.Size * 0.5;
        foreach (var s in segs)
        {
            var rights = segs.Count(o => Other(s, o) && Math.Abs(o.Right - s.Right) < 0.8 && Math.Abs(o.Left - s.Left) > 0.8);
            var lefts = segs.Count(o => Other(s, o) && Math.Abs(o.Left - s.Left) < 0.8 && Math.Abs(o.Right - s.Right) > 0.8);
            var both = segs.Count(o => Other(s, o) && Math.Abs(o.Left - s.Left) < 0.8 && Math.Abs(o.Right - s.Right) < 0.8);
            s.AlignRight = rights > lefts || (Amount().IsMatch(s.Text) && rights + both > 0 && rights >= lefts);
        }
    }

    [GeneratedRegex(@"^[-+−]?\(?[\d\s\u00a0\u202f.,']*\d[\d\s\u00a0\u202f.,']*\)?\s?(€|\$|£|%|EUR|USD)?$")]
    private static partial Regex Amount();

    private static double Size(Letter l) => l.PointSize > 0 ? l.PointSize : l.FontSize;

    private static FontStyle StyleOf(Letter l)
    {
        var (family, weight, italic) = ParseFont(l.FontName ?? "");
        return new FontStyle(family, weight, italic, Math.Round(Size(l) * 2, MidpointRounding.AwayFromZero) / 2, Hex(l.Color));
    }

    /// <summary>"ABCDEF+SegoeUI-Semibold" → Segoe UI, SemiBold.</summary>
    private static (string Family, string? Weight, bool Italic) ParseFont(string name)
    {
        var n = Regex.Replace(name, "^[A-Z]{6}\\+", "");
        var parts = n.Split('-', ',');
        var basePart = parts[0];
        var style = parts.Length > 1 ? string.Join("", parts.Skip(1)) : "";
        foreach (var suffix in new[] { "BoldItalic", "BoldOblique", "SemiboldItalic", "Semibold", "SemiBold", "Bold", "Italic", "Oblique", "Light", "Medium", "Black", "Regular" })
            if (basePart.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && basePart.Length > suffix.Length + 2)
            {
                style = suffix + style;
                basePart = basePart[..^suffix.Length];
                break;
            }
        var weightWord = Regex.IsMatch(style, "^(Bold|Italic|Oblique|Semibold|SemiBold|Light|Medium|Black|Regular|Heavy|Demi|Book|Roman|MT|PS|PSMT)+$", RegexOptions.IgnoreCase);
        var family = Families.TryGetValue(basePart, out var f) ? f
            : !weightWord && style.Length > 0 && Installed(basePart + style) is { } whole ? Installed(basePart + style)!   // "SegoeUI-Symbol" is a family of its own
            : Installed(basePart) ?? Regex.Replace(basePart, "(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ");
        if (!weightWord && style.Length > 0 && family == Installed(basePart + style)) style = "";
        var st = style.ToLowerInvariant();
        string? weight = st.Contains("black") || st.Contains("heavy") ? "Heavy"
            : st.Contains("extrabold") ? "ExtraBold"
            : st.Contains("semibold") || st.Contains("demibold") ? "SemiBold"
            : st.Contains("bold") ? "Bold"
            : st.Contains("medium") ? "Medium"
            : st.Contains("light") ? "Light" : null;
        return (family, weight, st.Contains("italic") || st.Contains("oblique"));
    }

    private static Dictionary<string, string>? _installed;

    /// <summary>Installed font family for a PDF name without spaces ("SegoeUISymbol" → "Segoe UI Symbol").</summary>
    private static string? Installed(string squeezed)
    {
        if (_installed == null)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (OperatingSystem.IsWindowsVersionAtLeast(6, 1))
                    foreach (var fam in new System.Drawing.Text.InstalledFontCollection().Families)
                        d.TryAdd(fam.Name.Replace(" ", ""), fam.Name);
            }
            catch (Exception e) when (e is TypeInitializationException or PlatformNotSupportedException or DllNotFoundException or ArgumentException) { }
            _installed = d;
        }
        return _installed.GetValueOrDefault(squeezed.Replace(" ", ""));
    }

    // =================================================================== rules

    private sealed record RuleSeg(bool Horizontal, double From, double To, double At, double Thick, string Color, int Z, string Style = "Solid")
    {
        public static RuleSeg Of(PdfRectangle r, double pageHeight, double thick, string color, int z)
        {
            var horizontal = r.Width >= r.Height;
            return horizontal
                ? new RuleSeg(true, r.Left, r.Right, pageHeight - r.Top + r.Height / 2, thick, color, z)
                : new RuleSeg(false, pageHeight - r.Top, pageHeight - r.Bottom, r.Left + r.Width / 2, thick, color, z);
        }
    }

    /// <summary>Fill pieces of one colour that touch, on the same row (same top and bottom) or the same column, become one.</summary>
    private static List<(double L, double T, double R, double B, string Fill, int Z)> JoinFills(List<(double L, double T, double R, double B, string Fill, int Z)> pieces)
    {
        var list = pieces.ToList();
        for (var changed = true; changed;)
        {
            changed = false;
            for (var i = 0; i < list.Count && !changed; i++)
                for (var j = i + 1; j < list.Count && !changed; j++)
                {
                    var (a, b) = (list[i], list[j]);
                    if (a.Fill != b.Fill) continue;
                    var row = Math.Abs(a.T - b.T) < 0.6 && Math.Abs(a.B - b.B) < 0.6 && b.L <= a.R + 1 && a.L <= b.R + 1;
                    var col = Math.Abs(a.L - b.L) < 0.6 && Math.Abs(a.R - b.R) < 0.6 && b.T <= a.B + 1 && a.T <= b.B + 1;
                    if (!row && !col) continue;
                    list[i] = (Math.Min(a.L, b.L), Math.Min(a.T, b.T), Math.Max(a.R, b.R), Math.Max(a.B, b.B), a.Fill, Math.Min(a.Z, b.Z));
                    list.RemoveAt(j);
                    changed = true;
                }
        }
        return list;
    }

    // =================================================================== tables

    /// <param name="Top">Points from the top of the paper, like Bottom, Left and Right.</param>
    /// <param name="Bounds">Column edges, from the table's left to its right.</param>
    private sealed record TableGuess(double Top, double Bottom, double Left, double Right, List<double> Bounds, List<string>? Header, int Rows, List<Seg> Segs)
    {
        public double HeaderHeight { get; init; }
        /// <summary>Distance from one row to the next (points).</summary>
        public double Pitch { get; init; }
        /// <summary>Per column: right-aligned (amounts).</summary>
        public List<bool> RightAligned { get; init; } = [];
        public FontStyle? HeaderStyle { get; init; }
        public FontStyle? RowStyle { get; init; }
    }

    /// <summary>
    /// Lines whose texts share their edges, three or more of them, over four columns or more: the lines of an invoice,
    /// a VAT breakdown. Lines of one or two texts in between (a second description line, a comment) belong to it.
    /// </summary>
    private static List<TableGuess> FindTables(List<Seg> segs, List<(double L, double T, double R, double B)> fills)
    {
        var lines = new List<List<Seg>>();
        foreach (var s in segs.OrderBy(s => s.Baseline).ThenBy(s => s.Left))
        {
            if (lines.Count > 0 && Math.Abs(lines[^1][0].Baseline - s.Baseline) < Math.Max(1.5, s.Size * 0.3)) lines[^1].Add(s);
            else lines.Add([s]);
        }
        foreach (var l in lines) l.Sort((a, b) => a.Left.CompareTo(b.Left));
        static bool Aligned(Seg a, Seg b) => Math.Abs(a.Left - b.Left) <= 3 || Math.Abs(a.Right - b.Right) <= 3;

        var found = new List<TableGuess>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Count < 3) continue;
            var full = new List<List<Seg>> { lines[i] };
            var all = new List<List<Seg>> { lines[i] };
            var last = lines[i][0].Baseline;
            var gaps = new List<double>();
            var j = i + 1;
            for (; j < lines.Count; j++)
            {
                var line = lines[j];
                var gap = line[0].Baseline - last;
                // A wide white space ends the table (the VAT breakdown below the lines).
                if (gap > Math.Max(30, 2.5 * (gaps.Count > 0 ? gaps.Min() : gap))) break;
                var known = full.SelectMany(x => x).ToList();
                var shared = line.Count(s => known.Any(k => Aligned(k, s)));
                if (line.Count >= 3 && shared >= 3)
                {
                    gaps.Add(line[0].Baseline - full[^1][0].Baseline);
                    full.Add(line);
                }
                else if (line.Count > 2 || shared < line.Count || line[0].Left < full[0][0].Left - 3) break;
                all.Add(line);
                last = line[0].Baseline;
            }
            // A header: the first line looks unlike the others (weight, size, colour, capitals).
            var isHeader = full.Count >= 3 && (full[0][0].First.Weight != full[1][0].First.Weight || Math.Abs(full[0][0].First.Size - full[1][0].First.Size) > 0.4
                || full[0][0].First.Color != full[1][0].First.Color || full[0].All(s => s.Text.Any(char.IsLetter) && s.Text == s.Text.ToUpperInvariant()));
            var rowLines = full.Skip(isHeader ? 1 : 0).ToList();
            // Rows of a table look alike; a box of labels over values (an information box) alternates two looks.
            var alike = rowLines.Count >= 2 && rowLines.GroupBy(l => (l.Count, l[0].First.Weight, Math.Round(l[0].First.Size * 2))).Max(g => g.Count()) >= rowLines.Count * 0.7;
            if (full.Count >= 3 && alike)
            {
                var cols = Columns(isHeader ? full[0] : null, full.SelectMany(x => x).ToList());
                if (cols.Count >= 4)
                {
                    var header = isHeader ? cols.Select(c => string.Join(" ", full[0].Where(s => s.Left >= c.L - 1 && s.Right <= c.R + 1).Select(s => s.Text.Trim()))).ToList() : null;
                    // Row pitch: the median gap between rows (the header's gap left out).
                    var rowGaps = gaps.Skip(isHeader ? 1 : 0).OrderBy(g => g).ToList();
                    if (rowGaps.Count == 0) rowGaps = gaps.OrderBy(g => g).ToList();
                    var pitch = rowGaps.Count > 0 ? rowGaps[rowGaps.Count / 2] : 20;
                    var firstTop = full[0].Min(s => s.Baseline - s.Size);
                    // The header's bar, when there is one, gives the table its edges.
                    var bar = fills.Where(f => f.T <= full[0][0].Baseline && f.B >= full[0][0].Baseline - full[0][0].Size * 0.5 && f.R - f.L >= (cols[^1].R - cols[0].L) * 0.6).OrderByDescending(f => f.R - f.L).FirstOrDefault();
                    var hasBar = bar.R > bar.L;
                    double left = hasBar ? bar.L : cols[0].L - 2, right = hasBar ? bar.R : cols[^1].R + 2;
                    double top = Math.Min(hasBar ? bar.T - 0.5 : double.MaxValue, firstTop - pitch * 0.4), bottom = all[^1][0].Baseline + pitch * 0.45;
                    // A column edge where the PDF's text starts (left-aligned) or ends (right-aligned), less a cell's padding.
                    const double pad = 2;
                    var bounds = new List<double> { left };
                    for (var c = 0; c + 1 < cols.Count; c++)
                        bounds.Add(!cols[c + 1].Right ? cols[c + 1].L - pad : cols[c].Right ? cols[c].R + pad : (cols[c].R + cols[c + 1].L) / 2);
                    bounds.Add(right);
                    var headerHeight = !isHeader ? 0 : hasBar ? bar.B - bar.T : rowGaps.Count > 0 ? gaps[0] : pitch;
                    found.Add(new TableGuess(top, bottom, left, right, bounds, header, full.Count - (isHeader ? 1 : 0), all.SelectMany(x => x).ToList())
                    {
                        HeaderHeight = headerHeight, Pitch = pitch, RightAligned = cols.Select(c => c.Right).ToList(),
                        HeaderStyle = isHeader ? full[0][0].First : null, RowStyle = rowLines.GroupBy(l => l[0].First).OrderByDescending(g => g.Count()).First().Key,
                    });
                }
            }
            i = j - 1;
        }
        return found;
    }

    /// <summary>
    /// Splits the texts of a table's rows that run over the gap between two header texts, at the space between their
    /// letters that falls in that gap. Returns how many were split.
    /// </summary>
    private static int SplitAtColumns(List<Seg> segs, List<TableGuess> tables, double pageHeight)
    {
        var count = 0;
        foreach (var t in tables.Where(t => t.Header != null))
        {
            var head = t.Segs.Where(s => Math.Abs(s.Baseline - t.Segs.Min(x => x.Baseline)) < 1.5).OrderBy(s => s.Left).ToList();
            var gaps = head.Zip(head.Skip(1), (a, b) => (From: a.Right - 3, To: b.Left + 3)).Where(g => g.To > g.From).ToList();
            foreach (var s in t.Segs.Except(head).ToList())
            {
                var letters = s.Letters;
                for (var g = 0; g < gaps.Count; g++)
                {
                    var (from, to) = gaps[g];
                    if (!(s.Left < from && s.Right > to)) continue;
                    // The space between two inked letters that lies in the gap between the header texts.
                    var ink = letters.Select((l, i) => (l, i)).Where(x => !string.IsNullOrWhiteSpace(x.l.Value)).ToList();
                    var cut = -1;
                    for (var k = 1; k < ink.Count && cut < 0; k++)
                    {
                        double a = ink[k - 1].l.EndBaseLine.X, b = ink[k].l.StartBaseLine.X;
                        if (b - a > 0.15 * Size(ink[k].l) && a < to && b > from) cut = ink[k].i;
                    }
                    if (cut <= 0) continue;
                    var left = Make(letters.Take(cut).ToList(), pageHeight, 0);
                    var right = Make(letters.Skip(cut).ToList(), pageHeight, 0);
                    if (string.IsNullOrWhiteSpace(left.Text) || string.IsNullOrWhiteSpace(right.Text)) continue;
                    var at = segs.IndexOf(s);
                    segs[at] = left;
                    segs.Insert(at + 1, right);
                    count++;
                    break;
                }
            }
        }
        return count;
    }

    /// <summary>
    /// The columns of a table: one per header text when there is a header, else the texts side by side. A text running
    /// over two columns ("12 pce" under QTÉ and UNITÉ) does not join them. Right: most texts of the column are right-aligned.
    /// </summary>
    private static List<(double L, double R, bool Right)> Columns(List<Seg>? header, List<Seg> segs)
    {
        var cols = new List<(double L, double R)>();
        if (header != null) cols = header.OrderBy(s => s.Left).Select(s => (s.Left, s.Right)).ToList();
        else
            foreach (var s in segs.OrderBy(s => s.Left))
            {
                if (cols.Count > 0 && s.Left <= cols[^1].R + 1) cols[^1] = (cols[^1].L, Math.Max(cols[^1].R, s.Right));
                else cols.Add((s.Left, s.Right));
            }
        var result = new List<(double L, double R, bool Right)>();
        for (var c = 0; c < cols.Count; c++)
        {
            // The texts under this column only: not reaching into the next one or the previous one.
            double lo = c > 0 ? cols[c - 1].R : double.MinValue, hi = c + 1 < cols.Count ? cols[c + 1].L : double.MaxValue;
            var own = segs.Where(s => s.Right > cols[c].L - 1 && s.Left < cols[c].R + 1 && s.Left > lo && s.Right < hi).ToList();
            if (own.Count == 0) own = segs.Where(s => s.Left >= cols[c].L - 1 && s.Right <= cols[c].R + 1).ToList();
            var right = own.Count(s => s.AlignRight) * 2 > own.Count;
            result.Add((own.Count > 0 ? own.Min(s => s.Left) : cols[c].L, own.Count > 0 ? own.Max(s => s.Right) : cols[c].R, right));
        }
        return result;
    }

    /// <summary>
    /// Tells where a table found in the PDF lies in the draft, and the one rdlc_edit batch that replaces its static copy
    /// with a table: delete by region, add a table at its place, set its column widths.
    /// </summary>
    private static void TableNote(TableGuess t, List<(XElement E, double L, double T, double R, double B)> placed, Dictionary<Seg, XElement> textOf, Split zones, double leftMargin, HashSet<string> names, List<string> notes)
    {
        var covered = placed.Where(p => p.L >= t.Left - 2 && p.R <= t.Right + 2 && p.T >= t.Top - 2 && p.B <= t.Bottom + 2).Select(p => p.E)
            .Concat(t.Segs.Select(s => textOf[s])).Distinct().ToList();
        var where = $"y {Cm(t.Top)} to {Cm(t.Bottom)} on the paper";
        var what = (t.Header != null ? $"a header (\"{string.Join(" | ", t.Header)}\") and " : "") + $"{t.Rows} row(s) in {t.Bounds.Count - 1} columns";
        if (covered.Count == 0 || covered.Any(e => !zones.Body.Items.Contains(e)))
        {
            notes.Add($"The lines at {where} look like a table: {what}.");
            return;
        }
        double top = covered.Min(e => Pt(e, "Top")), bottom = covered.Max(e => Pt(e, "Top") + Pt(e, "Height"));
        double left = Math.Min(covered.Min(e => Pt(e, "Left")), Math.Max(0, t.Left - leftMargin)), right = covered.Max(e => Pt(e, "Left") + Pt(e, "Width"));
        var name = Name(names, "Table");
        var widths = t.Bounds.Zip(t.Bounds.Skip(1), (a, b) => b - a).ToList();
        string Q(string s) => System.Text.Json.JsonSerializer.Serialize(s, Readable);
        var fields = (t.Header ?? Enumerable.Range(1, widths.Count).Select(n => "column " + n).ToList()).Select(h => Q($"<field for {h}>"));
        string Cells(int row) => string.Join(", ", Enumerable.Range(0, widths.Count).Select(c => Q($"{name}@{row},{c}")));
        var detail = t.Header != null ? 1 : 0;
        var ops = new List<string>
        {
            $"{{\"type\": \"delete\", \"region\": {{\"top\": \"{Cm(top - 0.6)}\", \"bottom\": \"{Cm(bottom + 0.6)}\", \"left\": \"{Cm(Math.Max(0, left - 0.6))}\", \"right\": \"{Cm(right + 0.6)}\"}}}}",
            $"{{\"type\": \"add\", \"itemType\": \"Tablix\", \"name\": \"{name}\", \"x\": \"{Cm(Math.Max(0, t.Left - leftMargin))}\", \"y\": \"{Cm(top)}\", \"w\": \"{Cm(t.Right - t.Left)}\", \"fields\": [{string.Join(", ", fields)}]}}",
        };
        ops.AddRange(widths.Select((w, c) => $"{{\"type\": \"track\", \"id\": \"{name}\", \"col\": {c}, \"value\": \"{Cm(w)}\"}}"));
        // Rows as high as the PDF's; without a header in the PDF, the table's header row goes.
        if (t.Header == null) ops.Add($"{{\"type\": \"deleteRow\", \"id\": \"{name}\", \"row\": 0}}");
        else ops.Add($"{{\"type\": \"track\", \"id\": \"{name}\", \"row\": 0, \"value\": \"{Cm(t.HeaderHeight)}\"}}");
        ops.Add($"{{\"type\": \"track\", \"id\": \"{name}\", \"row\": {detail}, \"value\": \"{Cm(t.Pitch)}\"}}");
        // The header: the PDF's words, font and bar (the bar's box goes with the static copy).
        if (t.Header != null)
        {
            ops.AddRange(t.Header.Select((h, c) => $"{{\"type\": \"text\", \"id\": \"{name}@0,{c}\", \"text\": {Q(h)}}}"));
            var bar = covered.Where(e => e.Name.LocalName == "Rectangle" && e.Element(R + "Style")?.Element(R + "BackgroundColor") != null && Pt(e, "Top") <= top + 2 && Pt(e, "Width") >= (right - left) * 0.6)
                .Select(e => e.Element(R + "Style")!.Element(R + "BackgroundColor")!.Value).FirstOrDefault();
            if (t.HeaderStyle is { } hs) ops.Add($"{{\"type\": \"set\", \"ids\": [{Cells(0)}], \"style\": {{{StyleJson(hs)}{(bar != null ? $", \"BackgroundColor\": {Q(bar)}" : "")}}}}}");
        }
        // The rows: the PDF's font, its rules between rows, amounts on the right.
        var rule = covered.Where(e => e.Name.LocalName == "Line" && Pt(e, "Height") == 0 && Pt(e, "Width") >= (right - left) * 0.6).ToList();
        var border = "";
        if (rule.Count >= Math.Max(2, t.Rows - 1) && rule[^1].Element(R + "Style")?.Element(R + "Border") is { } rb)
            border = $", \"BottomBorder.Style\": \"Solid\", \"BottomBorder.Color\": {Q(rb.Element(R + "Color")?.Value ?? "#000000")}, \"BottomBorder.Width\": {Q(rb.Element(R + "Width")?.Value ?? "0.5pt")}";
        if (t.RowStyle is { } rs) ops.Add($"{{\"type\": \"set\", \"ids\": [{Cells(detail)}], \"style\": {{{StyleJson(rs)}{border}}}}}");
        var rightCols = t.RightAligned.Select((r, c) => (r, c)).Where(x => x.r).Select(x => x.c).ToList();
        if (rightCols.Count > 0)
            ops.Add($"{{\"type\": \"set\", \"ids\": [{string.Join(", ", rightCols.SelectMany(c => (t.Header != null ? new[] { 0, detail } : [detail]).Select(r => Q($"{name}@{r},{c}"))))}], \"style\": {{\"TextAlign\": \"Right\"}}}}");
        // Amounts printed with two decimals ("2 041,20") keep them.
        var headerLine = t.Header != null ? t.Segs.Min(s => s.Baseline) : double.MinValue;
        var rowSegs = t.Segs.Where(s => s.Baseline > headerLine + 1.5).ToList();
        var money = Enumerable.Range(0, widths.Count).Where(c =>
        {
            var texts = rowSegs.Where(s => (s.Left + s.Right) / 2 > t.Bounds[c] && (s.Left + s.Right) / 2 < t.Bounds[c + 1]).Select(s => s.Text.Trim()).ToList();
            return texts.Count > 0 && texts.Count(x => Regex.IsMatch(x, @"\d[.,]\d{2}\s?(€|\$|£)?$")) * 10 >= texts.Count * 6;
        }).ToList();
        if (money.Count > 0) ops.Add($"{{\"type\": \"set\", \"ids\": [{string.Join(", ", money.Select(c => Q($"{name}@{detail},{c}")))}], \"style\": {{\"Format\": \"#,##0.00\"}}}}");
        // Text as far from its column's edge as in the PDF: a cell's padding (2pt unless set).
        var pads = new List<(string Key, double Pt, string Cell)>();
        var headerSegs = t.Segs.Where(s => Math.Abs(s.Baseline - headerLine) < 1.5).ToList();
        foreach (var (row, inRow) in t.Header != null ? new[] { (0, headerSegs), (detail, rowSegs) } : [(detail, rowSegs)])
            for (var c = 0; c < widths.Count; c++)
            {
                var inCol = inRow.Where(s => (s.Left + s.Right) / 2 > t.Bounds[c] && (s.Left + s.Right) / 2 < t.Bounds[c + 1]).ToList();
                if (inCol.Count == 0) continue;
                var atRight = c < t.RightAligned.Count && t.RightAligned[c];
                var edges = (atRight ? inCol.Select(s => t.Bounds[c + 1] - s.Right) : inCol.Select(s => s.Left - t.Bounds[c])).OrderBy(x => x).ToList();
                var pt = Math.Round(Math.Clamp(edges[edges.Count / 2], 0, 28) * 2) / 2;
                if (Math.Abs(pt - 2) >= 0.75) pads.Add((atRight ? "PaddingRight" : "PaddingLeft", pt, Q($"{name}@{row},{c}")));
            }
        foreach (var g in pads.GroupBy(p => (p.Key, p.Pt)))
            ops.Add($"{{\"type\": \"set\", \"ids\": [{string.Join(", ", g.Select(p => p.Cell))}], \"style\": {{\"{g.Key.Key}\": \"{Num(g.Key.Pt)}pt\"}}}}");
        // Texts centred between the rules around their row (or in the header's bar) stay centred in the table's rows.
        var hrules = placed.Where(p => p.E.Name.LocalName == "Line" && p.B - p.T < 2 && p.L >= t.Left - 2 && p.R <= t.Right + 2 && p.R - p.L >= (t.Right - t.Left) * 0.6).Select(p => (p.T + p.B) / 2).OrderBy(y => y).ToList();
        bool Centred(Seg s, double above, double below) => Math.Abs((s.Baseline - s.Size * 0.35) - (above + below) / 2) < 2;
        var middle = new List<int>();
        if (t.Header != null && placed.FirstOrDefault(p => p.E.Name.LocalName == "Rectangle" && p.T <= headerLine && p.B >= headerLine && p.R - p.L >= (t.Right - t.Left) * 0.6) is { E: not null } hb
            && Centred(t.Segs.First(s => Math.Abs(s.Baseline - headerLine) < 1.5), hb.T, hb.B)) middle.Add(0);
        if (rowSegs.FirstOrDefault() is { } firstRow && hrules.LastOrDefault(y => y < firstRow.Baseline - firstRow.Size) is var above && hrules.FirstOrDefault(y => y > firstRow.Baseline) is var below
            && above > 0 && below > 0 && Centred(firstRow, above, below)) middle.Add(detail);
        if (middle.Count > 0) ops.Add($"{{\"type\": \"set\", \"ids\": [{string.Join(", ", middle.Distinct().SelectMany(r => Enumerable.Range(0, widths.Count).Select(c => Q($"{name}@{r},{c}"))))}], \"style\": {{\"VerticalAlign\": \"Middle\"}}}}");
        // What lay below the static copy keeps its distance to the table, which is now one row high in the design.
        var saved = bottom - top - (t.Header != null ? t.HeaderHeight : 0) - t.Pitch;
        if (saved > 3) ops.Add($"{{\"type\": \"move\", \"region\": {{\"top\": \"{Cm(bottom + 0.6)}\"}}, \"y\": \"-{Cm(saved)}\"}}");
        notes.Add($"The lines at {where} look like a table: {what}. Their static copy ({covered.Count} item(s): texts, rules, fills) lies in the body at y {Cm(top)} to {Cm(bottom)}. "
            + $"To replace it with a table bound to the data, put fields in place of the <field for ...> and send this rdlc_edit batch (it also gives the table the PDF's widths, row heights, header and fonts, and moves up what lay below){(saved > 3 ? "" : "")}: [{string.Join(", ", ops)}]. "
            + "Then filter the table on its data item (rdlc_inspect names a column per data item) and add the second lines (insertRow below) where the PDF has them.");
    }

    // JSON an agent reads: "RÉF." rather than "RÉF.".
    private static readonly System.Text.Json.JsonSerializerOptions Readable = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>A font as the style of a table cell, in an rdlc_edit 'set': weights Windows installs as families become those families.</summary>
    private static string StyleJson(FontStyle f)
    {
        var family = f.Family;
        var weight = f.Weight;
        if (weight != null && WeightFamilies.TryGetValue((family, weight), out var own)) (family, weight) = (own, null);
        var parts = new List<string> { $"\"FontFamily\": \"{family}\"", $"\"FontSize\": \"{Num(f.Size)}pt\"", $"\"FontWeight\": \"{weight ?? "Normal"}\"" };
        if (f.Italic) parts.Add("\"FontStyle\": \"Italic\"");
        parts.Add($"\"Color\": \"{f.Color ?? "#000000"}\"");
        return string.Join(", ", parts);
    }

    private static List<RuleSeg> MergeRules(List<RuleSeg> segs)
    {
        var result = new List<RuleSeg>();
        foreach (var g in segs.GroupBy(s => (s.Horizontal, s.Color, Thick: Math.Round(s.Thick * 4))))
        {
            // Same track: positions within half a point.
            var tracks = new List<List<RuleSeg>>();
            foreach (var s in g.OrderBy(s => s.At))
            {
                var t = tracks.LastOrDefault();
                if (t != null && Math.Abs(t[0].At - s.At) < 0.6) t.Add(s);
                else tracks.Add([s]);
            }
            foreach (var track in tracks)
            {
                // Touching pieces make one piece.
                var pieces = new List<RuleSeg>();
                foreach (var s in track.OrderBy(s => s.From))
                {
                    if (pieces.Count > 0 && s.From - pieces[^1].To <= 0.8)
                        pieces[^1] = pieces[^1] with { To = Math.Max(pieces[^1].To, s.To) };
                    else pieces.Add(s);
                }
                // Short pieces at a steady pace are dashes (or dots) of one line.
                for (var i = 0; i < pieces.Count;)
                {
                    var j = i;
                    while (j + 1 < pieces.Count && Dash(pieces[j]) && Dash(pieces[j + 1]) && pieces[j + 1].From - pieces[j].To < 9) j++;
                    if (j - i >= 3)
                    {
                        var dot = pieces.Skip(i).Take(j - i + 1).Average(p => p.To - p.From) <= pieces[i].Thick * 1.6;
                        result.Add(pieces[i] with { To = pieces[j].To, Style = dot ? "Dotted" : "Dashed" });
                    }
                    else for (var k = i; k <= j; k++) result.Add(pieces[k]);
                    i = j + 1;
                }
            }
        }
        return result.OrderBy(r => r.Z).ToList();

        static bool Dash(RuleSeg s) => s.To - s.From < 10;
    }

    private static XElement RuleLine(string name, RuleSeg s) =>
        new(R + "Line", new XAttribute("Name", name),
            s.Horizontal ? Place(s.From, s.At, s.To - s.From, 0) : Place(s.At, s.From, 0, s.To - s.From),
            new XElement(R + "ZIndex", s.Z),
            new XElement(R + "Style", new XElement(R + "Border",
                new XElement(R + "Color", s.Color), new XElement(R + "Style", s.Style), new XElement(R + "Width", Num(Math.Max(0.25, s.Thick)) + "pt"))));

    // =================================================================== RDL

    private static XElement TextBox(Seg s, HashSet<string> names, int z)
    {
        var st = s.First;
        var (ascent, height) = Metrics.TryGetValue(st.Family, out var m) ? m : (0.95, 1.2);
        var top = s.Baseline - ascent * st.Size;
        var boxHeight = height * st.Size + 0.5;
        var width = s.Right - s.Left;
        double left, w;
        if (s.AlignRight)
        {
            left = Math.Min(s.Left, Math.Max(0, s.MinLeft));
            w = s.Right + 1 - left;
        }
        else
        {
            left = s.Left;
            w = Math.Max(s.MaxRight - 1 - s.Left, width + 1);
        }

        // Runs: consecutive letters of one look.
        var runs = new List<XElement>();
        var sb = new StringBuilder();
        FontStyle? cur = null;
        Letter? prev = null;
        var spaced = false; // the previous run ended with a space
        void Flush()
        {
            if (cur == null || sb.Length == 0) return;
            var text = spaced ? sb.ToString().TrimStart() : sb.ToString();
            if (text.Length > 0) runs.Add(new XElement(R + "TextRun", new XElement(R + "Value", text), RunStyle(cur, st)));
            spaced = text.EndsWith(' ');
            sb.Clear();
        }
        foreach (var l in s.Letters)
        {
            if (string.IsNullOrWhiteSpace(l.Value)) { if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' '); continue; }
            var look = StyleOf(l);
            if (cur != null && look != cur) { Flush(); }
            if (prev != null && sb.Length > 0 && sb[^1] != ' ' && l.StartBaseLine.X - prev.EndBaseLine.X > 0.3 * Size(l)) sb.Append(' ');
            else if (prev != null && sb.Length == 0 && runs.Count > 0 && l.StartBaseLine.X - prev.EndBaseLine.X > 0.15 * Size(l)) sb.Append(' ');
            cur = look;
            sb.Append(l.Value);
            prev = l;
        }
        Flush();
        if (runs.Count > 0 && runs[^1].Element(R + "Value") is { } lastValue) lastValue.Value = lastValue.Value.TrimEnd();
        if (runs.Count > 0 && runs[0].Element(R + "Value") is { } firstValue) firstValue.Value = firstValue.Value.TrimStart();

        return new XElement(R + "Textbox", new XAttribute("Name", Name(names, "T_" + Words(s.Text))),
            new XElement(R + "CanGrow", "false"),
            new XElement(R + "KeepTogether", "true"),
            new XElement(R + "Paragraphs", new XElement(R + "Paragraph",
                new XElement(R + "TextRuns", runs),
                new XElement(R + "Style", s.AlignRight ? new XElement(R + "TextAlign", "Right") : null))),
            Place(left, top, w, boxHeight),
            new XElement(R + "ZIndex", z),
            new XElement(R + "Style", Border(),
                new XElement(R + "PaddingLeft", "0pt"), new XElement(R + "PaddingRight", "0pt"),
                new XElement(R + "PaddingTop", "0pt"), new XElement(R + "PaddingBottom", "0pt")));
    }

    // Windows installs these weights as families of their own; the report engine draws "SemiBold" as Bold otherwise.
    private static readonly Dictionary<(string, string), string> WeightFamilies = new()
    {
        [("Segoe UI", "SemiBold")] = "Segoe UI Semibold", [("Segoe UI", "Light")] = "Segoe UI Light",
        [("Segoe UI", "Heavy")] = "Segoe UI Black", [("Arial", "Heavy")] = "Arial Black",
    };

    private static XElement RunStyle(FontStyle f, FontStyle box)
    {
        var family = f.Family;
        var weight = f.Weight;
        if (weight != null && WeightFamilies.TryGetValue((family, weight), out var own)) (family, weight) = (own, null);
        return new XElement(R + "Style",
        new XElement(R + "FontFamily", family),
        new XElement(R + "FontSize", Num(f.Size) + "pt"),
        weight != null ? new XElement(R + "FontWeight", weight) : null,
        f.Italic ? new XElement(R + "FontStyle", "Italic") : null,
        f.Color != null && f.Color != "#000000" ? new XElement(R + "Color", f.Color) : null);
    }

    private static XElement Box(string name, PdfRectangle r, double pageHeight, string? fill, string? stroke, double strokeWidth, int z) =>
        new(R + "Rectangle", new XAttribute("Name", name),
            new XElement(R + "KeepTogether", "true"),
            Place(r.Left, pageHeight - r.Top, r.Width, r.Height),
            new XElement(R + "ZIndex", z),
            new XElement(R + "Style",
                stroke != null ? new XElement(R + "Border", new XElement(R + "Color", stroke), new XElement(R + "Style", "Solid"), new XElement(R + "Width", Num(strokeWidth) + "pt")) : Border(),
                fill != null ? new XElement(R + "BackgroundColor", fill) : null));

    /// <summary>Bottom of the body: a full-page band must stop there or the report spills onto a blank page.</summary>
    [ThreadStatic] private static double _floor;
    /// <summary>Top margin: PDF positions are from the paper's edge, the body starts below the margin.</summary>
    [ThreadStatic] private static double _dy;
    /// <summary>Right edge of the body: nothing may stick out, or the engine widens the report onto a second page.</summary>
    [ThreadStatic] private static double _right;
    /// <summary>Left margin: PDF positions are from the paper's edge, the body starts after the margin.</summary>
    [ThreadStatic] private static double _dx;

    private static IEnumerable<XElement> Place(double left, double top, double width, double height)
    {
        top = Math.Max(0, top - _dy);
        if (_floor > 0 && top + height > _floor) height = Math.Max(0, _floor - top);
        left = Math.Max(0, left - _dx);
        if (_right > 0 && left + width > _right) width = Math.Max(0, _right - left);
        return
        [
            new XElement(R + "Top", Cm(top)), new XElement(R + "Left", Cm(Math.Max(0, left))),
            new XElement(R + "Height", Cm(Math.Max(0, height))), new XElement(R + "Width", Cm(Math.Max(0, width))),
        ];
    }

    private static XElement Border() => new(R + "Border", new XElement(R + "Style", "None"));

    private static string BuildReport(Split zones, List<XElement> images, double w, double h, double top, double bottom, double leftMargin, double rightMargin, string? background, string? likeXml, List<string> notes)
    {
        XElement? like = null;
        if (likeXml != null)
        {
            try { like = XDocument.Parse(likeXml.TrimStart('﻿')).Root; }
            catch (System.Xml.XmlException e) { notes.Add("The layout given as model could not be read: " + e.Message); }
        }
        XElement? Copy(string local) => like?.Elements().FirstOrDefault(e => e.Name.LocalName == local) is { } e ? Renamespace(e) : null;

        var embedded = images.Count + (like?.Elements().FirstOrDefault(e => e.Name.LocalName == "EmbeddedImages")?.Elements().Count() ?? 0) > 0
            ? new XElement(R + "EmbeddedImages", (Copy("EmbeddedImages")?.Elements() ?? []).Concat(images))
            : null;
        var report = new XElement(R + "Report",
            new XAttribute(XNamespace.Xmlns + "rd", Rd.NamespaceName),
            new XElement(R + "AutoRefresh", "0"),
            Copy("DataSources") ?? new XElement(R + "DataSources", new XElement(R + "DataSource", new XAttribute("Name", "DataSource"),
                new XElement(R + "ConnectionProperties", new XElement(R + "DataProvider", "SQL"), new XElement(R + "ConnectString")),
                new XElement(Rd + "SecurityType", "None"))),
            Typed(Copy("DataSets"), likeXml, notes) ?? new XElement(R + "DataSets", new XElement(R + "DataSet", new XAttribute("Name", "DataSet_Result"),
                new XElement(R + "Query", new XElement(R + "DataSourceName", "DataSource"), new XElement(R + "CommandText")),
                new XElement(R + "Fields", new XElement(R + "Field", new XAttribute("Name", "No"), new XElement(R + "DataField", "No"))))),
            new XElement(R + "ReportSections", new XElement(R + "ReportSection",
                new XElement(R + "Body",
                    zones.Body.Items.Count > 0 ? new XElement(R + "ReportItems", zones.Body.Items) : null,
                    new XElement(R + "Height", Cm(zones.Body.Height)),
                    new XElement(R + "Style", Border())),
                new XElement(R + "Width", Cm(w - leftMargin - rightMargin - BodySlack)),
                // A page background only covers what is inside the margins: with one, the space at the top and bottom
                // is kept by empty header and footer bands instead, so the background runs the full height of every page.
                new XElement(R + "Page",
                    Band("PageHeader", zones.Header),
                    Band("PageFooter", zones.Footer),
                    new XElement(R + "PageHeight", Cm(h)), new XElement(R + "PageWidth", Cm(w)),
                    new XElement(R + "LeftMargin", Cm(leftMargin)), new XElement(R + "RightMargin", Cm(rightMargin)),
                    new XElement(R + "TopMargin", Cm(background == null ? top : 0)), new XElement(R + "BottomMargin", Cm(background == null ? bottom : 0)),
                    new XElement(R + "Style", background == null ? null : new XElement(R + "BackgroundImage",
                        new XElement(R + "Source", "Embedded"), new XElement(R + "Value", background),
                        new XElement(R + "MIMEType", "image/png"), new XElement(R + "BackgroundRepeat", "RepeatY")))))),
            Copy("ReportParameters"),
            Copy("ReportParametersLayout"),
            Copy("Code"),
            embedded,
            Copy("Language") ?? new XElement(R + "Language", "fr-FR"),
            new XElement(R + "ConsumeContainerWhitespace", "true"),
            new XElement(Rd + "ReportUnitType", "Cm"));
        var text = new XDocument(new XDeclaration("1.0", "utf-8", null), report).Declaration + "\n" + report;
        return text.Replace("\r\n", "\n").Replace("\n", "\r\n");
    }

    /// <summary>
    /// The model's fields with the types its expressions imply, written down: the new layout does not use them yet, so
    /// without this a total could pass for text until an expression adds it up.
    /// </summary>
    private static XElement? Typed(XElement? dataSets, string? likeXml, List<string> notes)
    {
        if (dataSets == null || likeXml == null) return dataSets;
        var types = RdlcStudio.Data.ReportData.InferSchema(likeXml).GroupBy(f => (f.DataSet, f.Name)).ToDictionary(g => g.Key, g => g.First().TypeName);
        var added = 0;
        foreach (var ds in dataSets.Elements(R + "DataSet"))
            foreach (var f in ds.Element(R + "Fields")?.Elements(R + "Field") ?? [])
                if (f.Element(Rd + "TypeName") == null && types.TryGetValue((ds.Attribute("Name")?.Value ?? "", f.Attribute("Name")?.Value ?? ""), out var t))
                {
                    f.Add(new XElement(Rd + "TypeName", t));
                    added++;
                }
        if (added > 0) notes.Add($"{added} field(s) of the model got their type written (rd:TypeName), from how the model uses them.");
        return dataSets;
    }

    private static XElement? Band(string name, Zone? zone) => zone == null || zone.Height < 1 && zone.Items.Count == 0 ? null : new XElement(R + name,
        new XElement(R + "Height", Cm(zone.Height)),
        new XElement(R + "PrintOnFirstPage", "true"), new XElement(R + "PrintOnLastPage", "true"),
        zone.Items.Count > 0 ? new XElement(R + "ReportItems", zone.Items) : null,
        new XElement(R + "Style", Border()));

    /// <summary>Elements of a 2008/2010 layout moved into the 2016 namespace used here.</summary>
    private static XElement Renamespace(XElement e)
    {
        var copy = new XElement(e.Name.Namespace == Rd ? e.Name : R + e.Name.LocalName,
            e.Attributes().Where(a => !a.IsNamespaceDeclaration),
            e.Nodes().Select(XNode? (n) => n is XElement c ? Renamespace(c) : n is XText t ? new XText(t.Value) : null));
        return copy;
    }

    // =================================================================== helpers

    private static string? Hex(IColor? c)
    {
        if (c == null) return null;
        try
        {
            var (r, g, b) = c.ToRGBValues();
            return $"#{(int)Math.Round(r * 255):x2}{(int)Math.Round(g * 255):x2}{(int)Math.Round(b * 255):x2}";
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or ArgumentException) { return null; }
    }

    private static string Cm(double pt) => Num(pt / PtPerCm) + "cm";

    private static string Num(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);

    private static string Words(string text)
    {
        var plain = new string(text.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
        var parts = Regex.Matches(plain, "[A-Za-z0-9]+").Select(m => m.Value).Take(4).Select(p => char.ToUpperInvariant(p[0]) + p[1..]);
        var s = string.Concat(parts);
        return s.Length == 0 ? "Text" : s.Length > 32 ? s[..32] : s;
    }

    private static string Name(HashSet<string> taken, string stem)
    {
        stem = Regex.Replace(stem, "[^A-Za-z0-9_]", "");
        if (stem.Length == 0 || !char.IsLetter(stem[0])) stem = "T" + stem;
        var name = stem;
        for (var i = 2; !taken.Add(name); i++) name = stem + i;
        return name;
    }
}
