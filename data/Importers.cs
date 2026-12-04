using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;

namespace RdlcStudio.Data;

/// <summary>Schema view used by importers: field name/datafield -> type, plus ordered dataset list.</summary>
internal sealed class ImportSchema
{
    public List<RdlDataSet> DataSets = new();
    public Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase);      // by name and datafield, per dataset "ds|field"
    public Dictionary<string, string> Canon = new(StringComparer.OrdinalIgnoreCase);      // key(name) -> DataField
    public Dictionary<string, string> Exact = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Ambiguous = new(StringComparer.OrdinalIgnoreCase);
    public string FirstDataSet => DataSets.FirstOrDefault()?.Name ?? "DataSet_Result";

    public static ImportSchema From(string rdlXml)
    {
        var info = RdlReader.Parse(rdlXml);
        var built = ModelBuilder.BuildAll(info, null);
        var s = new ImportSchema { DataSets = info.DataSets };
        foreach (var b in built)
            foreach (var f in b.Fields)
            {
                s.Types[b.Ds.Name + "|" + f.Rdl.DataField] = f.Type;
                s.Types[b.Ds.Name + "|" + f.Rdl.Name] = f.Type;
                s.Exact[b.Ds.Name + "|" + f.Rdl.DataField] = f.Rdl.DataField;
                s.Exact.TryAdd(b.Ds.Name + "|" + f.Rdl.Name, f.Rdl.DataField);
                foreach (var nm in new[] { f.Rdl.DataField, f.Rdl.Name })
                {
                    var ck = b.Ds.Name + "|" + Names.Key(nm);
                    if (s.Canon.TryGetValue(ck, out var prev) && prev != f.Rdl.DataField) s.Ambiguous.Add(ck); else s.Canon[ck] = f.Rdl.DataField;
                }
            }
        return s;
    }

    public string? FieldFor(string ds, string column)
    {
        if (Exact.TryGetValue(ds + "|" + column, out var e)) return e;
        var k = ds + "|" + Names.Key(column);
        if (!Ambiguous.Contains(k) && Canon.TryGetValue(k, out var c)) return c;
        return null;
    }

    public string TypeOf(string ds, string dataField, string? fallback = null)
        => Types.TryGetValue(ds + "|" + dataField, out var t) ? t : fallback ?? "System.String";

    public IEnumerable<string> FieldsOf(string ds) => DataSets.FirstOrDefault(d => d.Name.Equals(ds, StringComparison.OrdinalIgnoreCase))?.Fields.Select(f => f.DataField) ?? Enumerable.Empty<string>();
}

internal static class Importers
{
    static readonly System.Text.RegularExpressions.Regex IsoDateRx = new(@"^\d{4}-\d{2}-\d{2}");

    // =========================================================== common shaping
    sealed class RawTable
    {
        public string DataSet = "";
        public List<string> Columns = new();
        public List<Dictionary<string, object?>> Rows = new();      // by original column name
        public Dictionary<string, string> DeclaredTypes = new(StringComparer.OrdinalIgnoreCase);  // $types / decimalformatter
        /// <summary>Exported by BC itself: real dates come typed, so a date written as text was text in the dataset.</summary>
        public bool FromBc;
    }

    static void Shape(RawTable t, ImportSchema schema, ReportDataResult res, bool lossless)
    {
        var ds = t.DataSet;
        var hints = new ParseHints();
        // learn number / date conventions on the columns that need them
        var colField = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var colType = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var unknown = new List<string>();
        foreach (var c in t.Columns)
        {
            var fld = schema.FieldFor(ds, c);
            colField[c] = fld;
            string type = t.DeclaredTypes.TryGetValue(c, out var dt) ? dt : fld != null ? schema.TypeOf(ds, fld) : "System.String";
            colType[c] = type;
            if (fld == null) unknown.Add(c);
        }
        int learned = 0;
        foreach (var row in t.Rows)
        {
            foreach (var c in t.Columns)
            {
                if (colType[c] == "System.String") continue;
                if (row.TryGetValue(c, out var v) && v is string s && learned < 4000) { ValueParse.Learn(hints, s); learned++; }
            }
            if (learned >= 4000) break;
        }
        var notes = new List<string>();
        // Real data beats a guessed type: a column BC fills with text (a caption where a number was expected) stays text.
        foreach (var c in t.Columns)
        {
            if (colType[c] == "System.String" || t.DeclaredTypes.ContainsKey(c)) continue;
            int filled = 0, refused = 0;
            string? example = null;
            foreach (var row in t.Rows.Take(2000))
            {
                if (!row.TryGetValue(c, out var v) || v is not string s || s.Trim().Length == 0) continue;
                filled++;
                if (ValueParse.Coerce(s, colType[c], hints, null, c) == null) { refused++; example ??= s; }
            }
            if (t.FromBc && colType[c] == "System.DateTime" && filled > 0 && !t.Rows.Take(2000).Any(r => r.TryGetValue(c, out var v) && v is string s && IsoDateRx.IsMatch(s)))
            {
                notes.Add($"{colField[c] ?? c}: BC sent it as text ('{t.Rows.Select(r => r.GetValueOrDefault(c) as string).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))}'), kept as printed.");
                colType[c] = "System.String";
                res.TextColumns.Add(colField[c] ?? c);
                continue;
            }
            if (filled > 0 && refused * 2 > filled)
            {
                notes.Add($"{colField[c] ?? c}: the data holds text ('{(example!.Length > 30 ? example[..30] + "…" : example)}'), kept as text.");
                colType[c] = "System.String";
                res.TextColumns.Add(colField[c] ?? c);
            }
        }
        var rows = new List<DataRowDict>(t.Rows.Count);
        var schemaFields = schema.FieldsOf(ds).ToList();
        foreach (var raw in t.Rows)
        {
            var d = new DataRowDict();
            foreach (var f in schemaFields) d[f] = null;
            foreach (var c in t.Columns)
            {
                raw.TryGetValue(c, out var v);
                var key = colField[c] ?? c;
                var type = colType[c];
                d[key] = ValueParse.Coerce(v, type, hints, notes.Count < 20 ? notes : null, key);
            }
            rows.Add(d);
        }
        if (!res.DataSets.ContainsKey(ds)) res.DataSets[ds] = rows; else res.DataSets[ds].AddRange(rows);
        if (schemaFields.Count > 0)
        {
            var present = new HashSet<string>(t.Columns.Select(c => colField[c] ?? c), StringComparer.OrdinalIgnoreCase);
            var missing = schemaFields.Where(f => !present.Contains(f)).ToList();
            if (missing.Count > 0) res.Notes.Add($"{ds}: {missing.Count} column(s) of the layout are missing from the file (left blank): {Cap(missing)}");
        }
        if (unknown.Count > 0) res.Notes.Add($"{ds}: {unknown.Count} column(s) are not used by the layout: {Cap(unknown)}");
        foreach (var n in notes.Distinct().Take(10)) res.Notes.Add($"{ds}: {n}");
        if (t.Rows.Count == 0) res.Notes.Add($"{ds}: the file has no rows.");
    }

    static string Cap(List<string> l) => string.Join(", ", l.Take(8)) + (l.Count > 8 ? $" … (+{l.Count - 8})" : "");

    static string MapDataSet(string? name, ImportSchema schema, ReportDataResult res)
    {
        if (name != null)
        {
            var m = schema.DataSets.FirstOrDefault(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (m != null) return m.Name;
        }
        return schema.FirstDataSet;
    }

    // =========================================================== JSON
    public static ReportDataResult ImportJson(string text, string rdlXml)
    {
        var res = new ReportDataResult { Source = "json" };
        var schema = ImportSchema.From(rdlXml);
        JsonDocument doc;
        try { doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (Exception ex) { res.Notes.Add("Invalid JSON: " + ex.Message); return res; }
        using (doc)
        {
            var root = doc.RootElement;
            var tables = new List<RawTable>();
            Dictionary<string, Dictionary<string, string>> declared = new(StringComparer.OrdinalIgnoreCase);
            if (root.ValueKind == JsonValueKind.Array)
                tables.Add(TableFromArray(schema.FirstDataSet, root));
            else if (root.ValueKind == JsonValueKind.Object)
            {
                var arrays = new List<JsonProperty>();
                foreach (var p in root.EnumerateObject())
                {
                    if (p.Name == "$culture" && p.Value.ValueKind == JsonValueKind.String) { res.Culture = p.Value.GetString(); continue; }
                    if (p.Name == "$parameters" && p.Value.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var kv in p.Value.EnumerateObject())
                            res.Parameters[kv.Name] = kv.Value.ValueKind == JsonValueKind.String ? kv.Value.GetString() ?? "" : kv.Value.ValueKind is JsonValueKind.Null ? "" : kv.Value.GetRawText();
                    }
                    else if (p.Name == "$types" && p.Value.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var dsp in p.Value.EnumerateObject())
                        {
                            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            foreach (var fp in dsp.Value.EnumerateObject()) d[fp.Name] = fp.Value.GetString() ?? "System.String";
                            declared[dsp.Name] = d;
                        }
                    }
                    else if (p.Name.StartsWith('$')) { }
                    else if (p.Value.ValueKind == JsonValueKind.Array) arrays.Add(p);
                    else if (p.Value.ValueKind == JsonValueKind.Object && p.Value.EnumerateObject().Any(q => q.Value.ValueKind == JsonValueKind.Array))
                        arrays.AddRange(p.Value.EnumerateObject().Where(q => q.Value.ValueKind == JsonValueKind.Array));
                }
                foreach (var a in arrays)
                {
                    var known = schema.DataSets.Any(d => d.Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase));
                    if (!known && arrays.Count == 1 && schema.DataSets.Count > 0) res.Notes.Add($"'{a.Name}' is used for dataset '{schema.FirstDataSet}'.");
                    else if (!known && schema.DataSets.Count > 0) { res.Notes.Add($"'{a.Name}' is ignored: no dataset has this name."); continue; }
                    tables.Add(TableFromArray(known ? schema.DataSets.First(d => d.Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase)).Name : (schema.DataSets.Count > 0 ? schema.FirstDataSet : a.Name), a.Value));
                }
                if (arrays.Count == 0) res.Notes.Add("The JSON holds no rows.");
            }
            else res.Notes.Add("Unexpected JSON: neither an array nor an object.");
            foreach (var t in tables)
            {
                if (declared.TryGetValue(t.DataSet, out var dt)) foreach (var kv in dt) t.DeclaredTypes[kv.Key] = kv.Value;
                Shape(t, schema, res, true);
            }
        }
        return res;
    }

    static RawTable TableFromArray(string ds, JsonElement arr)
    {
        var t = new RawTable { DataSet = ds };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in item.EnumerateObject())
            {
                if (seen.Add(p.Name)) t.Columns.Add(p.Name);
                row[p.Name] = p.Value.ValueKind switch
                {
                    JsonValueKind.String => p.Value.GetString(),
                    JsonValueKind.Number => NumberValue(p.Value),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Null or JsonValueKind.Undefined => null,
                    _ => p.Value.GetRawText()
                };
            }
            t.Rows.Add(row);
        }
        return t;
    }

    static object NumberValue(JsonElement e)
    {
        if (e.TryGetInt64(out var l)) return e.GetRawText().Contains('.') ? (object)decimal.Parse(e.GetRawText(), CultureInfo.InvariantCulture) : l;
        if (decimal.TryParse(e.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
        return e.GetDouble();
    }

    // =========================================================== XML
    public static ReportDataResult ImportXml(string text, string rdlXml)
    {
        var res = new ReportDataResult { Source = "xml" };
        var schema = ImportSchema.From(rdlXml);
        XDocument doc;
        try { doc = XDocument.Parse(text.TrimStart('﻿', ' ', '\r', '\n', '\t')); }
        catch (Exception ex) { res.Notes.Add("Invalid XML: " + ex.Message); return res; }
        var root = doc.Root;
        if (root == null) { res.Notes.Add("The XML is empty."); return res; }

        var bcRoot = root.Name.LocalName.Equals("ReportDataSet", StringComparison.OrdinalIgnoreCase)
                     || root.Elements().Any(e => e.Name.LocalName.Equals("DataItems", StringComparison.OrdinalIgnoreCase));
        if (bcRoot)
        {
            var t = new RawTable { DataSet = schema.FirstDataSet, FromBc = true };
            // Captions come in the report's language, numbers and dates in the user's region: =User!Language is the region.
            res.Culture = (string?)root.Attribute("formatRegion") ?? (string?)root.Attribute("language");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var items in root.Elements().Where(e => e.Name.LocalName.Equals("DataItems", StringComparison.OrdinalIgnoreCase)))
                foreach (var di in items.Elements().Where(e => e.Name.LocalName.Equals("DataItem", StringComparison.OrdinalIgnoreCase)))
                    Flatten(di, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase), t, seen);
            // BC ReportParameters in the same export
            foreach (var pe in root.Descendants().Where(e => e.Name.LocalName is "Parameter" or "ReportParameter" or "Label"))
            {
                var n = (string?)pe.Attribute("name") ?? (string?)pe.Attribute("Name");
                if (n != null) res.Parameters[n] = pe.Value;
            }
            Shape(t, schema, res, false);
            return res;
        }
        // flat: <DataSet_Result><Result>..</Result></DataSet_Result> / <NewDataSet><Table>..</Table></NewDataSet>
        {
            var dsName = MapDataSet(root.Name.LocalName, schema, res);
            var t = new RawTable { DataSet = dsName };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var rowEls = root.Elements().Where(e => e.HasElements || e.Attributes().Any()).ToList();
            // a single wrapper element holding the rows (<Root><DataSet_Result><Result>..)
            if (rowEls.Count == 1 && rowEls[0].Elements().Count() > 0 && rowEls[0].Elements().All(e => e.HasElements))
            {
                dsName = MapDataSet(rowEls[0].Name.LocalName, schema, res); t.DataSet = dsName;
                rowEls = rowEls[0].Elements().ToList();
            }
            foreach (var re in rowEls)
            {
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var a in re.Attributes()) { if (a.IsNamespaceDeclaration) continue; AddCol(t, seen, row, ValueParse.DecodeXmlName(a.Name.LocalName), a.Value); }
                foreach (var c in re.Elements()) AddCol(t, seen, row, ValueParse.DecodeXmlName(c.Name.LocalName), c.HasElements ? c.ToString(SaveOptions.DisableFormatting) : c.Value);
                t.Rows.Add(row);
            }
            Shape(t, schema, res, false);
        }
        return res;
    }

    static void AddCol(RawTable t, HashSet<string> seen, Dictionary<string, object?> row, string name, string value)
    {
        if (seen.Add(name)) t.Columns.Add(name);
        row[name] = value;
    }

    static void Flatten(XElement di, Dictionary<string, object?> inherited, RawTable t, HashSet<string> seen)
    {
        var cur = new Dictionary<string, object?>(inherited, StringComparer.OrdinalIgnoreCase);
        var cols = di.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("Columns", StringComparison.OrdinalIgnoreCase));
        if (cols != null)
            foreach (var c in cols.Elements())
            {
                var name = (string?)c.Attribute("name") ?? ValueParse.DecodeXmlName(c.Name.LocalName);
                if (seen.Add(name)) t.Columns.Add(name);
                cur[name] = c.Value;
                if (c.Attribute("decimalformatter") is { } fmt)
                {
                    if (!t.DeclaredTypes.ContainsKey(name)) t.DeclaredTypes[name] = "System.Decimal";
                    // BC turns the formatter into the <Column>Format field the layout reads; the XML only carries the attribute.
                    var mask = name + "Format";
                    if (seen.Add(mask)) t.Columns.Add(mask);
                    cur[mask] = fmt.Value;
                    t.DeclaredTypes.TryAdd(mask, "System.String");
                }
            }
        var kids = new List<XElement>();
        foreach (var nested in di.Elements().Where(e => e.Name.LocalName.Equals("DataItems", StringComparison.OrdinalIgnoreCase)))
            kids.AddRange(nested.Elements().Where(e => e.Name.LocalName.Equals("DataItem", StringComparison.OrdinalIgnoreCase)));
        if (kids.Count == 0) { t.Rows.Add(cur); return; }
        foreach (var k in kids) Flatten(k, cur, t, seen);
    }

    // =========================================================== XLSX
    static readonly XNamespace Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    static readonly XNamespace RNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public static ReportDataResult ImportXlsx(Stream s, string rdlXml)
    {
        var res = new ReportDataResult { Source = "xlsx" };
        var schema = ImportSchema.From(rdlXml);
        Stream src = s;
        if (!s.CanSeek) { var ms = new MemoryStream(); s.CopyTo(ms); ms.Position = 0; src = ms; }
        ZipArchive zip;
        try { zip = new ZipArchive(src, ZipArchiveMode.Read, leaveOpen: true); }
        catch (Exception ex) { res.Notes.Add("Unreadable XLSX: " + ex.Message); return res; }
        using (zip)
        {
            XDocument? Load(string path)
            {
                var e = zip.GetEntry(path) ?? zip.Entries.FirstOrDefault(x => x.FullName.Equals(path, StringComparison.OrdinalIgnoreCase));
                if (e == null) return null;
                using var st = e.Open();
                return XDocument.Load(st);
            }
            var wb = Load("xl/workbook.xml");
            if (wb == null) { res.Notes.Add("Invalid XLSX: xl/workbook.xml is missing."); return res; }
            var rels = Load("xl/_rels/workbook.xml.rels");
            var relMap = rels?.Root?.Elements().ToDictionary(e => (string)e.Attribute("Id")!, e => (string)e.Attribute("Target")!) ?? new();
            var shared = new List<string>();
            var ss = Load("xl/sharedStrings.xml");
            if (ss?.Root != null)
                foreach (var si in ss.Root.Elements(Ns + "si")) shared.Add(string.Concat(si.Descendants(Ns + "t").Select(t => t.Value)));
            var dateXf = ReadDateStyles(Load("xl/styles.xml"));

            var sheets = wb.Root!.Descendants(Ns + "sheet").Select(e => (Name: (string)e.Attribute("name")!, Rid: (string?)e.Attribute(RNs + "id"))).ToList();
            var tables = new List<RawTable>();
            foreach (var (name, rid) in sheets)
            {
                string? target = rid != null && relMap.TryGetValue(rid, out var tg) ? tg : null;
                if (target == null) continue;
                var path = target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target.Replace("../", "");
                var sh = Load(path);
                if (sh == null) continue;
                tables.Add(ReadSheet(name, sh, shared, dateXf));
            }
            if (tables.Count == 0) { res.Notes.Add("The XLSX has no readable sheet."); return res; }
            // dataset mapping: sheet named like a dataset, else the first sheet whose header matches the RDL fields
            var fieldKeys = schema.DataSets.SelectMany(d => d.Fields).Select(f => Names.Key(f.DataField)).ToHashSet();
            RawTable? pick = null;
            foreach (var d in schema.DataSets)
            {
                var named = tables.FirstOrDefault(t => t.DataSet.Equals(d.Name, StringComparison.OrdinalIgnoreCase));
                if (named != null) { named.DataSet = d.Name; Shape(named, schema, res, false); pick ??= named; }
            }
            if (pick == null)
            {
                pick = tables.FirstOrDefault(t => t.Columns.Count(c => fieldKeys.Contains(Names.Key(c))) >= Math.Min(2, Math.Max(1, fieldKeys.Count)))
                       ?? tables[0];
                if (!pick.DataSet.Equals(schema.FirstDataSet, StringComparison.OrdinalIgnoreCase) && tables.Count > 1)
                    res.Notes.Add($"Sheet '{pick.DataSet}' is used as data.");
                pick.DataSet = schema.FirstDataSet;
                Shape(pick, schema, res, false);
            }
        }
        return res;
    }

    static HashSet<int> ReadDateStyles(XDocument? styles)
    {
        var res = new HashSet<int>();
        if (styles?.Root == null) return res;
        var custom = new Dictionary<int, string>();
        foreach (var nf in styles.Root.Descendants(Ns + "numFmt"))
            custom[(int)nf.Attribute("numFmtId")!] = (string)nf.Attribute("formatCode")!;
        var xfs = styles.Root.Element(Ns + "cellXfs")?.Elements(Ns + "xf").ToList();
        if (xfs == null) return res;
        for (int i = 0; i < xfs.Count; i++)
        {
            int id = (int?)xfs[i].Attribute("numFmtId") ?? 0;
            bool date = (id >= 14 && id <= 22) || (id >= 45 && id <= 47);
            if (!date && custom.TryGetValue(id, out var code))
            {
                var c = System.Text.RegularExpressions.Regex.Replace(code, @"\[[^\]]*\]|""[^""]*""|\\.", "");
                date = System.Text.RegularExpressions.Regex.IsMatch(c, @"[dmyhs]") && !System.Text.RegularExpressions.Regex.IsMatch(c, @"[#0]");
            }
            if (date) res.Add(i);
        }
        return res;
    }

    static int ColIndex(string cellRef)
    {
        int n = 0;
        foreach (var ch in cellRef) { if (!char.IsLetter(ch)) break; n = n * 26 + (char.ToUpperInvariant(ch) - 'A' + 1); }
        return n - 1;
    }

    static RawTable ReadSheet(string name, XDocument sh, List<string> shared, HashSet<int> dateXf)
    {
        var t = new RawTable { DataSet = name, FromBc = true };
        var rows = sh.Root!.Descendants(Ns + "row").ToList();
        if (rows.Count == 0) return t;
        List<string?>? header = null;
        foreach (var row in rows)
        {
            var cells = new Dictionary<int, object?>();
            int auto = 0;
            foreach (var c in row.Elements(Ns + "c"))
            {
                int idx = c.Attribute("r") != null ? ColIndex((string)c.Attribute("r")!) : auto;
                auto = idx + 1;
                var ty = (string?)c.Attribute("t");
                var v = c.Element(Ns + "v")?.Value;
                int style = (int?)c.Attribute("s") ?? 0;
                object? val = null;
                switch (ty)
                {
                    case "s": val = v != null && int.TryParse(v, out var si) && si < shared.Count ? shared[si] : null; break;
                    case "inlineStr": val = string.Concat(c.Descendants(Ns + "t").Select(x => x.Value)); break;
                    case "str": val = v; break;
                    case "b": val = v == "1" || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase); break;
                    case "e": val = null; break;
                    case "d": val = v != null && DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dd) ? dd : v; break;
                    default:
                        if (v == null) { val = null; break; }
                        if (dateXf.Contains(style) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var ser)) val = ValueParse.FromSerial(ser);
                        else if (decimal.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var dec)) val = dec;
                        else val = v;
                        break;
                }
                cells[idx] = val;
            }
            if (header == null)
            {
                if (cells.Count == 0) continue;
                int max = cells.Keys.Max();
                header = new List<string?>();
                for (int i = 0; i <= max; i++) header.Add(cells.TryGetValue(i, out var h) ? Convert.ToString(h, CultureInfo.InvariantCulture)?.Trim() : null);
                foreach (var h in header) if (!string.IsNullOrEmpty(h) && !t.Columns.Contains(h, StringComparer.OrdinalIgnoreCase)) t.Columns.Add(h);
                continue;
            }
            if (cells.Values.All(x => x == null || (x is string s && s.Length == 0))) continue;
            var r = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (i, v) in cells)
                if (i < header.Count && !string.IsNullOrEmpty(header[i])) r[header[i]!] = v;
            t.Rows.Add(r);
        }
        return t;
    }
}
