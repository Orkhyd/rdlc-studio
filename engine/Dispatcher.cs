using System.Collections.Concurrent;
using System.Text.Json;
using RdlcStudio.Data;

namespace RdlcStudio.Engine;

/// <summary>
/// The engine's only entry point for hosts (VS Code over stdio, the web server, the CLI).
/// Stateless: the host owns the text. Small caches only avoid re-parsing what was just sent.
/// </summary>
public sealed class Dispatcher
{
    public const string Version = "1.0.0";

    private readonly Lru<string, Report> _reports = new(4);
    private readonly Lru<string, ReportDataResult> _data = new(4);
    private readonly Lru<string, List<FieldSchema>> _schemas = new(8);

    public object? Invoke(string method, JsonElement p)
    {
        switch (method)
        {
            case "hello":
                return new { version = Version, runtime = Environment.Version.ToString(), os = Environment.OSVersion.ToString() };
            case "warmup":
                Warmup();
                return new { ok = true };
            case "model":
                return Model(Str(p, "xml")!, Opt(p, "path"), Opt(p, "alPath"));
            case "apply":
            {
                var xml = Str(p, "xml")!;
                var ops = Editor.ParseOps(p.GetProperty("ops"));
                var (next, ids) = Editor.Apply(xml, ops);
                return new { xml = next, ids, model = Model(next, Opt(p, "path"), Opt(p, "alPath")) };
            }
            case "copy":
                return new { fragments = Editor.Copy(Str(p, "xml")!, p.GetProperty("ids").Deserialize<List<string>>()!) };
            case "snippet":
            {
                var r = GetReport(Str(p, "xml")!);
                var id = Str(p, "id")!;
                var e = r.Find(id) ?? r.Band(id) ?? (id == "body" ? r.Body : null) ?? throw new EditException($"'{id}' no longer exists in the report.");
                return r.SnippetOf(e, id);
            }
            case "locate":
                return new { id = GetReport(Str(p, "xml")!).IdAt(p.GetProperty("offset").GetInt32()) };
            case "image":
            {
                var r = GetReport(Str(p, "xml")!);
                var name = Str(p, "name");
                var i = r.Root.El("EmbeddedImages")?.Els("EmbeddedImage").FirstOrDefault(x => x.Attr("Name") == name);
                return i == null ? null : new { mimeType = i.Text("MIMEType") ?? "image/png", data = (i.Text("ImageData") ?? "").Trim() };
            }
            case "data.generate":
            {
                var xml = Str(p, "xml")!;
                var opt = new GenerateOptions { AlPath = Opt(p, "alPath"), Language = Opt(p, "language") };
                if (p.TryGetProperty("lines", out var l) && l.ValueKind == JsonValueKind.Number) opt.LineCount = l.GetInt32();
                if (p.TryGetProperty("documents", out var dc) && dc.ValueKind == JsonValueKind.Number) opt.Documents = dc.GetInt32();
                return DataReply(ReportData.Generate(xml, Opt(p, "path"), opt));
            }
            case "data.import":
            {
                var xml = Str(p, "xml")!;
                ReportDataResult d;
                if (Opt(p, "file") is { } file) d = ReportData.ImportFile(file, xml);
                else if (Opt(p, "base64") is { } b64)
                {
                    using var ms = new MemoryStream(Convert.FromBase64String(b64));
                    d = ReportData.ImportXlsx(ms, xml);
                }
                else d = ReportData.ImportText(Str(p, "text")!, xml);
                if (d.DataSets.Values.Sum(x => x.Count) == 0) throw new EditException(d.Notes.FirstOrDefault() ?? "The file holds no rows.");
                return DataReply(d);
            }
            case "render":
            {
                var xml = Str(p, "xml")!;
                var json = Opt(p, "data");
                var data = json == null
                    ? ReportData.Generate(xml, Opt(p, "path"), new GenerateOptions { AlPath = Opt(p, "alPath") })
                    : _data.Get(Report.Hash(json) + Report.Hash(DataSetsOf(xml)), () => ReportData.ImportText(json, xml));
                var dpi = p.TryGetProperty("dpi", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt32() : 110;
                return RenderReply(Renderer.Render(xml, data, Schema(xml, Opt(p, "path"), Opt(p, "alPath")), Opt(p, "format") ?? "PDF", Opt(p, "culture"), dpi, mapItems: p.TryGetProperty("mapItems", out var mi) && mi.ValueKind == JsonValueKind.True));
            }
            case "al.link":
                return AlProject.FindForLayout(Str(p, "path")!);
            case "reports":
                return ListReports(Str(p, "folder")!, p.TryGetProperty("max", out var mx) && mx.ValueKind == JsonValueKind.Number ? mx.GetInt32() : 500);
            case "new":
                return new { xml = Starter.Create(Opt(p, "alPath"), Opt(p, "title")) };
            case "trace":
            {
                var bytes = Opt(p, "file") is { } f ? File.ReadAllBytes(f) : Convert.FromBase64String(Str(p, "base64")!);
                var page = p.TryGetProperty("page", out var pg) && pg.ValueKind == JsonValueKind.Number ? pg.GetInt32() : 1;
                var t = PdfTrace.Trace(bytes, page, Opt(p, "likeXml"));
                return new { xml = t.Xml, notes = t.Notes, texts = t.Texts, boxes = t.Boxes, rules = t.Rules, images = t.Images, pages = t.Pages };
            }
            default:
                throw new InvalidOperationException($"Unknown method '{method}'.");
        }
    }

    public ReportModel Model(string xml, string? path, string? alPath)
    {
        var r = GetReport(xml);
        return r.ToModel(Schema(xml, path, alPath));
    }

    public List<FieldSchema> Schema(string xml, string? path, string? alPath)
    {
        // Types depend on the dataset and on how fields are used; the latter barely moves while editing.
        var key = DataSetsOf(xml) + "\n" + path + "\n" + alPath;
        return _schemas.Get(Report.Hash(key), () => ReportData.InferSchema(xml, path, alPath));
    }

    private static string DataSetsOf(string xml)
    {
        var i = xml.IndexOf("<DataSets>", StringComparison.Ordinal);
        var j = i < 0 ? -1 : xml.IndexOf("</DataSets>", i, StringComparison.Ordinal);
        return j < 0 ? "" : xml[i..j];
    }

    private Report GetReport(string xml) => _reports.Get(Report.Hash(xml), () => new Report(xml));

    private object DataReply(ReportDataResult d)
    {
        var json = ReportData.ToJson(d);
        return new { json, source = d.Source, notes = d.Notes, rows = d.DataSets.ToDictionary(x => x.Key, x => x.Value.Count) };
    }

    private static object RenderReply(RenderResult r) => new
    {
        pages = r.Pages,
        ok = r.Ok,
        durationMs = r.DurationMs,
        format = r.Format,
        files = r.Files.Select(Convert.ToBase64String).ToList(),
        errors = r.Errors,
        warnings = r.Warnings,
    };

    private static readonly string[] SkippedFolders = [".git", ".alpackages", ".altemplates", "node_modules", ".vs", ".snapshots", ".altestrunner", "bin", "obj"];

    public static object ListReports(string folder, int max)
    {
        var files = new List<object>();
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((folder, 0));
        while (queue.Count > 0 && files.Count < max)
        {
            var (dir, depth) = queue.Dequeue();
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    if (!f.EndsWith(".rdlc", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase)) continue;
                    var info = new FileInfo(f);
                    files.Add(new { name = info.Name, path = f, folder = Path.GetRelativePath(folder, dir), bytes = info.Length, modified = new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds() });
                }
                if (depth >= 8) continue;
                foreach (var d in Directory.EnumerateDirectories(dir))
                    if (!SkippedFolders.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)) queue.Enqueue((d, depth + 1));
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { }
        }
        return new { folder, files };
    }

    private static int _warm;

    /// <summary>Renders a tiny report so the first real preview does not pay for JIT.</summary>
    public static void Warmup()
    {
        if (Interlocked.Exchange(ref _warm, 1) == 1) return;
        var xml = Starter.Create(null, "Warm up");
        Renderer.Render(xml, new ReportDataResult(), [], "PDF", "fr-FR");
    }

    private static string? Opt(JsonElement p, string name) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string? Str(JsonElement p, string name) => Opt(p, name) ?? throw new InvalidOperationException($"Missing argument '{name}'.");

    private sealed class Lru<TKey, TValue>(int capacity) where TKey : notnull
    {
        private readonly LinkedList<(TKey Key, Lazy<TValue> Value)> _list = new();

        public TValue Get(TKey key, Func<TValue> make)
        {
            Lazy<TValue> lazy;
            lock (_list)
            {
                var n = _list.First;
                while (n != null && !n.Value.Key.Equals(key)) n = n.Next;
                if (n != null) _list.Remove(n);
                lazy = n?.Value.Value ?? new Lazy<TValue>(make);
                _list.AddFirst((key, lazy));
                if (_list.Count > capacity) _list.RemoveLast();
            }
            try { return lazy.Value; }
            catch
            {
                lock (_list)
                {
                    for (var n = _list.First; n != null; n = n.Next)
                        if (n.Value.Key.Equals(key)) { _list.Remove(n); break; }
                }
                throw;
            }
        }
    }
}
