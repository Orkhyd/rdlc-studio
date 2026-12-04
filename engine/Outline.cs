using System.Text;

namespace RdlcStudio.Engine;

/// <summary>Compact, line-numbered description of a report: what an AI agent (or a human in a terminal) needs to find its way.</summary>
public static class Outline
{
    public sealed class Options
    {
        /// <summary>List the dataset fields (they can be many).</summary>
        public bool Fields { get; init; } = true;
        /// <summary>Show font, colours, alignment and borders of each item.</summary>
        public bool Styles { get; init; } = true;
        /// <summary>Only this item and what it contains.</summary>
        public string? Item { get; init; }
    }

    public static string Describe(Report r, ReportModel m, bool fields = true) => Describe(r, m, new Options { Fields = fields });

    /// <summary>
    /// BC sends the rows of every data item in one dataset: a line row leaves the VAT columns empty, and so on. A table
    /// that shows one data item filters on a column of it. Said only when the dataset holds several such items.
    /// </summary>
    private static string? RowsOf(DataSetModel ds)
    {
        var items = ds.Fields.Where(f => f.DataItem != null && !System.Text.RegularExpressions.Regex.IsMatch(f.Name, "(Caption|Lbl|Label|Format)$"))
            .GroupBy(f => f.DataItem!).ToList();
        // The first data item is the document header: its columns are on every row.
        if (items.Count < 3) return null;
        var keys = new List<string>();
        foreach (var g in items.Skip(1))
        {
            var key = g.FirstOrDefault(f => f.Type is "Int32" or "Int64" && System.Text.RegularExpressions.Regex.IsMatch(f.Name, "(?i)(line|entry)_?no|no_"))
                ?? g.FirstOrDefault(f => f.Type == "String" && System.Text.RegularExpressions.Regex.IsMatch(f.Name, "(?i)identifier|code|description|no"))
                ?? g.First();
            // NotEqual "" lets the rows where the column is missing through: Len counts them as 0.
            keys.Add(key.Type == "String"
                ? $"{g.Key}: =Len(Fields!{key.Name}.Value) GreaterThan 0 (dataType Integer)"
                : key.Type is "Int32" or "Int64" or "Decimal" ? $"{g.Key}: =Fields!{key.Name}.Value GreaterThan 0" : $"{g.Key}: =IsNothing(Fields!{key.Name}.Value) Equal False");
        }
        return "  Rows of several data items share this dataset (a line row has empty VAT columns, and so on): a table that "
            + "shows one of them filters on one of its columns (rdlc_edit tablix filters), e.g. " + string.Join("; ", keys) + ". A text column: test its Len, not NotEqual \"\", which lets empty rows through.";
    }

    public static string Describe(Report r, ReportModel m, Options o)
    {
        var sb = new StringBuilder();
        if (o.Item != null)
        {
            var found = Find(m.Bands.SelectMany(b => b.Items), o.Item) ?? throw new EditException($"'{o.Item}' does not exist. Ids are listed by rdlc_inspect without 'item'.");
            Item(found, 0, false);
            return sb.ToString();
        }

        sb.AppendLine($"Page {m.Page.Width.Raw} x {m.Page.Height.Raw}, margins L{m.Page.Left.Raw} R{m.Page.Right.Raw} T{m.Page.Top.Raw} B{m.Page.Bottom.Raw}, body width {m.BodyWidth.Raw}, unit {m.Unit}, language {m.Language ?? "-"}");
        foreach (var ds in m.DataSets)
        {
            sb.AppendLine($"Dataset {ds.Name}: {ds.Fields.Count} fields{(o.Fields ? "" : " (listed with fields: true)")}");
            if (!o.Fields) continue;
            foreach (var g in ds.Fields.GroupBy(f => f.DataItem ?? ""))
                sb.AppendLine("  " + (g.Key.Length > 0 ? g.Key + ": " : "") + string.Join(", ", g.Select(f => f.Name + (f.Type == "String" ? "" : ":" + f.Type))));
            if (RowsOf(ds) is { } hint) sb.AppendLine(hint);
        }
        if (m.Parameters.Count > 0) sb.AppendLine("Parameters: " + string.Join(", ", m.Parameters.Select(p => p.Name)));
        if (m.Images.Count > 0) sb.AppendLine("Embedded images: " + string.Join(", ", m.Images.Select(p => p.Name)));
        if (!string.IsNullOrWhiteSpace(m.Code)) sb.AppendLine($"VB code: {m.Code.Split('\n').Length} lines");
        foreach (var b in m.Bands)
        {
            sb.AppendLine($"[{b.Id}] height {b.Height.Raw}");
            Items(b.Items, 1);
        }
        foreach (var i in m.Issues) sb.AppendLine($"{i.Severity}: {i.Message}");
        return sb.ToString();

        // Runs of look-alike rules or boxes (a traced dashed line, a grid) are summed up in one line.
        void Items(List<ItemModel> items, int depth)
        {
            for (var k = 0; k < items.Count; k++)
            {
                var i = items[k];
                var run = 1;
                if (i.Type is "Line" or "Rectangle" && (i.Children?.Count ?? 0) == 0)
                    while (k + run < items.Count && Similar(items[k + run], i)) run++;
                if (run >= 4)
                {
                    var last = items[k + run - 1];
                    sb.Append(' ', depth * 2).AppendLine($"{run} x {i.Type} {i.Id} .. {last.Id}  from ({i.Left.Raw}, {i.Top.Raw}) to ({last.Left.Raw}, {last.Top.Raw}){StyleOf(i)}");
                    k += run - 1;
                }
                else Item(i, depth, false);
            }
        }

        static bool Similar(ItemModel a, ItemModel b) =>
            a.Type == b.Type && (a.Children?.Count ?? 0) == 0 && a.Style.GetValueOrDefault("Border.Color") == b.Style.GetValueOrDefault("Border.Color")
            && a.Style.GetValueOrDefault("BackgroundColor") == b.Style.GetValueOrDefault("BackgroundColor")
            && (Math.Abs(a.Top.Px - b.Top.Px) < 1 || Math.Abs(a.Left.Px - b.Left.Px) < 1);

        // inline: the line is already started (a cell's "col 2: "); what the item holds is still indented under it.
        void Item(ItemModel i, int depth, bool inline)
        {
            var e = r.Find(i.Id);
            var line = e == null ? 0 : r.Doc.Position(e.Start).Line;
            if (!inline) sb.Append(' ', depth * 2);
            sb.Append($"{i.Type} {i.Id} @line {line}");
            if (!i.InCell) sb.Append($" ({i.Left.Raw}, {i.Top.Raw})");
            sb.Append($" {i.Width.Raw} x {i.Height.Raw}");
            if (i.Paragraphs != null)
            {
                var text = string.Join("\\n", i.Paragraphs.Select(p => string.Concat(p.Runs.Select(x => x.Value)))).Replace("\n", " ");
                if (text.Length > 0) sb.Append("  ").Append(text.Length > 110 ? text[..107] + "..." : text);
                else sb.Append("  (empty)");
                if (i.Paragraphs.Any(p => p.Runs.Count > 1)) sb.Append($"  [{i.Paragraphs.Sum(p => p.Runs.Count)} runs: edit with 'run']");
            }
            if (i.Type == "Image") sb.Append($"  {i.Source}: {i.Value}");
            if (i.DataSet != null) sb.Append($"  dataset {i.DataSet}");
            if (i.Hidden != null) sb.Append("  hidden ").Append(i.Hidden.Length > 80 ? i.Hidden[..77] + "..." : i.Hidden);
            if (i.PageBreak != null) sb.Append("  page break ").Append(i.PageBreak).Append(i.ResetPageNumber ? ", page numbers restart" : "");
            sb.AppendLine(StyleOf(i));
            if (i.Children != null) Items(i.Children, depth + 1);
            if (i.Tablix is not { } t) return;
            var pad = new string(' ', depth * 2 + 2);
            sb.AppendLine($"{pad}columns {string.Join(" ", t.Columns.Select((c, k) => $"{k}:{c.Raw}"))}");
            foreach (var f in t.Filters) sb.AppendLine($"{pad}filter {f.Expression} {f.Operator} {string.Join(", ", f.Values)}");
            sb.AppendLine($"{pad}row groups ('member' takes a group's name or a row number, which stay valid when rows are added; or the path shown):");
            Members(t.RowMembers, pad + "  ");
            for (var ri = 0; ri < t.Rows.Count; ri++)
            {
                sb.AppendLine($"{pad}row {ri} height {t.Rows[ri].Height.Raw}  ({RowRole(t, ri)})");
                var empty = new List<string>();
                foreach (var c in t.Rows[ri].Cells)
                {
                    var where = $"col {c.Col}{(c.ColSpan > 1 ? "-" + (c.Col + c.ColSpan - 1) : "")}";
                    if (c.Item == null)
                    {
                        empty.Add($"{where} (no item: add one with parent '{i.Id}@{ri},{c.Col}')");
                        continue;
                    }
                    var blank = c.Item.Type == "Textbox" && c.Item.Paragraphs!.All(p => p.Runs.All(x => x.Value.Length == 0));
                    // The font of an empty cell shows nothing: only a fill, a border or a condition is worth a line.
                    var shows = c.Item.Hidden != null || c.Item.Style.Any(s => s.Key == "BackgroundColor" || s.Key.EndsWith("Border.Style", StringComparison.Ordinal) && s.Value != "None");
                    if (blank && (!o.Styles || !shows))
                    {
                        empty.Add($"{where} {c.Item.Id}");
                        continue;
                    }
                    sb.Append(pad).Append($"  {where}: ");
                    Item(c.Item, depth + 2, true);
                }
                if (empty.Count > 0) sb.AppendLine($"{pad}  empty: {string.Join(", ", empty)}");
            }
        }

        void Members(List<MemberModel> members, string pad)
        {
            foreach (var mm in members)
            {
                var rows = mm.Count == 1 ? $"row {mm.First}" : $"rows {mm.First}-{mm.First + mm.Count - 1}";
                var what = mm.Group != null
                    ? $"group {mm.Group} on {(mm.GroupExpressions.Count > 0 ? string.Join(", ", mm.GroupExpressions) : "each record (details)")}"
                    : "static";
                var flags = new List<string>();
                if (mm.PageBreak != null) flags.Add("page break " + mm.PageBreak + (mm.ResetPageNumber ? ", page numbers restart" : ""));
                if (mm.KeepWithGroup != null) flags.Add("keep with " + mm.KeepWithGroup);
                if (mm.RepeatOnNewPage) flags.Add("repeats on each page");
                if (mm.Hidden != null) flags.Add("hidden " + mm.Hidden);
                sb.AppendLine($"{pad}path {mm.Path}: {rows} {what}{(flags.Count > 0 ? "; " + string.Join("; ", flags) : "")}");
                foreach (var f in mm.Filters) sb.AppendLine($"{pad}  filter {f.Expression} {f.Operator} {string.Join(", ", f.Values)}");
                Members(mm.Members, pad + "  ");
            }
        }

        string StyleOf(ItemModel i)
        {
            if (!o.Styles) return "";
            var s = new Dictionary<string, string>(i.Style);
            // Text formatting sits on the text runs; the first one stands for the box.
            if (i.Paragraphs is { Count: > 0 } ps)
            {
                foreach (var (k, v) in ps[0].Style) s.TryAdd(k, v);
                if (ps[0].Runs.Count > 0) foreach (var (k, v) in ps[0].Runs[0].Style) s[k] = v;
            }
            var parts = new List<string>();
            void Add(string key, string? label = null)
            {
                if (s.TryGetValue(key, out var v) && v.Length > 0) parts.Add(label == null ? v : label + v);
            }
            Add("FontFamily");
            Add("FontSize");
            if (s.GetValueOrDefault("FontWeight") is { } fw && fw != "Normal") parts.Add(fw.ToLowerInvariant());
            if (s.GetValueOrDefault("FontStyle") == "Italic") parts.Add("italic");
            Add("Color");
            Add("TextAlign", "align ");
            if (s.GetValueOrDefault("VerticalAlign") is { } va && va != "Top") parts.Add("valign " + va);
            Add("Format", "format ");
            Add("BackgroundColor", "fill ");
            var border = s.GetValueOrDefault("Border.Style");
            if (border is { } bs && bs != "None") parts.Add($"border {bs} {s.GetValueOrDefault("Border.Width")} {s.GetValueOrDefault("Border.Color")}".TrimEnd());
            foreach (var side in new[] { "Top", "Bottom", "Left", "Right" })
                if (s.GetValueOrDefault(side + "Border.Style") is { } ss && ss != "None")
                    parts.Add($"{side.ToLowerInvariant()} {ss} {s.GetValueOrDefault(side + "Border.Width")} {s.GetValueOrDefault(side + "Border.Color")}".TrimEnd());
            if (i.Type == "Line" && s.GetValueOrDefault("Border.Style") is null) parts.Add("line");
            return parts.Count == 0 ? "" : "  {" + string.Join(" ", parts) + "}";
        }
    }

    private static string RowRole(TablixModel t, int row)
    {
        var path = new List<MemberModel>();
        void Walk(List<MemberModel> ms)
        {
            foreach (var m in ms)
            {
                if (row < m.First || row >= m.First + m.Count) continue;
                path.Add(m);
                Walk(m.Members);
                return;
            }
        }
        Walk(t.RowMembers);
        var groups = path.Where(m => m.Group != null).ToList();
        if (groups.Count == 0) return "printed once" + (path.LastOrDefault()?.RepeatOnNewPage == true ? ", on each page" : "");
        var inner = groups[^1];
        var leaf = path[^1];
        // Rows inside the details group (a second description line, a comment line) print for every record too.
        if (inner.GroupExpressions.Count == 0) return leaf == inner || inner.Count == 1 ? "each record" : $"each record, line {row - inner.First + 1} of {inner.Count}";
        if (leaf == inner) return "each " + inner.Group;
        // The only row of its group (a letterhead in a group of its own): printed once per value, nothing to be before.
        if (inner.Count == 1) return $"once per {inner.Group}" + (leaf.RepeatOnNewPage ? ", on each page" : "");
        return $"once per {inner.Group}, {(leaf.KeepWithGroup == "Before" || row == inner.First + inner.Count - 1 ? "after" : "before")} its rows"
            + (leaf.RepeatOnNewPage ? ", on each page" : "");
    }

    public static ItemModel? Find(IEnumerable<ItemModel> items, string id)
    {
        foreach (var i in items)
        {
            if (i.Id == id) return i;
            var kids = (i.Children ?? []).Concat(i.Tablix?.Rows.SelectMany(r => r.Cells).Where(c => c.Item != null).Select(c => c.Item!) ?? [])
                .Concat(i.Tablix?.HeaderCells.Where(c => c.Item != null).Select(c => c.Item!) ?? []);
            if (Find(kids, id) is { } f) return f;
        }
        return null;
    }

    /// <summary>Where an item is: "body at (1cm, 2cm)", "Ledger row 2 col 0", "Rectangle1 at (…)".</summary>
    public static string Locate(ReportModel m, string id)
    {
        string? Search(IEnumerable<ItemModel> items, string where)
        {
            foreach (var i in items)
            {
                if (i.Id == id) return i.InCell ? where : $"{where} at ({i.Left.Raw}, {i.Top.Raw})";
                if (i.Children != null && Search(i.Children, i.Id) is { } a) return a;
                if (i.Tablix is { } t)
                {
                    for (var r = 0; r < t.Rows.Count; r++)
                        foreach (var c in t.Rows[r].Cells)
                            if (c.Item != null && Search([c.Item], $"{i.Id} row {r} col {c.Col}") is { } b) return b;
                    foreach (var h in t.HeaderCells)
                        if (h.Item != null && Search([h.Item], $"{i.Id} {h.Area} header") is { } b) return b;
                }
            }
            return null;
        }
        foreach (var b in m.Bands)
            if (Search(b.Items, b.Id) is { } s) return s;
        return "?";
    }
}
