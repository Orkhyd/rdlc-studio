using System.Security.Cryptography;
using System.Text;

namespace RdlcStudio.Engine;

/// <summary>A parsed RDL text with item lookup. Reading side; see Editor for mutations.</summary>
public sealed class Report
{
    public static readonly HashSet<string> ItemTypes = new(StringComparer.Ordinal)
    {
        "Textbox", "Rectangle", "Line", "Image", "Tablix", "Subreport", "Chart", "GaugePanel", "Map", "CustomReportItem",
    };

    private readonly Dictionary<string, Elem> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<Elem, string> _ids = new(ReferenceEqualityComparer.Instance);

    public CstDocument Doc { get; }
    public Elem Root => Doc.Root;
    public string Unit { get; }
    public Elem Section { get; }
    public Elem? Page => Section.El("Page");
    public Elem? Body => Section.El("Body");

    public Report(string xml)
    {
        Doc = CstDocument.Parse(xml);
        if (Root.Name != "Report") throw new InvalidOperationException($"This is not an RDL report (root element is <{Root.Name}>).");
        Section = Root.El("ReportSections", "ReportSection") ?? Root;
        if (Body == null) throw new InvalidOperationException("The report has no <Body>.");
        Unit = Root.Text("rd:ReportUnitType")?.Trim().ToLowerInvariant() switch { "inch" or "in" => "in", "mm" => "mm", "cm" => "cm", _ => GuessUnit() };
        Index();
    }

    private string GuessUnit()
    {
        var w = Section.Text("Width") ?? Page?.Text("PageWidth") ?? "";
        return w.TrimEnd().EndsWith("in", StringComparison.OrdinalIgnoreCase) ? "in" : "cm";
    }

    /// <summary>(Re)builds the id maps. Must be called after structural edits.</summary>
    public void Index()
    {
        _byId.Clear();
        _ids.Clear();
        foreach (var e in Root.Descendants())
        {
            if (!ItemTypes.Contains(e.Name) || !IsItemPosition(e)) continue;
            var name = e.Attr("Name") ?? e.Name;
            var id = name;
            for (var n = 2; _byId.ContainsKey(id); n++) id = name + "~" + n;
            _byId[id] = e;
            _ids[e] = id;
        }
    }

    private static bool IsItemPosition(Elem e) => e.Parent?.Name is "ReportItems" or "CellContents";

    public Elem? Find(string id) => _byId.GetValueOrDefault(id);
    public Elem Get(string id) => Find(id) ?? throw new EditException($"'{id}' no longer exists in the report.");
    public string IdOf(Elem e) => _ids[e];
    public string? TryIdOf(Elem e) => _ids.GetValueOrDefault(e);
    public IEnumerable<KeyValuePair<string, Elem>> Items => _byId;

    public Elem? Band(string id) => id switch
    {
        "header" => Page?.El("PageHeader"),
        "footer" => Page?.El("PageFooter"),
        "body" => Body,
        _ => null,
    };

    public Measure Size(Elem e, string child) => Units.Parse(e.Text(child), Unit);

    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();

    // ---- model --------------------------------------------------------------------------------------------

    public ReportModel ToModel(IReadOnlyList<RdlcStudio.Data.FieldSchema>? schema = null)
    {
        var m = new ReportModel
        {
            Schema = Root.Attr("xmlns") ?? "",
            Unit = Unit,
            Hash = Hash(Doc.Text),
            Language = Root.Text("Language"),
            Code = Root.Text("Code"),
            BodyWidth = Units.Parse(Section.Text("Width") ?? Root.Text("Width"), Unit),
            HasMultipleSections = Root.El("ReportSections")?.Els("ReportSection").Skip(1).Any() ?? false,
        };
        var page = Page;
        m.Page = new PageModel
        {
            // Defaults from the RDL specification when the element is absent.
            Width = Units.Parse(page?.Text("PageWidth") ?? "8.5in", Unit),
            Height = Units.Parse(page?.Text("PageHeight") ?? "11in", Unit),
            Left = Units.Parse(page?.Text("LeftMargin"), Unit),
            Right = Units.Parse(page?.Text("RightMargin"), Unit),
            Top = Units.Parse(page?.Text("TopMargin"), Unit),
            Bottom = Units.Parse(page?.Text("BottomMargin"), Unit),
            Columns = int.TryParse(page?.Text("Columns"), out var pc) ? pc : 1,
            Style = ReadStyle(page?.El("Style")),
        };
        foreach (var id in new[] { "header", "body", "footer" })
        {
            var band = Band(id);
            if (band == null) continue;
            m.Bands.Add(new BandModel
            {
                Id = id,
                Height = Size(band, "Height"),
                PrintOnFirstPage = IsTrue(band.Text("PrintOnFirstPage"), id == "body"),
                PrintOnLastPage = IsTrue(band.Text("PrintOnLastPage"), id == "body"),
                Style = ReadStyle(band.El("Style")),
                Items = ReadItems(band, id),
            });
        }

        var types = schema?.GroupBy(s => s.DataSet, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        foreach (var ds in Root.El("DataSets")?.Els("DataSet") ?? [])
        {
            var dm = new DataSetModel { Name = ds.Attr("Name") ?? "" };
            foreach (var f in ds.El("Fields")?.Els("Field") ?? [])
            {
                var name = f.Attr("Name") ?? "";
                var s = types?.GetValueOrDefault(dm.Name)?.GetValueOrDefault(name);
                dm.Fields.Add(new FieldModel
                {
                    Name = name,
                    DataField = f.Text("DataField") ?? name,
                    Type = (s?.TypeName ?? f.Text("rd:TypeName") ?? "System.String").Replace("System.", ""),
                    DataItem = s?.DataItem,
                    Source = s?.Source,
                });
            }
            m.DataSets.Add(dm);
        }
        foreach (var p in Root.El("ReportParameters")?.Els("ReportParameter") ?? [])
        {
            m.Parameters.Add(new ParameterModel
            {
                Name = p.Attr("Name") ?? "",
                DataType = p.Text("DataType") ?? "String",
                Prompt = p.Text("Prompt"),
                Default = p.El("DefaultValue", "Values")?.Text("Value"),
                MultiValue = IsTrue(p.Text("MultiValue"), false),
            });
        }
        foreach (var i in Root.El("EmbeddedImages")?.Els("EmbeddedImage") ?? [])
        {
            var data = i.Text("ImageData") ?? "";
            m.Images.Add(new ImageModel
            {
                Name = i.Attr("Name") ?? "",
                MimeType = i.Text("MIMEType") ?? "image/png",
                Bytes = data.Length * 3 / 4,
                Hash = Hash(data),
            });
        }
        foreach (var v in Root.El("Variables")?.Els("Variable") ?? [])
            m.Variables.Add(new VariableModel { Name = v.Attr("Name") ?? "", Value = v.Text("Value") ?? "" });

        m.Issues = FindIssues(m);
        return m;
    }

    private List<ItemModel> ReadItems(Elem container, string parentId)
    {
        var list = new List<ItemModel>();
        foreach (var e in container.El("ReportItems")?.Els() ?? [])
            if (ItemTypes.Contains(e.Name)) list.Add(ReadItem(e, parentId, false));
        return list;
    }

    private ItemModel ReadItem(Elem e, string parentId, bool inCell)
    {
        var id = IdOf(e);
        var it = new ItemModel
        {
            Id = id,
            Type = e.Name,
            Name = e.Attr("Name") ?? "",
            Parent = parentId,
            InCell = inCell,
            Left = Size(e, "Left"),
            Top = Size(e, "Top"),
            Width = Size(e, "Width"),
            Height = Size(e, "Height"),
            ZIndex = int.TryParse(e.Text("ZIndex"), out var z) ? z : 0,
            Style = ReadStyle(e.El("Style")),
            Hidden = e.El("Visibility")?.Text("Hidden"),
            ToggleItem = e.El("Visibility")?.Text("ToggleItem"),
            ToolTip = e.Text("ToolTip"),
            Hyperlink = e.El("ActionInfo", "Actions", "Action")?.Text("Hyperlink") ?? e.El("Action")?.Text("Hyperlink"),
            DocumentMapLabel = e.Text("DocumentMapLabel"),
            PageBreak = e.El("PageBreak")?.Text("BreakLocation"),
            ResetPageNumber = IsTrue(e.El("PageBreak")?.Text("ResetPageNumber"), false),
            RepeatWith = e.Text("RepeatWith"),
            KeepTogether = e.El("KeepTogether") is { } kt ? IsTrue(kt.Value, false) : null,
        };
        switch (e.Name)
        {
            case "Textbox":
                it.CanGrow = IsTrue(e.Text("CanGrow"), false);
                it.CanShrink = IsTrue(e.Text("CanShrink"), false);
                it.Paragraphs = ReadParagraphs(e);
                break;
            case "Image":
                it.Source = e.Text("Source") ?? "External";
                it.Value = e.Text("Value");
                it.MimeType = e.Text("MIMEType");
                it.Sizing = e.Text("Sizing") ?? "AutoSize";
                break;
            case "Rectangle":
                it.Children = ReadItems(e, id);
                break;
            case "Tablix":
                it.DataSet = e.Text("DataSetName");
                it.Tablix = ReadTablix(e, id);
                var w = it.Tablix.BodyX + it.Tablix.Columns.Sum(c => c.Px);
                var h = it.Tablix.BodyY + it.Tablix.Rows.Sum(r => r.Height.Px);
                // The real extent of a tablix is the sum of its tracks; Width/Height elements are only a cache.
                it.Width = new Measure(Units.Format(w, Unit), Math.Round(w, 4), Unit);
                it.Height = new Measure(Units.Format(h, Unit), Math.Round(h, 4), Unit);
                break;
        }
        return it;
    }

    private static List<ParagraphModel> ReadParagraphs(Elem e)
    {
        var list = new List<ParagraphModel>();
        foreach (var p in e.El("Paragraphs")?.Els("Paragraph") ?? [])
        {
            var pm = new ParagraphModel { Style = ReadStyle(p.El("Style")) };
            foreach (var k in new[] { "LeftIndent", "RightIndent", "HangingIndent", "SpaceBefore", "SpaceAfter" })
                if (p.Text(k) is { } v) pm.Style[k] = v;
            foreach (var r in p.El("TextRuns")?.Els("TextRun") ?? [])
                pm.Runs.Add(new RunModel { Value = r.Text("Value") ?? "", Style = ReadStyle(r.El("Style")), MarkupType = r.Text("MarkupType") });
            list.Add(pm);
        }
        if (list.Count == 0 && e.Text("Value") is { } legacy)
            list.Add(new ParagraphModel { Runs = { new RunModel { Value = legacy } } });
        return list;
    }

    public static Dictionary<string, string> ReadStyle(Elem? style)
    {
        var d = new Dictionary<string, string>();
        foreach (var c in style?.Els() ?? [])
        {
            if (c.Name.Contains(':')) continue;
            if (c.Els().Any())
            {
                foreach (var g in c.Els()) d[c.Name + "." + g.Name] = g.Value;
            }
            else if (!c.IsSelfClosing) d[c.Name] = c.Value;
        }
        return d;
    }

    public static Elem? CellItem(Elem? contents) => contents?.Els().FirstOrDefault(c => ItemTypes.Contains(c.Name));

    private TablixModel ReadTablix(Elem e, string id)
    {
        var t = new TablixModel
        {
            NoRowsMessage = e.Text("NoRowsMessage"),
            RepeatColumnHeaders = IsTrue(e.Text("RepeatColumnHeaders"), false),
            RepeatRowHeaders = IsTrue(e.Text("RepeatRowHeaders"), false),
            KeepTogether = IsTrue(e.Text("KeepTogether"), false),
            Filters = ReadFilters(e),
            Sort = ReadSort(e),
        };
        var body = e.El("TablixBody");
        foreach (var c in body?.El("TablixColumns")?.Els("TablixColumn") ?? []) t.Columns.Add(Size(c, "Width"));

        var rIdx = 0;
        foreach (var r in body?.El("TablixRows")?.Els("TablixRow") ?? [])
        {
            var rm = new TablixRowModel { Height = Size(r, "Height") };
            var cIdx = 0;
            foreach (var cell in r.El("TablixCells")?.Els("TablixCell") ?? [])
            {
                var contents = cell.El("CellContents");
                var spannedOver = contents == null && CoveredBySpan(rm, cIdx);
                if (!spannedOver)
                {
                    var cm = new TablixCellModel { Col = cIdx, ColSpan = Math.Max(1, int.TryParse(contents?.Text("ColSpan"), out var cs) ? cs : 1) };
                    if (CellItem(contents) is { } item)
                    {
                        cm.Item = ReadItem(item, id + "@" + rIdx + "," + cIdx, true);
                        var w = t.Columns.Skip(cIdx).Take(cm.ColSpan).Sum(x => x.Px);
                        Place(cm.Item, 0, 0, w, rm.Height.Px);
                    }
                    rm.Cells.Add(cm);
                }
                cIdx++;
            }
            t.Rows.Add(rm);
            rIdx++;
        }

        var rowLeaf = 0;
        t.RowMembers = ReadMembers(e.El("TablixRowHierarchy"), "", ref rowLeaf);
        var colLeaf = 0;
        t.ColumnMembers = ReadMembers(e.El("TablixColumnHierarchy"), "", ref colLeaf);

        // Group header cells: sizes along the axis come from TablixHeader/Size, extents from the tracks they cover.
        t.BodyX = HeaderDepth(e.El("TablixRowHierarchy"));
        t.BodyY = HeaderDepth(e.El("TablixColumnHierarchy"));
        var leaf = 0;
        ReadHeaders(e.El("TablixRowHierarchy"), id, "row", 0, t, ref leaf, "");
        leaf = 0;
        ReadHeaders(e.El("TablixColumnHierarchy"), id, "column", 0, t, ref leaf, "");
        ReadCorner(e, id, t);
        return t;

        static bool CoveredBySpan(TablixRowModel rm, int c) => rm.Cells.Any(x => x.Col < c && x.Col + x.ColSpan > c);
    }

    private void Place(ItemModel item, double x, double y, double w, double h)
    {
        item.Left = new Measure(Units.Format(x, Unit), x, Unit);
        item.Top = new Measure(Units.Format(y, Unit), y, Unit);
        if (item.Type == "Tablix") return; // sized by its own tracks
        item.Width = new Measure(Units.Format(w, Unit), Math.Round(w, 4), Unit);
        item.Height = new Measure(Units.Format(h, Unit), Math.Round(h, 4), Unit);
    }

    private double HeaderDepth(Elem? hierarchy)
    {
        double max = 0;
        foreach (var m in hierarchy?.El("TablixMembers")?.Els("TablixMember") ?? [])
        {
            var own = m.El("TablixHeader") is { } h ? Size(h, "Size").Px : 0;
            max = Math.Max(max, own + HeaderDepth(m));
        }
        return max;
    }

    private static int LeafCount(Elem member)
    {
        var kids = member.El("TablixMembers")?.Els("TablixMember").ToList();
        return kids is { Count: > 0 } ? kids.Sum(LeafCount) : 1;
    }

    private void ReadHeaders(Elem? hierarchy, string id, string area, double depth, TablixModel t, ref int leaf, string path)
    {
        var i = 0;
        foreach (var m in hierarchy?.El("TablixMembers")?.Els("TablixMember") ?? [])
        {
            var p = path.Length == 0 ? i.ToString() : path + "." + i;
            var first = leaf;
            var count = LeafCount(m);
            var own = 0.0;
            if (m.El("TablixHeader") is { } h)
            {
                own = Size(h, "Size").Px;
                var hc = new HeaderCellModel { Id = id + "@" + area + ":" + p, Area = area };
                if (area == "row")
                {
                    hc.X = depth;
                    hc.Y = t.BodyY + t.Rows.Take(first).Sum(r => r.Height.Px);
                    hc.W = own;
                    hc.H = t.Rows.Skip(first).Take(count).Sum(r => r.Height.Px);
                }
                else
                {
                    hc.X = t.BodyX + t.Columns.Take(first).Sum(c => c.Px);
                    hc.Y = depth;
                    hc.W = t.Columns.Skip(first).Take(count).Sum(c => c.Px);
                    hc.H = own;
                }
                if (CellItem(h.El("CellContents")) is { } item)
                {
                    hc.Item = ReadItem(item, hc.Id, true);
                    Place(hc.Item, 0, 0, hc.W, hc.H);
                }
                t.HeaderCells.Add(hc);
            }
            if (m.El("TablixMembers")?.Els("TablixMember").Any() == true) ReadHeaders(m, id, area, depth + own, t, ref leaf, p);
            else leaf++;
            i++;
        }
    }

    private void ReadCorner(Elem e, string id, TablixModel t)
    {
        var rows = e.El("TablixCorner", "TablixCornerRows")?.Els("TablixCornerRow").ToList();
        if (rows == null || rows.Count == 0 || t.BodyX <= 0 || t.BodyY <= 0) return;
        var xs = Levels(e.El("TablixRowHierarchy"));
        var ys = Levels(e.El("TablixColumnHierarchy"));
        for (var r = 0; r < rows.Count; r++)
        {
            var cells = rows[r].Els("TablixCornerCell").ToList();
            for (var c = 0; c < cells.Count; c++)
            {
                var contents = cells[c].El("CellContents");
                if (contents == null) continue;
                var cs = int.TryParse(contents.Text("ColSpan"), out var a) ? a : 1;
                var rs = int.TryParse(contents.Text("RowSpan"), out var b) ? b : 1;
                var hc = new HeaderCellModel
                {
                    Id = id + "@corner:" + r + "." + c,
                    Area = "corner",
                    X = xs.Take(c).Sum(),
                    Y = ys.Take(r).Sum(),
                    W = xs.Skip(c).Take(cs).Sum(),
                    H = ys.Skip(r).Take(rs).Sum(),
                };
                if (CellItem(contents) is { } item)
                {
                    hc.Item = ReadItem(item, hc.Id, true);
                    Place(hc.Item, 0, 0, hc.W, hc.H);
                }
                t.HeaderCells.Add(hc);
            }
        }
    }

    /// <summary>Thickness of each header level along the deepest branch.</summary>
    private List<double> Levels(Elem? hierarchy)
    {
        var best = new List<double>();
        foreach (var m in hierarchy?.El("TablixMembers")?.Els("TablixMember") ?? [])
        {
            var l = new List<double>();
            if (m.El("TablixHeader") is { } h) l.Add(Size(h, "Size").Px);
            l.AddRange(Levels(m));
            if (l.Count > best.Count) best = l;
        }
        return best;
    }

    private static List<MemberModel> ReadMembers(Elem? hierarchy, string path, ref int leaf)
    {
        var list = new List<MemberModel>();
        var i = 0;
        foreach (var m in hierarchy?.El("TablixMembers")?.Els("TablixMember") ?? [])
        {
            var g = m.El("Group");
            var mm = new MemberModel
            {
                Path = path.Length == 0 ? i.ToString() : path + "." + i,
                Group = g?.Attr("Name"),
                GroupExpressions = g?.El("GroupExpressions")?.Els("GroupExpression").Select(x => x.Value).ToList() ?? [],
                Filters = g == null ? [] : ReadFilters(g),
                Sort = ReadSort(m),
                PageBreak = g?.El("PageBreak")?.Text("BreakLocation"),
                ResetPageNumber = IsTrue(g?.El("PageBreak")?.Text("ResetPageNumber"), false),
                Hidden = m.El("Visibility")?.Text("Hidden"),
                ToggleItem = m.El("Visibility")?.Text("ToggleItem"),
                KeepWithGroup = m.Text("KeepWithGroup"),
                RepeatOnNewPage = IsTrue(m.Text("RepeatOnNewPage"), false),
                KeepTogether = IsTrue(m.Text("KeepTogether"), false),
                HasHeader = m.El("TablixHeader") != null,
                First = leaf,
            };
            if (m.El("TablixMembers")?.Els("TablixMember").Any() == true) mm.Members = ReadMembers(m, mm.Path, ref leaf);
            else leaf++;
            mm.Count = leaf - mm.First;
            list.Add(mm);
            i++;
        }
        return list;
    }

    private static List<FilterModel> ReadFilters(Elem e) =>
        (e.El("Filters")?.Els("Filter") ?? []).Select(f => new FilterModel
        {
            Expression = f.Text("FilterExpression") ?? "",
            Operator = f.Text("Operator") ?? "Equal",
            Values = f.El("FilterValues")?.Els("FilterValue").Select(v => v.Value).ToList() ?? [],
            DataType = f.El("FilterValues", "FilterValue")?.Attr("DataType"),
        }).ToList();

    private static List<SortModel> ReadSort(Elem e) =>
        (e.El("SortExpressions")?.Els("SortExpression") ?? []).Select(s => new SortModel
        {
            Expression = s.Text("Value") ?? "",
            Descending = s.Text("Direction") == "Descending",
        }).ToList();

    public static bool IsTrue(string? v, bool dflt) => v == null ? dflt : v.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);

    // ---- checks -------------------------------------------------------------------------------------------

    private List<Issue> FindIssues(ReportModel m)
    {
        var issues = new List<Issue>();
        foreach (var (id, _) in _byId)
            if (id.Contains('~')) issues.Add(new Issue { Severity = "error", Message = $"Duplicate name '{id[..id.LastIndexOf('~')]}'. Report item names must be unique.", ItemId = id });

        var printable = m.Page.Width.Px - m.Page.Left.Px - m.Page.Right.Px;
        // The engine adds a page to the right as soon as something passes the edge by about 0.0015cm.
        const double Overflow = 0.05;
        if (m.BodyWidth.Px > printable + Overflow && m.Page.Columns <= 1)
            issues.Add(new Issue { Message = $"The body is {m.BodyWidth.Raw} wide but only {Units.Format(printable, Unit)} fits between the margins: expect blank pages." });
        // Content that fits on a page in a body that does not: the empty bottom of the body prints on a page of its own.
        if (m.Bands.FirstOrDefault(b => b.Id == "body") is { } body)
        {
            var room = m.Page.Height.Px - m.Page.Top.Px - m.Page.Bottom.Px - m.Bands.Where(b => b.Id != "body").Sum(b => b.Height.Px);
            var used = body.Items.Select(i => i.Top.Px + i.Height.Px).DefaultIfEmpty(0).Max();
            if (body.Height.Px > room + 0.5 && used <= room + 0.5)
                issues.Add(new Issue { Message = $"The body is {body.Height.Raw} tall but only {Units.Format(room, Unit)} fits between the header and the footer, and its content ends at {Units.Format(used, Unit)}: the empty space below goes to a blank page. Make the body as tall as its content." });
        }

        foreach (var (id, t) in _byId.Where(x => x.Value.Name == "Tablix")) RepeatIssues(t.El("TablixRowHierarchy"), "", 0, true);

        // RepeatOnNewPage acts only on a static row that has a group beside it and KeepWithGroup: otherwise the row
        // prints once, without a word from the engine. Returns the index of the next row.
        int RepeatIssues(Elem? parent, string path, int row, bool grouped)
        {
            var kids = parent?.El("TablixMembers")?.Els("TablixMember").ToList() ?? [];
            var table = parent?.Ancestors().FirstOrDefault(a => a.Name == "Tablix") is { } tx ? TryIdOf(tx) : null;
            for (var i = 0; i < kids.Count; i++)
            {
                var k = kids[i];
                var p = path.Length == 0 ? i.ToString(System.Globalization.CultureInfo.InvariantCulture) : path + "." + i;
                var repeats = k.El("Group") == null && k.Text("RepeatOnNewPage")?.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) == true;
                if (repeats && grouped && table != null)
                {
                    var at = $"Row {row} of '{table}' (member {p}) has RepeatOnNewPage";
                    if (!kids.Any(x => x.El("Group") != null))
                        issues.Add(new Issue { ItemId = table, Message = $"{at} but no group beside it: it prints once and never repeats. Put it right before the group it heads (rdlc_edit 'group' with path \"\" builds a group around such a row)." });
                    else if (k.Text("KeepWithGroup")?.Trim() is not ("After" or "Before"))
                        issues.Add(new Issue { ItemId = table, Message = $"{at} but no KeepWithGroup: it does not repeat. Set KeepWithGroup After (Before for a row below the group) with rdlc_edit 'member'." });
                }
                row = k.El("TablixMembers")?.Els("TablixMember").Any() == true ? RepeatIssues(k, p, row, k.El("Group") != null) : row + 1;
            }
            return row;
        }

        var dsNames = m.DataSets.Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var band in m.Bands) Walk(band.Items, band.Id == "body" ? m.BodyWidth.Px : double.MaxValue, band.Id == "body");

        void Walk(IEnumerable<ItemModel> items, double availableWidth, bool body = false)
        {
            foreach (var it in items)
            {
                if (body && !it.InCell && it.Left.Px + it.Width.Px > availableWidth + Overflow)
                    issues.Add(new Issue { ItemId = it.Id, Message = $"'{it.Name}' ends at {Units.Format(it.Left.Px + it.Width.Px, Unit)}, past the body width ({Units.Format(availableWidth, Unit)}): the engine adds a page to the right for it. Make it end inside the body." });
                else if (!body && !it.InCell && availableWidth < double.MaxValue && it.Left.Px + it.Width.Px > availableWidth + 1.5)
                    issues.Add(new Issue { Severity = "info", Message = $"'{it.Name}' extends past the right edge of its container; the renderer widens the report.", ItemId = it.Id });
                if (it.Type == "Tablix" && it.DataSet is { } ds && !dsNames.Contains(ds))
                    issues.Add(new Issue { Severity = "error", Message = $"'{it.Name}' uses dataset '{ds}', which does not exist.", ItemId = it.Id });
                if (it.Type == "Image" && it.Source == "Embedded" && it.Value is { } v && !v.StartsWith('=') && m.Images.All(x => x.Name != v))
                    issues.Add(new Issue { Severity = "error", Message = $"'{it.Name}' shows embedded image '{v}', which does not exist.", ItemId = it.Id });
                if (it.Children != null) Walk(it.Children, it.Width.Px);
                if (it.Tablix != null)
                {
                    Walk(it.Tablix.Rows.SelectMany(r => r.Cells).Where(c => c.Item != null).Select(c => c.Item!), double.MaxValue);
                    Walk(it.Tablix.HeaderCells.Where(c => c.Item != null).Select(c => c.Item!), double.MaxValue);
                }
            }
        }
        return issues;
    }

    // ---- source mapping -----------------------------------------------------------------------------------

    public Snippet SnippetOf(Elem e, string id)
    {
        var (sl, sc) = Doc.Position(e.Start);
        var (el, ec) = Doc.Position(e.End);
        return new Snippet { Id = id, Start = e.Start, End = e.End, StartLine = sl, StartColumn = sc, EndLine = el, EndColumn = ec, Xml = Doc.Text[e.Start..e.End] };
    }

    /// <summary>Report item (or band) holding a text offset: caret in the XML editor → selection on the canvas.</summary>
    public string? IdAt(int offset)
    {
        for (var e = Doc.ElementAt(offset); e != null; e = e.Parent)
        {
            if (TryIdOf(e) is { } id) return id;
            if (e == Page?.El("PageHeader")) return "header";
            if (e == Page?.El("PageFooter")) return "footer";
        }
        return null;
    }
}
