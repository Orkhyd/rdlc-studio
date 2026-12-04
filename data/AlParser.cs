using System.Text;
using System.Text.RegularExpressions;

namespace RdlcStudio.Data;

public sealed class AlColumnModel
{
    public required string Name { get; init; }
    public string Expression { get; init; } = "";
    public bool IncludeCaption { get; set; }
    /// <summary>Owning dataitem name; null when the owner is unknown (reportextension addafter/addbefore on a base element).</summary>
    public string? DataItem { get; set; }
    /// <summary>System.* type name when deducible from the expression (Format(), variables, labels), else null.</summary>
    public string? TypeName { get; set; }
}

public sealed class AlDataItemModel
{
    public required string Name { get; init; }
    public string Source { get; init; } = "";
    public string? Parent { get; set; }
    /// <summary>True for a reportextension placeholder for a dataitem of the (unavailable) base report.</summary>
    public bool Placeholder { get; set; }
    public int Order { get; set; }
    public List<string> Children { get; } = new();
}

public sealed class AlReportModel
{
    public string AlPath { get; set; } = "";
    public string ObjectType { get; set; } = "report";
    public int ObjectId { get; set; }
    public string ObjectName { get; set; } = "";
    public string? Extends { get; set; }
    public List<AlDataItemModel> DataItems { get; } = new();
    public List<AlColumnModel> Columns { get; } = new();
    /// <summary>labels { Name = 'text'; } block + Label / TextConst variables (default language text).</summary>
    public Dictionary<string, string> Labels { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>French variants (FRA= of TextConst, or comment fr-FR=…) when present.</summary>
    public Dictionary<string, string> LabelsFr { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> VarTypes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> LayoutPaths { get; } = new();
    public bool HasDataset { get; set; }
}

internal enum TK { Ident, Quoted, Str, Num, P, Eof }
internal readonly record struct Tok(TK K, string T, int Start, int End);

internal static class AlLexer
{
    public static List<Tok> Lex(string s)
    {
        var res = new List<Tok>(s.Length / 4 + 8);
        int i = 0, n = s.Length;
        while (i < n)
        {
            char c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < n && s[i + 1] == '/') { while (i < n && s[i] != '\n') i++; continue; }
            if (c == '/' && i + 1 < n && s[i + 1] == '*') { var e = s.IndexOf("*/", i + 2, StringComparison.Ordinal); i = e < 0 ? n : e + 2; continue; }
            if (c == '#') { // preprocessor directive line
                int j = i; while (j < n && s[j] != '\n') j++; i = j; continue; }
            if (c == '\'')
            {
                int j = i + 1; var sb = new StringBuilder();
                while (j < n)
                {
                    if (s[j] == '\'') { if (j + 1 < n && s[j + 1] == '\'') { sb.Append('\''); j += 2; continue; } break; }
                    sb.Append(s[j]); j++;
                }
                res.Add(new Tok(TK.Str, sb.ToString(), i, Math.Min(j + 1, n)));
                i = Math.Min(j + 1, n); continue;
            }
            if (c == '"')
            {
                int j = i + 1; var sb = new StringBuilder();
                while (j < n)
                {
                    if (s[j] == '"') { if (j + 1 < n && s[j + 1] == '"') { sb.Append('"'); j += 2; continue; } break; }
                    sb.Append(s[j]); j++;
                }
                res.Add(new Tok(TK.Quoted, sb.ToString(), i, Math.Min(j + 1, n)));
                i = Math.Min(j + 1, n); continue;
            }
            if (char.IsLetter(c) || c == '_')
            {
                int j = i + 1; while (j < n && (char.IsLetterOrDigit(s[j]) || s[j] == '_')) j++;
                res.Add(new Tok(TK.Ident, s.Substring(i, j - i), i, j)); i = j; continue;
            }
            if (char.IsDigit(c))
            {
                int j = i + 1; while (j < n && (char.IsLetterOrDigit(s[j]) || s[j] == '.')) j++;
                res.Add(new Tok(TK.Num, s.Substring(i, j - i), i, j)); i = j; continue;
            }
            res.Add(new Tok(TK.P, c.ToString(), i, i + 1)); i++;
        }
        res.Add(new Tok(TK.Eof, "", n, n));
        return res;
    }
}

internal sealed class AlParser
{
    readonly string _src;
    readonly List<Tok> _t;
    int _p;
    readonly AlReportModel _m = new();
    int _order;
    readonly Dictionary<string, string> _varText = new(StringComparer.OrdinalIgnoreCase);

    AlParser(string src) { _src = src; _t = AlLexer.Lex(src); }

    public static AlReportModel? ParseText(string text, string path)
    {
        var p = new AlParser(text);
        p._m.AlPath = path;
        try { p.ParseObject(); } catch { /* best effort */ }
        if (p._m.ObjectName.Length == 0 && p._m.DataItems.Count == 0 && p._m.Columns.Count == 0) return null;
        p.Finish();
        return p._m;
    }

    Tok Cur => _t[Math.Min(_p, _t.Count - 1)];
    Tok Peek(int k = 1) => _t[Math.Min(_p + k, _t.Count - 1)];
    bool IsP(string s) => Cur.K == TK.P && Cur.T == s;
    bool IsKw(string s) => Cur.K == TK.Ident && string.Equals(Cur.T, s, StringComparison.OrdinalIgnoreCase);
    bool Eof => Cur.K == TK.Eof;

    void ParseObject()
    {
        while (!Eof)
        {
            if (Cur.K == TK.Ident && (IsKw("report") || IsKw("reportextension")) && Peek().K == TK.Num)
            {
                _m.ObjectType = Cur.T.ToLowerInvariant();
                _p++;
                int.TryParse(Cur.T, out var id); _m.ObjectId = id; _p++;
                _m.ObjectName = Cur.T; _p++;
                if (IsKw("extends")) { _p++; _m.Extends = Cur.T; _p++; }
                if (IsP("{")) { _p++; ParseObjectBody(); }
                return;
            }
            _p++;
        }
    }

    void ParseObjectBody()
    {
        while (!Eof && !IsP("}"))
        {
            if (IsKw("dataset") && Peek().K == TK.P && Peek().T == "{") { _p += 2; _m.HasDataset = true; ParseBody(null, false); continue; }
            if (IsKw("labels") && Peek().T == "{") { _p += 2; ParseLabels(); continue; }
            if (IsKw("rendering") && Peek().T == "{") { _p += 2; ParseRendering(); continue; }
            if (IsKw("var")) { _p++; ParseVars(); continue; }
            if (IsKw("requestpage") && Peek().T == "{") { _p += 1; SkipBlock(); continue; }
            if (IsKw("trigger") || IsKw("procedure") || (IsKw("local") && Peek().K == TK.Ident) || ((IsKw("protected") || IsKw("internal")) && Peek().K == TK.Ident && !string.Equals(Peek().T, "var", StringComparison.OrdinalIgnoreCase))) { SkipProc(); continue; }
            if (IsKw("protected") || IsKw("internal") || IsKw("local")) { _p++; continue; }
            if (Cur.K == TK.Ident && Peek().K == TK.P && Peek().T == "=")
            {
                var name = Cur.T; _p += 2;
                var start = Cur.Start;
                while (!Eof && !IsP(";") && !IsP("}")) _p++;
                if (name.Equals("RDLCLayout", StringComparison.OrdinalIgnoreCase) && _t[Math.Max(0, _p - 1)].K == TK.Str)
                    _m.LayoutPaths.Add(_t[_p - 1].T);
                if (IsP(";")) _p++;
                continue;
            }
            _p++;
        }
        if (IsP("}")) _p++;
    }

    void SkipBlock()
    {
        // at '{' (or before it): skip balanced braces
        while (!Eof && !IsP("{")) _p++;
        int depth = 0;
        while (!Eof)
        {
            if (IsP("{")) depth++;
            else if (IsP("}")) { depth--; if (depth == 0) { _p++; return; } }
            _p++;
        }
    }

    void SkipProc()
    {
        // skip to first 'begin' then to the matching 'end'
        while (!Eof && !IsKw("begin"))
        {
            if (IsP("}") ) return;      // malformed: leave the enclosing block
            _p++;
        }
        int depth = 0;
        while (!Eof)
        {
            if (IsKw("begin") || IsKw("case")) depth++;
            else if (IsKw("end")) { depth--; if (depth <= 0) { _p++; if (IsP(";")) _p++; return; } }
            _p++;
        }
    }

    void ParseLabels()
    {
        while (!Eof && !IsP("}"))
        {
            if (Cur.K is TK.Ident or TK.Quoted && Peek().T == "=" && Peek(2).K == TK.Str)
            {
                var name = Cur.T; var text = Peek(2).T; _p += 3;
                _m.Labels[name] = text;
                while (!Eof && !IsP(";") && !IsP("}"))
                {
                    if (Cur.K == TK.Ident && Cur.T.Equals("Comment", StringComparison.OrdinalIgnoreCase) && Peek().T == "=" && Peek(2).K == TK.Str)
                    {
                        var cm = Peek(2).T;
                        var fr = Regex.Match(cm, @"fr-[A-Z]{2}\s*=\s*([^;|]+)", RegexOptions.IgnoreCase);
                        if (fr.Success) _m.LabelsFr[name] = fr.Groups[1].Value.Trim();
                    }
                    _p++;
                }
                if (IsP(";")) _p++;
                continue;
            }
            _p++;
        }
        if (IsP("}")) _p++;
    }

    void ParseRendering()
    {
        // rendering { layout(Name) { Type = RDLC; LayoutFile = 'x'; } }
        int depth = 1;
        string? type = null; List<string> files = new();
        while (!Eof && depth > 0)
        {
            if (IsP("{")) depth++;
            else if (IsP("}")) depth--;
            else if (Cur.K == TK.Ident && Peek().T == "=" )
            {
                if (Cur.T.Equals("Type", StringComparison.OrdinalIgnoreCase)) type = Peek(2).T;
                else if (Cur.T.Equals("LayoutFile", StringComparison.OrdinalIgnoreCase) && Peek(2).K == TK.Str)
                {
                    var f = Peek(2).T;
                    if (f.EndsWith(".rdlc", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(type, "RDLC", StringComparison.OrdinalIgnoreCase)) _m.LayoutPaths.Add(f);
                }
            }
            else if (IsKw("layout") && Peek().T == "(") type = null;
            _p++;
        }
    }

    // ---- var sections ----
    static readonly HashSet<string> StopKw = new(StringComparer.OrdinalIgnoreCase)
    { "procedure", "trigger", "local", "protected", "internal", "begin", "dataset", "labels", "rendering", "requestpage", "var", "layout", "elements" };

    void ParseVars()
    {
        while (!Eof && !IsP("}"))
        {
            if (Cur.K == TK.Ident && StopKw.Contains(Cur.T) && !(Peek().T == ":" )) return;
            // names
            var names = new List<string>();
            int save = _p;
            while (Cur.K is TK.Ident or TK.Quoted)
            {
                names.Add(Cur.T); _p++;
                if (IsP("@")) { _p += 2; }
                if (IsP(",")) { _p++; continue; }
                break;
            }
            if (!IsP(":") || names.Count == 0) { _p = save; if (Cur.K == TK.Ident && StopKw.Contains(Cur.T)) return; _p = Math.Max(_p + 1, save + 1); if (IsP("}")) return; continue; }
            _p++; // ':'
            var typeStart = _p;
            string typeName = Cur.T;
            string? labelText = null, labelFr = null;
            if (Cur.K == TK.Ident && Cur.T.Equals("Label", StringComparison.OrdinalIgnoreCase))
            {
                _p++;
                if (Cur.K == TK.Str) { labelText = Cur.T; _p++; }
                while (!Eof && !IsP(";") && !IsP("}"))
                {
                    if (Cur.K == TK.Ident && Cur.T.Equals("Comment", StringComparison.OrdinalIgnoreCase) && Peek().T == "=" && Peek(2).K == TK.Str)
                    {
                        var fr = Regex.Match(Peek(2).T, @"fr-[A-Z]{2}\s*=\s*([^;|]+)", RegexOptions.IgnoreCase);
                        if (fr.Success) labelFr = fr.Groups[1].Value.Trim();
                    }
                    _p++;
                }
                foreach (var nm in names)
                {
                    if (labelText != null) { _m.Labels[nm] = labelText; _m.VarTypes[nm] = "Label"; }
                    if (labelFr != null) _m.LabelsFr[nm] = labelFr;
                }
            }
            else if (Cur.K == TK.Ident && Cur.T.Equals("TextConst", StringComparison.OrdinalIgnoreCase))
            {
                _p++;
                if (Cur.K == TK.Str)
                {
                    var parsed = ParseTextConst(Cur.T);
                    foreach (var nm in names)
                    {
                        _m.VarTypes[nm] = "Label";
                        if (parsed.TryGetValue("ENU", out var en) || parsed.TryGetValue("ENG", out en) || parsed.TryGetValue("ENA", out en) || parsed.TryGetValue("FRA", out en) || parsed.Count > 0 && (en = parsed.Values.First()) != null)
                            _m.Labels[nm] = en!;
                        if (parsed.TryGetValue("FRA", out var fr) || parsed.TryGetValue("FRB", out fr)) _m.LabelsFr[nm] = fr!;
                    }
                }
                while (!Eof && !IsP(";") && !IsP("}")) _p++;
            }
            else
            {
                var sb = new StringBuilder();
                int depth = 0;
                while (!Eof && !(IsP(";") && depth == 0) && !IsP("}"))
                {
                    if (IsP("[") || IsP("(")) depth++;
                    if (IsP("]") || IsP(")")) depth--;
                    sb.Append(Cur.T).Append(' ');
                    _p++;
                }
                var tn = typeName.ToLowerInvariant();
                if (tn == "array") { var m = Regex.Match(sb.ToString(), @"of\s+(\w+)", RegexOptions.IgnoreCase); tn = m.Success ? m.Groups[1].Value.ToLowerInvariant() : "array"; }
                foreach (var nm in names) _m.VarTypes[nm] = tn;
            }
            if (IsP(";")) _p++;
        }
    }

    static Dictionary<string, string> ParseTextConst(string s)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // ENU=Total;FRA=Total
        foreach (Match m in Regex.Matches(s, @"(?:^|;)\s*([A-Z]{3})=([^;]*)"))
            d[m.Groups[1].Value] = m.Groups[2].Value;
        return d;
    }

    // ---- dataset ----
    void ParseBody(string? owner, bool inExtensionAdd, string? addTarget = null, string? addKind = null)
    {
        while (!Eof && !IsP("}"))
        {
            if (IsKw("dataitem") && Peek().T == "(") { ParseDataItem(owner); continue; }
            if (IsKw("column") && Peek().T == "(") { ParseColumn(owner, inExtensionAdd); continue; }
            if (Cur.K == TK.Ident && (IsKw("add") || IsKw("addafter") || IsKw("addbefore") || IsKw("addfirst") || IsKw("addlast")) && (Peek().T == "(" || Peek().T == "{"))
            {
                var kind = Cur.T.ToLowerInvariant(); _p++;
                string? target = null;
                if (IsP("(")) { _p++; var sb = new StringBuilder(); while (!Eof && !IsP(")")) { if (Cur.K != TK.P) sb.Append(Cur.T); _p++; } target = sb.ToString(); if (IsP(")")) _p++; }
                if (IsP("{"))
                {
                    _p++;
                    string? ownerForAdd;
                    if (kind is "add" or "addfirst" or "addlast") ownerForAdd = target ?? owner;
                    else ownerForAdd = null;      // addafter/addbefore: container unknown (target may be a column or dataitem)
                    if (ownerForAdd != null && !_m.DataItems.Any(d => d.Name.Equals(ownerForAdd, StringComparison.OrdinalIgnoreCase)))
                        _m.DataItems.Add(new AlDataItemModel { Name = ownerForAdd, Placeholder = true, Order = _order++, Parent = owner != ownerForAdd ? owner : null });
                    ParseBody(ownerForAdd, true, target, kind);
                }
                continue;
            }
            if (IsKw("modify") && Peek().T == "(") { _p++; while (!Eof && !IsP("{")) _p++; SkipBlock(); continue; }
            if (IsKw("trigger") || IsKw("procedure") || IsKw("local") && Peek().K == TK.Ident) { SkipProc(); continue; }
            if (IsKw("var")) { _p++; ParseVars(); continue; }
            if (Cur.K == TK.Ident && Peek().T == "=" )
            {
                while (!Eof && !IsP(";") && !IsP("}")) _p++;
                if (IsP(";")) _p++;
                continue;
            }
            _p++;
        }
        if (IsP("}")) _p++;
    }

    void ParseDataItem(string? parent)
    {
        _p++; // dataitem
        _p++; // (
        string name = Cur.T; _p++;
        if (IsP(";")) _p++;
        var src = new StringBuilder();
        int depth = 0;
        while (!Eof && !(IsP(")") && depth == 0))
        {
            if (IsP("(")) depth++;
            if (IsP(")")) depth--;
            src.Append(Cur.T);
            _p++;
        }
        if (IsP(")")) _p++;
        var existing = _m.DataItems.FirstOrDefault(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && d.Placeholder);
        var di = existing ?? new AlDataItemModel { Name = name, Source = src.ToString(), Parent = parent, Order = _order++ };
        if (existing != null) { existing.Placeholder = false; if (parent != null) existing.Parent = parent; }
        else _m.DataItems.Add(di);
        if (parent != null) { var pd = _m.DataItems.FirstOrDefault(d => d.Name.Equals(parent, StringComparison.OrdinalIgnoreCase)); if (pd != null && !pd.Children.Contains(name)) pd.Children.Add(name); }
        if (IsP("{")) { _p++; ParseBody(name, false); }
    }

    void ParseColumn(string? owner, bool ext)
    {
        _p++; // column
        _p++; // (
        string name;
        if (Cur.K is TK.Ident or TK.Quoted) { name = Cur.T; _p++; } else name = "";
        // skip to first top-level ';'
        while (!Eof && !IsP(";") && !IsP(")")) _p++;
        string expr = "";
        if (IsP(";"))
        {
            _p++;
            int depth = 0;
            int startPos = Cur.Start, endPos = Cur.Start;
            while (!Eof)
            {
                if (IsP("(") || IsP("[")) depth++;
                else if (IsP(")") || IsP("]")) { if (depth == 0) break; depth--; }
                endPos = Cur.End;
                _p++;
            }
            expr = endPos > startPos ? _src.Substring(startPos, endPos - startPos) : "";
        }
        if (IsP(")")) _p++;
        var col = new AlColumnModel { Name = name, Expression = expr.Trim(), DataItem = owner };
        if (IsP("{"))
        {
            _p++;
            while (!Eof && !IsP("}"))
            {
                if (IsKw("IncludeCaption") && Peek().T == "=") { col.IncludeCaption = Peek(2).T.Equals("true", StringComparison.OrdinalIgnoreCase); }
                if (IsKw("trigger") || IsKw("procedure")) { SkipProc(); continue; }
                _p++;
            }
            if (IsP("}")) _p++;
        }
        else if (IsP(";")) _p++;
        if (name.Length > 0) _m.Columns.Add(col);
    }

    void Finish()
    {
        // deduce column types from expressions
        foreach (var c in _m.Columns) c.TypeName = AlTypes.Infer(c.Expression, _m.VarTypes, c.Name);
        // placeholder parents: dataitem children registry
        foreach (var d in _m.DataItems)
            if (d.Parent != null)
            {
                var pd = _m.DataItems.FirstOrDefault(x => x.Name.Equals(d.Parent, StringComparison.OrdinalIgnoreCase));
                if (pd != null && !pd.Children.Contains(d.Name)) pd.Children.Add(d.Name);
            }
    }
}

internal static class AlTypes
{
    static readonly Regex DateName = new(@"(^|[^a-z])(date|datum)([^a-z]|$)|date\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string? FromAlType(string t)
    {
        t = t.ToLowerInvariant();
        if (t.StartsWith("text") || t.StartsWith("code") || t == "label" || t == "guid" || t == "option" && false) return "System.String";
        return t switch
        {
            "decimal" => "System.Decimal",
            "integer" or "option" or "enum" => "System.Int32",
            "biginteger" => "System.Int64",
            "boolean" => "System.Boolean",
            "date" or "datetime" => "System.DateTime",
            "time" => "System.String",
            "blob" or "media" or "mediaset" => "System.Byte[]",
            _ => null
        };
    }

    public static string? Infer(string expr, Dictionary<string, string> vars, string colName)
    {
        var e = expr.Trim();
        if (e.Length == 0) return null;
        if (Regex.IsMatch(e, @"^(Format|FieldCaption|TableCaption|CopyStr|UpperCase|LowerCase|StrSubstNo|Text|SelectStr|Format)\s*\(", RegexOptions.IgnoreCase)) return "System.String";
        if (Regex.IsMatch(e, @"^(Round|Abs|Power)\s*\(", RegexOptions.IgnoreCase)) return "System.Decimal";
        if (Regex.IsMatch(e, @"^(Today|WorkDate|CurrentDateTime|DMY2Date)\b", RegexOptions.IgnoreCase)) return "System.DateTime";
        if (Regex.IsMatch(e, @"^'.*'$", RegexOptions.Singleline) || Regex.IsMatch(e, @"^"".*""$") && false) return "System.String";
        if (Regex.IsMatch(e, @"^(true|false)$", RegexOptions.IgnoreCase)) return "System.Boolean";
        if (Regex.IsMatch(e, @"^-?\d+$")) return "System.Int32";
        if (Regex.IsMatch(e, @"^-?\d+\.\d+$")) return "System.Decimal";
        // plain variable
        var m = Regex.Match(e, @"^(\w+)(\[.*\])?$");
        if (m.Success && vars.TryGetValue(m.Groups[1].Value, out var vt))
        {
            var t = FromAlType(vt);
            if (t != null) return t;
        }
        // Record.Field expression : use the field name conventions
        var f = Regex.Match(e, @"(?:^|\.)""([^""]+)""$|\.(\w+)$");
        string? fld = f.Success ? (f.Groups[1].Success ? f.Groups[1].Value : f.Groups[2].Value) : null;
        if (fld != null)
        {
            if (Regex.IsMatch(fld, @"^(Picture|Image|Logo|Signature|Photo)$", RegexOptions.IgnoreCase)) return "System.Byte[]";
            if (Regex.IsMatch(fld, @"(Date|Datum)$|^(Date|Posting Date|Due Date)$", RegexOptions.IgnoreCase) && !Regex.IsMatch(fld, @"Formula|Calc", RegexOptions.IgnoreCase)) return "System.DateTime";
            if (Regex.IsMatch(fld, @"(Quantity|Qty\.?|Amount|Price|Cost|%|Discount|Rate|Factor|Weight|Volume|Balance|Base|Base \(LCY\)|Profit|Total)( \(LCY\)| \(Base\))?$", RegexOptions.IgnoreCase) && !Regex.IsMatch(fld, @"^(Description|Code|No\.)", RegexOptions.IgnoreCase)) return "System.Decimal";
            if (Regex.IsMatch(fld, @"^(Line No\.|Entry No\.|Position|Level)$", RegexOptions.IgnoreCase)) return "System.Int32";
        }
        return null;
    }
}
