using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace RdlcStudio.Engine;

/// <summary>One edit. Only the members an operation needs are set; see Editor.Apply for the vocabulary.</summary>
public sealed class Op
{
    public string Type { get; set; } = "";
    public string? Id { get; set; }
    public List<string>? Ids { get; set; }
    public string? Parent { get; set; }
    public string? ItemType { get; set; }
    public string? Name { get; set; }
    public string? Text { get; set; }
    public int? Paragraph { get; set; }
    public int? Run { get; set; }
    public List<ParagraphEdit>? Paragraphs { get; set; }
    /// <summary>Geometry: numbers are px at 96 dpi, strings carry a unit ("2.5cm").</summary>
    [JsonConverter(typeof(LengthConverter))] public double? X { get; set; }
    [JsonConverter(typeof(LengthConverter))] public double? Y { get; set; }
    [JsonConverter(typeof(LengthConverter))] public double? W { get; set; }
    [JsonConverter(typeof(LengthConverter))] public double? H { get; set; }
    public List<Box>? Boxes { get; set; }
    /// <summary>Property name → raw value. Null removes the property.</summary>
    [JsonConverter(typeof(LooseStringMapConverter))] public Dictionary<string, string?>? Props { get; set; }
    [JsonConverter(typeof(LooseStringMapConverter))] public Dictionary<string, string?>? Style { get; set; }
    public string? Mode { get; set; }
    public int? Row { get; set; }
    public int? Col { get; set; }
    public int? Count { get; set; }
    public bool? Enabled { get; set; }
    public string? Axis { get; set; }
    public string? Path { get; set; }
    /// <summary>member, wrapGroup: a group by its name, which, unlike a path, stays the same when rows are added.</summary>
    public string? Group { get; set; }
    public string? DataSet { get; set; }
    [JsonConverter(typeof(LooseStringListConverter))] public List<string>? Fields { get; set; }
    [JsonConverter(typeof(LooseStringListConverter))] public List<string>? Expressions { get; set; }
    /// <summary>One expression, where a list is expected.</summary>
    public string? Expression { get; set; }
    /// <summary>group: add a header row (default true) / a footer row (default false).</summary>
    public bool? Header { get; set; }
    public bool? Footer { get; set; }
    public List<FilterModel>? Filters { get; set; }
    public List<SortModel>? Sort { get; set; }
    public List<string>? Fragments { get; set; }
    public string? Data { get; set; }
    public string? MimeType { get; set; }
    public string? Value { get; set; }
    /// <summary>Selects the items lying entirely inside a rectangle, instead of (or on top of) ids.</summary>
    public Region? Region { get; set; }
}

/// <summary>Part of one container: its items that lie entirely inside count. Missing edges are open.</summary>
public sealed class Region
{
    /// <summary>"body" (default), "header", "footer", a rectangle id or a cell id.</summary>
    public string? Parent { get; set; }
    [JsonConverter(typeof(LengthConverter))] public double? Top { get; set; }
    [JsonConverter(typeof(LengthConverter))] public double? Bottom { get; set; }
    [JsonConverter(typeof(LengthConverter))] public double? Left { get; set; }
    [JsonConverter(typeof(LengthConverter))] public double? Right { get; set; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class Box
{
    public string Id { get; set; } = "";
    [JsonConverter(typeof(LengthConverter))] public double? X { get; set; }
    [JsonConverter(typeof(LengthConverter))] public double? Y { get; set; }
    [JsonConverter(typeof(LengthConverter))] public double? W { get; set; }
    [JsonConverter(typeof(LengthConverter))] public double? H { get; set; }
    /// <summary>New container (band or rectangle id) when the item is dragged into another one.</summary>
    public string? Parent { get; set; }
}

public sealed class ParagraphEdit
{
    public List<RunEdit> Runs { get; set; } = new();
    /// <summary>Index of the existing paragraph whose formatting is kept.</summary>
    public int? From { get; set; }
}

public sealed class RunEdit
{
    public string Value { get; set; } = "";
    public int? From { get; set; }
}

public sealed partial class Editor
{
    [GeneratedRegex("(?<!\\r)\\n")]
    private static partial Regex BareLf();

    private static readonly HashSet<string> RunStyles = new() { "FontFamily", "FontSize", "FontWeight", "FontStyle", "TextDecoration", "Color", "Format", "Language", "Calendar", "NumeralLanguage", "NumeralVariant" };
    private static readonly HashSet<string> ParagraphStyles = new() { "TextAlign", "LineHeight" };
    private static readonly HashSet<string> ParagraphProps = new() { "LeftIndent", "RightIndent", "HangingIndent", "SpaceBefore", "SpaceAfter" };
    private static readonly HashSet<string> SizeStyles = new() { "FontSize", "PaddingLeft", "PaddingRight", "PaddingTop", "PaddingBottom", "LineHeight", "Width" };

    private readonly Report _r;

    private Editor(Report r) => _r = r;

    /// <summary>Applies edits in order and returns the new text plus the ids the UI should select.</summary>
    public static (string Xml, List<string> Ids) Apply(string xml, IEnumerable<Op> ops)
    {
        var r = ApplyDetailed(xml, ops);
        return (r.Xml, r.Ids);
    }

    /// <param name="Ids">What the last operation touched: the designer selects it.</param>
    /// <param name="Created">Every item the batch created and kept, in order.</param>
    /// <param name="Log">One line per operation: what it created and removed.</param>
    public sealed record Result(string Xml, List<string> Ids, List<string> Created, List<string> Log);

    /// <param name="listLimit">How many created or removed ids a log line names before "and N more".</param>
    public static Result ApplyDetailed(string xml, IEnumerable<Op> ops, int listLimit = 20)
    {
        var report = new Report(xml);
        var ed = new Editor(report);
        var ids = new List<string>();
        var created = new List<string>();
        var log = new List<string>();
        var n = 0;
        var batch = ops.ToList();
        foreach (var op in batch)
        {
            n++;
            var before = report.Items.Select(k => k.Key).ToHashSet(StringComparer.Ordinal);
            List<string> touched;
            try
            {
                touched = ed.Run(op);
            }
            catch (EditException e) when (batch.Count > 1)
            {
                throw new EditException($"Operation {n} ({op.Type}{Target(op)}): {e.Message} Nothing was saved.");
            }
            report.Index();
            if (touched.Count > 0) ids = touched;
            var after = report.Items.Select(k => k.Key).ToList();
            var afterSet = after.ToHashSet(StringComparer.Ordinal);
            var added = after.Where(x => !before.Contains(x)).ToList();
            var removed = before.Where(x => !afterSet.Contains(x)).ToList();
            created.RemoveAll(x => !afterSet.Contains(x));
            created.AddRange(added);
            var parts = new List<string>();
            if (added.Count > 0) parts.Add("created " + List(added));
            if (removed.Count > 0) parts.Add($"removed {(removed.Count > 6 ? removed.Count + " items: " : "")}{List(removed)}");
            parts.AddRange(ed._notes);
            ed._notes.Clear();
            log.Add($"{n}. {op.Type}{Target(op)}: {(parts.Count > 0 ? string.Join("; ", parts) : "done")}");
        }
        var text = report.Doc.ToXml();
        // Text built by an edit uses LF; keep a consistently CRLF file consistent.
        if (report.Doc.Eol == "\r\n" && !BareLf().IsMatch(xml)) text = BareLf().Replace(text, "\r\n");
        return new Result(text, ids, created, log);

        static string Target(Op op) => op.Id != null ? " " + op.Id : op.Ids is { Count: > 0 } l ? " " + (l.Count == 1 ? l[0] : $"{l.Count} items") : op.Parent != null ? " in " + op.Parent : "";
        string List(List<string> names) => names.Count <= listLimit ? string.Join(", ", names) : string.Join(", ", names.Take(listLimit)) + $" and {names.Count - listLimit} more";
    }

    /// <summary>The operation names, for error messages and documentation.</summary>
    public static readonly string[] Operations =
    [
        "set", "text", "run", "paragraphs", "add", "delete", "duplicate", "paste", "order", "rename", "geometry", "move",
        "band", "toggleBand", "page", "report",
        "tablix", "track", "insertColumn", "insertRow", "deleteColumn", "deleteRow", "moveColumn", "mergeCells", "splitCell", "cellItem",
        "group", "member", "wrapGroup",
        "addImage", "removeImage", "addField", "removeField", "parameter",
    ];

    /// <summary>What an operation wants the caller to know, beyond what it created and removed.</summary>
    private readonly List<string> _notes = new();

    private List<string> Ids(Op op)
    {
        var listed = op.Ids ?? (op.Id != null ? [op.Id] : []);
        if (op.Region is { } region) return listed.Concat(InRegion(region)).Distinct(StringComparer.Ordinal).ToList();
        return listed.Count > 0 ? listed : throw new EditException("Nothing is selected: give ids, or a region.");
    }

    /// <summary>An item by its id, or what a table cell shows by the cell's id ("Table@0,2").</summary>
    private Elem ItemOrCell(string id) =>
        _r.Find(id) ?? (id.Contains('@') && CellContents(id, create: false) is { } c && Report.CellItem(c) is { } item ? item : _r.Get(id));

    /// <summary>Items of one container lying entirely inside the region (half a pixel of slack for rounding).</summary>
    private List<string> InRegion(Region g)
    {
        var parent = g.Parent ?? "body";
        var holder = _r.Band(parent) ?? _r.Find(parent) ?? CellItemRectangle(parent)
            ?? throw new EditException(parent is "header" or "footer" ? $"The report has no page {parent}." : $"'{parent}' does not exist.");
        double top = g.Top ?? double.MinValue, bottom = g.Bottom ?? double.MaxValue, left = g.Left ?? double.MinValue, right = g.Right ?? double.MaxValue;
        if (top > bottom || left > right) throw new EditException("The region is empty: top must be above bottom, left before right.");
        var hits = new List<string>();
        var tables = new List<string>();
        foreach (var e in holder.El("ReportItems")?.Els().Where(x => Report.ItemTypes.Contains(x.Name)) ?? [])
        {
            double x = _r.Size(e, "Left").Px, y = _r.Size(e, "Top").Px, w = _r.Size(e, "Width").Px, h = _r.Size(e, "Height").Px;
            // A line may run up or left: its box is between both ends.
            double x0 = Math.Min(x, x + w), x1 = Math.Max(x, x + w), y0 = Math.Min(y, y + h), y1 = Math.Max(y, y + h);
            if (!(x0 >= left - 0.5 && x1 <= right + 0.5 && y0 >= top - 0.5 && y1 <= bottom + 0.5)) continue;
            // A region picks drawn items; a table in it is usually the one just built there.
            if (e.Name is "Tablix" or "Chart" or "Subreport" or "GaugePanel") tables.Add(_r.IdOf(e));
            else hits.Add(_r.IdOf(e));
        }
        if (tables.Count > 0) _notes.Add($"the region left out {string.Join(", ", tables)} (tables are named in ids)");
        if (hits.Count == 0)
        {
            string Edge(double? v) => v is { } px ? Units.Format(px, _r.Unit) : "open";
            throw new EditException($"No item of '{parent}' lies entirely inside the region (top {Edge(g.Top)}, bottom {Edge(g.Bottom)}, left {Edge(g.Left)}, right {Edge(g.Right)}){(tables.Count > 0 ? $" apart from the table(s) {string.Join(", ", tables)}, which regions leave out: name them in ids" : "")}. rdlc_inspect shows where the items are.");
        }
        return hits;
    }

    private List<string> Run(Op op)
    {
        _names = null;
        _nextSuffix.Clear();
        switch (op.Type)
        {
            case "set": foreach (var id in Ids(op)) SetProps(ItemOrCell(id), op); return [];
            case "geometry": return Geometry(op);
            case "move": return Move(op);
            case "text": SetText(ItemOrCell(op.Id!), op.Text ?? ""); return [];
            case "run": SetRun(ItemOrCell(op.Id!), op.Paragraph ?? 0, op.Run ?? 0, op.Text ?? ""); return [];
            case "paragraphs": SetParagraphs(ItemOrCell(op.Id!), op.Paragraphs ?? []); return [];
            case "add": return [Add(op)];
            case "delete": Delete(Ids(op)); return [];
            case "duplicate": return Duplicate(op);
            case "paste": return Paste(op);
            case "order": Order(op); return [];
            case "rename": return [Rename(op.Id!, op.Name ?? "")];
            case "band": SetBand(op); return [];
            case "toggleBand": ToggleBand(op); return [];
            case "page": SetPage(op); return [];
            case "report": SetReport(op); return [];
            case "track": SetTracks(op); return [];
            case "insertColumn": InsertColumn(op); return [];
            case "insertRow": InsertRow(op); return [];
            case "deleteColumn": DeleteColumn(op); return [];
            case "deleteRow": DeleteRow(op); return [];
            case "moveColumn": MoveColumn(op); return [];
            case "mergeCells": MergeCells(op); return [];
            case "splitCell": SplitCell(op); return [];
            case "cellItem": return [SetCellItem(op)];
            case "member": SetMember(op); return [];
            case "wrapGroup": WrapGroup(op); return [];
            case "group" or "addGroup" or "groupBy": return AddGroup(op);
            case "tablix": SetTablix(op); return [];
            case "addImage": AddEmbeddedImage(op); return [];
            case "removeImage": RemoveEmbeddedImage(op.Name!); return [];
            case "addField": AddField(op); return [];
            case "removeField": RemoveField(op); return [];
            case "parameter": SetParameter(op); return [];
            default:
                if (string.IsNullOrEmpty(op.Type))
                    throw new EditException("Each operation needs a \"type\" naming it, e.g. {\"type\": \"delete\", \"ids\": [\"Textbox3\"]}. Operations: " + string.Join(", ", Operations) + ".");
                var near = Operations.OrderBy(o => Distance(o.ToLowerInvariant(), op.Type.ToLowerInvariant())).First();
                throw new EditException($"Unknown operation '{op.Type}'{(Distance(near.ToLowerInvariant(), op.Type.ToLowerInvariant()) <= 3 ? $" (did you mean '{near}'?)" : "")}. Operations: {string.Join(", ", Operations)}.");
        }
    }

    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length];
    }

    // ---- generic properties -------------------------------------------------------------------------------

    private void SetProps(Elem e, Op op)
    {
        foreach (var (key, raw) in (op.Props ?? []).OrderBy(p => p.Key == "ResetPageNumber" ? 1 : 0))
        {
            var value = raw;
            switch (key)
            {
                case "Left" or "Top" or "Width" or "Height":
                    if (e.Parent?.Name == "CellContents") throw new EditException("Cells are sized by the rows and columns of their table.");
                    if (value == null) e.Set(key, null);
                    else SetSize(e, key, value);
                    break;
                case "Hidden" or "ToggleItem":
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        var v = e.El("Visibility");
                        v?.Set(key, null);
                        if (v != null && !v.Els().Any()) v.Remove();
                    }
                    else e.Ensure("Visibility").Set(key, value);
                    break;
                case "PageBreak" or "ResetPageNumber":
                    PageBreak(e, key, string.IsNullOrEmpty(value) ? null : value);
                    break;
                case "Hyperlink":
                    SetHyperlink(e, value);
                    break;
                case "ZIndex" or "CanGrow" or "CanShrink" or "KeepTogether" or "ToolTip" or "Source" or "Value" or "MIMEType" or "Sizing" or "RepeatWith" or "DocumentMapLabel" or "Bookmark":
                    if (key == "Value" && e.Name == "Image") e.Set(key, string.IsNullOrEmpty(value) ? "=Nothing" : value);
                    else e.Set(key, string.IsNullOrEmpty(value) ? null : value);
                    break;
                default:
                    throw new EditException($"Property '{key}' is not supported.");
            }
        }
        if (op.Style is { Count: > 0 }) SetStyle(e, op.Style, op.Paragraph, op.Run);
    }

    /// <summary>
    /// PageBreak of a group or an item: where it breaks, and whether page numbers restart there (each invoice of a
    /// print numbered "Page 1 / 2" on its own).
    /// </summary>
    private static void PageBreak(Elem owner, string key, string? value)
    {
        if (key == "PageBreak")
        {
            if (value == null) owner.El("PageBreak")?.Remove();
            else owner.Ensure("PageBreak").Set("BreakLocation", value);
            return;
        }
        var on = value != null && !value.Equals("false", StringComparison.OrdinalIgnoreCase);
        var pb = owner.El("PageBreak");
        if (pb == null)
        {
            if (!on) return;
            throw new EditException("ResetPageNumber needs a page break: give PageBreak (\"Between\", \"Start\" or \"End\") too.");
        }
        pb.Set("ResetPageNumber", on ? "true" : null);
    }

    private void SetSize(Elem e, string key, string value)
    {
        var cur = e.El(key);
        var unit = Units.Parse(cur?.Value, _r.Unit).Unit;
        var norm = Units.Normalize(value, unit);
        if (cur != null && Math.Abs(Units.Parse(cur.Value, _r.Unit).Px - Units.Parse(norm, _r.Unit).Px) < 0.0001) return;
        e.Set(key, norm);
    }

    private static void SetHyperlink(Elem e, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            e.El("ActionInfo")?.Remove();
            return;
        }
        var actions = e.Ensure("ActionInfo").Ensure("Actions");
        actions.Ensure("Action").Set("Hyperlink", value);
    }

    /// <summary>Sets a pixel size in the unit already used by the element, only when it really changes.</summary>
    /// <summary>Clamps new values; an existing out of range one (negative position, zero size) is left alone until changed.</summary>
    private bool SetAtLeast(Elem e, string key, double px, double min) =>
        Math.Abs(_r.Size(e, key).Px - px) >= 0.02 && SetPx(e, key, Math.Max(min, px));

    private bool SetPx(Elem e, string key, double px)
    {
        // An absent size means 0: do not add noise for a zero.
        var cur = Units.Parse(e.Text(key), _r.Unit);
        if (Math.Abs(cur.Px - px) < 0.02) return false;
        e.Set(key, Units.Format(px, cur.Unit is "pt" or "pc" ? _r.Unit : cur.Unit));
        return true;
    }

    private void SetStyle(Elem e, Dictionary<string, string?> style, int? para, int? run)
    {
        var paragraphs = e.Name == "Textbox" ? e.El("Paragraphs")?.Els("Paragraph").ToList() ?? [] : [];
        foreach (var (key, raw) in style)
        {
            var value = string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
            if (value != null && SizeStyles.Contains(key.Split('.')[^1]) && !value.StartsWith('=')) value = Units.Normalize(value, "pt");
            if (paragraphs.Count > 0 && RunStyles.Contains(key))
            {
                var pi = 0;
                foreach (var p in paragraphs)
                {
                    var ri = 0;
                    foreach (var r in p.El("TextRuns")?.Els("TextRun") ?? [])
                    {
                        if ((para == null || para == pi) && (run == null || run == ri)) PutStyle(r, key, value);
                        ri++;
                    }
                    pi++;
                }
                // A leftover box level value would otherwise win back once the run value is cleared.
                if (para == null && e.El("Style")?.El(key) != null) PutStyle(e, key, null);
            }
            else if (paragraphs.Count > 0 && ParagraphStyles.Contains(key))
            {
                for (var i = 0; i < paragraphs.Count; i++)
                    if (para == null || para == i) PutStyle(paragraphs[i], key, value);
                if (para == null && e.El("Style")?.El(key) != null) PutStyle(e, key, null);
            }
            else if (paragraphs.Count > 0 && ParagraphProps.Contains(key))
            {
                for (var i = 0; i < paragraphs.Count; i++)
                    if (para == null || para == i) paragraphs[i].Set(key, value);
            }
            else PutStyle(e, key, value);
        }
    }

    private static void PutStyle(Elem e, string key, string? value)
    {
        var dot = key.IndexOf('.');
        if (dot > 0)
        {
            var group = key[..dot];
            var prop = key[(dot + 1)..];
            if (value == null)
            {
                var g = e.El("Style")?.El(group);
                g?.Set(prop, null);
                if (g != null && !g.Els().Any()) g.Remove();
            }
            else e.Ensure("Style").Ensure(group).Set(prop, value);
            return;
        }
        if (value == null) e.El("Style")?.Set(key, null);
        else e.Ensure("Style").Set(key, value);
    }

    // ---- geometry -----------------------------------------------------------------------------------------

    private List<string> Geometry(Op op)
    {
        var selected = new List<string>();
        foreach (var b in op.Boxes ?? [])
        {
            var e = _r.Get(b.Id);
            if (e.Parent?.Name == "CellContents") throw new EditException("Cells are sized by the rows and columns of their table.");
            var parent = e.Parent;
            // Without a position, an item moved into another container stays where it was on the page.
            if (b.Parent != null) e = b.X == null && b.Y == null ? MoveKeepingPlace(e, b.Parent) : Reparent(e, b.Parent);
            var grows = e.Parent != parent;
            if (b.X is { } x) SetAtLeast(e, "Left", x, 0);
            if (b.Y is { } y) grows |= SetAtLeast(e, "Top", y, 0);
            var min = e.Name == "Line" ? 0 : 1;
            if (e.Name == "Tablix")
            {
                var before = Extent(e);
                if (b.W is { } tw) ScaleTracks(e, "TablixColumns", "TablixColumn", "Width", tw - HeaderSize(e, "TablixRowHierarchy"));
                if (b.H is { } th) ScaleTracks(e, "TablixRows", "TablixRow", "Height", th - HeaderSize(e, "TablixColumnHierarchy"));
                grows |= SyncTablixSize(e, before);
            }
            else
            {
                if (b.W is { } w) SetAtLeast(e, "Width", w, min);
                if (b.H is { } h) grows |= SetAtLeast(e, "Height", h, min);
            }
            if (grows) GrowContainer(e);
            selected.Add(b.Id);
        }
        return selected;
    }

    /// <summary>
    /// Without parent: shifts the items by x, y. With parent: moves them into that container as one block, keeping
    /// their arrangement; the block stays where it is on the page when that is inside the container, else its corner
    /// goes to the container's corner, or to x, y when given.
    /// </summary>
    private List<string> Move(Op op)
    {
        if (op.Parent == null && op.X == null && op.Y == null)
            throw new EditException("Give where to: parent (the items keep their place on the page), and/or x, y.");
        var ids = Ids(op);
        // A region drawn around the block often holds the rectangle the block goes into: that one stays.
        if (op.Parent != null && op.Region != null && (_r.Band(op.Parent) ?? _r.Find(op.Parent) ?? CellItemRectangle(op.Parent)) is { } dest)
        {
            var listed = op.Ids ?? (op.Id != null ? [op.Id] : []);
            var skip = ids.Where(id => !listed.Contains(id) && _r.Get(id) is var e && (e == dest || dest.Ancestors().Contains(e))).ToList();
            if (skip.Count > 0)
            {
                ids = ids.Except(skip).ToList();
                if (ids.Count == 0) throw new EditException($"The region holds nothing but {string.Join(", ", skip)}, where the items should go.");
                _notes.Add($"the region left out {string.Join(", ", skip)}, where the items go");
            }
        }
        var items = TopMost(ids.Select(_r.Get).ToList());
        if (items.FirstOrDefault(i => i.Parent?.Name == "CellContents") is { } cell)
            throw new EditException($"'{_r.IdOf(cell)}' is what a table cell shows: replace it with cellItem, or move what is inside it.");
        var moved = new List<Elem>();
        if (op.Parent == null)
        {
            foreach (var e in items)
            {
                if (op.X is { } dx) SetPx(e, "Left", Math.Max(0, _r.Size(e, "Left").Px + dx));
                if (op.Y is { } dy) SetPx(e, "Top", Math.Max(0, _r.Size(e, "Top").Px + dy));
                GrowContainer(e);
                moved.Add(e);
            }
        }
        else
        {
            var at = items.Select(PagePos).ToList();
            double minX = at.Min(p => p.X), minY = at.Min(p => p.Y);
            var blockW = items.Select((e, i) => at[i].X + Math.Abs(_r.Size(e, "Width").Px)).Max() - minX;
            // Where the region's top edge is on the page, before anything moves.
            double? regionTop = null;
            if (op.Region is { Top: { } gt } g)
                regionTop = Origin(_r.Band(g.Parent ?? "body") ?? _r.Find(g.Parent ?? "body") ?? CellItemRectangle(g.Parent ?? "body")!).Y + gt;
            foreach (var e in items) moved.Add(Reparent(e, op.Parent));
            var holder = moved[0].Parent!.Parent!;
            var (ox, oy) = Origin(holder);
            var (rw, rh) = Room(holder);
            // Where the block's top-left corner lands, inside the container. Across, it keeps its place on the page,
            // pulled inside where it sticks out. Down, it keeps its place when that is inside the container; else its
            // distance from the region's top edge (the margin drawn around it), else it goes to the top.
            var keepX = Math.Clamp(minX - ox, 0, Math.Max(0, rw - blockW));
            double keepY = minY >= oy - 0.5 && minY <= oy + rh ? Math.Max(0, minY - oy) : regionTop is { } rt ? Math.Max(0, minY - rt) : 0;
            double bx = op.X ?? keepX, by = op.Y ?? keepY;
            for (var i = 0; i < moved.Count; i++)
            {
                SetPx(moved[i], "Left", Math.Max(0, bx + at[i].X - minX));
                SetPx(moved[i], "Top", Math.Max(0, by + at[i].Y - minY));
                GrowContainer(moved[i]);
            }
            // Say where the block went, and whether it moved on the page: guessing that costs a render.
            double dx = ox + bx - minX, dy = oy + by - minY;
            string Len(double px) => Units.Format(Math.Abs(px), _r.Unit);
            var shift = Math.Abs(dx) < 0.5 && Math.Abs(dy) < 0.5 ? "it stays where it was on the page"
                : "on the page it moved " + string.Join(", ", new[] { Math.Abs(dx) >= 0.5 ? $"{Len(dx)} {(dx > 0 ? "right" : "left")}" : null, Math.Abs(dy) >= 0.5 ? $"{Len(dy)} {(dy > 0 ? "down" : "up")}" : null }.Where(s => s != null));
            var why = op.X == null && Math.Abs(dx) >= 0.5 ? $" (it lay {(minX < ox ? "left of" : "past the right edge of")} {op.Parent}, which spans x {Units.Format(ox, _r.Unit)} to {Units.Format(ox + rw, _r.Unit)} on the page)" : "";
            _notes.Add($"the block's top-left corner is at x {Units.Format(bx, _r.Unit)}, y {Units.Format(by, _r.Unit)} in {op.Parent}; {shift}{why}");
        }
        _r.Index();
        return moved.Select(_r.IdOf).ToList();
    }

    /// <summary>Width and height a container offers: a band, a rectangle, a table cell (merged columns included).</summary>
    private (double W, double H) Room(Elem holder)
    {
        if (holder.Name == "Rectangle" && holder.Parent?.Name == "CellContents") holder = holder.Parent;
        if (holder.Name == "CellContents" && holder.Parent is { Name: "TablixCell" } cell)
        {
            var tablix = holder.Ancestors().First(a => a.Name == "Tablix");
            var col = Cells(cell.Parent!.Parent!).IndexOf(cell);
            var w = tablix.El("TablixBody", "TablixColumns")?.Els("TablixColumn").Skip(col).Take(SpanOf(cell)).Sum(c => _r.Size(c, "Width").Px) ?? 0;
            return (w, _r.Size(cell.Parent!.Parent!, "Height").Px);
        }
        if (holder.Name == "Rectangle") return (_r.Size(holder, "Width").Px, _r.Size(holder, "Height").Px);
        return (_r.Size(_r.Section, "Width").Px, _r.Size(holder, "Height").Px);
    }

    private Elem MoveKeepingPlace(Elem e, string parentId)
    {
        var id = _r.IdOf(e);
        var (px, py) = PagePos(e);
        var moved = Reparent(e, parentId);
        var (ox, oy) = Origin(moved.Parent!.Parent!);
        if (px < ox - 0.5 || py < oy - 0.5) _notes.Add($"{id} started above or left of {parentId}: it now sits at its edge");
        SetPx(moved, "Left", Math.Max(0, px - ox));
        SetPx(moved, "Top", Math.Max(0, py - oy));
        return moved;
    }

    /// <summary>Where an item sits on the first page it prints on, in px from the top-left corner inside the margins.</summary>
    private (double X, double Y) PagePos(Elem item)
    {
        if (item.Parent?.Name == "CellContents") return Origin(item.Parent);
        var o = Origin(item.Parent!.Parent!);
        return (o.X + _r.Size(item, "Left").Px, o.Y + _r.Size(item, "Top").Px);
    }

    /// <summary>Top-left corner of what a container holds (a band, a rectangle, a table cell), on the page.</summary>
    private (double X, double Y) Origin(Elem holder)
    {
        switch (holder.Name)
        {
            case "Body":
                return (0, _r.Band("header") is { } header ? _r.Size(header, "Height").Px : 0);
            case "PageFooter":
            {
                var page = _r.Page;
                var room = page == null ? 0 : _r.Size(page, "PageHeight").Px - _r.Size(page, "TopMargin").Px - _r.Size(page, "BottomMargin").Px;
                return (0, room - _r.Size(holder, "Height").Px);
            }
            case "Rectangle":
                return holder.Parent?.Name == "CellContents" ? Origin(holder.Parent) : PagePos(holder);
            case "CellContents":
            {
                var tablix = holder.Ancestors().First(a => a.Name == "Tablix");
                var (tx, ty) = PagePos(tablix);
                // Group header and corner cells: the corner of the table is close enough.
                if (holder.Parent is not { Name: "TablixCell" } cell) return (tx, ty);
                var row = cell.Parent!.Parent!;
                var col = Cells(row).IndexOf(cell);
                var rows = Rows(tablix);
                var x = HeaderSize(tablix, "TablixRowHierarchy") + (tablix.El("TablixBody", "TablixColumns")?.Els("TablixColumn").Take(col).Sum(c => _r.Size(c, "Width").Px) ?? 0);
                var y = HeaderSize(tablix, "TablixColumnHierarchy") + rows.Take(rows.IndexOf(row)).Sum(r => _r.Size(r, "Height").Px);
                return (tx + x, ty + y);
            }
            default:
                return (0, 0); // the page header starts the page
        }
    }

    private double HeaderSize(Elem tablix, string hierarchy)
    {
        double Depth(Elem? h) => (h?.El("TablixMembers")?.Els("TablixMember") ?? [])
            .Select(m => (m.El("TablixHeader") is { } th ? _r.Size(th, "Size").Px : 0) + Depth(m)).DefaultIfEmpty(0).Max();
        return Depth(tablix.El(hierarchy));
    }

    private void ScaleTracks(Elem tablix, string group, string track, string size, double total)
    {
        var tracks = tablix.El("TablixBody", group)?.Els(track).ToList() ?? [];
        var cur = tracks.Sum(t => _r.Size(t, size).Px);
        if (tracks.Count == 0 || cur <= 0 || total < tracks.Count * 2 || Math.Abs(cur - total) < 0.05) return;
        foreach (var t in tracks) SetPx(t, size, _r.Size(t, size).Px * total / cur);
    }

    private (double W, double H) Extent(Elem tablix) => (
        HeaderSize(tablix, "TablixRowHierarchy") + (tablix.El("TablixBody", "TablixColumns")?.Els("TablixColumn").Sum(c => _r.Size(c, "Width").Px) ?? 0),
        HeaderSize(tablix, "TablixColumnHierarchy") + (tablix.El("TablixBody", "TablixRows")?.Els("TablixRow").Sum(c => _r.Size(c, "Height").Px) ?? 0));

    /// <summary>
    /// Width/Height of a tablix only cache the sum of its tracks. They are shifted by what the edit changed rather
    /// than recomputed, so an edit that changes nothing leaves even a stale value alone. True when the height moved.
    /// </summary>
    private bool SyncTablixSize(Elem tablix, (double W, double H) before)
    {
        var now = Extent(tablix);
        if (Math.Abs(now.W - before.W) > 0.02 && tablix.El("Width") != null) SetPx(tablix, "Width", Math.Max(0, _r.Size(tablix, "Width").Px + now.W - before.W));
        var taller = Math.Abs(now.H - before.H) > 0.02;
        if (taller && tablix.El("Height") != null) SetPx(tablix, "Height", Math.Max(0, _r.Size(tablix, "Height").Px + now.H - before.H));
        return taller;
    }

    /// <summary>A band or rectangle that became too short for its content is extended, like Report Builder does.</summary>
    private void GrowContainer(Elem item)
    {
        var container = item.Parent?.Parent;
        if (container == null || container.Name == "CellContents") return;
        var bottom = _r.Size(item, "Top").Px + _r.Size(item, "Height").Px;
        if (container.Name is "Body" or "PageHeader" or "PageFooter")
        {
            if (bottom > _r.Size(container, "Height").Px + 0.05) SetPx(container, "Height", bottom);
        }
        else if (container.Name == "Rectangle" && container.Parent?.Name != "CellContents")
        {
            if (bottom > _r.Size(container, "Height").Px + 0.05)
            {
                SetPx(container, "Height", bottom);
                GrowContainer(container);
            }
        }
        else if (container.Name == "Rectangle" && container.Parent?.Parent is { Name: "TablixCell" } cell)
        {
            // A rectangle in a cell is as tall as its row: the row grows.
            var row = cell.Parent!.Parent!;
            var tablix = row.Ancestors().First(a => a.Name == "Tablix");
            if (bottom > _r.Size(row, "Height").Px + 0.05)
            {
                var before = Extent(tablix);
                SetPx(row, "Height", bottom);
                if (SyncTablixSize(tablix, before)) GrowContainer(tablix);
            }
        }
    }

    private Elem ContainerItems(string parentId)
    {
        var c = _r.Band(parentId) ?? _r.Find(parentId) ?? CellItemRectangle(parentId) ?? EmptyCellAsRectangle(parentId)
            ?? throw new EditException(parentId is "header" or "footer" ? $"The report has no page {parentId}." : $"'{parentId}' no longer exists.");
        if (c.Name is not ("Body" or "PageHeader" or "PageFooter" or "Rectangle")) throw new EditException($"'{parentId}' cannot hold other items.");
        return c.Ensure("ReportItems");
    }

    private Elem? CellItemRectangle(string cellId)
    {
        var contents = CellContents(cellId, create: false);
        return Report.CellItem(contents) is { Name: "Rectangle" } r ? r : null;
    }

    /// <summary>A cell showing an empty text box becomes a rectangle when items are moved into it.</summary>
    private Elem? EmptyCellAsRectangle(string cellId)
    {
        if (CellContents(cellId, create: false) is not { } contents || Report.CellItem(contents) is not { } item) return null;
        var empty = item.Name == "Textbox" && item.Descendants("Value").All(v => string.IsNullOrWhiteSpace(v.Value));
        if (!empty) throw new EditException($"The cell {cellId} shows a {item.Name}{(item.Name == "Textbox" ? " with text" : "")}: turn it into a rectangle first (cellItem Rectangle keeps it inside).");
        var rect = new Elem("Rectangle", ("Name", UniqueName("Rectangle1")), new Elem("KeepTogether", "true"), new Elem("Style", new Elem("Border", new Elem("Style", "None"))));
        item.ReplaceWith(rect);
        _r.Index();
        _notes.Add($"the empty cell {cellId} became rectangle {_r.IdOf(rect)}");
        return rect;
    }

    private Elem Reparent(Elem e, string parentId)
    {
        var target = ContainerItems(parentId);
        if (target == e.Parent) return e;
        if (target.Ancestors().Contains(e)) throw new EditException("An item cannot be moved into itself.");
        var band = target.Ancestors().FirstOrDefault(a => a.Name is "PageHeader" or "PageFooter");
        if (band != null && (e.Name is "Tablix" or "Subreport" or "Chart" or "GaugePanel" || e.Descendants("Tablix").Any()))
            throw new EditException("Tables are not allowed in the page header or footer.");
        var oldItems = e.Parent!;
        var bare = e.CloneBare();
        e.Remove();
        DropEmptyItems(oldItems);
        target.Append(bare);
        _r.Index();
        return bare;
    }

    // <ReportItems /> without children is not valid RDL.
    private static void DropEmptyItems(Elem? items)
    {
        if (items is { Name: "ReportItems" } && !items.Els().Any()) items.Remove();
    }

    // ---- text ---------------------------------------------------------------------------------------------

    private static bool IsExpr(string v) => v.AsSpan().TrimStart().StartsWith("=");

    private void SetText(Elem e, string text)
    {
        if (e.Name != "Textbox") throw new EditException("Only text boxes hold text.");
        text = text.Replace("\r\n", "\n");
        var paragraphs = e.El("Paragraphs");
        if (paragraphs == null)
        {
            e.Append(new Elem("Paragraphs", NewParagraph(text)));
            return;
        }
        var lines = text.StartsWith('=') ? [text] : text.Split('\n');
        var existing = paragraphs.Els("Paragraph").ToList();
        for (var i = 0; i < lines.Length; i++)
        {
            Elem p;
            if (i < existing.Count) p = existing[i];
            else
            {
                p = existing.Count > 0 ? existing[^1].CloneBare() : NewParagraph("");
                paragraphs.Append(p);
            }
            var runs = p.Ensure("TextRuns");
            var first = runs.Els("TextRun").FirstOrDefault();
            if (first == null)
            {
                first = new Elem("TextRun", new Elem("Value"), new Elem("Style"));
                runs.Append(first);
            }
            SetRunValue(first, lines[i]);
            foreach (var extra in runs.Els("TextRun").Skip(1).ToList()) extra.Remove();
        }
        foreach (var extra in existing.Skip(lines.Length)) extra.Remove();
    }

    private static Elem NewParagraph(string text) =>
        new("Paragraph", new Elem("TextRuns", new Elem("TextRun", new Elem("Value", text), new Elem("Style"))), new Elem("Style"));

    private static void SetRunValue(Elem run, string value)
    {
        var v = run.El("Value");
        if (v != null) v.SetValue(value);
        else run.InsertAt(0, new Elem("Value", value));
        // Labels (<<Field>> placeholders) describe the old expression.
        if (run.El("Label") is { } label) label.Remove();
    }

    private void SetRun(Elem e, int para, int run, string text)
    {
        var r = e.El("Paragraphs")?.Els("Paragraph").ElementAtOrDefault(para)?.El("TextRuns")?.Els("TextRun").ElementAtOrDefault(run)
            ?? throw new EditException("This piece of text no longer exists.");
        SetRunValue(r, text.Replace("\r\n", "\n"));
    }

    private void SetParagraphs(Elem e, List<ParagraphEdit> edits)
    {
        if (e.Name != "Textbox") throw new EditException("Only text boxes hold text.");
        var paragraphs = e.Ensure("Paragraphs");
        var old = paragraphs.Els("Paragraph").ToList();
        // Same shape: patch values in place so formatting and whitespace stay untouched.
        var sameShape = old.Count == edits.Count && edits.Select((p, i) => (p, i)).All(x =>
            (x.p.From ?? x.i) == x.i && (old[x.i].El("TextRuns")?.Els("TextRun").Count() ?? 0) == x.p.Runs.Count && x.p.Runs.Select((r, j) => (r.From ?? j) == j).All(b => b));
        if (sameShape)
        {
            for (var i = 0; i < edits.Count; i++)
            {
                var runs = old[i].El("TextRuns")!.Els("TextRun").ToList();
                for (var j = 0; j < runs.Count; j++)
                    if ((runs[j].Text("Value") ?? "") != edits[i].Runs[j].Value) SetRunValue(runs[j], edits[i].Runs[j].Value);
            }
            return;
        }
        var fresh = new List<Elem>();
        foreach (var pe in edits)
        {
            var src = old.ElementAtOrDefault(pe.From ?? Math.Min(fresh.Count, old.Count - 1));
            var srcRuns = src?.El("TextRuns")?.Els("TextRun").ToList() ?? [];
            var p = src?.CloneBare() ?? NewParagraph("");
            p.El("TextRuns")?.Remove();
            var runs = new Elem("TextRuns");
            foreach (var re in pe.Runs)
            {
                var r = srcRuns.ElementAtOrDefault(re.From ?? 0)?.CloneBare() ?? new Elem("TextRun", new Elem("Value"), new Elem("Style"));
                SetRunValue(r, re.Value);
                runs.AddRaw(r);
            }
            if (pe.Runs.Count == 0) runs.AddRaw(new Elem("TextRun", new Elem("Value"), new Elem("Style")));
            p.InsertAt(0, runs);
            fresh.Add(p);
        }
        foreach (var o in old) o.Remove();
        foreach (var p in fresh) paragraphs.Append(p);
    }

    // ---- create / delete / copy ---------------------------------------------------------------------------

    private string UniqueName(string wanted)
    {
        var clean = Regex.Replace(wanted, @"[^\w]", "");
        if (clean.Length == 0 || !(char.IsLetter(clean[0]) || clean[0] == '_')) clean = "Item" + clean;
        // The name is taken as soon as it is handed out, so one operation can create several items.
        if (Names().Add(clean)) return clean;
        var stem = Regex.Replace(clean, @"\d+$", "");
        if (stem.Length == 0) stem = clean;
        var i = _nextSuffix.GetValueOrDefault(stem, 1);
        while (!Names().Add(stem + i)) i++;
        _nextSuffix[stem] = i + 1;
        return stem + i;
    }

    private HashSet<string>? _names;
    private readonly Dictionary<string, int> _nextSuffix = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every name used in the report when the current operation started.</summary>
    private HashSet<string> Names() =>
        _names ??= _r.Root.Descendants().Select(e => e.Attr("Name")).Where(n => n != null).ToHashSet(StringComparer.OrdinalIgnoreCase)!;

    private string Add(Op op)
    {
        var type = op.ItemType ?? "Textbox";
        var parent = op.Parent ?? "body";
        if (CellContents(parent, create: false) is { } cc && Report.CellItem(cc)?.Name != "Rectangle")
            return SetCellItem(new Op { Id = parent, ItemType = type, Text = op.Text, Name = op.Name, Props = op.Props, Style = op.Style });
        var items = ContainerItems(parent);
        var band = items.Ancestors().FirstOrDefault(a => a.Name is "PageHeader" or "PageFooter");
        if (band != null && type == "Tablix") throw new EditException("Tables are not allowed in the page header or footer.");
        // A new table takes its settings at once: dataset, filters, "no rows" message.
        Op? table = null;
        if (type == "Tablix")
        {
            var own = (op.Props ?? []).Where(p => TablixProps.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);
            if (own.Remove("DataSetName", out var dsn) && !string.IsNullOrEmpty(dsn)) op.DataSet ??= dsn;
            if (op.Props != null) op.Props = op.Props.Where(p => !TablixProps.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);
            if (op.Props is { Count: 0 }) op.Props = null;
            if (own.Count > 0 || op.Filters != null || op.Sort != null) table = new Op { Type = "tablix", Props = own, Filters = op.Filters, Sort = op.Sort };
        }
        var e = NewItem(type, op);
        var defaults = type switch
        {
            "Line" => (W: 200.0, H: 0.0),
            "Rectangle" => (200, 100),
            "Image" => (120, 80),
            _ => (150, 22.7),
        };
        e.Set("Top", Units.Format(Math.Max(0, op.Y ?? 0), _r.Unit));
        e.Set("Left", Units.Format(Math.Max(0, op.X ?? 0), _r.Unit));
        if (type != "Tablix")
        {
            e.Set("Height", Units.Format(op.H ?? defaults.H, _r.Unit));
            e.Set("Width", Units.Format(op.W ?? defaults.W, _r.Unit));
        }
        MoveToEnd(e, "Style");
        items.Append(e);
        _r.Index();
        if (type == "Tablix")
        {
            var (w, h) = Extent(e);
            e.Set("Height", Units.Format(h, _r.Unit));
            e.Set("Width", Units.Format(w, _r.Unit));
            MoveToEnd(e, "Style");
        }
        if (type == "Image" && op.Props != null) op.Props = op.Props.Where(p => p.Key is not ("Source" or "Value")).ToDictionary(p => p.Key, p => p.Value);
        if (op.Props != null || op.Style != null) SetProps(e, op);
        GrowContainer(e);
        if (table != null)
        {
            table.Id = _r.IdOf(e);
            SetTablix(table);
        }
        return _r.IdOf(e);
    }

    private static void MoveToEnd(Elem e, string child)
    {
        var c = e.El(child);
        if (c == null) return;
        e.Children.Remove(c);
        e.Children.Add(c);
    }

    private Elem NewItem(string type, Op op)
    {
        var name = UniqueName(op.Name ?? type + "1");
        switch (type)
        {
            case "Textbox": return NewTextbox(name, op.Text ?? "", op.Style);
            case "Rectangle":
                return new Elem("Rectangle", ("Name", name), new Elem("KeepTogether", "true"),
                    new Elem("Style", new Elem("Border", new Elem("Style", "Solid"), new Elem("Width", "0.5pt"))));
            case "Line":
                return new Elem("Line", ("Name", name), new Elem("Style", new Elem("Border", new Elem("Style", "Solid"), new Elem("Width", "1pt"))));
            case "Image":
            {
                // <Value> is mandatory: an image without a picture yet is bound to nothing.
                var value = op.Props?.GetValueOrDefault("Value");
                var source = string.IsNullOrEmpty(value) ? "Database" : op.Props?.GetValueOrDefault("Source") ?? "Embedded";
                return new Elem("Image", ("Name", name), new Elem("Source", source),
                    new Elem("Value", string.IsNullOrEmpty(value) ? "=Nothing" : value), new Elem("MIMEType", op.MimeType ?? "image/png"), new Elem("Sizing", "FitProportional"),
                    new Elem("Style", new Elem("Border", new Elem("Style", "None"))));
            }
            case "Tablix": return NewTablix(name, op);
            default: throw new EditException($"Cannot create a {type}.");
        }
    }

    private Elem NewTextbox(string name, string text, Dictionary<string, string?>? style = null)
    {
        var font = DominantFont();
        var runStyle = new Elem("Style", new Elem("FontFamily", font.Family), new Elem("FontSize", font.Size));
        var paragraphs = new Elem("Paragraphs", text.Split('\n').Select((l, i) => i == 0 || !text.StartsWith('=')
            ? new Elem("Paragraph", new Elem("TextRuns", new Elem("TextRun", new Elem("Value", text.StartsWith('=') ? text : l), runStyle.CloneBare())), new Elem("Style"))
            : null).Where(x => x != null).Cast<Elem>().ToList());
        return new Elem("Textbox", ("Name", name),
            new Elem("CanGrow", "true"), new Elem("KeepTogether", "true"), paragraphs,
            new Elem("rd:DefaultName", name),
            new Elem("Style", new Elem("Border", new Elem("Style", "None")),
                new Elem("PaddingLeft", "2pt"), new Elem("PaddingRight", "2pt"), new Elem("PaddingTop", "2pt"), new Elem("PaddingBottom", "2pt")));
    }

    private (string Family, string Size)? _font;

    /// <summary>New text matches the font the report already uses most.</summary>
    private (string Family, string Size) DominantFont()
    {
        if (_font is { } f) return f;
        string Top(string name, string dflt) => _r.Root.Descendants(name).Where(e => e.Parent?.Parent?.Name == "TextRun").Select(e => e.Value).Where(v => v.Length > 0 && !v.StartsWith('='))
            .GroupBy(v => v).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? dflt;
        _font = (Top("FontFamily", "Segoe UI"), Top("FontSize", "9pt"));
        return _font.Value;
    }

    private Elem NewTablix(string name, Op op)
    {
        var ds = op.DataSet ?? _r.Root.El("DataSets")?.Els("DataSet").FirstOrDefault()?.Attr("Name");
        var fields = op.Fields is { Count: > 0 } ? op.Fields : ["", "", ""];
        string N(string w) => UniqueName(w);
        var colWidth = Units.Format(Math.Max(40, (op.W ?? Math.Min(140 * fields.Count, 640)) / fields.Count), _r.Unit);
        var rowHeight = Units.Format(op.H is { } th ? Math.Max(8, th / 2) : 22.7, _r.Unit);
        // No cell borders: BC layouts draw rules where the design has them (style BottomBorder…), rarely a grid.
        Elem Cell(string nm, string text, bool bold)
        {
            var tb = NewTextbox(nm, text);
            if (bold) SetStyle(tb, new() { ["FontWeight"] = "Bold" }, null, null);
            return new Elem("TablixCell", new Elem("CellContents", tb));
        }
        return new Elem("Tablix", ("Name", name),
            new Elem("TablixBody",
                new Elem("TablixColumns", fields.Select(_ => new Elem("TablixColumn", new Elem("Width", colWidth))).ToList()),
                new Elem("TablixRows",
                    new Elem("TablixRow", new Elem("Height", rowHeight), new Elem("TablixCells", fields.Select((f, i) => Cell(N("Header_" + (f.Length > 0 ? f : "Col" + (i + 1))), f.Length > 0 ? HeaderText(f, ds) : "", true)).ToList())),
                    new Elem("TablixRow", new Elem("Height", rowHeight), new Elem("TablixCells", fields.Select((f, i) => Cell(N(f.Length > 0 ? f : "Cell" + (i + 1)), f.Length > 0 ? $"=Fields!{f}.Value" : "", false)).ToList())))),
            new Elem("TablixColumnHierarchy", new Elem("TablixMembers", fields.Select(_ => new Elem("TablixMember")).ToList())),
            new Elem("TablixRowHierarchy", new Elem("TablixMembers",
                new Elem("TablixMember", new Elem("KeepWithGroup", "After"), new Elem("RepeatOnNewPage", "true")),
                new Elem("TablixMember", new Elem("Group", ("Name", N(name + "_Details")))))),
            ds == null ? null : new Elem("DataSetName", ds),
            new Elem("Style", new Elem("Border", new Elem("Style", "None"))));
    }

    /// <summary>
    /// Column title: the dataset's caption for that column when it has one (BC sends "Posting_DateCaption" next to
    /// "Detailed_Cust__Ledg__Entry__Posting_Date_"), else words made from the name.
    /// </summary>
    private string HeaderText(string field, string? dataSet)
    {
        static string Key(string n) => Regex.Replace(n, "[^A-Za-z0-9]", "").ToLowerInvariant();
        var key = Key(field);
        var names = _r.Root.El("DataSets")?.Els("DataSet").FirstOrDefault(d => d.Attr("Name") == dataSet)?.El("Fields")?.Els("Field").Select(f => f.Attr("Name") ?? "") ?? [];
        var caption = names.Where(n => Regex.IsMatch(n, "(Caption|Lbl|Label)$"))
            .Select(n => (Name: n, Base: Key(Regex.Replace(n, "(Caption|Lbl|Label)$", ""))))
            .Where(x => x.Base.Length >= 4 && key.Contains(x.Base, StringComparison.Ordinal))
            .OrderByDescending(x => x.Base.Length).FirstOrDefault();
        return caption.Name != null ? $"=Fields!{caption.Name}.Value" : Humanize(field);
    }

    private static string Humanize(string field)
    {
        var s = Regex.Replace(field, "(Caption|Lbl|Label)$", "");
        // "Table__Field__": the field is the last part. "Field_Table": the first.
        if (s.Contains("__")) s = s.Split("__", StringSplitOptions.RemoveEmptyEntries).LastOrDefault(p => p.Trim('_').Length > 0) ?? s;
        else s = s.Split('_')[0] is { Length: > 1 } head ? head : s;
        return Regex.Replace(s, "([a-z])([A-Z])", "$1 $2").Replace('_', ' ').Trim();
    }

    private void Delete(List<string> ids)
    {
        foreach (var id in ids)
        {
            // Deleting a selection that includes a container and its content: the content is already gone.
            var e = _r.Find(id);
            if (e == null)
            {
                _notes.Add($"'{id}' does not exist");
                continue;
            }
            if (e.Ancestors().LastOrDefault() != _r.Root) continue;
            if (e.Parent!.Name == "CellContents")
            {
                // A cell must keep an item: reset it to an empty text box.
                if (e.Name == "Textbox") SetText(e, "");
                else e.ReplaceWith(NewTextbox(UniqueName("Textbox1"), ""));
                continue;
            }
            var items = e.Parent;
            e.Remove();
            DropEmptyItems(items);
        }
    }

    /// <summary>Gives every named item/group of a copied subtree a free name and rewires references inside it.</summary>
    private void MakeNamesUnique(List<Elem> roots)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var root in roots)
        {
            foreach (var e in new[] { root }.Concat(root.Descendants()))
            {
                if (!(Report.ItemTypes.Contains(e.Name) || e.Name == "Group") || e.Attr("Name") is not { } old) continue;
                var fresh = UniqueName(old);
                if (fresh == old) continue;
                e.SetAttr("Name", fresh);
                e.El("rd:DefaultName")?.SetValue(fresh);
                map[old] = fresh;
            }
        }
        if (map.Count == 0) return;
        foreach (var root in roots)
        {
            foreach (var e in new[] { root }.Concat(root.Descendants()))
            {
                if (e.Els().Any() || e.Children.Count == 0) continue;
                if (e.Name is "ToggleItem" or "RepeatWith" && map.TryGetValue(e.Value, out var t)) e.SetValue(t);
                else if (IsExpr(e.Value) && (e.Value.Contains("ReportItems!") || e.Value.Contains('"')))
                {
                    var v = Regex.Replace(e.Value, @"ReportItems!(\w+)", m => map.TryGetValue(m.Groups[1].Value, out var n) ? "ReportItems!" + n : m.Value);
                    // Scope names in aggregates: Sum(x, "Group1")
                    v = Regex.Replace(v, @"[(,]\s*""(\w+)""\s*\)", m => map.TryGetValue(m.Groups[1].Value, out var n) ? m.Value.Replace("\"" + m.Groups[1].Value + "\"", "\"" + n + "\"") : m.Value);
                    if (v != e.Value) e.SetValue(v);
                }
            }
        }
    }

    private List<string> Duplicate(Op op)
    {
        var fresh = new List<Elem>();
        var srcs = TopMost(Ids(op).Select(_r.Get).ToList());
        if (srcs.Any(s => s.Parent!.Name == "CellContents")) throw new EditException("Table cells cannot be duplicated. Insert a row or a column instead.");
        foreach (var src in srcs) fresh.Add(src.CloneBare());
        MakeNamesUnique(fresh);
        for (var i = 0; i < srcs.Count; i++)
        {
            var c = fresh[i];
            srcs[i].Parent!.Append(c);
            SetPx(c, "Left", _r.Size(c, "Left").Px + (op.X ?? 12));
            SetPx(c, "Top", _r.Size(c, "Top").Px + (op.Y ?? 12));
            GrowContainer(c);
        }
        _r.Index();
        return fresh.Select(_r.IdOf).ToList();
    }

    private static List<Elem> TopMost(List<Elem> els) => els.Where(e => !e.Ancestors().Any(els.Contains)).ToList();

    /// <summary>Raw XML of items, ready for the clipboard. The default namespaces are carried so fragments move between reports.</summary>
    public static List<string> Copy(string xml, IEnumerable<string> ids)
    {
        var r = new Report(xml);
        return TopMost(ids.Select(r.Get).ToList()).Select(e =>
        {
            var c = e.CloneBare();
            // A cell item has no position of its own.
            if (e.Parent?.Name == "CellContents")
            {
                var m = FindModel(r.ToModel(), r.IdOf(e));
                if (m != null && c.Name != "Tablix")
                {
                    c.Set("Height", m.Height.Raw);
                    c.Set("Width", m.Width.Raw);
                    MoveToEnd(c, "Style");
                }
            }
            return c.ToXml();
        }).ToList();
    }

    private static ItemModel? FindModel(ReportModel m, string id)
    {
        ItemModel? Search(IEnumerable<ItemModel> items)
        {
            foreach (var i in items)
            {
                if (i.Id == id) return i;
                var kids = (i.Children ?? []).Concat(i.Tablix?.Rows.SelectMany(r => r.Cells).Where(c => c.Item != null).Select(c => c.Item!) ?? [])
                    .Concat(i.Tablix?.HeaderCells.Where(c => c.Item != null).Select(c => c.Item!) ?? []);
                if (Search(kids) is { } f) return f;
            }
            return null;
        }
        return Search(m.Bands.SelectMany(b => b.Items));
    }

    private List<string> Paste(Op op)
    {
        var fresh = new List<Elem>();
        foreach (var f in op.Fragments ?? [])
        {
            // Wrapped so that prefixes used by Report Builder resolve.
            var doc = CstDocument.Parse("<x xmlns:rd=\"rd\" xmlns:am=\"am\" xmlns:cl=\"cl\" xmlns:df=\"df\">" + f + "</x>");
            foreach (var e in doc.Root.Els())
            {
                if (!Report.ItemTypes.Contains(e.Name)) throw new EditException("The clipboard does not hold report items.");
                fresh.Add(e.CloneBare());
            }
        }
        if (fresh.Count == 0) throw new EditException("The clipboard does not hold report items.");
        MakeNamesUnique(fresh);

        var parent = op.Parent ?? "body";
        var cell = CellContents(parent, create: false);
        if (cell != null && Report.CellItem(cell) is not { Name: "Rectangle" })
        {
            if (fresh.Count != 1) throw new EditException("Only one item fits in a cell. Add a rectangle to the cell first.");
            var only = fresh[0];
            foreach (var k in new[] { "Left", "Top", "Width", "Height" }) if (only.Name != "Tablix") only.Set(k, null);
            if (Report.CellItem(cell) is { } old) old.ReplaceWith(only);
            else cell.InsertAt(0, only);
            _r.Index();
            return [_r.IdOf(only)];
        }

        var items = ContainerItems(parent);
        if (items.Ancestors().Any(a => a.Name is "PageHeader" or "PageFooter") && fresh.Any(f => f.Name == "Tablix" || f.Descendants("Tablix").Any()))
            throw new EditException("Tables are not allowed in the page header or footer.");
        var minX = fresh.Min(f => _r.Size(f, "Left").Px);
        var minY = fresh.Min(f => _r.Size(f, "Top").Px);
        foreach (var f in fresh)
        {
            items.Append(f);
            if (op.X is { } x) SetPx(f, "Left", Math.Max(0, _r.Size(f, "Left").Px - minX + x));
            if (op.Y is { } y) SetPx(f, "Top", Math.Max(0, _r.Size(f, "Top").Px - minY + y));
            GrowContainer(f);
        }
        _r.Index();
        return fresh.Select(_r.IdOf).ToList();
    }

    private void Order(Op op)
    {
        foreach (var group in Ids(op).Select(_r.Get).GroupBy(e => e.Parent))
        {
            if (group.Key?.Name != "ReportItems") throw new EditException("Table cells have no drawing order.");
            int Z(Elem e) => int.TryParse(e.Text("ZIndex"), out var z) ? z : 0;
            var all = group.Key.Els().Select((e, i) => (e, i)).OrderBy(x => Z(x.e)).ThenBy(x => x.i).Select(x => x.e).ToList();
            var sel = all.Where(group.Contains).ToList();
            var rest = all.Where(e => !sel.Contains(e)).ToList();
            List<Elem> next;
            switch (op.Mode)
            {
                case "front": next = [.. rest, .. sel]; break;
                case "back": next = [.. sel, .. rest]; break;
                case "forward":
                {
                    next = [.. all];
                    for (var i = next.Count - 2; i >= 0; i--)
                        if (sel.Contains(next[i]) && !sel.Contains(next[i + 1])) (next[i], next[i + 1]) = (next[i + 1], next[i]);
                    break;
                }
                default:
                {
                    next = [.. all];
                    for (var i = 1; i < next.Count; i++)
                        if (sel.Contains(next[i]) && !sel.Contains(next[i - 1])) (next[i], next[i - 1]) = (next[i - 1], next[i]);
                    break;
                }
            }
            for (var i = 0; i < next.Count; i++)
                if (Z(next[i]) != i) next[i].Set("ZIndex", i == 0 ? null : i.ToString(CultureInfo.InvariantCulture));
        }
    }

    private string Rename(string id, string name)
    {
        var e = _r.Get(id);
        if (!Regex.IsMatch(name, @"^[\p{L}_][\p{L}\p{N}_]*$")) throw new EditException("Names start with a letter and contain letters, digits and underscores only.");
        var old = e.Attr("Name") ?? "";
        if (old == name) return id;
        if (_r.Root.Descendants().Any(x => x != e && Report.ItemTypes.Contains(x.Name) && string.Equals(x.Attr("Name"), name, StringComparison.OrdinalIgnoreCase)))
            throw new EditException($"There is already an item named '{name}'.");
        e.SetAttr("Name", name);
        if (e.El("rd:DefaultName")?.Value == old) e.El("rd:DefaultName")!.SetValue(name);
        foreach (var x in _r.Root.Descendants().Where(x => x.Children.Count > 0 && !x.Els().Any()).ToList())
        {
            if (x.Name is "ToggleItem" or "RepeatWith" && x.Value == old) x.SetValue(name);
            else if (x.Value.Contains("ReportItems!" + old, StringComparison.Ordinal) || (e.Name == "Tablix" && IsExpr(x.Value) && x.Value.Contains("\"" + old + "\"", StringComparison.Ordinal)))
            {
                var v = Regex.Replace(x.Value, @"ReportItems!" + Regex.Escape(old) + @"\b", "ReportItems!" + name);
                if (e.Name == "Tablix") v = Regex.Replace(v, "(,\\s*)\"" + Regex.Escape(old) + "\"(\\s*\\))", "$1\"" + name + "\"$2");
                if (v != x.Value) x.SetValue(v);
            }
        }
        _r.Index();
        return _r.IdOf(e);
    }

    // ---- bands, page, report ------------------------------------------------------------------------------

    private void SetBand(Op op)
    {
        var band = _r.Band(op.Id!) ?? throw new EditException($"The report has no page {op.Id}.");
        if (op.H is { } h)
        {
            var content = (band.El("ReportItems")?.Els() ?? []).Where(e => Report.ItemTypes.Contains(e.Name))
                .Select(e => _r.Size(e, "Top").Px + _r.Size(e, "Height").Px).DefaultIfEmpty(0).Max();
            // The renderer never makes a band shorter than its content.
            SetPx(band, "Height", Math.Max(h, Math.Round(content, 2)));
        }
        foreach (var (k, v) in op.Props ?? [])
        {
            if (k == "Height") SetSize(band, k, v ?? "0");
            else if (k is "PrintOnFirstPage" or "PrintOnLastPage") band.Set(k, v);
            else throw new EditException($"Property '{k}' is not supported.");
        }
        if (op.Style != null) SetStyle(band, op.Style, null, null);
    }

    private void ToggleBand(Op op)
    {
        var name = op.Id == "footer" ? "PageFooter" : "PageHeader";
        var page = _r.Page;
        var existing = page?.El(name);
        if (op.Enabled == false)
        {
            existing?.Remove();
            return;
        }
        if (existing != null) return;
        if (page == null)
        {
            page = new Elem("Page", new Elem("Style"));
            _r.Section.Append(page);
        }
        var band = new Elem(name, new Elem("Height", _r.Unit == "in" ? "0.6in" : "1.5cm"), new Elem("PrintOnFirstPage", "true"), new Elem("PrintOnLastPage", "true"),
            new Elem("Style", new Elem("Border", new Elem("Style", "None"))));
        if (name == "PageHeader" || page.El("PageHeader") == null) page.InsertAt(0, band);
        else page.InsertAfter(page.El("PageHeader")!, band);
    }

    private void SetPage(Op op)
    {
        var page = _r.Page;
        if (page == null)
        {
            page = new Elem("Page", new Elem("Style"));
            _r.Section.Append(page);
        }
        foreach (var (k, v) in op.Props ?? [])
        {
            switch (k)
            {
                case "PageWidth" or "PageHeight" or "LeftMargin" or "RightMargin" or "TopMargin" or "BottomMargin":
                    SetSize(page, k, v ?? "0");
                    // Interactive size mirrors the page in most layouts; keep it in step when it did.
                    break;
                case "BodyWidth":
                    SetSize(_r.Section.El("Width") != null || _r.Root.El("Width") == null ? _r.Section : _r.Root, "Width", v ?? "0");
                    break;
                case "Columns":
                    page.Set("Columns", v is null or "1" ? null : v);
                    break;
                default: throw new EditException($"Property '{k}' is not supported.");
            }
        }
        if (op.Style != null) SetStyle(page, op.Style, null, null);
    }

    private void SetReport(Op op)
    {
        foreach (var (k, v) in op.Props ?? [])
        {
            if (k is not ("Language" or "Code" or "Description" or "Author")) throw new EditException($"Property '{k}' is not supported.");
            _r.Root.Set(k, string.IsNullOrEmpty(v) ? null : v);
        }
    }

    // ---- images, fields, parameters -----------------------------------------------------------------------

    private void AddEmbeddedImage(Op op)
    {
        var images = _r.Root.Ensure("EmbeddedImages");
        var name = op.Name ?? "Image";
        images.Els("EmbeddedImage").FirstOrDefault(i => i.Attr("Name") == name)?.Remove();
        if (_r.Root.El("EmbeddedImages") == null) images = _r.Root.Ensure("EmbeddedImages");
        images.Append(new Elem("EmbeddedImage", ("Name", name), new Elem("MIMEType", op.MimeType ?? "image/png"), new Elem("ImageData", op.Data ?? "")));
    }

    private void RemoveEmbeddedImage(string name)
    {
        var images = _r.Root.El("EmbeddedImages");
        images?.Els("EmbeddedImage").FirstOrDefault(i => i.Attr("Name") == name)?.Remove();
        if (images != null && !images.Els().Any()) images.Remove();
    }

    private Elem DataSetElem(string? name)
    {
        var sets = _r.Root.El("DataSets")?.Els("DataSet").ToList() ?? [];
        return (name == null ? sets.FirstOrDefault() : sets.FirstOrDefault(d => d.Attr("Name") == name))
            ?? throw new EditException(name == null ? "The report has no dataset." : $"Dataset '{name}' does not exist.");
    }

    private void AddField(Op op)
    {
        var fields = DataSetElem(op.DataSet).Ensure("Fields");
        foreach (var name in op.Fields ?? [op.Name ?? ""])
        {
            if (!Regex.IsMatch(name, @"^[\p{L}_][\p{L}\p{N}_]*$")) throw new EditException($"'{name}' is not a valid field name.");
            if (fields.Els("Field").Any(f => string.Equals(f.Attr("Name"), name, StringComparison.OrdinalIgnoreCase))) continue;
            fields.Append(new Elem("Field", ("Name", name), new Elem("DataField", name), op.Value == null ? null : new Elem("rd:TypeName", op.Value)));
        }
    }

    private void RemoveField(Op op)
    {
        var fields = DataSetElem(op.DataSet).El("Fields");
        fields?.Els("Field").FirstOrDefault(f => f.Attr("Name") == op.Name)?.Remove();
    }

    private void SetParameter(Op op)
    {
        var all = _r.Root.El("ReportParameters");
        var p = all?.Els("ReportParameter").FirstOrDefault(x => x.Attr("Name") == op.Name);
        if (op.Enabled == false)
        {
            p?.Remove();
            if (all != null && !all.Els().Any()) all.Remove();
            return;
        }
        if (p == null)
        {
            p = new Elem("ReportParameter", ("Name", op.Name!), new Elem("DataType", "String"), new Elem("Prompt", op.Name!));
            _r.Root.Ensure("ReportParameters").Append(p);
        }
        if (op.Value != null) p.Ensure("DefaultValue").Ensure("Values").Set("Value", op.Value);
    }

    // ---- filters, sorts, groups ---------------------------------------------------------------------------

    private static void WriteFilters(Elem e, List<FilterModel> filters)
    {
        var old = e.El("Filters");
        if (filters.Count == 0)
        {
            old?.Remove();
            return;
        }
        var fresh = new Elem("Filters", filters.Select(f => new Elem("Filter",
            new Elem("FilterExpression", f.Expression), new Elem("Operator", f.Operator),
            new Elem("FilterValues", f.Values.Select(v =>
            {
                var fv = new Elem("FilterValue", v);
                if (!string.IsNullOrEmpty(f.DataType)) fv.SetAttr("DataType", f.DataType);
                return fv;
            }).ToList()))).ToList());
        if (old != null) old.ReplaceWith(fresh);
        else e.Append(fresh);
    }

    private static void WriteSort(Elem e, List<SortModel> sort)
    {
        var old = e.El("SortExpressions");
        if (sort.Count == 0)
        {
            old?.Remove();
            return;
        }
        var fresh = new Elem("SortExpressions", sort.Select(s => new Elem("SortExpression", new Elem("Value", s.Expression),
            s.Descending ? new Elem("Direction", "Descending") : null)).ToList());
        if (old != null) old.ReplaceWith(fresh);
        else e.Append(fresh);
    }

    public static Op[] ParseOps(JsonElement e) =>
        e.Deserialize<Op[]>(Json.Options) ?? [];
}
