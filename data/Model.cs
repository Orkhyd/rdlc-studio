using System.Text.RegularExpressions;

namespace RdlcStudio.Data;

internal enum GKind { Root, Line, AssemblyLine, ShipmentLine, VatAmountLine, VatClauseLine, ReportTotalsLine, UsReportTotalsLine, LineFee, PaymentReporting, LeftHeader, RightHeader, LetterText, Totals, Other }

internal sealed class Group
{
    public string Name = "";
    public GKind Kind;
    public Group? Parent;
    public List<Group> Children = new();
    public List<FieldInfo> Fields = new();
    public int Order;
    public bool FromAl;
    public string Key => Names.Key(Name);
    public int Depth => Parent == null ? 0 : Parent.Depth + 1;
    public override string ToString() => Name;
}

internal sealed class FieldInfo
{
    public RdlField Rdl = null!;
    public string Type = "System.String";
    public Group Group = null!;
    public string? DataItem;
    public string? Source;
    public AlColumnModel? Al;
    public bool IsCaption;     // *Lbl / *Caption / constant: present on every row
    public bool IsMask;        // <X>Format / <X>AutoFormat: present on every row
    public string? MaskOf;     // name of the value field
    public bool Varies;        // flat-mode: varies by row
    public int Idx;
    public string Stem = "";   // lowercase alnum key without group suffix / decoration
    public string StemRaw = "";
    public string Name => Rdl.Name;
}

internal sealed class BuiltDataSet
{
    public RdlDataSet Ds = null!;
    public List<FieldInfo> Fields = new();
    public Group Root = null!;
    public List<Group> Groups = new();
    public bool FlatMode;
    public List<string> Notes = new();
    public Group? MainLine;
    public Dictionary<string, FieldInfo> ByName = new(StringComparer.OrdinalIgnoreCase);
}

internal static partial class ModelBuilder
{
    static readonly HashSet<string> GenericSuffix = new(StringComparer.OrdinalIgnoreCase)
    {
        "lbl","caption","format","visible","exported","number","description","code","name","date","text","no","amount","type","status",
        "address","city","contact","constant","groupconstant","total","cap","label","txt","value","id","nr","qty","pct","amt","desc","caption2",
        "show","hide","print","len","size","width","height","color","colour","align","unit","price","base","key","info","1","2","3","4","5","6","7","8","9",
        "valign","bold","italic","fontsize","debit","credit","balance","entryno","lineno","per","pos","position","indent","level","sum","count","net","gross","vat"
    };

    [GeneratedRegex(@"(?i)(entry|ledg|_line|line_|detail|posting|document_?no|journal|source_?code|amount|amt|debit|credit|balance|solde|qty|quantity|period|description|external_?doc)")]
    private static partial Regex LineLike();

    [GeneratedRegex(@"^[A-Z][A-Z0-9]{1,7}_")]
    private static partial Regex AffixRx();

    [GeneratedRegex(@"^(.*?)(?:_?(Format|AutoFormat|Caption|Cap|Label)|_?(?i:Lbl|Caption))$")]
    private static partial Regex DecoRx();

    /// <summary>Split a field name into (core, decoration) where decoration is Lbl/Caption/Format... or "".</summary>
    public static (string Core, string Deco) StripDeco(string name)
    {
        var core = name; var deco = "";
        for (int guard = 0; guard < 3; guard++)
        {
            var m = DecoRx().Match(core);
            if (!m.Success || m.Groups[1].Value.Length == 0) break;
            var d = m.Groups[2].Success ? m.Groups[2].Value : (core.EndsWith("caption", StringComparison.OrdinalIgnoreCase) ? "Caption" : "Lbl");
            var rest = m.Groups[1].Value;
            // camel boundary check for Cap/Format/Label: previous char must not be an uppercase letter run that makes it part of an acronym word
            core = rest; if (deco.Length == 0) deco = d;
        }
        return (core, deco);
    }

    public static (string? Stem, string? Suffix) SplitSuffix(string core)
    {
        int i = core.LastIndexOf('_');
        if (i <= 0 || i == core.Length - 1) return (null, null);
        return (core[..i], core[(i + 1)..]);
    }

    public static GKind KindOf(string name)
    {
        var k = Names.Key(name);
        if (k.Contains("vatclause")) return GKind.VatClauseLine;
        if (k.Contains("usreporttotals")) return GKind.UsReportTotalsLine;
        if (k.Contains("reporttotals") || k == "totalsline") return GKind.ReportTotalsLine;
        if (Regex.IsMatch(k, @"vat(amount|amt)?(line|spec)|vatline|vatsummary|taxamountline|vatamtline")) return GKind.VatAmountLine;
        if (k.Contains("assembl")) return GKind.AssemblyLine;
        if (k == "shipmentline") return GKind.ShipmentLine;
        if (k == "linefee" || k == "linefees") return GKind.LineFee;
        if (k.Contains("paymentreporting")) return GKind.PaymentReporting;
        if (k == "leftheader") return GKind.LeftHeader;
        if (k == "rightheader") return GKind.RightHeader;
        if (k == "lettertext") return GKind.LetterText;
        if (k == "totals" || k == "total") return GKind.Totals;
        if (Regex.IsMatch(k, @"(header|hdr|head)$") || k is "header" or "doc" or "document") return GKind.Root;
        if (Regex.IsMatch(k, @"(line|lines|comp|component|entry|entries|detail|details|row|rows)$")) return GKind.Line;
        return GKind.Other;
    }

    static string PickType(RdlField f, FieldInfo fi, RdlInfo info, HashSet<string> allNames, AlColumnModel? col, string deco)
    {
        if (f.ExplicitType != null) return f.ExplicitType;
        info.Hints.Types.TryGetValue(f.Name, out var hint);
        if (col?.TypeName != null && hint != "text") return col.TypeName;
        if (hint == "text") return "System.String";
        if (hint != null && hint[0] != '!') return hint;
        var t = GuessType(f, info, allNames, deco);
        return hint == "!bytes" && t == "System.Byte[]" ? "System.String" : t;
    }

    /// <summary>Hungarian Booleans of NAV code: BooX, GBooX, BooGX (G for global, L for local).</summary>
    static bool BooName(List<string> t) =>
        t.Count > 0 && (Regex.IsMatch(t[0], @"^(gboo|gbool|lboo|boo|bool|boog|bool)$") || t.Count > 1 && t[0] is "g" or "l" && t[1] is "boo" or "bool");

    static string GuessType(RdlField f, RdlInfo info, HashSet<string> allNames, string deco)
    {
        info.Usage.TryGetValue(f.Name, out var u);
        var n = f.Name; var lower = n.ToLowerInvariant();
        // decorated names are strings
        if (deco is "Lbl" or "Caption" or "Cap" or "Label" || Regex.IsMatch(lower, @"(lbl|caption|label|text|txt|format|autoformat)$"))
        {
            // <X>Format pair is a string mask
            return "System.String";
        }
        if (u != null)
        {
            if (u.Image || u.Base64) return "System.Byte[]";
            if (u.FilterType != null) return u.FilterType;
        }
        // mask pair → decimal
        if (allNames.Contains(n + "Format") || allNames.Contains(n + "AutoFormat") || allNames.Contains(n + "_Format")) return "System.Decimal";
        if (u != null)
        {
            if (u.Sum) return "System.Decimal";
            if (u.Date) return "System.DateTime";
            if (u.Bool) return "System.Boolean";
            if (u.FormatMaskNumeric) return "System.Decimal";
            if (u.NumericCompare)
                return u.IntCompare && Regex.IsMatch(lower, @"(^|_)(no|type|count|level|index|copies|number|nos)(_|$)|lineno|entryno|outputno|noof|type") ? "System.Int32" : (u.IntCompare && !u.Numeric && Regex.IsMatch(lower, @"no$|no_|type") ? "System.Int32" : "System.Decimal");
            if (u.Numeric) return "System.Decimal";
        }
        // name conventions
        var toks = Names.Tokens(string.Join("", Names.Tokens(n).Where(t => true)));
        var core = StripDeco(n).Core;
        var (stem, suffix) = SplitSuffix(core);
        var s = Names.Key(stem ?? core);
        var toks2 = Names.Tokens(stem ?? core);
        var last = toks2.Count > 0 ? toks2[^1] : s;
        var first = toks2.Count > 0 ? toks2[0] : s;
        var groupKey = u?.Grouped == true && !u.Image;
        if (!groupKey && Regex.IsMatch(last, @"^(picture|logo|image|pic|photo|signature|qrcode|qr|barcode|qrimage|stamp|img)$") && toks2.Count <= 4) return "System.Byte[]";
        if (!groupKey && Regex.IsMatch(s, @"^(picture|logo|image|photo|signature|qrcode|barcode)") && !Regex.IsMatch(s, @"(position|text|caption|lbl|type|size|width|height|format|visible)")) return "System.Byte[]";
        if (Regex.IsMatch(lower, @"_?(visible|exported)$") || BooName(toks2) || (stem is { Length: <= 5 } && suffix != null && BooName(Names.Tokens(suffix))) || (toks2.Count >= 2 && Regex.IsMatch(first, @"^(show|hide|is|has|print|display|use|enable|disable|with|without|allow)$") && !Regex.IsMatch(last, @"^(text|caption|lbl|format|no|code|name|description|type|title|label|value|date)$"))) return "System.Boolean";
        if (Regex.IsMatch(s, @"^(isprepmt|recapshow)") || s.Contains("isprepmt")) return "System.Boolean";
        if (Regex.IsMatch(s, @"(lineno|entryno|outputno|noofcopies|numberofcopies|noofrecords|noofvat|nooflines|rowno|sortorder|position)$") || Regex.IsMatch(s, @"^(noof|numberof)")) return "System.Int32";
        if (Regex.IsMatch(last, @"^(amount|amt|qty|quantity|price|pct|percent|percentage|cost|discount|balance|base|rate|weight|volume|debit|credit|total|subtotal|vatbase|vatamount|vatamt|amounts)$")) return "System.Decimal";
        if (Regex.IsMatch(s, @"(amount|amt|quantity|qty|unitprice|discountpct|vatpct|vatpercent)(lcy|fcy|incl|excl|includingvat|excludingvat|inclvat|exclvat|ttc|ht)?$")) return "System.Decimal";
        return "System.String";
    }

    public static List<BuiltDataSet> BuildAll(RdlInfo info, AlReportModel? al)
    {
        var res = new List<BuiltDataSet>();
        foreach (var ds in info.DataSets) res.Add(Build(info, al, ds));
        return res;
    }

    public static BuiltDataSet Build(RdlInfo info, AlReportModel? al, RdlDataSet ds)
    {
        var b = new BuiltDataSet { Ds = ds };
        var allNames = new HashSet<string>(ds.Fields.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);

        // AL column lookup
        Dictionary<string, AlColumnModel>? colByName = null, colByKey = null;
        if (al != null)
        {
            colByName = new(StringComparer.OrdinalIgnoreCase); colByKey = new();
            foreach (var c in al.Columns) { colByName.TryAdd(c.Name, c); colByKey.TryAdd(Names.Key(c.Name), c); }
        }

        var aliasToGroup = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);
        var groups = new List<Group>();
        Group? root = null;

        // ---- AL dataitems become groups ----
        Dictionary<string, Group> alGroups = new(StringComparer.OrdinalIgnoreCase);
        if (al != null && al.DataItems.Count > 0)
        {
            var usedDi = new HashSet<string>(al.Columns.Where(c => c.DataItem != null).Select(c => c.DataItem!), StringComparer.OrdinalIgnoreCase);
            foreach (var di in al.DataItems.OrderBy(d => d.Order))
            {
                var g = new Group { Name = di.Name, Kind = KindOf(di.Name), Order = di.Order, FromAl = true };
                alGroups[di.Name] = g; groups.Add(g);
            }
            foreach (var di in al.DataItems)
                if (di.Parent != null && alGroups.TryGetValue(di.Parent, out var pg) && alGroups.TryGetValue(di.Name, out var cg) && pg != cg)
                    cg.Parent = pg;
            // root = the header-like top-level dataitem, else the first top-level real dataitem; for a reportextension the add(Header) placeholder
            var tops = groups.Where(g => g.Parent == null && !al.DataItems.First(d => d.Name == g.Name).Placeholder).ToList();
            root = tops.FirstOrDefault(g => g.Kind == GKind.Root) ?? tops.FirstOrDefault() ?? groups.FirstOrDefault(g => g.Kind == GKind.Root);
            // other header-like AL groups are aliases of the root (their children move under the root)
            if (root != null)
                foreach (var g in groups.Where(g => g != root && g.Kind == GKind.Root && g.Parent == null).ToList())
                {
                    alGroups[g.Name] = root; groups.Remove(g);
                    foreach (var c in groups.Where(c => c.Parent == g)) c.Parent = root;
                }
        }

        // ---- per-field info ----
        foreach (var f in ds.Fields)
        {
            AlColumnModel? col = null;
            if (colByName != null && !colByName.TryGetValue(f.Name, out col)) colByKey!.TryGetValue(Names.Key(f.Name), out col);
            var (core, deco) = StripDeco(f.Name);
            var fi = new FieldInfo { Rdl = f, Al = col, Source = col?.Expression };
            fi.Type = PickType(f, fi, info, allNames, col, deco);
            var maskOf = MaskTarget(f.Name, allNames);
            if (maskOf != null) { fi.IsMask = true; fi.MaskOf = maskOf; fi.Type = "System.String"; }
            if (deco is "Lbl" or "Caption" or "Label" || (deco == "Cap" && !fi.IsMask)) fi.IsCaption = true;
            if (!fi.IsCaption && col != null)
            {
                var ex = col.Expression.Trim();
                if (al!.VarTypes.TryGetValue(ex, out var vt) && vt == "Label") fi.IsCaption = true;
                else if (ex.StartsWith('\'')) fi.IsCaption = true;
            }
            if (!fi.IsCaption && Regex.IsMatch(f.Name, @"(?:Lbl|Caption)$", RegexOptions.IgnoreCase)) fi.IsCaption = true;
            var (stem, suffix) = SplitSuffix(core);
            fi.StemRaw = stem ?? core;
            fi.Stem = Names.Key(stem ?? core);
            fi.Idx = b.Fields.Count; b.Fields.Add(fi); b.ByName[f.Name] = fi;
        }

        // Fields compared with each other have the same type; the better known one decides.
        foreach (var (x, y) in info.Hints.SameType)
        {
            if (!b.ByName.TryGetValue(x, out var fx) || !b.ByName.TryGetValue(y, out var fy) || fx.Type == fy.Type) continue;
            bool Sure(FieldInfo f) => f.Rdl.ExplicitType != null || f.Al?.TypeName != null || info.Hints.Types.ContainsKey(f.Name);
            if (Sure(fx) && !Sure(fy)) fy.Type = fx.Type;
            else if (Sure(fy) && !Sure(fx)) fx.Type = fy.Type;
            else if (!Sure(fx)) fx.Type = fy.Type = fx.Type == "System.String" ? fy.Type : fx.Type;
        }

        // ---- suffix discovery ----
        var suffixFields = new Dictionary<string, List<(FieldInfo F, string Stem, string Suffix)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var fi in b.Fields)
        {
            if (fi.IsCaption && !fi.IsMask) { }
            var (core, _) = StripDeco(fi.Name);
            var (stem, suffix) = SplitSuffix(core);
            if (suffix == null) continue;
            var sk = Names.Key(suffix);
            if (sk.Length < 3 || GenericSuffix.Contains(sk) || sk.All(char.IsDigit)) continue;
            if (!suffixFields.TryGetValue(sk, out var lst)) suffixFields[sk] = lst = new();
            lst.Add((fi, Names.Key(stem!), suffix));
        }
        var groupBySuffix = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);
        foreach (var (sk, lst) in suffixFields)
        {
            int distinctStems = lst.Select(x => x.Stem).Distinct().Count();
            bool knownKind = KindOf(sk) != GKind.Other;
            // Not data items: request page filters, control numbers, and "A_B" columns whose B is a field itself.
            if (sk is "filter" or "filters" || sk.StartsWith("control") || lst.All(x => allNames.Contains(x.Suffix))) continue;
            if (lst.Count < 2 || distinctStems < 2) { if (!(knownKind && lst.Count >= 1)) continue; }
            // AL dataitem with the same key wins
            Group? g = alGroups.Values.FirstOrDefault(x => x.Key == sk);
            if (g == null && alGroups.Count > 0)
                g = alGroups.Values.Where(x => x != root && x.Key.Length >= 4 && sk.EndsWith(x.Key) && KindOf(sk) == KindOf(x.Key) && KindOf(sk) != GKind.Other).OrderByDescending(x => x.Key.Length).FirstOrDefault();
            if (g == null)
            {
                var canon = lst.GroupBy(x => x.Suffix).OrderByDescending(x => x.Count()).First().Key;
                g = new Group { Name = canon, Kind = KindOf(canon), Order = 1000 + lst.Min(x => x.F.Idx) };
                groups.Add(g);
            }
            groupBySuffix[sk] = g;
        }

        // Classic NAV names put the data item first: "Detailed_Cust__Ledg__Entry__Posting_Date_". A prefix ending at a
        // double underscore, shared by 3 fields or more and naming lines or entries, is a line data item.
        var prefixGroups = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);
        if (alGroups.Count == 0)
        {
            var candidates = new Dictionary<string, List<FieldInfo>>(StringComparer.OrdinalIgnoreCase);
            foreach (var fi in b.Fields)
            {
                if (fi.IsCaption || fi.IsMask) continue;
                for (var at = fi.Name.IndexOf("__", StringComparison.Ordinal); at > 0; at = fi.Name.IndexOf("__", at + 2, StringComparison.Ordinal))
                {
                    if (at + 2 >= fi.Name.Length) break;
                    var prefix = fi.Name[..at];
                    if (!candidates.TryGetValue(prefix, out var l)) candidates[prefix] = l = new();
                    l.Add(fi);
                }
            }
            foreach (var (prefix, list) in candidates.Where(c => c.Value.Count >= 3).OrderByDescending(c => c.Key.Length))
            {
                var k = Names.Key(prefix);
                if (!Regex.IsMatch(k, "(entry|entries|line|lines|ledg|detail)$")) continue;
                // "Detailed_Cust__Ledg" is the start of "Detailed_Cust__Ledg__Entry": the same data item.
                var longer = prefixGroups.Values.Distinct().FirstOrDefault(x => Names.Key(x.Name).StartsWith(k, StringComparison.Ordinal));
                var g = longer ?? groups.FirstOrDefault(x => x.Key == k) ?? new Group { Name = prefix.Replace("__", " ").Replace('_', ' ').Trim(), Kind = GKind.Line, Order = 900 + list.Min(x => x.Idx) };
                if (!groups.Contains(g)) groups.Add(g);
                foreach (var fi in list) prefixGroups.TryAdd(fi.Name, g);
            }
        }

        // header-like suffix groups are aliases of the root
        foreach (var (sk, g) in groupBySuffix.ToList())
        {
            if (g.Kind == GKind.Root) groupBySuffix.Remove(sk);
        }
        // a pure-inferred root
        bool alHeader = root != null;
        if (root == null)
        {
            root = new Group { Name = al != null && al.DataItems.Count > 0 ? "Header" : "Header", Kind = GKind.Root, Order = -1 };
            groups.Insert(0, root);
        }
        root.Kind = GKind.Root;
        // other root-level AL dataitems (siblings of root) stay separate trees: attach under the root, BC emits them as independent branches
        foreach (var g in groups.Where(g => g != root && g.Parent == null)) g.Parent = root;
        // header placeholders/real dataitems named header-like but not the root → alias
        foreach (var g in groups.Where(g => g != root && g.Kind == GKind.Root && g.Parent == root && !g.FromAl).ToList()) { groups.Remove(g); }

        // ---- assign fields to groups ----
        foreach (var fi in b.Fields)
        {
            Group? g = null;
            if (fi.Al?.DataItem != null && alGroups.TryGetValue(fi.Al.DataItem, out var ag)) g = ag;
            if (g == null)
            {
                var (core, _) = StripDeco(fi.Name);
                var (_, suffix) = SplitSuffix(core);
                if (suffix != null && groupBySuffix.TryGetValue(Names.Key(suffix), out var sg)) g = sg;
            }
            if (g == null && !fi.IsCaption && !fi.IsMask && prefixGroups.TryGetValue(fi.Name, out var pg)) g = pg;
            if (fi.IsCaption || fi.IsMask) g = root;
            g ??= root;
            // a placeholder dataitem (reportextension add(Header)) maps to the root when it is header-like or unknown
            fi.Group = g;
            fi.DataItem = g.Name;
            g.Fields.Add(fi);
        }

        // A column without suffix that is only used next to the columns of one data item belongs to it
        // (UnitPrice in the row showing Description_Line).
        var moved = new Dictionary<FieldInfo, Dictionary<Group, int>>();
        foreach (var row in info.RowFields)
        {
            var owner = row.Keys.Select(k => b.ByName.GetValueOrDefault(k)).Where(f => f != null && f.Group != root)
                .GroupBy(f => f!.Group).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
            if (owner == null) continue;
            foreach (var (name, refs) in row)
            {
                if (!b.ByName.TryGetValue(name, out var f) || f.Group != root || f.IsCaption || f.IsMask || f.Al?.DataItem != null) continue;
                if (!moved.TryGetValue(f, out var per)) moved[f] = per = new();
                per[owner] = per.GetValueOrDefault(owner) + refs;
            }
        }
        foreach (var (f, per) in moved)
        {
            if (per.Count != 1 || per.Values.Sum() != info.FieldRefs.GetValueOrDefault(f.Name)) continue;
            root.Fields.Remove(f);
            f.Group = per.Keys.First();
            f.DataItem = f.Group.Name;
            f.Group.Fields.Add(f);
        }

        // Stems: drop a customer affix (ABC_Name) and the data item suffix (Name_Line), keep everything else.
        var affixes = b.Fields.Select(f => AffixRx().Match(f.Name)).Where(m => m.Success).GroupBy(m => m.Value).Where(g => g.Count() >= 3).Select(g => g.Key).ToHashSet();
        foreach (var fi in b.Fields)
        {
            var name = AffixRx().Match(fi.Name) is { Success: true } am && affixes.Contains(am.Value) && fi.Name.Length > am.Length ? fi.Name[am.Length..] : fi.Name;
            var (core, _) = StripDeco(name);
            var (stem, suffix) = SplitSuffix(core);
            var isGroup = suffix != null && (groupBySuffix.ContainsKey(Names.Key(suffix)) || KindOf(suffix) != GKind.Other);
            fi.StemRaw = isGroup ? stem! : core;
            fi.Stem = Names.Key(fi.StemRaw);
        }

        // placeholders with no real parent: attach to root
        foreach (var g in groups) if (g != root && g.Parent == null) g.Parent = root;

        // ---- hierarchy refinement from RDL group expressions ----
        var fieldGroup = b.Fields.ToDictionary(f => f.Name, f => f.Group, StringComparer.OrdinalIgnoreCase);
        foreach (var tx in info.Tablixes)
        {
            if (tx.DataSet != null && !tx.DataSet.Equals(ds.Name, StringComparison.OrdinalIgnoreCase)) continue;
            Group? prev = null;
            foreach (var gf in tx.GroupFields)
            {
                if (!fieldGroup.TryGetValue(gf, out var g)) continue;
                if (g == root) { prev = root; continue; }
                if (prev != null && prev != g && g.Parent == root && !g.FromAl && prev != root && !IsAncestor(g, prev))
                    g.Parent = prev;
                prev = g;
            }
        }
        // default: assembly lines hang under the main line group
        var lines = groups.Where(g => g.Kind == GKind.Line && g.Fields.Count > 0).ToList();
        b.MainLine = lines.OrderByDescending(g => g.Fields.Count).FirstOrDefault();
        // Period labels ("September 2026") follow the entries' dates, so that "group by month" layouts show months.
        if (b.MainLine != null && !b.MainLine.FromAl)
            foreach (var fi in root.Fields.Where(f => !f.IsCaption && !f.IsMask && f.Al == null && f.Type == "System.String" && Regex.IsMatch(f.Name, "(?i)period_?name|month|mois")).ToList())
            {
                root.Fields.Remove(fi);
                fi.Group = b.MainLine;
                fi.DataItem = b.MainLine.Name;
                b.MainLine.Fields.Add(fi);
            }
        // In a ledger, a balance column not yet placed in the layout is the running balance of the entries ("BalanceLCY");
        // the copies NAV made for totals carry a _Control suffix or say what total they are.
        var ledger = b.MainLine != null && b.MainLine.Fields.Any(f => Regex.IsMatch(f.Name, "(?i)debit")) && b.MainLine.Fields.Any(f => Regex.IsMatch(f.Name, "(?i)credit"));
        if (ledger && !b.MainLine!.FromAl)
            foreach (var fi in root.Fields.Where(f => !f.IsCaption && !f.IsMask && f.Al == null && info.FieldRefs.GetValueOrDefault(f.Name) == 0
                         && Regex.IsMatch(f.Name, "(?i)balance|solde") && !Regex.IsMatch(f.Name, "(?i)control|prev|start|open|begin|total|report|general|period|end|clos|only|exclude")).ToList())
            {
                root.Fields.Remove(fi);
                fi.Group = b.MainLine;
                fi.DataItem = b.MainLine.Name;
                b.MainLine.Fields.Add(fi);
            }
        foreach (var g in groups.Where(g => g.Kind == GKind.AssemblyLine && g.Parent == root && !g.FromAl))
            if (b.MainLine != null && b.MainLine != g) g.Parent = b.MainLine;

        // ---- finalize tree ----
        foreach (var g in groups) g.Children.Clear();
        foreach (var g in groups.Where(g => g != root && g.Parent != null)) g.Parent!.Children.Add(g);
        foreach (var g in groups) g.Children.Sort((x, y) => ChildRank(x).CompareTo(ChildRank(y)) is var c && c != 0 ? c : x.Order.CompareTo(y.Order));
        b.Root = root; b.Groups = groups.Where(g => g == root || g.Fields.Count > 0 || g.Children.Any()).ToList();

        // ---- flat mode (no detail groups with fields) ----
        bool anyDetail = groups.Any(g => g != root && g.Fields.Count > 0);
        if (!anyDetail)
        {
            b.FlatMode = true;
            foreach (var fi in b.Fields)
            {
                info.Usage.TryGetValue(fi.Name, out var u);
                bool inTablix = u != null && !u.UsedOutsideTablix && !u.InPageArea;
                // A layout still being drawn has no table yet: fields named like ledger or line columns vary anyway,
                // so that a preview shows several dates, amounts and groups.
                bool unused = u == null || !u.UsedOutsideTablix && !u.InPageArea && !inTablix;
                fi.Varies = (inTablix || unused && LineLike().IsMatch(fi.Name)) && !fi.IsCaption && !fi.IsMask && ds.Fields.Count > 0;
                if (fi.Varies) fi.DataItem = "Line";
            }
            // constants that follow the varying ones (formatted pairs) stay constant
        }
        return b;
    }

    static bool IsAncestor(Group anc, Group g) { for (var p = g.Parent; p != null; p = p.Parent) if (p == anc) return true; return false; }

    static int ChildRank(Group g) => g.FromAl ? 0 : g.Kind switch
    {
        GKind.Line => 1, GKind.AssemblyLine => 2, GKind.ShipmentLine => 3, GKind.VatAmountLine => 4, GKind.VatClauseLine => 5,
        GKind.ReportTotalsLine => 6, GKind.UsReportTotalsLine => 7, GKind.LineFee => 8, GKind.PaymentReporting => 9,
        GKind.LeftHeader => 10, GKind.RightHeader => 11, GKind.LetterText => 12, GKind.Totals => 13, _ => 5
    };

    /// <summary>If <paramref name="name"/> is a number-format mask column (X + Format) return the value field.</summary>
    static string? MaskTarget(string name, HashSet<string> all)
    {
        foreach (var suf in new[] { "AutoFormat", "Format", "_Format" })
        {
            if (name.Length > suf.Length && name.EndsWith(suf, StringComparison.Ordinal))
            {
                var baseName = name[..^suf.Length];
                if (all.Contains(baseName)) return baseName;
            }
        }
        if (Regex.IsMatch(name, @"(AutoFormat|Format)$") && name.Length > 6)
        {
            // value field may be hidden behind a suffix: X_LineFormat <-> X_Line
            var b = Regex.Replace(name, @"(AutoFormat|Format)$", "");
            if (all.Contains(b)) return b;
            return b.Length > 0 ? "?" : null;   // a mask whose value column is not in the dataset (still a mask)
        }
        return null;
    }
}
