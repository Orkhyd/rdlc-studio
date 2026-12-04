using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Reporting.NETCore;
using RdlcStudio.Data;

namespace RdlcStudio.Engine;

public sealed class RenderMessage
{
    public string? Code { get; set; }
    /// <summary>Report item the message is about, when it can be told.</summary>
    public string? ItemId { get; set; }
    public string? Property { get; set; }
    public string Message { get; set; } = "";
}

public sealed class RenderResult
{
    public bool Ok { get; set; }
    public long DurationMs { get; set; }
    public string Format { get; set; } = "PDF";
    /// <summary>The rendered file. For PNG, one entry per page.</summary>
    public List<byte[]> Files { get; set; } = new();
    public List<RenderMessage> Errors { get; set; } = new();
    public List<RenderMessage> Warnings { get; set; } = new();
    /// <summary>Pages of the rendered document (0 when unknown).</summary>
    public int Pages { get; set; }
    /// <summary>For PNG: page number of the first file.</summary>
    public int FirstPage { get; set; } = 1;
}

/// <summary>Runs the real report processing engine (the LocalReport code behind BC's RDLC printing).</summary>
public static partial class Renderer
{
    // LocalReport compiles expressions through shared state; one at a time is also faster than fighting for cores.
    private static readonly object Gate = new();

    // RDLC_PNG_VIA_PDF=1 also draws pages from the PDF on Windows (or Wine): one engine pass instead of one per page.
    private static readonly bool PngViaPdf = !OperatingSystem.IsWindows() || Sandbox.IsTrue(Environment.GetEnvironmentVariable("RDLC_PNG_VIA_PDF"));

    // Chr(177) and friends, used by every classic BC layout, need the Windows code pages.
    static Renderer() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static RenderResult Render(string xml, ReportDataResult data, IReadOnlyList<FieldSchema> schema, string format, string? culture = null, int dpi = 110, int maxPages = 50, bool mapItems = false, int firstPage = 1)
    {
        if (Sandbox.PublicMode)
        {
            if (Sandbox.Problem(xml) is { } problem)
            {
                var refused = new RenderResult { Format = format.ToUpperInvariant() };
                refused.Errors.Add(new RenderMessage { Code = "sandbox", Message = problem });
                return refused;
            }
        }
        lock (Gate)
        {
            RenderResult? result = null;
            // Own thread: the culture decides number/date formats, and deep reports need a bigger stack than the pool gives.
            var t = new Thread(() =>
            {
                var ci = ResolveCulture(xml, culture, data.Culture);
                Thread.CurrentThread.CurrentCulture = ci;
                Thread.CurrentThread.CurrentUICulture = CultureInfo.GetCultureInfo("en-US"); // engine messages
                result = RenderCore(xml, data, schema, format.ToUpperInvariant(), dpi, maxPages, mapItems, firstPage);
            }, 16 * 1024 * 1024) { IsBackground = true };
            t.Start();
            t.Join();
            return result!;
        }
    }

    /// <summary>The chosen culture, else the layout's own fixed language, else the region of the print the data comes from
    /// (what BC passes as User!Language), else French.</summary>
    private static CultureInfo ResolveCulture(string xml, string? culture, string? dataCulture)
    {
        foreach (var c in new[] { culture, LanguageRx().Match(xml) is { Success: true } m ? m.Groups[1].Value : null, dataCulture, "fr-FR" })
        {
            if (string.IsNullOrWhiteSpace(c) || c.StartsWith('=')) continue;
            try { return CultureInfo.GetCultureInfo(c); }
            catch (CultureNotFoundException) { }
        }
        return CultureInfo.InvariantCulture;
    }

    [GeneratedRegex(@"<Language>([a-zA-Z]{2}-[a-zA-Z]{2})</Language>\s*(?:<ConsumeContainerWhitespace>|<rd:|</Report>|<Code>|<EmbeddedImages>|<DataSources>|<DataSets>)")]
    private static partial Regex LanguageRx();

    private static RenderResult RenderCore(string xml, ReportDataResult data, IReadOnlyList<FieldSchema> schema, string format, int dpi, int maxPages, bool mapItems, int firstPage)
    {
        // A runtime error in a Hidden expression stops the engine. When sample values are to blame (a text where the
        // layout expects a number), blank them: VB accepts Nothing everywhere.
        var blank = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var attempt = 0; ; attempt++)
        {
            var res = RenderOnce(xml, data, schema, format, dpi, maxPages, mapItems, firstPage, blank);
            if (blank.Count > 0) res.Warnings.Insert(0, new RenderMessage { Code = "sampleData", Message = $"These values do not fit how the layout uses them and were left blank: {Some(blank)}." });
            if (res.Ok || attempt >= 8) return res;
            var culprits = res.Errors.Where(e => IsConversion(e.Message) && e.ItemId != null).SelectMany(e => FieldsOf(xml, e.ItemId!)).Where(f => !blank.Contains(f)).ToList();
            if (culprits.Count == 0) return res;
            blank.UnionWith(culprits);
        }
    }

    private static bool IsConversion(string m) =>
        m.Contains("was not in a correct format", StringComparison.Ordinal) || m.Contains("is not valid.", StringComparison.Ordinal) && (m.Contains("Conversion from", StringComparison.Ordinal) || m.Contains("data type", StringComparison.Ordinal));

    private static IEnumerable<string> FieldsOf(string xml, string itemId)
    {
        Elem? e;
        try { e = new Report(xml).Find(itemId); }
        catch (Exception x) when (x is InvalidOperationException or System.Xml.XmlException) { yield break; }
        if (e == null) yield break;
        // The message names the item; the failing Hidden may sit on one of its table members.
        var hidden = e.Name == "Tablix"
            ? e.Els("Visibility").Concat(new[] { "TablixRowHierarchy", "TablixColumnHierarchy" }.SelectMany(h => e.El(h)?.Descendants("Visibility") ?? []).Where(v => v.Parent?.Name is "TablixMember"))
            : e.Els("Visibility");
        foreach (var h in hidden)
            foreach (Match m in FieldRx().Matches(h.Text("Hidden") ?? "")) yield return m.Groups[1].Value;
    }

    private static RenderResult RenderOnce(string xml, ReportDataResult data, IReadOnlyList<FieldSchema> schema, string format, int dpi, int maxPages, bool mapItems, int firstPage, HashSet<string> blank)
    {
        var sw = Stopwatch.StartNew();
        var res = new RenderResult { Format = format };
        try
        {
            using var report = new LocalReport { EnableExternalImages = !Sandbox.PublicMode, EnableHyperlinks = true };
            var (definition, sets) = Prepare(xml, mapItems, res.Warnings);
            using (var s = new MemoryStream(Encoding.UTF8.GetBytes(definition))) report.LoadReportDefinition(s);

            var types = schema.GroupBy(f => f.DataField, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().TypeName, StringComparer.OrdinalIgnoreCase);
            // Real data decides: what it carries as text is text, whatever type the layout suggested.
            foreach (var rows in data.DataSets.Values)
                foreach (var key in types.Keys.ToList())
                    if (types[key] != "System.String" && rows.Take(200).Any(r => r.TryGetValue(key, out var v) && v is string s && s.Trim().Length > 0) && rows.Take(200).All(r => !r.TryGetValue(key, out var v) || v is null or string))
                        types[key] = "System.String";
            foreach (var (name, columns) in sets)
            {
                var rows = data.DataSets.GetValueOrDefault(name) ?? (data.DataSets.Count == 1 ? data.DataSets.Values.First() : []);
                report.DataSources.Add(new ReportDataSource(name, BuildTable(name, columns, types, rows, blank)));
            }

            var declared = report.GetParameters();
            if (declared is { Count: > 0 })
            {
                var values = new List<ReportParameter>();
                foreach (var p in declared)
                {
                    if (!data.Parameters.TryGetValue(p.Name, out var v) || (v.Length == 0 && p.DataType != ParameterDataType.String))
                    {
                        if (p.Values is { Count: > 0 }) continue; // the report supplies its own default
                        v = p.DataType switch
                        {
                            ParameterDataType.Boolean => "false",
                            ParameterDataType.Integer or ParameterDataType.Float => "0",
                            ParameterDataType.DateTime => DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            _ => p.Name,
                        };
                    }
                    // BC passes captions; an empty one is refused unless the parameter allows blanks.
                    values.Add(new ReportParameter(p.Name, v.Length == 0 && !p.AllowBlank ? " " : v));
                }
                report.SetParameters(values);
            }

            Warning[] warnings;
            switch (format)
            {
                case "PNG" when PngViaPdf:
                    (res.Files, res.Pages, warnings) = RenderPagesFromPdf(report, dpi, Math.Max(1, firstPage), maxPages);
                    res.FirstPage = Math.Max(1, firstPage);
                    break;
                case "PNG":
                    (res.Files, res.Pages, warnings) = RenderPages(report, dpi, Math.Max(1, firstPage), maxPages);
                    res.FirstPage = Math.Max(1, firstPage);
                    break;
                case "DOCX":
                    res.Files.Add(report.Render("WORDOPENXML", null, out _, out _, out _, out _, out warnings));
                    break;
                case "XLSX":
                    res.Files.Add(report.Render("EXCELOPENXML", null, out _, out _, out _, out _, out warnings));
                    break;
                default:
                    res.Files.Add(report.Render("PDF", null, out _, out _, out _, out _, out warnings));
                    res.Pages = PdfPages().Matches(Encoding.Latin1.GetString(res.Files[0])).Count;
                    break;
            }
            res.Ok = true;
            foreach (var w in warnings ?? []) res.Warnings.Add(Describe(w.Message, w.Code, w.ObjectName));
        }
        catch (Exception ex)
        {
            Collect(ex, res.Errors);
        }
        res.DurationMs = sw.ElapsedMilliseconds;
        return res;
    }

    /// <summary>
    /// Pages first..first+count-1 as PNG, and the number of pages. The image renderer reports no page count (always 0,
    /// "estimate"), but past the last page it returns nothing: that is how the end is found. Pages not wanted are
    /// rendered tiny, only to be counted.
    /// </summary>
    private static (List<byte[]> Files, int Pages, Warning[] Warnings) RenderPages(LocalReport report, int dpi, int first, int count)
    {
        var files = new List<byte[]>();
        Warning[] warnings = [];
        var pages = 0;
        for (var p = 1; p <= 500; p++)
        {
            var wanted = p >= first && p < first + count;
            // Pages that are only counted use the same resolution: at a few dpi the engine paginates differently.
            var info = $"<DeviceInfo><OutputFormat>PNG</OutputFormat><DpiX>{dpi}</DpiX><DpiY>{dpi}</DpiY><StartPage>{p}</StartPage><EndPage>{p}</EndPage></DeviceInfo>";
            var bytes = report.Render("IMAGE", info, out _, out _, out _, out _, out var w);
            if (p == 1) warnings = w;
            if (bytes.Length == 0) break;
            pages = p;
            if (wanted) files.Add(bytes);
        }
        return (files, pages, warnings);
    }

    /// <summary>
    /// The image renderer draws through GDI+, which .NET has on Windows only. Elsewhere the PDF renderer paginates the
    /// same way, and PDFium draws its pages.
    /// </summary>
    private static (List<byte[]> Files, int Pages, Warning[] Warnings) RenderPagesFromPdf(LocalReport report, int dpi, int first, int count)
    {
        var pdf = report.Render("PDF", null, out _, out _, out _, out _, out var warnings);
        if (!PdfRaster.Available) throw new InvalidOperationException("Drawing pages as PNG needs PDFium (libpdfium), which is missing on this system. PDF export still works.");
        var pages = PdfRaster.PageCount(pdf);
        var files = new List<byte[]>();
        for (var p = first; p <= pages && p < first + count; p++) files.Add(PdfRaster.Render(pdf, p, dpi).ToPng());
        return (files, pages, warnings);
    }

    [GeneratedRegex(@"/Type\s*/Page(?![a-zA-Z])")]
    private static partial Regex PdfPages();

    /// <summary>Removes designer metadata the engine rejects. In memory only.</summary>
    private static (string Xml, List<(string DataSet, List<string> Columns)> Sets) Prepare(string xml, bool mapItems, List<RenderMessage> warnings)
    {
        xml = xml.TrimStart((char)0xFEFF);
        var doc = CstDocument.Parse(xml);
        foreach (var e in doc.Root.Els().Where(e => e.Name.EndsWith(":AuthoringMetadata", StringComparison.Ordinal)).ToList()) e.Remove();

        // Same for captions, which BC passes as parameters.
        var parameters = doc.Root.El("ReportParameters")?.Els("ReportParameter").Select(p => p.Attr("Name") ?? "").ToHashSet(StringComparer.Ordinal) ?? [];
        var absent = ParameterRx().Matches(xml).Select(m => m.Groups[1].Value).Where(n => !parameters.Contains(n)).Distinct(StringComparer.Ordinal).ToList();
        if (absent.Count > 0)
        {
            doc.Root.El("ReportParametersLayout")?.Remove();
            foreach (var n in absent)
                doc.Root.Ensure("ReportParameters").Append(new Elem("ReportParameter", ("Name", n), new Elem("DataType", "String"), new Elem("Nullable", "true"), new Elem("AllowBlank", "true"), new Elem("Prompt", n)));
            warnings.Add(new RenderMessage { Code = "missingParameter", Message = $"Used but not declared as parameters of this layout: {Some(absent)}." });
        }

        var sets = doc.Root.El("DataSets")?.Els("DataSet").ToList() ?? [];
        if (sets.Count > 0)
        {
            foreach (var f in sets.SelectMany(d => d.El("Fields")?.Els("Field") ?? []))
            {
                var name = f.Attr("Name") ?? "";
                var clean = NotIdentifier().Replace(name, "");
                if (clean != name) f.SetAttr("Name", clean);
            }
            // BC rewrites the dataset from AL at compile time, so a layout may use a column its own dataset lacks.
            var known = sets.SelectMany(d => d.El("Fields")?.Els("Field") ?? []).Select(f => f.Attr("Name") ?? "").ToHashSet(StringComparer.Ordinal);
            var missing = FieldRx().Matches(xml).Select(m => m.Groups[1].Value).Where(n => !known.Contains(n)).Distinct(StringComparer.Ordinal).ToList();
            if (missing.Count > 0)
            {
                var fields = sets[0].Ensure("Fields");
                foreach (var n in missing) fields.Append(new Elem("Field", ("Name", n), new Elem("DataField", n)));
                warnings.Add(new RenderMessage { Code = "missingField", Message = $"Used but not declared in the dataset of this layout (Business Central adds them when it compiles): {Some(missing)}." });
            }
            // Layouts that were never compiled can hold an empty field list, which the engine refuses.
            foreach (var d in sets)
                if (d.El("Fields")?.Els("Field").Any() != true) d.Ensure("Fields").Append(new Elem("Field", ("Name", "Dummy"), new Elem("DataField", "Dummy")));
        }
        if (mapItems) MapItems(doc.Root);
        return (doc.ToXml(), sets.Select(d => (d.Attr("Name") ?? "", d.El("Fields")!.Els("Field").Select(f => f.Text("DataField") ?? f.Attr("Name")!).ToList())).ToList());
    }

    private static string Some(IReadOnlyCollection<string> names) => string.Join(", ", names.Take(10)) + (names.Count > 10 ? $" and {names.Count - 10} more" : "");

    public const string ItemLink = "http://rdlc.item/";

    /// <summary>Gives every item an invisible link, so that the preview can tell which item a spot of the PDF comes from.</summary>
    private static void MapItems(Elem root)
    {
        foreach (var e in root.Descendants().Where(e => e.Name is "Textbox" or "Image" && e.Parent?.Name is "ReportItems" or "CellContents").ToList())
        {
            if (e.El("ActionInfo") != null || e.El("Action") != null || e.Attr("Name") is not { } name) continue;
            e.Append(new Elem("ActionInfo", new Elem("Actions", new Elem("Action", new Elem("Hyperlink", ItemLink + Uri.EscapeDataString(name))))));
        }
    }

    [GeneratedRegex(@"[^\p{L}\p{N}_]")]
    private static partial Regex NotIdentifier();

    [GeneratedRegex(@"Fields!(\w+)\.", RegexOptions.IgnoreCase)]
    private static partial Regex FieldRx();

    [GeneratedRegex(@"Parameters!(\w+)\.", RegexOptions.IgnoreCase)]
    private static partial Regex ParameterRx();

    // ---- data ---------------------------------------------------------------------------------------------

    private static DataTable BuildTable(string name, List<string> columns, Dictionary<string, string> types, List<DataRowDict> rows, HashSet<string> blank)
    {
        var table = new DataTable(name);
        foreach (var c in columns)
        {
            if (string.IsNullOrEmpty(c) || table.Columns.Contains(c)) continue;
            table.Columns.Add(c, types.GetValueOrDefault(c) switch
            {
                "System.Decimal" => typeof(decimal),
                "System.Double" => typeof(double),
                "System.Int32" => typeof(int),
                "System.Int64" => typeof(long),
                "System.Boolean" => typeof(bool),
                "System.DateTime" => typeof(DateTime),
                "System.Byte[]" => typeof(byte[]),
                _ => typeof(string),
            });
        }
        foreach (var row in rows)
        {
            var dr = table.NewRow();
            foreach (DataColumn c in table.Columns)
                dr[c] = row.TryGetValue(c.ColumnName, out var v) && !blank.Contains(c.ColumnName) ? Coerce(v, c.DataType) : DBNull.Value;
            table.Rows.Add(dr);
        }
        return table;
    }

    private static object Coerce(object? v, Type t)
    {
        if (v == null) return DBNull.Value;
        if (v.GetType() == t) return v;
        try
        {
            if (t == typeof(string)) return v is DateTime d ? d.ToString("d", CultureInfo.CurrentCulture) : Convert.ToString(v, CultureInfo.CurrentCulture) ?? "";
            if (t == typeof(byte[])) return v is string s && s.Length > 0 ? Convert.FromBase64String(s.Contains(',') ? s[(s.IndexOf(',') + 1)..] : s) : DBNull.Value;
            if (v is string str)
            {
                if (str.Length == 0) return DBNull.Value;
                if (t == typeof(bool)) return str is "1" || str.Equals("true", StringComparison.OrdinalIgnoreCase) || str.Equals("yes", StringComparison.OrdinalIgnoreCase) || str.Equals("oui", StringComparison.OrdinalIgnoreCase);
                if (t == typeof(DateTime)) return DateTime.TryParse(str, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) ? dt : DBNull.Value;
                if (decimal.TryParse(str, NumberStyles.Any, CultureInfo.InvariantCulture, out var dec)) return Convert.ChangeType(dec, t, CultureInfo.InvariantCulture);
                return DBNull.Value;
            }
            return Convert.ChangeType(v, t, CultureInfo.InvariantCulture);
        }
        catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException)
        {
            return DBNull.Value;
        }
    }

    // ---- messages -----------------------------------------------------------------------------------------

    [GeneratedRegex(@"[‘'""“]([\w]+)(?:\.(Paragraphs\[\d+\]\.TextRuns\[\d+\]))?[’'""”]")]
    private static partial Regex ObjectRx();

    [GeneratedRegex(@"^The (.+?) (?:expression|property)")]
    private static partial Regex PropertyRx();

    private static RenderMessage Describe(string message, string? code = null, string? objectName = null)
    {
        var item = objectName;
        if (string.IsNullOrEmpty(item))
        {
            var m = Regex.Match(message, @"(?:text\s?run|textbox|text box|image|tablix|rectangle|line|chart|group(?:ing)?)\s+[‘'""“]([\w.\[\]]+)[’'""”]", RegexOptions.IgnoreCase);
            item = m.Success ? m.Groups[1].Value : ObjectRx().Match(message) is { Success: true } o ? o.Groups[1].Value : null;
        }
        if (item != null && item.Contains('.')) item = item[..item.IndexOf('.')];
        return new RenderMessage
        {
            Code = code,
            ItemId = item,
            Property = PropertyRx().Match(message) is { Success: true } p ? p.Groups[1].Value : null,
            Message = message,
        };
    }

    private static void Collect(Exception ex, List<RenderMessage> errors)
    {
        // "An error occurred during local report processing." and friends only wrap the useful text.
        var chain = new List<Exception>();
        for (Exception? e = ex; e != null; e = e.InnerException) chain.Add(e);
        var useful = chain.Where(e => !e.Message.StartsWith("An error occurred during", StringComparison.Ordinal) && !e.Message.StartsWith("The definition of the report", StringComparison.Ordinal)).ToList();
        foreach (var e in useful.Count > 0 ? useful : chain)
            foreach (var line in e.Message.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (errors.All(x => x.Message != line)) errors.Add(Describe(line));
    }
}
