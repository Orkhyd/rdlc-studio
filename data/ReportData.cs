using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace RdlcStudio.Data;

public static class ReportData
{
    /// <summary>Optional: deduces field types from the syntax of the expressions of a layout.</summary>
    public static Func<string, TypeHintSet>? TypeHintSource { get; set; }

    // ------------------------------------------------------------------ schema
    /// <summary>Field types: rd:TypeName > AL > RDL inference (Filter DataType, Image, comparisons, Sum, Format pair, name convention).</summary>
    public static List<FieldSchema> InferSchema(string rdlXml, string? rdlPath = null, string? alPath = null)
    {
        var res = new List<FieldSchema>();
        try
        {
            var info = RdlReader.Parse(rdlXml);
            var al = ResolveAl(rdlPath, alPath, out _);
            foreach (var b in ModelBuilder.BuildAll(info, al))
                foreach (var f in b.Fields)
                    res.Add(new FieldSchema
                    {
                        DataSet = b.Ds.Name, Name = f.Rdl.Name, DataField = f.Rdl.DataField, TypeName = f.Type,
                        DataItem = f.DataItem, Source = f.Source
                    });
        }
        catch { }
        return res;
    }

    static AlReportModel? ResolveAl(string? rdlPath, string? alPath, out string? how)
    {
        how = null;
        try
        {
            string? p = alPath;
            if (string.IsNullOrEmpty(p) || !File.Exists(p))
            {
                p = null;
                if (!string.IsNullOrEmpty(rdlPath)) p = AlProject.FindForLayout(rdlPath)?.AlPath;
            }
            if (p == null) return null;
            var m = AlProject.Parse(p);
            if (m == null || (m.Columns.Count == 0 && m.DataItems.Count == 0 && m.Labels.Count == 0)) return null;
            how = p;
            return m;
        }
        catch { return null; }
    }

    // ------------------------------------------------------------------ generate
    public static ReportDataResult Generate(string rdlXml, string? rdlPath, GenerateOptions options)
    {
        options ??= new GenerateOptions();
        var res = new ReportDataResult { Source = "generated" };
        try
        {
            var info = RdlReader.Parse(rdlXml);
            if (info.DataSets.Count == 0) { res.Notes.Add("The layout has no dataset."); return res; }
            var al = ResolveAl(rdlPath, options.AlPath, out var alFile);
            if (al == null) res.Notes.Add("No AL source found: rows are inferred from the field names.");
            else
            {
                res.Notes.Add($"AL source: {Path.GetFileName(alFile)} ({al.ObjectType} {al.ObjectName}).");
                if (al.ObjectType == "reportextension") res.Notes.Add($"Extends '{al.Extends}': columns of the base report are inferred from their names.");
            }

            var sample = new StringBuilder();
            if (al != null) foreach (var l in al.Labels.Values) sample.Append(l).Append(' ');
            foreach (var t in info.LiteralTexts.Take(400)) sample.Append(t).Append(' ');
            var lang = options.Language?.Trim().ToLowerInvariant();
            if (lang != "fr" && lang != "en") lang = Names.GuessLanguage(sample.ToString());

            var nameHint = (rdlPath != null ? Path.GetFileNameWithoutExtension(rdlPath) : "") + " " + (al?.ObjectName ?? "");
            var fieldHint = string.Join(' ', info.DataSets.SelectMany(d => d.Fields).Select(f => f.Name).Take(250));
            var docs = Math.Clamp(options.Documents, 1, 50);
            var doc = Doc.Create(lang, Math.Max(1, options.LineCount), nameHint, fieldHint);
            var built = ModelBuilder.BuildAll(info, al).ToList();
            foreach (var b in built)
            {
                // Each document is generated on its own (its customer, number, lines and balances), one after the other.
                var rows = new List<DataRowDict>();
                for (var k = 0; k < docs; k++)
                {
                    var d = k == 0 ? doc : Doc.Create(lang, Math.Max(1, options.LineCount), nameHint, fieldHint, k);
                    var gen = new DataSetGen(b, info, new Synth(d, al, info, b), d, options);
                    rows.AddRange(gen.Run());
                    if (k == 0) foreach (var n in gen.Notes.Distinct().Take(10)) res.Notes.Add($"{b.Ds.Name}: {n}");
                }
                res.DataSets[b.Ds.Name] = rows;
                if (b.FlatMode) res.Notes.Add($"{b.Ds.Name}: no data item hierarchy detected, {res.DataSets[b.Ds.Name].Count} flat row(s).");
                else res.Notes.Add($"{b.Ds.Name}: {res.DataSets[b.Ds.Name].Count} row(s) from {string.Join(", ", b.Groups.Where(g => g.Fields.Count > 0).Select(g => g.Name))}{(docs > 1 ? $", {docs} documents" : "")}.");
                if (al != null)
                {
                    var missing = b.Fields.Count(f => f.Al == null && !f.IsCaption && !f.IsMask);
                    if (missing > 0) res.Notes.Add($"{b.Ds.Name}: {missing} field(s) are not declared in this AL object.");
                }
            }
            var syn0 = new Synth(doc, al, info, ModelBuilder.Build(info, al, info.DataSets[0]));
            foreach (var p in info.Parameters)
                if (p.Name.Length > 0) res.Parameters[p.Name] = syn0.ParamText(p);
        }
        catch (Exception ex)
        {
            res.Notes.Add("Sample data is incomplete: " + ex.GetType().Name + " " + ex.Message);
        }
        return res;
    }

    // ------------------------------------------------------------------ import
    public static ReportDataResult ImportFile(string path, string rdlXml)
    {
        try
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".xlsx" || ext == ".xlsm")
            {
                using var fs = File.OpenRead(path);
                return ImportXlsx(fs, rdlXml);
            }
            return ImportText(File.ReadAllText(path), rdlXml);
        }
        catch (Exception ex)
        {
            var r = new ReportDataResult { Source = Path.GetExtension(path).TrimStart('.').ToLowerInvariant() };
            r.Notes.Add("Unreadable file: " + ex.Message);
            return r;
        }
    }

    public static ReportDataResult ImportText(string text, string rdlXml)
    {
        try
        {
            var t = (text ?? "").TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
            if (t.StartsWith('<')) return Importers.ImportXml(t, rdlXml);
            if (t.StartsWith('{') || t.StartsWith('[')) return Importers.ImportJson(t, rdlXml);
            var r = new ReportDataResult { Source = "json" };
            r.Notes.Add("Unknown format: expected JSON or XML.");
            return r;
        }
        catch (Exception ex)
        {
            var r = new ReportDataResult { Source = "json" };
            r.Notes.Add("Import is incomplete: " + ex.GetType().Name + " " + ex.Message);
            return r;
        }
    }

    public static ReportDataResult ImportXlsx(Stream s, string rdlXml)
    {
        try { return Importers.ImportXlsx(s, rdlXml); }
        catch (Exception ex)
        {
            var r = new ReportDataResult { Source = "xlsx" };
            r.Notes.Add("XLSX import is incomplete: " + ex.GetType().Name + " " + ex.Message);
            return r;
        }
    }

    // ------------------------------------------------------------------ json
    /// <summary>{ "DataSet_Result":[...], "$parameters":{...}, "$types":{...} } — byte[] as base64, DateTime ISO, decimals exact.</summary>
    public static string ToJson(ReportDataResult data)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            var types = new Dictionary<string, Dictionary<string, string>>();
            foreach (var (ds, rows) in data.DataSets)
            {
                w.WriteStartArray(ds);
                var tmap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var row in rows)
                {
                    w.WriteStartObject();
                    foreach (var (k, v) in row)
                    {
                        w.WritePropertyName(k);
                        WriteValue(w, v);
                        if (v != null && !tmap.ContainsKey(k) && TypeOfValue(v) is { } tn) tmap[k] = tn;
                    }
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                types[ds] = tmap;
            }
            if (!string.IsNullOrEmpty(data.Culture)) w.WriteString("$culture", data.Culture);
            w.WriteStartObject("$parameters");
            foreach (var (k, v) in data.Parameters) w.WriteString(k, v);
            w.WriteEndObject();
            w.WriteStartObject("$types");
            foreach (var (ds, map) in types)
            {
                w.WriteStartObject(ds);
                foreach (var (k, v) in map) w.WriteString(k, v);
                w.WriteEndObject();
            }
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    static string? TypeOfValue(object v) => v switch
    {
        decimal => "System.Decimal", int => "System.Int32", long => "System.Int64", bool => "System.Boolean",
        DateTime => "System.DateTime", byte[] => "System.Byte[]", string => "System.String", _ => null
    };

    static void WriteValue(Utf8JsonWriter w, object? v)
    {
        switch (v)
        {
            case null: w.WriteNullValue(); break;
            case string s: w.WriteStringValue(s); break;
            case bool b: w.WriteBooleanValue(b); break;
            case int i: w.WriteNumberValue(i); break;
            case long l: w.WriteNumberValue(l); break;
            case decimal d: w.WriteNumberValue(d); break;
            case double d: w.WriteNumberValue(d); break;
            case float f: w.WriteNumberValue(f); break;
            case DateTime dt: w.WriteStringValue(dt.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)); break;
            case byte[] bytes: w.WriteStringValue(Convert.ToBase64String(bytes)); break;
            default: w.WriteStringValue(Convert.ToString(v, CultureInfo.InvariantCulture)); break;
        }
    }
}
