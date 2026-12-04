using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace RdlcStudio.Data;

internal sealed class RdlField
{
    public string DataSet = "";
    public string Name = "";
    public string DataField = "";
    public string? ExplicitType;
}

internal sealed class RdlDataSet
{
    public string Name = "";
    public List<RdlField> Fields = new();
}

internal sealed class RdlParam
{
    public string Name = "";
    public string DataType = "String";
    public string? DefaultValue;
    public string? Prompt;
}

internal sealed class RdlTablix
{
    public string Name = "";
    public string? DataSet;
    public List<FilterSpec> Filters = new();          // tablix level
    public List<string> GroupFields = new();          // fields used in group expressions, in document order
    public HashSet<string> Fields = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>A Filters container (tablix, group or member) with the specs that apply to its rows (own + enclosing).</summary>
internal sealed class RdlFilterUnit
{
    public string Owner = "";
    public string? DataSet;
    public bool TablixLevel;
    public List<FilterSpec> Specs = new();
}

/// <summary>Per-field hints gathered from expressions.</summary>
internal sealed class FieldUsage
{
    public string? FilterType;         // Boolean | Integer | Float | DateTime
    public bool Image, Base64;
    public bool Sum, Numeric, NumericCompare, IntCompare, Bool, Str, Date, FormatMaskNumeric;
    public bool UsedOutsideTablix, InPageArea;
    /// <summary>A group key: a scalar, never a picture whatever its name says.</summary>
    public bool Grouped;
    /// <summary>A Hidden expression shows something when the flag is true (or false): sample data should show it.</summary>
    public bool ShowsWhenTrue, ShowsWhenFalse;
    public int TablixCount;
}

internal sealed class RdlInfo
{
    public TypeHintSet Hints = TypeHintSet.Empty;
    /// <summary>Per table row: field → number of references (nested tables excluded).</summary>
    public readonly List<Dictionary<string, int>> RowFields = new();
    /// <summary>Number of references of each field in the whole layout.</summary>
    public readonly Dictionary<string, int> FieldRefs = new(StringComparer.OrdinalIgnoreCase);
    public List<RdlDataSet> DataSets = new();
    public List<RdlParam> Parameters = new();
    public List<RdlTablix> Tablixes = new();
    public List<RdlFilterUnit> Units = new();
    public Dictionary<string, FieldUsage> Usage = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> LiteralTexts = new();       // static text values (language guess)
    public HashSet<string> ParamRefs = new(StringComparer.OrdinalIgnoreCase);
    public string TextSample = "";

    public FieldUsage U(string field)
    {
        if (!Usage.TryGetValue(field, out var u)) Usage[field] = u = new FieldUsage();
        return u;
    }
}

internal static partial class RdlReader
{
    static readonly XNamespace Rd = "http://schemas.microsoft.com/SQLServer/reporting/reportdesigner";

    [GeneratedRegex(@"Fields!(\w+)\.", RegexOptions.IgnoreCase)]
    private static partial Regex FieldRef();
    [GeneratedRegex(@"Parameters!(\w+)\.", RegexOptions.IgnoreCase)]
    private static partial Regex ParamRef();

    static bool Is(XElement e, string n) => e.Name.LocalName == n;

    [GeneratedRegex(@"Fields!(\w+)\.", RegexOptions.IgnoreCase)]
    private static partial Regex AnyField();

    static void CollectRowFields(XElement root, RdlInfo info)
    {
        void Scan(XElement e, Dictionary<string, int>? row)
        {
            foreach (var c in e.Elements())
            {
                if (Is(c, "TablixRow"))
                {
                    var r = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    info.RowFields.Add(r);
                    Scan(c, r);
                }
                else if (Is(c, "Tablix")) Scan(c, null);
                else if (c.HasElements) Scan(c, row);
                else if (c.Value.Contains("Fields!", StringComparison.OrdinalIgnoreCase))
                {
                    var totals = AggregateSpans(c.Value);
                    foreach (Match m in AnyField().Matches(c.Value))
                    {
                        var f = m.Groups[1].Value;
                        info.FieldRefs[f] = info.FieldRefs.GetValueOrDefault(f) + 1;
                        // Sum(Fields!Debit.Value) in a customer's header row says nothing about which record the row shows.
                        if (row != null && !totals.Any(s => m.Index > s.Start && m.Index < s.End)) row[f] = row.GetValueOrDefault(f) + 1;
                    }
                }
            }
        }
        Scan(root, null);
    }

    [GeneratedRegex(@"\b(Sum|First|Last|Max|Min|Count|CountDistinct|CountRows|Avg|RunningValue|Aggregate|StDev|StDevP|Var|VarP|Previous|Lookup|LookupSet|MultiLookup)\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex AggregateCall();

    /// <summary>Text spans inside aggregate calls, from the opening to the matching closing parenthesis.</summary>
    static List<(int Start, int End)> AggregateSpans(string expr)
    {
        var spans = new List<(int, int)>();
        foreach (Match m in AggregateCall().Matches(expr))
        {
            int depth = 0, i = m.Index + m.Length - 1;
            var quoted = false;
            for (; i < expr.Length; i++)
            {
                if (expr[i] == '"') quoted = !quoted;
                else if (quoted) continue;
                else if (expr[i] == '(') depth++;
                else if (expr[i] == ')' && --depth == 0) break;
            }
            spans.Add((m.Index, i));
        }
        return spans;
    }

    public static RdlInfo Parse(string xml)
    {
        var info = new RdlInfo();
        XDocument doc;
        try { doc = XDocument.Parse(xml.TrimStart('﻿', ' ', '\r', '\n', '\t')); }
        catch { return info; }
        var root = doc.Root;
        if (root == null) return info;
        info.Hints = ReportData.TypeHintSource?.Invoke(xml) ?? info.Hints;
        CollectRowFields(root, info);
        var missingFields = info.FieldRefs.Keys.ToList();

        foreach (var dsEl in root.Descendants().Where(e => Is(e, "DataSet") && e.Parent != null && Is(e.Parent, "DataSets")))
        {
            var ds = new RdlDataSet { Name = (string?)dsEl.Attribute("Name") ?? "DataSet_Result" };
            var fields = dsEl.Elements().FirstOrDefault(e => Is(e, "Fields"));
            if (fields != null)
                foreach (var f in fields.Elements().Where(e => Is(e, "Field")))
                {
                    var name = (string?)f.Attribute("Name") ?? "";
                    if (name.Length == 0) continue;
                    var df = f.Elements().FirstOrDefault(e => Is(e, "DataField"))?.Value;
                    var tn = f.Elements().FirstOrDefault(e => e.Name.LocalName == "TypeName")?.Value;
                    ds.Fields.Add(new RdlField
                    {
                        DataSet = ds.Name, Name = name,
                        DataField = string.IsNullOrWhiteSpace(df) ? name : df.Trim(),
                        ExplicitType = string.IsNullOrWhiteSpace(tn) ? null : NormalizeTypeName(tn.Trim())
                    });
                }
            info.DataSets.Add(ds);
        }
        // BC rewrites the dataset from AL when it compiles: a layout on disk may use columns its own dataset lacks.
        if (info.DataSets.Count > 0)
        {
            var known = info.DataSets.SelectMany(d => d.Fields).Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var n in missingFields.Where(n => !known.Contains(n)))
                info.DataSets[0].Fields.Add(new RdlField { DataSet = info.DataSets[0].Name, Name = n, DataField = n });
        }
        var defaultDs = info.DataSets.FirstOrDefault()?.Name;

        foreach (var p in root.Descendants().Where(e => Is(e, "ReportParameter") && e.Parent != null && Is(e.Parent, "ReportParameters")))
        {
            info.Parameters.Add(new RdlParam
            {
                Name = (string?)p.Attribute("Name") ?? "",
                DataType = p.Elements().FirstOrDefault(e => Is(e, "DataType"))?.Value ?? "String",
                Prompt = p.Elements().FirstOrDefault(e => Is(e, "Prompt"))?.Value,
                DefaultValue = p.Descendants().FirstOrDefault(e => Is(e, "Value") && e.Parent != null && Is(e.Parent, "Values") && e.Ancestors().Any(a => Is(a, "DefaultValue")))?.Value
            });
        }

        var sb = new System.Text.StringBuilder();
        Visit(root, info, new Ctx { DefaultDs = defaultDs }, sb);
        info.TextSample = sb.ToString();
        return info;
    }

    public static string NormalizeTypeName(string t)
    {
        var l = t.ToLowerInvariant().Replace("system.", "");
        return l switch
        {
            "string" => "System.String",
            "decimal" or "double" or "single" or "float" => "System.Decimal",
            "int32" or "int" or "int16" or "uint16" or "uint32" or "byte" => "System.Int32",
            "int64" or "uint64" => "System.Int64",
            "boolean" or "bool" => "System.Boolean",
            "datetime" or "datetimeoffset" or "date" => "System.DateTime",
            "byte[]" => "System.Byte[]",
            _ => "System.String"
        };
    }

    sealed class Ctx
    {
        public string? DefaultDs;
        public RdlTablix? Tablix;
        public bool InPage;
        public List<FilterSpec> Inherited = new();
        public bool InGroupExpr;
        public string? InheritedDs;
    }

    static void Visit(XElement e, RdlInfo info, Ctx ctx, System.Text.StringBuilder sb)
    {
        var name = e.Name.LocalName;
        var c = ctx;
        switch (name)
        {
            case "DataSets": return;
            case "ReportParameters": return;
            case "EmbeddedImages": return;
            case "PageHeader" or "PageFooter":
                c = new Ctx { DefaultDs = ctx.DefaultDs, Tablix = ctx.Tablix, InPage = true, Inherited = ctx.Inherited, InheritedDs = ctx.InheritedDs };
                break;
            case "Tablix":
            {
                var tx = new RdlTablix { Name = (string?)e.Attribute("Name") ?? "Tablix" };
                var dsn = e.Elements().FirstOrDefault(x => Is(x, "DataSetName"))?.Value;
                tx.DataSet = !string.IsNullOrWhiteSpace(dsn) ? dsn : ctx.InheritedDs ?? ctx.DefaultDs;
                c = new Ctx { DefaultDs = ctx.DefaultDs, Tablix = tx, InPage = ctx.InPage, Inherited = ctx.Inherited, InheritedDs = tx.DataSet };
                // tablix-level filters
                var fe = e.Elements().FirstOrDefault(x => Is(x, "Filters"));
                var own = ParseFilters(fe, info);
                tx.Filters.AddRange(own);
                if (ctx.Tablix != null) ctx.Tablix.Fields.UnionWith(Array.Empty<string>());
                info.Tablixes.Add(tx);
                var all = new List<FilterSpec>(ctx.Inherited);
                all.AddRange(own);
                c.Inherited = all;
                if (own.Count > 0)
                    info.Units.Add(new RdlFilterUnit { Owner = tx.Name, DataSet = tx.DataSet, TablixLevel = true, Specs = all });
                foreach (var ch in e.Elements())
                {
                    if (Is(ch, "Filters")) continue;
                    Visit(ch, info, c, sb);
                }
                // nested tablix fields flow into the parent tablix
                return;
            }
            case "Filters":
            {
                // group / member / chart level filters: record a unit with inherited specs
                var own = ParseFilters(e, info);
                if (own.Count > 0 && ctx.Tablix != null && e.Parent != null && !Is(e.Parent, "Tablix"))
                {
                    var all = new List<FilterSpec>(ctx.Inherited);
                    all.AddRange(own);
                    info.Units.Add(new RdlFilterUnit { Owner = ctx.Tablix.Name, DataSet = ctx.Tablix.DataSet, TablixLevel = false, Specs = all });
                }
                foreach (var f in e.Descendants()) Collect(f, info, ctx);
                return;
            }
            case "Group":
            {
                var specs = ParseFilters(e.Elements().FirstOrDefault(x => Is(x, "Filters")), info);
                if (specs.Count > 0)
                {
                    var all = new List<FilterSpec>(ctx.Inherited);
                    all.AddRange(specs);
                    c = new Ctx { DefaultDs = ctx.DefaultDs, Tablix = ctx.Tablix, InPage = ctx.InPage, Inherited = ctx.Inherited, InheritedDs = ctx.InheritedDs };
                    if (ctx.Tablix != null)
                        info.Units.Add(new RdlFilterUnit { Owner = ctx.Tablix.Name, DataSet = ctx.Tablix.DataSet, TablixLevel = false, Specs = all });
                }
                break;
            }
            case "GroupExpression":
                if (ctx.Tablix != null)
                    foreach (Match m in FieldRef().Matches(e.Value))
                    {
                        info.U(m.Groups[1].Value).Grouped = true;
                        if (!ctx.Tablix.GroupFields.Contains(m.Groups[1].Value, StringComparer.OrdinalIgnoreCase))
                            ctx.Tablix.GroupFields.Add(m.Groups[1].Value);
                    }
                break;
        }

        if (!e.HasElements)
        {
            Collect(e, info, ctx);
            return;
        }
        // Image with Database source
        if (name == "Image")
        {
            var src = e.Elements().FirstOrDefault(x => Is(x, "Source"))?.Value;
            if (string.Equals(src, "Database", StringComparison.OrdinalIgnoreCase))
            {
                var v = e.Elements().FirstOrDefault(x => Is(x, "Value"))?.Value ?? "";
                foreach (Match m in FieldRef().Matches(v)) info.U(m.Groups[1].Value).Image = true;
            }
        }
        foreach (var ch in e.Elements()) Visit(ch, info, c, sb);
    }

    // =Fields!X.Value | =Not Fields!X.Value | =IIF(Fields!X.Value [= TRUE|FALSE], TRUE|FALSE, FALSE|TRUE), Max/First around the field allowed.
    const string Flag = @"(?:(?:Max|Min|First|Last)\(\s*)?Fields!(\w+)\.Value\s*\)?";
    [GeneratedRegex(@"^=\s*(not\s*)?\(?\s*" + Flag + @"\s*\)?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex HiddenFlag();
    [GeneratedRegex(@"^=\s*iif\(\s*" + Flag + @"\s*(?:=\s*(true|false)\s*)?,\s*(true|false)\s*,\s*(true|false)\s*\)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex HiddenIif();

    /// <summary>Which value of a flag makes a hidden-by-flag part visible.</summary>
    static void Visibility(string text, RdlInfo info)
    {
        bool? hiddenWhenTrue = null;
        string? field = null;
        if (HiddenFlag().Match(text.Trim()) is { Success: true } a)
        {
            field = a.Groups[2].Value;
            hiddenWhenTrue = !a.Groups[1].Success;
        }
        else if (HiddenIif().Match(text.Trim()) is { Success: true } b && !b.Groups[3].Value.Equals(b.Groups[4].Value, StringComparison.OrdinalIgnoreCase))
        {
            field = b.Groups[1].Value;
            var test = !b.Groups[2].Success || b.Groups[2].Value.Equals("true", StringComparison.OrdinalIgnoreCase);
            var hiddenIfTest = b.Groups[3].Value.Equals("true", StringComparison.OrdinalIgnoreCase);
            hiddenWhenTrue = test == hiddenIfTest;
        }
        if (field == null || hiddenWhenTrue == null) return;
        var u = info.U(field);
        u.Bool = true; // decides Hidden on its own: a Boolean whatever its name says
        if (hiddenWhenTrue.Value) u.ShowsWhenFalse = true;
        else u.ShowsWhenTrue = true;
    }

    static void Collect(XElement leaf, RdlInfo info, Ctx ctx)
    {
        var text = leaf.Value;
        if (text.Length == 0) return;
        var tag = leaf.Name.LocalName;
        if (text.IndexOf("Fields!", StringComparison.OrdinalIgnoreCase) < 0)
        {
            if (tag == "Value" && text.Length < 200 && !text.StartsWith('=')) info.LiteralTexts.Add(text);
            if (tag == "Value" || tag == "Hidden")
                foreach (Match m in ParamRef().Matches(text)) info.ParamRefs.Add(m.Groups[1].Value);
            return;
        }
        foreach (Match m in ParamRef().Matches(text)) info.ParamRefs.Add(m.Groups[1].Value);
        if (tag == "Hidden") Visibility(text, info);
        var matches = FieldRef().Matches(text);
        foreach (Match m in matches)
        {
            var f = m.Groups[1].Value;
            var u = info.U(f);
            if (ctx.Tablix != null) ctx.Tablix.Fields.Add(f); else u.UsedOutsideTablix = true;
            if (ctx.InPage) u.InPageArea = true;
        }
        if (tag == "FilterExpression" || tag == "FilterValue") return;  // handled by ParseFilters
        ExprHints.Analyze(text, info);
    }

    [ThreadStatic] static RdlInfo? _cur;

    public static List<FilterSpec> ParseFilters(XElement? filters)
    {
        var list = new List<FilterSpec>();
        if (filters == null) return list;
        foreach (var f in filters.Elements().Where(x => Is(x, "Filter")))
        {
            var spec = FilterSpec.FromElement(f);
            if (spec != null) list.Add(spec);
            // field references inside any filter expression still count as usage
        }
        return list;
    }

    static List<FilterSpec> ParseFilters(XElement? filters, RdlInfo info)
    {
        var l = ParseFilters(filters);
        foreach (var s in l)
        {
            if (s.Transform != FilterSpec.Xf.Direct) continue;
            var t = s.DataType?.ToLowerInvariant() switch
            {
                "boolean" => "System.Boolean", "integer" => "System.Int32", "float" => "System.Decimal", "datetime" => "System.DateTime", _ => null
            };
            if (t != null) info.U(s.Field).FilterType ??= t;
        }
        return l;
    }
}

/// <summary>Type hints extracted from VB expressions.</summary>
internal static partial class ExprHints
{
    [GeneratedRegex(@"Convert\.ToBase64String\s*\(\s*Fields!(\w+)\.Value", RegexOptions.IgnoreCase)]
    private static partial Regex B64();
    [GeneratedRegex(@"\b(?:Sum|Avg|StDev|Var)\s*\(\s*(?:CDec\s*\(|CDbl\s*\(|Round\s*\()?\s*Fields!(\w+)\.Value", RegexOptions.IgnoreCase)]
    private static partial Regex Agg();
    [GeneratedRegex(@"\b(?:CDec|CDbl|CSng|Round|FormatNumber|FormatCurrency|FormatPercent|Abs|Fix|Int)\s*\(\s*Fields!(\w+)\.Value", RegexOptions.IgnoreCase)]
    private static partial Regex NumFn();
    [GeneratedRegex(@"\b(?:CDate|FormatDateTime|Year|Month|Day|Weekday|MonthName|DateAdd|DateDiff|DatePart)\s*\([^()]*?Fields!(\w+)\.Value", RegexOptions.IgnoreCase)]
    private static partial Regex DateFn();
    [GeneratedRegex(@"\bFormat\s*\(\s*Fields!(\w+)\.Value\s*,\s*""([^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex FormatFn();
    [GeneratedRegex(@"Fields!(\w+)\.Value\s*(?:<>|>=|<=|=|>|<)\s*(?:True|False)\b", RegexOptions.IgnoreCase)]
    private static partial Regex BoolCmp();
    [GeneratedRegex(@"\bNot\s+Fields!(\w+)\.Value\b(?!\s*(?:=|<|>))", RegexOptions.IgnoreCase)]
    private static partial Regex NotF();
    [GeneratedRegex(@"\bI[Ii][Ff]\s*\(\s*Fields!(\w+)\.Value\s*,", RegexOptions.IgnoreCase)]
    private static partial Regex IifDirect();
    [GeneratedRegex(@"Fields!(\w+)\.Value\s*(?:<>|>=|<=|=|>|<)\s*-?\d+(?:\.\d+)?(?![\w.""])", RegexOptions.IgnoreCase)]
    private static partial Regex NumCmp();
    [GeneratedRegex(@"-?\d+(?:\.\d+)?\s*(?:<>|>=|<=|=|>|<)\s*Fields!(\w+)\.Value", RegexOptions.IgnoreCase)]
    private static partial Regex NumCmpRev();
    [GeneratedRegex(@"Fields!(\w+)\.Value\s*(?:<>|=)\s*""", RegexOptions.IgnoreCase)]
    private static partial Regex StrCmp();
    [GeneratedRegex(@"\b(?:Len|Left|Right|Mid|Trim|LTrim|RTrim|UCase|LCase|Replace|InStr|StrConv|Split|Join)\s*\(\s*Fields!(\w+)\.Value", RegexOptions.IgnoreCase)]
    private static partial Regex StrFn();
    [GeneratedRegex(@"Fields!(\w+)\.Value\s*[*/]|[*/]\s*(?:Fields!\w+\.Value\s*[*/]\s*)?Fields!(\w+)\.Value", RegexOptions.IgnoreCase)]
    private static partial Regex Arith();

    // A field (possibly aggregated) that is itself an operand of And/Or/Not/IIf is a boolean.
    private const string BoolOperand = @"(?:(?:Max|Min|First|Last|CBool)\s*\(\s*)?Fields!(\w+)\.Value(?:\s*,\s*""\w*"")?\s*\)?";
    [GeneratedRegex(@"(?:^\s*=\s*\(*|[(,]\s*|\b(?:And|Or|AndAlso|OrElse|Xor|Not)\s*\(*\s*)" + BoolOperand + @"\s*\)*\s+(?:And|Or|AndAlso|OrElse|Xor)\b", RegexOptions.IgnoreCase)]
    private static partial Regex BoolLeft();
    [GeneratedRegex(@"\b(?:And|Or|AndAlso|OrElse|Xor|Not)[\s(]+" + BoolOperand + @"\s*(?=[,)]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex BoolRight();

    static bool C(string t, string needle) => t.Contains(needle, StringComparison.OrdinalIgnoreCase);

    public static void Analyze(string text, RdlInfo info)
    {
        // cheap substring pre-filters: most expressions are a plain =Fields!X.Value and need no regex at all
        bool hasParen = text.IndexOf('(') >= 0;
        if (C(text, "Base64")) foreach (Match m in B64().Matches(text)) { var u = info.U(m.Groups[1].Value); u.Base64 = true; u.Image = true; }
        if (hasParen && (C(text, "Sum") || C(text, "Avg") || C(text, "StDev") || C(text, "Var")))
            foreach (Match m in Agg().Matches(text)) info.U(m.Groups[1].Value).Sum = true;
        if (hasParen && (C(text, "CDec") || C(text, "CDbl") || C(text, "CSng") || C(text, "Round") || C(text, "FormatNumber") || C(text, "FormatCurrency") || C(text, "FormatPercent") || C(text, "Abs(") || C(text, "Fix(") || C(text, "Int(")))
            foreach (Match m in NumFn().Matches(text)) info.U(m.Groups[1].Value).Numeric = true;
        if (hasParen && (C(text, "Date") || C(text, "Year") || C(text, "Month") || C(text, "Day") || C(text, "Weekday")))
            foreach (Match m in DateFn().Matches(text)) info.U(m.Groups[1].Value).Date = true;
        if (hasParen && C(text, "Format"))
            foreach (Match m in FormatFn().Matches(text))
            {
                var u = info.U(m.Groups[1].Value);
                var mask = m.Groups[2].Value;
                if (Regex.IsMatch(mask, @"[dMyHhs]{2,}|yy|dd|MM") && !Regex.IsMatch(mask, @"^[#0,.% ]+$")) u.Date = true;
                else if (Regex.IsMatch(mask, @"^[#0,.%\- ]+$") && mask.Contains('0') || mask.Contains('#')) u.FormatMaskNumeric = true;
            }
        if (C(text, "True") || C(text, "False")) foreach (Match m in BoolCmp().Matches(text)) info.U(m.Groups[1].Value).Bool = true;
        if (C(text, "Not ")) foreach (Match m in NotF().Matches(text)) info.U(m.Groups[1].Value).Bool = true;
        if (C(text, "And") || C(text, "Or") || C(text, "Not") || C(text, "Xor"))
        {
            foreach (Match m in BoolLeft().Matches(text)) info.U(m.Groups[1].Value).Bool = true;
            foreach (Match m in BoolRight().Matches(text)) info.U(m.Groups[1].Value).Bool = true;
        }
        if (hasParen && C(text, "IIF")) foreach (Match m in IifDirect().Matches(text)) info.U(m.Groups[1].Value).Bool = true;
        if (text.IndexOfAny(new[] { '<', '>', '=' }) >= 0)
        {
            foreach (Match m in NumCmp().Matches(text)) MarkNumCmp(info, m.Groups[1].Value, m.Value);
            foreach (Match m in NumCmpRev().Matches(text)) MarkNumCmp(info, m.Groups[1].Value, m.Value);
            if (text.IndexOf('"') >= 0) foreach (Match m in StrCmp().Matches(text)) info.U(m.Groups[1].Value).Str = true;
        }
        if (hasParen && (C(text, "Len(") || C(text, "Left(") || C(text, "Right(") || C(text, "Mid(") || C(text, "Trim(") || C(text, "UCase(") || C(text, "LCase(") || C(text, "Replace(") || C(text, "InStr(") || C(text, "StrConv(") || C(text, "Split(") || C(text, "Join(")))
            foreach (Match m in StrFn().Matches(text)) info.U(m.Groups[1].Value).Str = true;
        if (text.IndexOf('*') >= 0 || text.IndexOf('/') >= 0)
            foreach (Match m in Arith().Matches(text))
                for (int g = 1; g <= 2; g++) if (m.Groups[g].Success) info.U(m.Groups[g].Value).Numeric = true;
    }

    static void MarkNumCmp(RdlInfo info, string field, string snippet)
    {
        var u = info.U(field);
        u.NumericCompare = true;
        if (!Regex.IsMatch(snippet, @"\d+\.\d+")) u.IntCompare = true;
    }
}

/// <summary>A simple Tablix/Group filter that can be evaluated against a row and satisfied by a candidate value.</summary>
internal sealed class FilterSpec
{
    public enum Xf { Direct, Str, Len, IsNothing }
    public string Field = "";
    public Xf Transform;
    public string Operator = "Equal";
    public string? DataType;                // Boolean | Integer | Float | DateTime | String | null
    public List<string> Values = new();

    static readonly Regex DirectRx = new(@"^=?\s*(?:fields!(\w+)\.value)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex StrRx = new(@"^=?\s*(?:cstr|microsoft\.visualbasic\.conversion\.cstr)\s*\(\s*fields!(\w+)\.value\s*\)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex LenRx = new(@"^=?\s*(?:cstr\s*\(\s*)?(?:microsoft\.visualbasic\.strings\.len|len)\s*\(\s*(?:cstr\s*\(\s*)?fields!(\w+)\.value\s*\)?\s*\)\s*\)?\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex NothingRx = new(@"^=?\s*isnothing\s*\(\s*fields!(\w+)\.value\s*\)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static FilterSpec? FromElement(XElement f)
    {
        var expr = f.Elements().FirstOrDefault(x => x.Name.LocalName == "FilterExpression")?.Value?.Trim() ?? "";
        var op = f.Elements().FirstOrDefault(x => x.Name.LocalName == "Operator")?.Value?.Trim() ?? "Equal";
        var vals = f.Elements().FirstOrDefault(x => x.Name.LocalName == "FilterValues")?.Elements().Where(x => x.Name.LocalName == "FilterValue").ToList() ?? new();
        var spec = new FilterSpec { Operator = op };
        Match m;
        if ((m = DirectRx.Match(expr)).Success) { spec.Field = m.Groups[1].Value; spec.Transform = Xf.Direct; }
        else if ((m = StrRx.Match(expr)).Success) { spec.Field = m.Groups[1].Value; spec.Transform = Xf.Str; }
        else if ((m = LenRx.Match(expr)).Success) { spec.Field = m.Groups[1].Value; spec.Transform = Xf.Len; }
        else if ((m = NothingRx.Match(expr)).Success) { spec.Field = m.Groups[1].Value; spec.Transform = Xf.IsNothing; }
        else return null;
        foreach (var v in vals)
        {
            var t = v.Value.Trim();
            if (t.StartsWith('='))
            {
                var inner = t.Substring(1).Trim();
                if (inner.Length >= 2 && inner[0] == '"' && inner[^1] == '"') t = inner[1..^1].Replace("\"\"", "\"");
                else if (Regex.IsMatch(inner, @"^-?\d+(\.\d+)?$") || inner.Equals("true", StringComparison.OrdinalIgnoreCase) || inner.Equals("false", StringComparison.OrdinalIgnoreCase)) t = inner;
                else return null;   // parameter / complex expression value
            }
            spec.Values.Add(v.Value.Trim().StartsWith('=') ? t : v.Value);
            spec.DataType ??= (string?)v.Attribute("DataType");
        }
        if (op is "TopN" or "BottomN" or "TopPercent" or "BottomPercent" or "Like") return null;
        if (spec.Values.Count == 0) return null;
        return spec;
    }

    static bool TryBool(string s, out bool b)
    {
        var t = s.Trim().ToLowerInvariant();
        if (t is "true" or "1" or "yes" or "oui") { b = true; return true; }
        if (t is "false" or "0" or "no" or "non" or "") { b = false; return true; }
        b = false; return false;
    }

    /// <summary>Evaluate the filter against the raw cell value of <see cref="Field"/>.</summary>
    public bool Eval(object? v)
    {
        switch (Transform)
        {
            case Xf.IsNothing:
            {
                var isNothing = v == null;
                return Cmp(isNothing ? 1m : 0m, Values.Select(x => TryBool(x, out var b) && b ? 1m : 0m).ToList(), Operator);
            }
            case Xf.Len:
            {
                decimal len = v == null ? 0 : (v is string s ? s.Length : Convert.ToString(v, CultureInfo.InvariantCulture)!.Length);
                return CmpNum(len, Values);
            }
            case Xf.Str:
            {
                var s = v switch { null => "", string x => x, bool b => b ? "True" : "False", IFormattable f => f.ToString(null, CultureInfo.InvariantCulture), _ => v.ToString() ?? "" };
                return CmpStr(s, Values);
            }
        }
        // Direct
        var dt = DataType?.ToLowerInvariant();
        if (v is bool bv || dt == "boolean")
        {
            bool val = v is bool bb ? bb : v is string vs ? (TryBool(vs, out var pb) && pb) : false;
            var vals = Values.Select(x => TryBool(x, out var b) && b ? 1m : 0m).ToList();
            return Cmp(val ? 1m : 0m, vals, Operator);
        }
        if (v is DateTime d)
        {
            var vals = Values.Select(x => DateTime.TryParse(x, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dd) ? (decimal)dd.Ticks : 0m).ToList();
            return Cmp(d.Ticks, vals, Operator);
        }
        if (v is int or long or decimal or double or float or short or byte || dt is "integer" or "float")
        {
            if (v == null) return Operator == "NotEqual";
            if (v is string vs2 && !decimal.TryParse(vs2, NumberStyles.Any, CultureInfo.InvariantCulture, out _)) return CmpStr(vs2, Values);
            var n = v is string s2 ? decimal.Parse(s2, NumberStyles.Any, CultureInfo.InvariantCulture) : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
            return CmpNum(n, Values);
        }
        if (v == null) return Operator is "NotEqual" || (Operator is "Equal" && Values.All(x => x.Length == 0));
        var str = v as string ?? Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
        // string value compared to numeric literal (e.g. " " vs 0)
        return CmpStr(str, Values);
    }

    bool CmpNum(decimal n, List<string> vals)
    {
        var nums = vals.Select(x => decimal.TryParse(x, NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : 0m).ToList();
        return Cmp(n, nums, Operator);
    }

    bool CmpStr(string s, List<string> vals)
    {
        switch (Operator)
        {
            case "Equal": return vals.Count > 0 && string.Equals(s, vals[0], StringComparison.Ordinal);
            case "NotEqual": return vals.Count == 0 || !string.Equals(s, vals[0], StringComparison.Ordinal);
            case "In": return vals.Contains(s);
            case "Between": return vals.Count >= 2 && string.CompareOrdinal(s, vals[0]) >= 0 && string.CompareOrdinal(s, vals[1]) <= 0;
        }
        // numeric ops on strings that look numeric
        if (decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var n)) return CmpNum(n, vals);
        var c = vals.Count == 0 ? 1 : string.CompareOrdinal(s, vals[0]);
        return Operator switch
        {
            "GreaterThan" => c > 0, "GreaterThanOrEqual" => c >= 0, "LessThan" => c < 0, "LessThanOrEqual" => c <= 0, _ => false
        };
    }

    static bool Cmp(decimal x, List<decimal> vals, string op)
    {
        if (vals.Count == 0) return true;
        var a = vals[0];
        return op switch
        {
            "Equal" => x == a,
            "NotEqual" => x != a,
            "GreaterThan" => x > a,
            "GreaterThanOrEqual" => x >= a,
            "LessThan" => x < a,
            "LessThanOrEqual" => x <= a,
            "In" => vals.Contains(x),
            "Between" => vals.Count >= 2 && x >= vals[0] && x <= vals[1],
            _ => true
        };
    }

    /// <summary>Candidate values (typed per <paramref name="type"/>) that satisfy this filter.</summary>
    public IEnumerable<object?> Candidates(string type)
    {
        string V0 = Values.Count > 0 ? Values[0] : "";
        decimal.TryParse(V0, NumberStyles.Any, CultureInfo.InvariantCulture, out var n0);
        decimal n1 = n0;
        if (Values.Count > 1) decimal.TryParse(Values[1], NumberStyles.Any, CultureInfo.InvariantCulture, out n1);

        if (Transform == Xf.IsNothing)
        {
            var wantNothing = TryBool(V0, out var b) && b;
            if (Operator == "NotEqual") wantNothing = !wantNothing;
            if (wantNothing) yield return null; else { yield return Default(type, 1); }
            yield break;
        }
        if (Transform == Xf.Len)
        {
            // want len op N
            var n = (int)n0;
            bool nonEmpty = Operator switch { "Equal" => n > 0, "NotEqual" => n == 0, "GreaterThan" => true, "GreaterThanOrEqual" => n > 0, "LessThan" => false, "LessThanOrEqual" => false, _ => true };
            if (!nonEmpty) { yield return type == "System.String" ? "" : null; yield break; }
            yield return Default(type, Math.Max(1, Operator == "Equal" ? n : 1));
            yield break;
        }

        switch (type)
        {
            case "System.Boolean":
            {
                bool tgt = TryBool(V0, out var bb) && bb;
                yield return Operator == "NotEqual" ? !tgt : tgt;
                yield break;
            }
            case "System.Int32" or "System.Int64" or "System.Decimal":
            {
                IEnumerable<decimal> cands = Operator switch
                {
                    "Equal" or "In" => Values.Select(x => decimal.TryParse(x, NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : 0m),
                    "NotEqual" => new[] { n0 + 1, n0 == 0 ? 1 : 0 },
                    "GreaterThan" => new[] { n0 + 1 },
                    "GreaterThanOrEqual" => new[] { n0, n0 + 1 },
                    "LessThan" => new[] { n0 - 1 },
                    "LessThanOrEqual" => new[] { n0, n0 - 1 },
                    "Between" => new[] { Math.Round((n0 + n1) / 2, 0) },
                    _ => new[] { n0 }
                };
                foreach (var c in cands)
                    yield return type switch { "System.Int32" => (object)(int)c, "System.Int64" => (long)c, _ => c };
                yield break;
            }
            case "System.DateTime":
            {
                DateTime.TryParse(V0, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d0);
                yield return Operator switch
                {
                    "GreaterThan" => d0.AddDays(1), "LessThan" => d0.AddDays(-1), "NotEqual" => d0.AddDays(1), _ => d0
                };
                yield break;
            }
            case "System.Byte[]":
                yield break;
            default:
            {
                switch (Operator)
                {
                    case "Equal": case "In": foreach (var v in Values) yield return v; break;
                    case "NotEqual": yield return V0.Length == 0 ? "X" : V0 + "X"; break;
                    case "GreaterThan": case "GreaterThanOrEqual":
                        yield return decimal.TryParse(V0, NumberStyles.Any, CultureInfo.InvariantCulture, out var g) ? (g + 1).ToString(CultureInfo.InvariantCulture) : V0 + "z"; break;
                    case "LessThan": case "LessThanOrEqual":
                        yield return decimal.TryParse(V0, NumberStyles.Any, CultureInfo.InvariantCulture, out var l) ? (l - 1).ToString(CultureInfo.InvariantCulture) : ""; break;
                    case "Between": yield return V0; break;
                    default: yield return V0; break;
                }
                yield break;
            }
        }
    }

    static object? Default(string type, int len) => type switch
    {
        "System.Boolean" => true, "System.Int32" => 1, "System.Int64" => 1L, "System.Decimal" => 1m,
        "System.DateTime" => new DateTime(2026, 11, 25), _ => new string('X', len)
    };
}
