using System.Globalization;

namespace RdlcStudio.Data;

internal sealed class FlatRow
{
    public Rec[] Chain = Array.Empty<Rec>();
    public Rec Leaf => Chain[^1];
}

internal sealed class DataSetGen
{
    readonly BuiltDataSet _b;
    readonly RdlInfo _info;
    readonly Synth _syn;
    readonly Doc _doc;
    readonly GenerateOptions _opt;
    readonly Dictionary<Group, List<Rec>> _recs = new();
    List<FlatRow> _rows = new();
    public List<string> Notes = new();
    int _lineCounter;

    public DataSetGen(BuiltDataSet b, RdlInfo info, Synth syn, Doc doc, GenerateOptions opt) { _b = b; _info = info; _syn = syn; _doc = doc; _opt = opt; }

    // ---------------- tree construction ----------------
    public List<DataRowDict> Run()
    {
        var root = _b.Root;
        if (_b.FlatMode)
        {
            int n = Math.Max(1, _doc.Lines.Count);
            var list = new List<Rec>();
            _recs[root] = list;
            for (int i = 0; i < n; i++) list.Add(NewRec(root, null, i, i));
        }
        else
        {
            var r = NewRec(root, null, 0, 0);
            _recs[root] = new List<Rec> { r };
            Expand(r);
        }
        Rebuild();
        ApplyFilterWitnesses();
        return Materialize();
    }

    Rec NewRec(Group g, Rec? parent, int idx, int gidx)
    {
        var r = new Rec { G = g, Parent = parent, Idx = idx, GIdx = gidx };
        foreach (var f in g.Fields)
        {
            if (_b.FlatMode && !f.Varies && gidx > 0 && g == _b.Root)
            {
                // constants are identical on every row
                r.V[f.Name] = _recs[g][0].V[f.Name];
                continue;
            }
            r.V[f.Name] = _syn.Value(f, r);
        }
        return r;
    }

    int CountFor(Group g, Rec parent)
    {
        int lines = Math.Max(1, _doc.Lines.Count);
        if (g == _b.MainLine)
        {
            return parent.G == _b.Root ? lines : Math.Max(1, (lines + 1) / 2);
        }
        switch (g.Kind)
        {
            case GKind.AssemblyLine: return parent.GIdx == Math.Min(1, lines - 1) ? 2 : 0;
            case GKind.ShipmentLine: return 2;
            case GKind.VatAmountLine or GKind.VatClauseLine: return 1;
            case GKind.ReportTotalsLine or GKind.UsReportTotalsLine: return 3;
            case GKind.LineFee or GKind.PaymentReporting or GKind.LeftHeader or GKind.RightHeader or GKind.LetterText or GKind.Totals: return 1;
            case GKind.Line: return 2;
            default: return 2;
        }
    }

    void Expand(Rec parent)
    {
        foreach (var child in parent.G.Children)
        {
            if (child.Fields.Count == 0 && !child.Children.Any(c => c.Fields.Count > 0)) continue;
            int n = CountFor(child, parent);
            if (!_recs.TryGetValue(child, out var list)) _recs[child] = list = new List<Rec>();
            for (int i = 0; i < n; i++)
            {
                var r = NewRec(child, parent, i, list.Count);
                list.Add(r);
                parent.Kids.Add(r);
                Expand(r);
            }
        }
    }

    // ---------------- flattening ----------------
    void Rebuild()
    {
        _rows = new List<FlatRow>();
        var root = _b.Root;
        if (_b.FlatMode) { foreach (var r in _recs[root]) _rows.Add(new FlatRow { Chain = new[] { r } }); return; }
        Walk(_recs[root][0], new List<Rec>());
    }

    void Walk(Rec r, List<Rec> chain)
    {
        chain.Add(r);
        // BC flattens like an outer join: a parent has a row of its own only when nothing is nested under it.
        if (r.Kids.Count == 0)
            _rows.Add(new FlatRow { Chain = chain.ToArray() });
        foreach (var k in r.Kids) Walk(k, chain);
        chain.RemoveAt(chain.Count - 1);
    }

    object? Get(FlatRow row, FieldInfo f)
    {
        var root = row.Chain[0];
        if (f.IsCaption || f.IsMask || f.Group == _b.Root)
            return root.V.TryGetValue(f.Name, out var v0) ? v0 : null;
        foreach (var r in row.Chain)
            if (r.G == f.Group) return r.V.TryGetValue(f.Name, out var v) ? v : null;
        return null;
    }

    Rec? RecFor(FlatRow row, FieldInfo f)
    {
        if (f.IsCaption || f.IsMask || f.Group == _b.Root) return row.Chain[0];
        foreach (var r in row.Chain) if (r.G == f.Group) return r;
        return null;
    }

    // ---------------- filter witnesses ----------------
    bool UnitOk(RdlFilterUnit u, FlatRow row)
    {
        foreach (var s in u.Specs)
        {
            if (!_b.ByName.TryGetValue(s.Field, out var f)) continue;     // field not in dataset: ignore
            if (!s.Eval(Get(row, f))) return false;
        }
        return true;
    }

    /// <summary>Units fixed with group semantics: a group filter sees the first row of the group, so that row must pass.</summary>
    readonly HashSet<RdlFilterUnit> _strict = new();

    bool UnitSatisfied(RdlFilterUnit u) => _strict.Contains(u) ? FirstRowOk(u) : _rows.Any(r => UnitOk(u, r));

    /// <summary>First row the group filter is evaluated on: the first one that reaches the group past the table's own filters.</summary>
    FlatRow? FirstRow(RdlFilterUnit u)
    {
        var target = TargetGroup(u.Specs.Where(s => _b.ByName.ContainsKey(s.Field)).ToList());
        var tablixUnits = _info.Units.Where(t => t.TablixLevel && t.Owner == u.Owner).ToList();
        return _rows.FirstOrDefault(r => r.Chain.Any(c => c.G == target) && tablixUnits.All(t => UnitOk(t, r)));
    }

    bool FirstRowOk(RdlFilterUnit u) => FirstRow(u) is { } r && UnitOk(u, r);

    Group TargetGroup(List<FilterSpec> specs) =>
        specs.Select(s => _b.ByName[s.Field]).Select(f => f.IsCaption || f.IsMask ? _b.Root : f.Group).OrderByDescending(g => g.Depth).First();

    void ApplyFilterWitnesses()
    {
        var units = _info.Units.Where(u => u.DataSet == null || u.DataSet.Equals(_b.Ds.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (units.Count == 0) return;
        var done = new List<RdlFilterUnit>();
        // Table filters first: they decide which rows the groups see.
        foreach (var u in units.OrderBy(u => u.TablixLevel ? 0 : 1))
        {
            var specs = u.Specs.Where(s => _b.ByName.ContainsKey(s.Field)).ToList();
            if (specs.Count == 0) continue;
            if (!u.TablixLevel)
            {
                _strict.Add(u);
                if (FirstRowOk(u)) { done.Add(u); continue; }
                if (FirstRow(u) is { } first && TryApply(first, u, specs, done) && FirstRowOk(u)) { done.Add(u); continue; }
                _strict.Remove(u);
            }
            if (UnitSatisfied(u)) { done.Add(u); continue; }
            if (TryFix(u, specs, done)) { done.Add(u); continue; }
            Notes.Add($"No sample row passes the filter of '{u.Owner}'.");
        }
    }

    bool TryFix(RdlFilterUnit u, List<FilterSpec> specs, List<RdlFilterUnit> done)
    {
        // target group = deepest group among the spec fields
        var target = TargetGroup(specs);
        // rows emitted by the target group (or deeper rows whose chain contains it)
        var candidates = _rows.Where(r => r.Chain.Any(c => c.G == target) && !(r.Leaf.G != target && _rows.Any(x => x.Leaf.G == target))).ToList();
        if (candidates.Count == 0) candidates = _rows.Where(r => r.Chain.Any(c => c.G == target)).ToList();
        foreach (var row in candidates.AsEnumerable().Reverse().Concat(Enumerable.Empty<FlatRow>()))
        {
            if (TryApply(row, u, specs, done)) return true;
        }
        // add a record to the target group (clone of the last one) and retry
        if (target != _b.Root && _recs.TryGetValue(target, out var list) && list.Count > 0 && list.Count < 40)
        {
            var last = list[^1];
            var parent = last.Parent;
            var nr = NewRec(target, parent, list.Count, list.Count);
            list.Add(nr); parent?.Kids.Add(nr);
            Expand(nr);
            Rebuild();
            var row = _rows.FirstOrDefault(r => r.Chain.Contains(nr) && r.Leaf == nr) ?? _rows.First(r => r.Chain.Contains(nr));
            if (TryApply(row, u, specs, done)) return true;
            // revert
            list.Remove(nr); parent?.Kids.Remove(nr); Rebuild();
        }
        return false;
    }

    bool TryApply(FlatRow row, RdlFilterUnit u, List<FilterSpec> specs, List<RdlFilterUnit> done)
    {
        var undo = new List<(Rec R, string Name, object? Old)>();
        void Revert() { foreach (var (r, n, o) in undo) r.V[n] = o; }
        // group specs by field and find a value satisfying all specs on that field
        foreach (var grp in specs.GroupBy(s => s.Field, StringComparer.OrdinalIgnoreCase))
        {
            var f = _b.ByName[grp.Key];
            var rec = RecFor(row, f);
            if (rec == null) { Revert(); return false; }
            var current = rec.V.TryGetValue(f.Name, out var cv) ? cv : null;
            if (grp.All(s => s.Eval(current))) continue;
            object? chosen = null; bool found = false;
            foreach (var cand in grp.SelectMany(s => s.Candidates(f.Type)).Distinct())
            {
                if (grp.All(s => s.Eval(cand))) { chosen = cand; found = true; break; }
            }
            if (!found) { Revert(); return false; }
            undo.Add((rec, f.Name, current));
            rec.V[f.Name] = chosen;
        }
        if (undo.Count > 0) PostFix(row, undo);
        if (!UnitOk(u, row)) { Revert(); return false; }
        // earlier satisfied units must still be satisfied
        foreach (var d in done) if (!UnitSatisfied(d)) { Revert(); return false; }
        return true;
    }

    /// <summary>After forcing values (e.g. Type = comment), blank amounts of comment lines.</summary>
    void PostFix(FlatRow row, List<(Rec R, string Name, object? Old)> changes)
    {
        foreach (var (r, name, _) in changes)
        {
            if (r.G != _b.MainLine) continue;
            if (!_b.ByName.TryGetValue(name, out var f)) continue;
            if (!System.Text.RegularExpressions.Regex.IsMatch(f.Stem, @"^(line)?type$")) continue;
            var v = r.V[name];
            bool comment = v is int i && i == 0 || v is string s && s.Trim().Length == 0 || v == null;
            if (!comment) continue;
            foreach (var g in r.G.Fields)
            {
                if (g.Name == name) continue;
                if (g.Type is "System.Decimal" && !g.IsMask) r.V[g.Name] = null;
                else if (System.Text.RegularExpressions.Regex.IsMatch(g.Stem, @"^(itemno|no|unitofmeasure|uom)$")) r.V[g.Name] = g.Type == "System.String" ? "" : null;
            }
        }
    }

    // ---------------- output ----------------
    List<DataRowDict> Materialize()
    {
        var res = new List<DataRowDict>(_rows.Count);
        foreach (var row in _rows)
        {
            var d = new DataRowDict();
            foreach (var f in _b.Fields) d[f.Rdl.DataField] = Get(row, f);
            res.Add(d);
        }
        return res;
    }
}
