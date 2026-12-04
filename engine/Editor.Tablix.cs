using System.Text.RegularExpressions;

namespace RdlcStudio.Engine;

// Table structure. Every body row/column has exactly one leaf member in the matching hierarchy; each operation keeps
// tracks, cells and members in step.
public sealed partial class Editor
{
    private Elem Tablix(string id)
    {
        var e = _r.Find(id);
        if (e is not { Name: "Tablix" }) throw new EditException($"Table '{id}' no longer exists.");
        return e;
    }

    private static List<Elem> Columns(Elem t) => t.El("TablixBody", "TablixColumns")?.Els("TablixColumn").ToList() ?? [];
    private static List<Elem> Rows(Elem t) => t.El("TablixBody", "TablixRows")?.Els("TablixRow").ToList() ?? [];
    private static List<Elem> Cells(Elem row) => row.El("TablixCells")?.Els("TablixCell").ToList() ?? [];

    private static int SpanOf(Elem? cell) => int.TryParse(cell?.El("CellContents")?.Text("ColSpan"), out var s) ? Math.Max(1, s) : 1;

    private static void SetSpan(Elem cell, int span) => cell.Ensure("CellContents").Set("ColSpan", span <= 1 ? null : span.ToString());

    /// <summary>Index of the cell that covers column c in a row (itself, or an earlier one spanning over it).</summary>
    private static int Owner(List<Elem> cells, int c)
    {
        for (var i = c; i >= 0; i--)
            if (cells[i].El("CellContents") != null) return i + SpanOf(cells[i]) > c ? i : c;
        return c;
    }

    private static List<Elem> Leaves(Elem? hierarchy)
    {
        var list = new List<Elem>();
        void Walk(Elem? m)
        {
            foreach (var k in m?.El("TablixMembers")?.Els("TablixMember") ?? [])
            {
                if (k.El("TablixMembers")?.Els("TablixMember").Any() == true) Walk(k);
                else list.Add(k);
            }
        }
        Walk(hierarchy);
        return list;
    }

    /// <summary>"Tablix1@2,3" (body), "Tablix1@row:0.1", "Tablix1@column:0", "Tablix1@corner:0.0".</summary>
    private Elem? CellContents(string cellId, bool create)
    {
        var at = cellId.LastIndexOf('@');
        if (at < 0) return null;
        var t = _r.Find(cellId[..at]);
        if (t is not { Name: "Tablix" }) return null;
        var rest = cellId[(at + 1)..];
        if (Regex.Match(rest, @"^(\d+),(\d+)$") is { Success: true } body)
        {
            var row = Rows(t).ElementAtOrDefault(int.Parse(body.Groups[1].Value));
            var cell = row == null ? null : Cells(row).ElementAtOrDefault(int.Parse(body.Groups[2].Value));
            if (cell == null) return null;
            return cell.El("CellContents") ?? (create ? cell.Ensure("CellContents") : null);
        }
        if (Regex.Match(rest, @"^(row|column):([\d.]+)$") is { Success: true } head)
        {
            var m = MemberAt(t, head.Groups[1].Value, head.Groups[2].Value);
            return m?.El("TablixHeader")?.El("CellContents");
        }
        if (Regex.Match(rest, @"^corner:(\d+)\.(\d+)$") is { Success: true } corner)
        {
            return t.El("TablixCorner", "TablixCornerRows")?.Els("TablixCornerRow").ElementAtOrDefault(int.Parse(corner.Groups[1].Value))
                ?.Els("TablixCornerCell").ElementAtOrDefault(int.Parse(corner.Groups[2].Value))?.El("CellContents");
        }
        return null;
    }

    private static Elem? MemberAt(Elem tablix, string axis, string path)
    {
        var cur = tablix.El(axis == "row" ? "TablixRowHierarchy" : "TablixColumnHierarchy");
        foreach (var p in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
            cur = int.TryParse(p, out var i) ? cur?.El("TablixMembers")?.Els("TablixMember").ElementAtOrDefault(i) : null;
        return cur;
    }

    /// <summary>Empty text box that looks like its neighbour.</summary>
    private Elem BlankCell(Elem? like)
    {
        var name = UniqueName("Textbox1");
        Elem tb;
        if (Report.CellItem(like?.El("CellContents")) is { Name: "Textbox" } src)
        {
            tb = src.CloneBare();
            tb.SetAttr("Name", name);
            tb.El("rd:DefaultName")?.SetValue(name);
            foreach (var p in tb.El("Paragraphs")?.Els("Paragraph").Skip(1).ToList() ?? []) p.Remove();
            foreach (var r in tb.El("Paragraphs", "Paragraph", "TextRuns")?.Els("TextRun").Skip(1).ToList() ?? []) r.Remove();
            if (tb.El("Paragraphs", "Paragraph", "TextRuns")?.El("TextRun") is { } run) SetRunValue(run, "");
            foreach (var k in new[] { "Visibility", "ActionInfo", "ToolTip", "DocumentMapLabel", "Bookmark", "UserSort" }) tb.El(k)?.Remove();
        }
        else tb = NewTextbox(name, "");
        return new Elem("TablixCell", new Elem("CellContents", tb));
    }

    // ---- sizes --------------------------------------------------------------------------------------------

    private void SetTracks(Op op)
    {
        var t = Tablix(op.Id!);
        var before = Extent(t);
        if (op.Col is { } c)
        {
            var cols = Columns(t);
            if (c < 0 || c >= cols.Count) throw new EditException("This column no longer exists.");
            if (op.Mode == "keepTotal" && c + 1 < cols.Count)
            {
                // The divider moves: the next column gives or takes the room.
                var delta = op.W!.Value - _r.Size(cols[c], "Width").Px;
                var next = _r.Size(cols[c + 1], "Width").Px - delta;
                if (next < 2) throw new EditException("The next column is too narrow.");
                SetPx(cols[c + 1], "Width", next);
            }
            if (op.Value != null) SetSize(cols[c], "Width", op.Value);
            else SetPx(cols[c], "Width", Math.Max(2, op.W!.Value));
        }
        if (op.Row is { } r)
        {
            var rows = Rows(t);
            if (r < 0 || r >= rows.Count) throw new EditException("This row no longer exists.");
            if (op.Value != null) SetSize(rows[r], "Height", op.Value);
            else SetPx(rows[r], "Height", Math.Max(1, op.H!.Value));
        }
        if (op.Path != null && MemberAt(t, op.Axis ?? "row", op.Path)?.El("TablixHeader") is { } header)
            SetPx(header, "Size", Math.Max(2, op.W ?? op.H ?? 20));
        if (SyncTablixSize(t, before)) GrowContainer(t);
    }

    // ---- columns ------------------------------------------------------------------------------------------

    private void InsertColumn(Op op)
    {
        var t = Tablix(op.Id!);
        var before = Extent(t);
        var cols = Columns(t);
        var c = Math.Clamp(op.Col ?? 0, 0, cols.Count - 1);
        for (var n = 0; n < Math.Max(1, op.Count ?? 1); n++)
        {
            var after = op.Mode != "before";
            var at = after ? c + 1 : c;
            cols = Columns(t);
            var width = op.W is { } w ? Units.Format(w, _r.Unit) : cols[c].Text("Width") ?? Units.Format(75, _r.Unit);
            var col = new Elem("TablixColumn", new Elem("Width", width));
            if (after) cols[c].Parent!.InsertAfter(cols[c], col);
            else cols[c].Parent!.InsertBefore(cols[c], col);

            foreach (var row in Rows(t))
            {
                var cells = Cells(row);
                var like = cells[Owner(cells, c)];
                // Inside a merged cell: widen it instead of splitting it.
                var owner = at > 0 && at < cells.Count ? Owner(cells, at) : at;
                Elem fresh;
                if (at < cells.Count && owner < at)
                {
                    SetSpan(cells[owner], SpanOf(cells[owner]) + 1);
                    fresh = new Elem("TablixCell");
                }
                else fresh = BlankCell(SpanOf(like) > 1 ? null : like);
                if (at >= cells.Count) cells[^1].Parent!.InsertAfter(cells[^1], fresh);
                else cells[at].Parent!.InsertBefore(cells[at], fresh);
            }
            InsertLeaf(t.El("TablixColumnHierarchy"), c, after, "TablixColumnHierarchy");
        }
        SyncTablixSize(t, before);
    }

    private void InsertLeaf(Elem? hierarchy, int leafIndex, bool after, string what, bool outside = false)
    {
        var leaves = Leaves(hierarchy);
        if (leafIndex >= leaves.Count) throw new EditException($"The table is inconsistent: {what} does not match its tracks.");
        var leaf = leaves[leafIndex];
        var fresh = new Elem("TablixMember");
        // Headers of the neighbouring level must exist for the new member too, or the hierarchy depth differs.
        if (leaf.El("TablixHeader") is { } th)
        {
            fresh.AddRaw(BlankHeader(th));
        }
        if (leaf.El("Group") == null)
        {
            CopyStaticFlags(leaf, fresh);
        }
        else if (!outside)
        {
            // Leaf is a detail group: the new track repeats with it, so the group gets two inner members.
            var members = new Elem("TablixMembers", new Elem("TablixMember"), new Elem("TablixMember"));
            leaf.Append(members);
            return;
        }
        if (after) leaf.Parent!.InsertAfter(leaf, fresh);
        else leaf.Parent!.InsertBefore(leaf, fresh);
    }

    /// <summary>Same size, empty text, names of its own.</summary>
    private Elem BlankHeader(Elem header)
    {
        var copy = header.CloneBare();
        MakeNamesUnique([copy]);
        foreach (var run in copy.Descendants("TextRun").ToList()) SetRunValue(run, "");
        return copy;
    }

    private void DeleteColumn(Op op)
    {
        var t = Tablix(op.Id!);
        var before = Extent(t);
        for (var n = 0; n < Math.Max(1, op.Count ?? 1); n++)
        {
            var cols = Columns(t);
            var c = op.Col ?? 0;
            if (c >= cols.Count) break;
            if (cols.Count == 1) throw new EditException("A table needs at least one column. Delete the table instead.");
            foreach (var row in Rows(t)) RemoveCell(Cells(row), c);
            cols[c].Remove();
            RemoveLeaf(t.El("TablixColumnHierarchy"), c);
        }
        SyncTablixSize(t, before);
    }

    private static void RemoveCell(List<Elem> cells, int c)
    {
        var owner = Owner(cells, c);
        var span = SpanOf(cells[owner]);
        if (span > 1)
        {
            if (owner == c)
            {
                // Content moves to the next covered cell.
                var contents = cells[c].El("CellContents")!.CloneBare();
                contents.Set("ColSpan", span - 1 <= 1 ? null : (span - 1).ToString());
                cells[c + 1].El("CellContents")?.Remove();
                cells[c + 1].Append(contents);
            }
            else SetSpan(cells[owner], span - 1);
        }
        cells[c].Remove();
    }

    private static void RemoveLeaf(Elem? hierarchy, int index)
    {
        var leaf = Leaves(hierarchy).ElementAtOrDefault(index);
        while (leaf != null && leaf.Name == "TablixMember")
        {
            var members = leaf.Parent;
            leaf.Remove();
            if (members == null || members.Els("TablixMember").Any()) break;
            // Last member of a group: the group itself goes.
            var owner = members.Parent;
            members.Remove();
            leaf = owner;
        }
    }

    private void MoveColumn(Op op)
    {
        var t = Tablix(op.Id!);
        var from = op.Col ?? 0;
        var to = op.Count ?? 0;
        var cols = Columns(t);
        if (from == to || from < 0 || to < 0 || from >= cols.Count || to >= cols.Count) return;
        var leaves = Leaves(t.El("TablixColumnHierarchy"));
        if (leaves.Count != cols.Count || leaves[from].Parent != leaves[to].Parent) throw new EditException("Columns can only be moved inside their own group.");
        foreach (var row in Rows(t))
        {
            var cells = Cells(row);
            if (cells.Skip(Math.Min(from, to)).Take(Math.Abs(from - to) + 1).Any(x => SpanOf(x) > 1 || x.El("CellContents") == null))
                throw new EditException("Unmerge the cells of these columns before moving them.");
        }
        MoveChild(cols, from, to);
        foreach (var row in Rows(t)) MoveChild(Cells(row), from, to);
        MoveChild(leaves, from, to);
    }

    private static void MoveChild(List<Elem> siblings, int from, int to)
    {
        var copy = siblings[from].CloneBare();
        var target = siblings[to];
        siblings[from].Remove();
        if (to > from) target.Parent!.InsertAfter(target, copy);
        else target.Parent!.InsertBefore(target, copy);
    }

    // ---- rows ---------------------------------------------------------------------------------------------

    private void InsertRow(Op op)
    {
        var t = Tablix(op.Id!);
        var before = Extent(t);
        var rows = Rows(t);
        var r = Math.Clamp(op.Row ?? 0, 0, rows.Count - 1);
        // "above"/"below" stay next to the row; "outsideAbove"/"outsideBelow" leave the detail group.
        var after = op.Mode is "below" or "outsideBelow";
        var outside = op.Mode is "outsideAbove" or "outsideBelow";
        for (var n = 0; n < Math.Max(1, op.Count ?? 1); n++)
        {
            rows = Rows(t);
            var like = rows[r];
            var cells = Cells(like);
            var fresh = new Elem("TablixRow", new Elem("Height", like.Text("Height") ?? Units.Format(22.7, _r.Unit)));
            var list = new Elem("TablixCells");
            for (var c = 0; c < cells.Count; c++)
            {
                var owner = Owner(cells, c);
                if (owner < c) list.AddRaw(new Elem("TablixCell"));
                else
                {
                    var b = BlankCell(cells[c]);
                    if (SpanOf(cells[c]) is > 1 and var span) b.El("CellContents")!.AddRaw(new Elem("ColSpan", span.ToString()));
                    list.AddRaw(b);
                }
            }
            fresh.AddRaw(list);
            if (after) like.Parent!.InsertAfter(like, fresh);
            else like.Parent!.InsertBefore(like, fresh);
            InsertRowLeaf(t, r, after, outside);
        }
        if (SyncTablixSize(t, before)) GrowContainer(t);
    }

    private void InsertRowLeaf(Elem t, int r, bool after, bool outside)
    {
        var h = t.El("TablixRowHierarchy");
        if (!outside)
        {
            InsertLeaf(h, r, after, "TablixRowHierarchy");
            return;
        }
        // Climb to the outermost member whose first/last row is r, so the new row does not repeat with the group.
        var leaves = Leaves(h);
        var m = leaves[r];
        while (m.Parent?.Parent is { Name: "TablixMember" } up)
        {
            var upLeaves = new List<Elem>();
            void Walk(Elem x)
            {
                var kids = x.El("TablixMembers")?.Els("TablixMember").ToList() ?? [];
                if (kids.Count == 0) upLeaves.Add(x);
                foreach (var k in kids) Walk(k);
            }
            Walk(up);
            if ((after ? upLeaves[^1] : upLeaves[0]) != leaves[r]) break;
            m = up;
        }
        var fresh = HeaderChain(m);
        // Static rows that touch must agree on these, or the engine refuses the table.
        var siblings = m.Parent!.Els("TablixMember").ToList();
        var next = siblings.ElementAtOrDefault(siblings.IndexOf(m) + (after ? 1 : -1));
        var like = m.El("Group") == null ? m : next?.El("Group") == null ? next : null;
        if (like != null) CopyStaticFlags(like, fresh);
        else fresh.AddRaw(new Elem("KeepWithGroup", after ? "Before" : "After"));
        if (after) m.Parent!.InsertAfter(m, fresh);
        else m.Parent!.InsertBefore(m, fresh);
    }

    private static void CopyStaticFlags(Elem from, Elem to)
    {
        foreach (var k in new[] { "KeepWithGroup", "RepeatOnNewPage", "KeepTogether", "FixedData" })
            if (from.Text(k) is { } v) to.AddRaw(new Elem(k, v));
    }

    /// <summary>A static member with as many (blank) header levels as the branch it stands next to.</summary>
    private Elem HeaderChain(Elem branch)
    {
        var e = new Elem("TablixMember");
        if (branch.El("TablixHeader") is { } th) e.AddRaw(BlankHeader(th));
        var inner = branch.El("TablixMembers")?.Els("TablixMember").FirstOrDefault(x => x.El("TablixHeader") != null || x.Descendants("TablixHeader").Any(h => h.Ancestors().TakeWhile(a => a != x).All(a => a.Name != "CellContents")));
        if (inner != null) e.AddRaw(new Elem("TablixMembers", HeaderChain(inner)));
        return e;
    }

    private void DeleteRow(Op op)
    {
        var t = Tablix(op.Id!);
        var before = Extent(t);
        for (var n = 0; n < Math.Max(1, op.Count ?? 1); n++)
        {
            var rows = Rows(t);
            var r = op.Row ?? 0;
            if (r >= rows.Count) break;
            if (rows.Count == 1) throw new EditException("A table needs at least one row. Delete the table instead.");
            rows[r].Remove();
            RemoveLeaf(t.El("TablixRowHierarchy"), r);
        }
        SyncTablixSize(t, before);
    }

    // ---- cells --------------------------------------------------------------------------------------------

    private void MergeCells(Op op)
    {
        var t = Tablix(op.Id!);
        var cells = Cells(Rows(t).ElementAtOrDefault(op.Row ?? 0) ?? throw new EditException("This row no longer exists."));
        var c = op.Col ?? 0;
        var last = Math.Min(cells.Count - 1, c + Math.Max(2, op.Count ?? 2) - 1);
        if (Owner(cells, c) != c) throw new EditException("Start the merge on the first cell.");
        // Swallow cells that are only partly inside the range.
        var end = Math.Max(last, Owner(cells, last) + SpanOf(cells[Owner(cells, last)]) - 1);
        var filled = Enumerable.Range(c, end - c + 1).FirstOrDefault(i => Report.CellItem(cells[i].El("CellContents")) is { } it && !(it.Name == "Textbox" && string.IsNullOrEmpty(it.El("Paragraphs")?.Descendants("Value").Aggregate("", (a, v) => a + v.Value))), -1);
        if (filled > c && Report.CellItem(cells[c].El("CellContents")) is { } first)
        {
            var moved = Report.CellItem(cells[filled].El("CellContents"))!.CloneBare();
            first.ReplaceWith(moved);
        }
        for (var i = c + 1; i <= end; i++) cells[i].El("CellContents")?.Remove();
        SetSpan(cells[c], end - c + 1);
    }

    private void SplitCell(Op op)
    {
        var t = Tablix(op.Id!);
        var cells = Cells(Rows(t).ElementAtOrDefault(op.Row ?? 0) ?? throw new EditException("This row no longer exists."));
        var c = Owner(cells, op.Col ?? 0);
        var span = SpanOf(cells[c]);
        if (span <= 1) throw new EditException("This cell is not merged.");
        SetSpan(cells[c], 1);
        for (var i = c + 1; i < c + span; i++)
        {
            var blank = BlankCell(cells[c]).El("CellContents")!;
            cells[i].Append(blank.CloneBare());
        }
    }

    /// <summary>Puts a new item in a cell. A rectangle keeps the previous item inside it.</summary>
    private string SetCellItem(Op op)
    {
        var contents = CellContents(op.Id!, create: true) ?? throw new EditException("This cell no longer exists.");
        var old = Report.CellItem(contents);
        // A table in a cell fills the cell (merged columns included): its columns share that width.
        if (op.ItemType == "Tablix" && op.W == null && contents.Parent is { Name: "TablixCell" } cell)
        {
            var tablix = contents.Ancestors().First(a => a.Name == "Tablix");
            var col = Cells(cell.Parent!.Parent!).IndexOf(cell);
            var width = tablix.El("TablixBody", "TablixColumns")?.Els("TablixColumn").Skip(col).Take(SpanOf(cell)).Sum(c => _r.Size(c, "Width").Px) ?? 0;
            if (width > 0) op = new Op { Type = op.Type, Id = op.Id, ItemType = op.ItemType, Name = op.Name, Fields = op.Fields, DataSet = op.DataSet, W = width, H = op.H, Style = op.Style };
        }
        var fresh = NewItem(op.ItemType ?? "Textbox", op);
        if (op.ItemType == "Rectangle")
        {
            fresh.El("Style")?.Remove();
            fresh.AddRaw(new Elem("Style", new Elem("Border", new Elem("Style", "None"))));
            if (old != null)
            {
                var inner = old.CloneBare();
                var size = FindModel(_r.ToModel(), _r.IdOf(old));
                inner.Set("Top", "0" + _r.Unit);
                inner.Set("Left", "0" + _r.Unit);
                if (size != null && inner.Name != "Tablix")
                {
                    inner.Set("Height", size.Height.Raw);
                    inner.Set("Width", size.Width.Raw);
                }
                MoveToEnd(inner, "Style");
                fresh.InsertAt(0, new Elem("ReportItems", inner));
                var shows = inner.Name == "Textbox" ? string.Concat(inner.Descendants("Value").Select(v => v.Value)) : "";
                _notes.Add($"the cell's {inner.Name} {inner.Attr("Name")}{(shows.Length > 0 ? $" ({(shows.Length > 40 ? shows[..40] + "…" : shows)})" : "")} is kept inside the rectangle: delete it if it is not wanted");
            }
        }
        if (old != null) old.ReplaceWith(fresh);
        else contents.InsertAt(0, fresh);
        if (fresh.Name == "Tablix")
        {
            if (op.Filters != null) WriteFilters(fresh, op.Filters);
            var (w, h) = Extent(fresh);
            fresh.Set("Height", Units.Format(h, _r.Unit));
            fresh.Set("Width", Units.Format(w, _r.Unit));
            MoveToEnd(fresh, "Style");
        }
        _r.Index();
        if (op.Style != null && op.ItemType is null or "Textbox") SetProps(fresh, new Op { Style = op.Style });
        return _r.IdOf(fresh);
    }

    // ---- groups -------------------------------------------------------------------------------------------

    private void SetTablix(Op op)
    {
        var t = Tablix(op.Id!);
        foreach (var (k, v) in op.Props ?? [])
        {
            if (!TablixProps.Contains(k))
                throw new EditException($"Property '{k}' is not supported. Table properties: {string.Join(", ", TablixProps)}.");
            t.Set(k, string.IsNullOrEmpty(v) ? null : v);
        }
        if (op.Filters != null) WriteFilters(t, op.Filters);
        if (op.Sort != null) WriteSort(t, op.Sort);
    }

    private static readonly HashSet<string> TablixProps = ["DataSetName", "NoRowsMessage", "RepeatColumnHeaders", "RepeatRowHeaders", "FixedColumnHeaders", "KeepTogether", "OmitBorderOnPageBreak", "LayoutDirection"];

    /// <summary>
    /// The member an operation names: group (a group's name), row or col (a body row or column, as numbered in cell ids:
    /// the member that owns it), or path. A name or a row number stays valid when rows are added elsewhere; a path may not.
    /// </summary>
    private Elem FindMember(Elem t, Op op)
    {
        var axis = op.Axis ?? (op.Col != null && op.Row == null ? "column" : "row");
        if (op.Group is { Length: > 0 } name)
            return t.Descendants("TablixMember").FirstOrDefault(m => string.Equals(m.El("Group")?.Attr("Name"), name, StringComparison.OrdinalIgnoreCase))
                ?? throw new EditException($"{op.Id} has no group '{name}'. Its groups: {string.Join(", ", t.Descendants("Group").Select(g => g.Attr("Name")).Where(n => n != null).DefaultIfEmpty("none"))}.");
        if ((axis == "row" ? op.Row : op.Col) is { } index && op.Path == null)
        {
            var leaves = Leaves(t.El(axis == "row" ? "TablixRowHierarchy" : "TablixColumnHierarchy"));
            if (index < 0 || index >= leaves.Count) throw new EditException($"{op.Id} has {leaves.Count} {axis}s, numbered from 0.");
            return leaves[index];
        }
        if (op.Path == null) throw new EditException("Name the member: group (a group's name), row (a row number, as in the cell ids), or path.");
        return MemberAt(t, axis, op.Path) ?? throw new EditException($"No {axis} member at path '{op.Path}' (paths change when rows are added: group or row stay valid).");
    }

    private void SetMember(Op op)
    {
        var t = Tablix(op.Id!);
        var m = FindMember(t, op);
        foreach (var (k, v) in (op.Props ?? []).OrderBy(p => p.Key == "ResetPageNumber" ? 1 : 0))
        {
            var value = string.IsNullOrEmpty(v) ? null : v;
            switch (k)
            {
                case "Hidden" or "ToggleItem":
                    if (value == null)
                    {
                        var vis = m.El("Visibility");
                        vis?.Set(k, null);
                        if (vis != null && !vis.Els().Any()) vis.Remove();
                    }
                    else m.Ensure("Visibility").Set(k, value);
                    break;
                case "KeepWithGroup" or "RepeatOnNewPage" or "KeepTogether" or "HideIfNoRows" or "FixedData":
                    m.Set(k, value is "false" or "None" ? null : value);
                    break;
                case "PageBreak" or "ResetPageNumber":
                    PageBreak(m.El("Group") ?? throw new EditException("Only groups can break pages: name the group with group: <its name> (rdlc_inspect lists them); a row number picks the row's own member."), k, value);
                    break;
                case "GroupName":
                    RenameGroup(m.El("Group") ?? throw new EditException("This is not a group."), value ?? "");
                    break;
                default: throw new EditException($"Property '{k}' is not supported.");
            }
        }
        if (op.Expressions != null)
        {
            var g = m.El("Group");
            var exprs = op.Expressions.Where(x => x.Trim().Length > 0).ToList();
            if (g == null)
            {
                if (exprs.Count == 0) return;
                g = new Elem("Group", ("Name", UniqueName("Group1")));
                m.InsertAt(0, g);
            }
            g.El("GroupExpressions")?.Remove();
            if (exprs.Count > 0) g.InsertAt(0, new Elem("GroupExpressions", exprs.Select(x => new Elem("GroupExpression", x)).ToList()));
        }
        if (op.Filters != null) WriteFilters(m.El("Group") ?? throw new EditException("Only groups can be filtered."), op.Filters);
        if (op.Sort != null) WriteSort(m, op.Sort);
    }

    private void RenameGroup(Elem g, string name)
    {
        if (!Regex.IsMatch(name, @"^[\p{L}_][\p{L}\p{N}_]*$")) throw new EditException("Names start with a letter and contain letters, digits and underscores only.");
        var old = g.Attr("Name") ?? "";
        if (old == name) return;
        if (_r.Root.Descendants().Any(x => x.Name is "Group" or "Tablix" or "DataSet" && string.Equals(x.Attr("Name"), name, StringComparison.OrdinalIgnoreCase)))
            throw new EditException($"'{name}' is already used by a group, table or dataset.");
        g.SetAttr("Name", name);
        foreach (var x in _r.Root.Descendants().Where(x => x.Children.Count > 0 && !x.Els().Any() && IsExpr(x.Value) && x.Value.Contains('"' + old + '"')).ToList())
        {
            var v = Regex.Replace(x.Value, "([,(]\\s*)\"" + Regex.Escape(old) + "\"(\\s*\\))", "$1\"" + name + "\"$2");
            if (v != x.Value) x.SetValue(v);
        }
    }

    /// <summary>
    /// Groups rows: they repeat per value of the expressions, inside a header row (default) and a footer row (on request)
    /// printed once per value. Without 'path' or 'row' the detail rows are grouped, so calling it twice nests a second
    /// group inside the first (customer, then month).
    /// </summary>
    private List<string> AddGroup(Op op)
    {
        var t = Tablix(op.Id ?? throw new EditException("Give the table: id."));
        if ((op.Axis ?? "row") != "row") throw new EditException("Only row groups are made this way; use wrapGroup with axis 'column' for a column group.");
        var h = t.El("TablixRowHierarchy") ?? throw new EditException("This table has no row hierarchy.");
        var exprs = (op.Expressions ?? []).Concat(op.Expression is { } one ? [one] : []).Where(x => x.Trim().Length > 0).ToList();
        if (exprs.Count == 0) throw new EditException("Give what to group on: expression \"=Fields!X.Value\".");
        var before = Extent(t);
        var leaves = Leaves(h);
        Elem m;
        // path "": around every row of the table (a customer group around the column headers and the ledger).
        var all = op.Path is { } p0 && p0.Trim().Length == 0;
        var tops = h.El("TablixMembers")?.Els("TablixMember").ToList() ?? [];
        if (all && tops.Count == 0) throw new EditException("This table has no rows.");
        if (all) m = h;
        else if (op.Path != null) m = MemberAt(t, "row", op.Path) ?? throw new EditException($"No row member at path '{op.Path}'.");
        else if (op.Row is { } row)
        {
            if (row < 0 || row >= leaves.Count) throw new EditException("This row does not exist.");
            m = leaves[row];
        }
        else
        {
            // The innermost group still without expressions (the details), else the last row.
            m = h.Descendants("TablixMember").LastOrDefault(x => x.El("Group") is { } g && g.El("GroupExpressions") == null) ?? leaves[^1];
        }
        var under = LeavesOf(m);
        var first = leaves.IndexOf(under[0]);
        var last = leaves.IndexOf(under[^1]);
        var rows = Rows(t);
        var header = op.Header ?? true;
        var footer = op.Footer ?? false;
        var made = new List<Elem>();

        Elem NewRow(Elem like)
        {
            var cells = Cells(like);
            var fresh = new Elem("TablixRow", new Elem("Height", like.Text("Height") ?? Units.Format(22.7, _r.Unit)));
            var list = new Elem("TablixCells");
            for (var c = 0; c < cells.Count; c++)
            {
                if (Owner(cells, c) < c)
                {
                    list.AddRaw(new Elem("TablixCell"));
                    continue;
                }
                var b = BlankCell(cells[c]);
                if (SpanOf(cells[c]) is > 1 and var span) b.El("CellContents")!.AddRaw(new Elem("ColSpan", span.ToString()));
                list.AddRaw(b);
                made.Add(Report.CellItem(b.El("CellContents"))!);
            }
            fresh.AddRaw(list);
            return fresh;
        }

        if (footer) rows[last].Parent!.InsertAfter(rows[last], NewRow(rows[last]));
        if (header)
        {
            var row = NewRow(rows[first]);
            rows[first].Parent!.InsertBefore(rows[first], row);
            // The group's value in its header, as a start.
            if (Report.CellItem(row.El("TablixCells")!.Els("TablixCell").First().El("CellContents")) is { Name: "Textbox" } tb)
                SetText(tb, exprs[0]);
        }

        var name = UniqueName(op.Name ?? GroupName(exprs[0]));
        var group = new Elem("Group", ("Name", name), new Elem("GroupExpressions", exprs.Select(x => new Elem("GroupExpression", x)).ToList()));
        if (op.Props?.GetValueOrDefault("PageBreak") is { Length: > 0 } pb) group.AddRaw(new Elem("PageBreak", new Elem("BreakLocation", pb)));
        if (op.Props?.GetValueOrDefault("ResetPageNumber") is { } reset) PageBreak(group, "ResetPageNumber", reset);
        var members = new Elem("TablixMembers");
        var inner = all ? tops : [m];
        // A row printed once cannot be a static neighbour of a row that repeats on every page (the engine refuses
        // the table): it gets a group of its own on the same values, which prints it once per group all the same.
        Elem Once(Elem row, Elem neighbour, string part)
        {
            if (neighbour.El("Group") != null || neighbour.Text("RepeatOnNewPage")?.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) != true) return row;
            var own = UniqueName(name + "_" + part);
            _notes.Add($"the {part.ToLowerInvariant()} row is in a group of its own ({own}) so that the row beside it keeps repeating on every page");
            return new Elem("TablixMember", new Elem("Group", ("Name", own), new Elem("GroupExpressions", exprs.Select(x => new Elem("GroupExpression", x)).ToList())), new Elem("TablixMembers", row));
        }
        if (header)
        {
            var hm = HeaderChain(inner[0]);
            hm.AddRaw(new Elem("KeepWithGroup", "After"));
            members.AddRaw(all ? Once(hm, inner[0], "Header") : hm);
        }
        foreach (var x in inner) members.AddRaw(x.CloneBare());
        if (footer)
        {
            var fm = HeaderChain(inner[^1]);
            fm.AddRaw(new Elem("KeepWithGroup", "Before"));
            members.AddRaw(all ? Once(fm, inner[^1], "Footer") : fm);
        }
        var wrapper = new Elem("TablixMember", group);
        // No sort unless asked: BC sends rows in the order the report wants, and sorting month names puts August first.
        if (op.Sort is { Count: > 0 } sort) wrapper.AddRaw(new Elem("SortExpressions", sort.Select(s => new Elem("SortExpression", new Elem("Value", s.Expression), s.Descending ? new Elem("Direction", "Descending") : null)).ToList()));
        wrapper.AddRaw(members);
        if (all)
        {
            var list = h.El("TablixMembers")!;
            foreach (var x in tops) x.Remove();
            list.AddRaw(wrapper);
        }
        else m.ReplaceWith(wrapper);
        _r.Index();
        if (SyncTablixSize(t, before)) GrowContainer(t);
        return made.Select(_r.IdOf).ToList();
    }

    private static List<Elem> LeavesOf(Elem member)
    {
        var kids = member.El("TablixMembers")?.Els("TablixMember").ToList() ?? [];
        return kids.Count == 0 ? [member] : kids.SelectMany(LeavesOf).ToList();
    }

    private static string GroupName(string expr) =>
        Regex.Match(expr, @"Fields!(\w+)") is { Success: true } m ? m.Groups[1].Value.Trim('_') + "Group" : "Group1";

    /// <summary>Adds a parent group around a member: its rows then repeat per value of the expression.</summary>
    private void WrapGroup(Op op)
    {
        var t = Tablix(op.Id!);
        var m = FindMember(t, op);
        var exprs = (op.Expressions ?? []).Where(x => x.Trim().Length > 0).ToList();
        var inner = m.CloneBare();
        var g = new Elem("Group", ("Name", UniqueName(op.Name ?? "Group1")), exprs.Count == 0 ? null : new Elem("GroupExpressions", exprs.Select(x => new Elem("GroupExpression", x)).ToList()));
        m.ReplaceWith(new Elem("TablixMember", g, new Elem("TablixMembers", inner)));
    }
}
