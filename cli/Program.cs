using System.Text;
using System.Text.Json;
using RdlcStudio.Cli;
using RdlcStudio.Data;
using RdlcStudio.Engine;

try { Console.OutputEncoding = new UTF8Encoding(false); }
catch (IOException) { }
var command = args.FirstOrDefault() ?? "help";
try
{
    switch (command)
    {
        case "stdio": return Stdio.Run();
        case "mcp": return Mcp.Run();
        case "render": return Commands.Render(new Args(args));
        case "inspect": return Commands.Inspect(new Args(args));
        case "check": return Commands.Check(new Args(args));
        case "data": return Commands.Data(new Args(args));
        case "edit": return Commands.Edit(new Args(args));
        case "new": return Commands.New(new Args(args));
        case "trace": return Commands.Trace(new Args(args));
        case "compare": return Commands.CompareCommand(new Args(args));
        default: return Commands.Help();
    }
}
catch (Exception e) when (e is EditException or IOException or InvalidOperationException or System.Xml.XmlException or JsonException)
{
    Console.Error.WriteLine("error: " + e.Message);
    return 2;
}

namespace RdlcStudio.Cli
{
    internal sealed class Args
    {
        private readonly Dictionary<string, string> _options = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Positional { get; } = new();

        public Args(string[] args)
        {
            for (var i = 1; i < args.Length; i++)
            {
                if (args[i].StartsWith("--")) _options[args[i][2..]] = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "true";
                else Positional.Add(args[i]);
            }
        }

        public string? this[string name] => _options.GetValueOrDefault(name);
        public string File => Positional.FirstOrDefault() is { } f ? Path.GetFullPath(f) : throw new InvalidOperationException("Missing report path.");
    }

    internal static class Commands
    {
        public static int Help()
        {
            Console.WriteLine("""
                rdlc-studio: work on Business Central / NAV RDLC layouts without a BC environment.

                  inspect <report> [--no-fields] [--no-styles] [--item id]
                                                              outline with ids, styles and line numbers
                  check   <report> [--data file] [--lines n] [--documents n]
                                                              compile and render; list errors and warnings (exit code 1 on error)
                  render  <report> [--format pdf|png|docx|xlsx] [--out path] [--data file] [--lines n] [--documents n] [--culture fr-FR] [--dpi 110]
                  data    <report> [--out file] [--lines n] [--documents n]
                                                              write the sample dataset as JSON; --documents: several
                                                              customers/documents, each with its own lines
                  edit    <report> --ops file.json            apply structured edits (file keeps its encoding and line endings)
                  new     <path> [--al report.al] [--title t] create a layout, with the columns of an AL report
                  trace   <file.pdf> --out <layout.rdl> [--like layout.rdl] [--page n] [--header 2cm] [--footer 1.5cm]
                                                              draft a layout from a printed page: texts, fills, rules and
                                                              pictures in place; --like takes the dataset of that layout
                  compare <report> --pdf <file.pdf> [--page n] [--layout-page n] [--data file] [--dpi 75] [--region l,t,r,b] [--out prefix]
                                                              the PDF a client sent next to the layout: what differs, in cm,
                                                              with the layout's item ids; --out writes <prefix>-side.png and
                                                              <prefix>-overlay.png
                  mcp                                         MCP server on stdin/stdout, for AI agents
                  stdio                                       engine protocol used by the editors

                --data accepts JSON, BC/NAV dataset XML and BC "data only" XLSX exports. A <report>.data.json|xml|xlsx next to
                the layout is used automatically; --data generated leaves it aside (for --lines and --documents).
                """);
            return 0;
        }

        /// <summary>data: "generated": sample data even when a data file lies next to the layout.</summary>
        public static bool Generated(string? dataFile) => string.Equals(dataFile?.Trim(), "generated", StringComparison.OrdinalIgnoreCase);

        public static ReportDataResult LoadData(string report, string xml, string? dataFile, int? lines, int? documents = null)
        {
            if (Generated(dataFile)) dataFile = null;
            else dataFile ??= Sidecar(report);
            if (dataFile != null) return ReportData.ImportFile(Path.GetFullPath(dataFile), xml);
            var o = new GenerateOptions();
            if (lines is { } n) o.LineCount = n;
            if (documents is { } d) o.Documents = d;
            return ReportData.Generate(xml, report, o);
        }

        public static string? Sidecar(string report)
        {
            // CustomerInvoice.data.json for CustomerInvoice.rdl; CustomerInvoice.rdl.data.json is understood too.
            var stem = Path.Combine(Path.GetDirectoryName(report) ?? "", Path.GetFileNameWithoutExtension(report));
            return new[] { stem, report }.SelectMany(s => new[] { ".data.json", ".data.xml", ".data.xlsx" }.Select(x => s + x)).FirstOrDefault(System.IO.File.Exists);
        }

        public static (RenderResult Result, Report Report) RenderFile(string path, string format, string? data, int? lines, string? culture, int dpi, int firstPage = 1, int pages = 50, int? documents = null, bool mapItems = false)
        {
            var xml = TextFile.Read(path).Text;
            var report = new Report(xml);
            var rows = LoadData(path, xml, data, lines, documents);
            var schema = ReportData.InferSchema(xml, path);
            return (Renderer.Render(xml, rows, schema, format, culture, dpi, pages, mapItems: mapItems || Environment.GetEnvironmentVariable("RDLC_MAP_ITEMS") == "1", firstPage: firstPage), report);
        }

        /// <summary>Which data a render used, so that nobody wonders why 'lines' changed nothing.</summary>
        public static string DataNote(string report, string? dataFile, int? lines, int? documents = null)
        {
            var asked = (lines, documents) switch
            {
                (not null, not null) => "'lines' and 'documents' are",
                (not null, null) => "'lines' is",
                (null, not null) => "'documents' is",
                _ => null,
            };
            if (dataFile != null && !Generated(dataFile)) return "data: " + Path.GetFileName(dataFile) + (asked != null ? $" ({asked} ignored with a data file)" : "");
            if (!Generated(dataFile) && Sidecar(report) is { } side)
                return $"data: {Path.GetFileName(side)} next to the layout{(asked != null ? $"; {asked} ignored: pass data: \"generated\" to use generated data" : "")}";
            var docs = documents is > 1 ? $"{documents} documents of about " : "";
            return $"data: generated sample, {docs}{lines ?? new GenerateOptions().LineCount} detail line(s)";
        }

        public static int? Int(Args a, string name) => int.TryParse(a[name], out var v) ? v : null;

        public static string Format(RenderMessage m, Report r)
        {
            var line = m.ItemId != null && r.Find(m.ItemId) is { } e ? $" (line {r.Doc.Position(e.Start).Line})" : "";
            return (m.ItemId != null ? m.ItemId + line + ": " : "") + m.Message + Hint(m.Message);
        }

        /// <summary>The engine's words, then what to do about them.</summary>
        private static string Hint(string message)
        {
            if (message.Contains("RepeatOnNewPage", StringComparison.Ordinal) || message.Contains("KeepWithGroup", StringComparison.Ordinal))
                return " Fix: static rows next to a group must have the same RepeatOnNewPage and KeepWithGroup (rdlc_edit 'member'). A row printed once (a letterhead, an opening balance) beside a row that repeats (column headers): give it a group of its own on the same value (rdlc_edit wrapGroup), or build the group with 'group' path \"\" which does it. A row printed once per group goes inside the group (rdlc_edit 'group' with header/footer); a row printed once for the table goes outside it.";
            if (message.Contains("scope parameter", StringComparison.Ordinal))
                return " Fix: the scope must name the dataset, a containing group or the containing table, e.g. First(Fields!X.Value, \"DataSet_Result\").";
            if (message.Contains("can be used only in the page header", StringComparison.Ordinal))
                return " Fix: Globals!PageNumber and TotalPages only work in the page header and footer.";
            if (message.Contains("Fields", StringComparison.Ordinal) && message.Contains("page header", StringComparison.OrdinalIgnoreCase))
                return " Fix: the page header and footer cannot read fields. Same value for the whole report: =First(Fields!X.Value, \"DataSet_Result\"). Value per document: a hidden text box in a table row that prints on every page, shown with =ReportItems!Name.Value.";
            if (message.Contains("outside of a data region", StringComparison.OrdinalIgnoreCase) || message.Contains("must be contained within", StringComparison.Ordinal))
                return " Fix: outside a table, wrap the field in an aggregate with the dataset: =First(Fields!X.Value, \"DataSet_Result\").";
            return "";
        }

        public static int Render(Args a)
        {
            var format = (a["format"] ?? (a["out"] is { } o ? Path.GetExtension(o).TrimStart('.') : "pdf")).ToLowerInvariant();
            int? lines = Int(a, "lines"), docs = Int(a, "documents");
            var (res, report) = RenderFile(a.File, format, a["data"], lines, a["culture"], Int(a, "dpi") ?? 110, documents: docs);
            Console.Error.WriteLine(DataNote(a.File, a["data"], lines, docs));
            foreach (var w in res.Warnings) Console.Error.WriteLine("warning: " + Format(w, report));
            if (!res.Ok)
            {
                foreach (var e in res.Errors) Console.Error.WriteLine("error: " + Format(e, report));
                return 1;
            }
            var stem = a["out"] != null ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(a["out"]!))!, Path.GetFileNameWithoutExtension(a["out"]!)) : Path.Combine(Environment.CurrentDirectory, Path.GetFileNameWithoutExtension(a.File));
            for (var i = 0; i < res.Files.Count; i++)
            {
                var file = stem + (res.Files.Count > 1 ? "-" + (i + 1) : "") + "." + format;
                System.IO.File.WriteAllBytes(file, res.Files[i]);
                Console.WriteLine(file);
            }
            return 0;
        }

        public static int Inspect(Args a)
        {
            var xml = TextFile.Read(a.File).Text;
            var r = new Report(xml);
            Console.Write(Outline.Describe(r, r.ToModel(ReportData.InferSchema(xml, a.File)), new Outline.Options { Fields = a["no-fields"] == null, Styles = a["no-styles"] == null, Item = a["item"] }));
            return 0;
        }

        public static int Check(Args a)
        {
            int? lines = Int(a, "lines"), docs = Int(a, "documents");
            var (res, report) = RenderFile(a.File, "PDF", a["data"], lines, a["culture"], 110, documents: docs);
            Console.Error.WriteLine(DataNote(a.File, a["data"], lines, docs));
            foreach (var i in report.ToModel().Issues) Console.WriteLine($"{i.Severity}: {i.Message}");
            foreach (var w in res.Warnings) Console.WriteLine("warning: " + Format(w, report));
            foreach (var e in res.Errors) Console.WriteLine("error: " + Format(e, report));
            Console.WriteLine(res.Ok ? $"ok: {res.Pages} page(s), rendered in {res.DurationMs} ms" : "failed");
            return res.Ok ? 0 : 1;
        }

        public static int Data(Args a)
        {
            var xml = TextFile.Read(a.File).Text;
            var data = LoadData(a.File, xml, a["data"], Int(a, "lines"), Int(a, "documents"));
            foreach (var n in data.Notes) Console.Error.WriteLine("note: " + n);
            var json = ReportData.ToJson(data);
            if (a["out"] is { } o) System.IO.File.WriteAllText(o, json);
            else Console.WriteLine(json);
            return 0;
        }

        public static int Edit(Args a)
        {
            var ops = JsonSerializer.Deserialize<Op[]>(System.IO.File.ReadAllText(a["ops"] ?? throw new InvalidOperationException("Missing --ops.")), Json.Options)!;
            var f = TextFile.Read(a.File);
            var result = Editor.ApplyDetailed(f.Text, ops);
            if (result.Xml != f.Text) TextFile.Write(a.File, result.Xml, f.Bom);
            foreach (var l in result.Log) Console.WriteLine(l);
            return 0;
        }

        public static int Trace(Args a)
        {
            var pdf = a.File;
            var outPath = Path.GetFullPath(a["out"] ?? throw new InvalidOperationException("Missing --out <layout.rdl>."));
            if (System.IO.File.Exists(outPath) && a["force"] == null) throw new InvalidOperationException("This file already exists (add --force to replace it): " + outPath);
            var like = a["like"] is { } l ? TextFile.Read(Path.GetFullPath(l)).Text : null;
            double? Zone(string name) => a[name] is { } v ? Units.Parse(v, "cm").Px * 72 / 96 : null;
            var r = PdfTrace.Trace(System.IO.File.ReadAllBytes(pdf), Int(a, "page") ?? 1, like, Zone("header"), Zone("footer"));
            TextFile.Write(outPath, r.Xml, bom: true);
            foreach (var n in r.Notes) Console.Error.WriteLine("note: " + n);
            Console.WriteLine($"{outPath}: {r.Texts} text(s), {r.Boxes} box(es), {r.Rules} rule(s), {r.Images} picture(s)");
            return 0;
        }

        /// <summary>Renders the layout to PDF (items marked, to name them) and compares one of its pages with a page of the client's PDF.</summary>
        public static (PageCompare.Result? Compare, RenderResult Render, Report Report) Compare(string path, string pdf, int page, int? layoutPage, string? data, int? lines, int? documents, PageCompare.Options options)
        {
            var (res, r) = RenderFile(path, "PDF", data, lines, null, 96, documents: documents, mapItems: true);
            if (!res.Ok) return (null, res, r);
            var design = System.IO.File.ReadAllBytes(pdf);
            var designPages = PdfRaster.PageCount(design);
            if (page < 1 || page > designPages) throw new InvalidOperationException($"{Path.GetFileName(pdf)} has {designPages} page(s): there is no page {page}.");
            var lp = layoutPage ?? Math.Min(page, Math.Max(1, res.Pages));
            if (lp > res.Pages) throw new InvalidOperationException($"The layout prints {res.Pages} page(s): there is no page {lp}.");
            return (PageCompare.Compare(design, page, res.Files[0], lp, options), res, r);
        }

        public static PageCompare.Box? Region(string? spec)
        {
            if (string.IsNullOrWhiteSpace(spec)) return null;
            var v = spec.Split(',', ';').Select(x => Units.Parse(x.Trim(), "cm").Px * 2.54 / 96).ToArray();
            if (v.Length != 4 || v[2] <= v[0] || v[3] <= v[1]) throw new InvalidOperationException("A region is left, top, right, bottom in cm, e.g. 0,20,21,29.7.");
            return new PageCompare.Box(v[0], v[1], v[2], v[3]);
        }

        public static int CompareCommand(Args a)
        {
            var pdf = Path.GetFullPath(a["pdf"] ?? throw new InvalidOperationException("Missing --pdf <file.pdf>."));
            var region = Region(a["region"]);
            var options = new PageCompare.Options { Dpi = Int(a, "dpi") ?? (region != null ? 150 : 75), Region = region };
            var (cmp, res, report) = Compare(a.File, pdf, Int(a, "page") ?? 1, Int(a, "layout-page"), a["data"], Int(a, "lines"), Int(a, "documents"), options);
            if (cmp == null)
            {
                foreach (var e in res.Errors) Console.Error.WriteLine("error: " + Format(e, report));
                return 1;
            }
            Console.WriteLine(DataNote(a.File, a["data"], Int(a, "lines"), Int(a, "documents")));
            Console.WriteLine(cmp.Report);
            if (a["out"] is { } prefix)
            {
                System.IO.File.WriteAllBytes(prefix + "-side.png", cmp.Side!);
                System.IO.File.WriteAllBytes(prefix + "-overlay.png", cmp.Overlay!);
            }
            return 0;
        }

        public static int New(Args a)
        {
            if (System.IO.File.Exists(a.File)) throw new InvalidOperationException("This file already exists: " + a.File);
            TextFile.Write(a.File, Starter.Create(a["al"], a["title"] ?? Path.GetFileNameWithoutExtension(a.File)), bom: true);
            Console.WriteLine(a.File);
            return 0;
        }
    }

    /// <summary>One JSON object per line: {id, method, params} → {id, result} | {id, error}.</summary>
    internal static class Stdio
    {
        public static int Run()
        {
            var dispatcher = new Dispatcher();
            var stdout = Console.OpenStandardOutput();
            // Libraries must not corrupt the protocol by printing.
            Console.SetOut(Console.Error);
            using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false), false, 1 << 16);
            var gate = new object();
            while (input.ReadLine() is { } line)
            {
                if (line.Length == 0) continue;
                _ = Task.Run(() =>
                {
                    object reply;
                    long id = 0;
                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        id = doc.RootElement.GetProperty("id").GetInt64();
                        var p = doc.RootElement.TryGetProperty("params", out var v) ? v : default;
                        reply = new { id, result = dispatcher.Invoke(doc.RootElement.GetProperty("method").GetString()!, p) };
                    }
                    catch (Exception e)
                    {
                        reply = new { id, error = new { message = e.Message, kind = e.GetType().Name } };
                    }
                    var bytes = JsonSerializer.SerializeToUtf8Bytes(reply, Json.Options);
                    lock (gate)
                    {
                        stdout.Write(bytes);
                        stdout.WriteByte((byte)'\n');
                        stdout.Flush();
                    }
                });
            }
            return 0;
        }
    }
}
