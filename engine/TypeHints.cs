using System.Text.RegularExpressions;
using RdlcStudio.Data;
using Microsoft.CodeAnalysis.VisualBasic;
using Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace RdlcStudio.Engine;

/// <summary>
/// Layouts saved by Report Builder carry no field types. How the expressions use a field tells: an operand of And is a
/// boolean, a factor is a number, a database image is a blob. The VB parser gives the context exactly.
/// </summary>
public static partial class TypeHints
{
    private enum Ctx { Any, Bool, Num, Int, Str, Date, Bytes }

    [Flags]
    private enum Seen { None = 0, Bool = 1, Num = 2, Int = 4, Str = 8, Date = 16, Bytes = 32, NotBytes = 64, EmptyStr = 128 }

    private static readonly object CacheGate = new();
    private static (string Hash, TypeHintSet Hints)? _last;

    /// <summary>Makes the data library use these hints.</summary>
    public static void Register() => ReportData.TypeHintSource ??= Infer;

    public static TypeHintSet Infer(string xml)
    {
        var hash = Report.Hash(xml);
        lock (CacheGate)
        {
            if (_last is { } l && l.Hash == hash) return l.Hints;
            var hints = Compute(xml);
            _last = (hash, hints);
            return hints;
        }
    }

    private static TypeHintSet Compute(string xml)
    {
        if (!xml.Contains("Fields!", StringComparison.OrdinalIgnoreCase)) return TypeHintSet.Empty;
        var v = new Visitor();
        foreach (var e in CstDocument.Parse(xml).Root.Descendants())
        {
            if (e.Children.Count == 0 || e.Els().Any()) continue;
            var text = e.Value.Trim();
            if (text.Length < 2 || text[0] != '=' || text.IndexOf("Fields!", StringComparison.OrdinalIgnoreCase) < 0) continue;
            v.Expression(text[1..], ContextOf(e));
        }
        return v.Resolve();
    }

    private static Ctx ContextOf(Elem e)
    {
        switch (e.Name)
        {
            case "Hidden": return Ctx.Bool;
            case "Value" when e.Parent?.Name == "Image": return e.Parent.Text("Source") == "Database" ? Ctx.Bytes : Ctx.Any;
            case "Value" when e.Parent?.Name == "TextRun":
            {
                var f = e.Parent.El("Style")?.Text("Format");
                if (f == null || f.StartsWith('=')) return Ctx.Any;
                // Formats linger on text boxes whose binding changed, and do nothing to text: weak evidence.
                var ctx = OfMask(f);
                var text = e.Value;
                if (ctx == Ctx.Date) return text.Contains("date", StringComparison.OrdinalIgnoreCase) ? ctx : Ctx.Any;
                return ctx == Ctx.Num && TextName().IsMatch(text) ? Ctx.Any : ctx;
            }
            case "FilterExpression":
                return e.Parent?.El("FilterValues", "FilterValue")?.Attr("DataType") switch
                {
                    "Boolean" => Ctx.Bool,
                    "Integer" => Ctx.Int,
                    "Float" => Ctx.Num,
                    "DateTime" => Ctx.Date,
                    _ => OfLiteral(e.Parent?.El("FilterValues")?.Text("FilterValue")),
                };
            default: return Ctx.Any;
        }
    }

    private static Ctx OfLiteral(string? v)
    {
        if (v == null) return Ctx.Any;
        v = v.TrimStart('=').Trim();
        if (v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("false", StringComparison.OrdinalIgnoreCase)) return Ctx.Bool;
        if (v.StartsWith('"')) return Ctx.Str;
        return Regex.IsMatch(v, @"^-?\d+$") ? Ctx.Int : Regex.IsMatch(v, @"^-?\d+\.\d+$") ? Ctx.Num : Ctx.Any;
    }

    private static Ctx OfMask(string mask)
    {
        if (NumberMask().IsMatch(mask)) return Ctx.Num;
        return DateMask().IsMatch(mask) ? Ctx.Date : Ctx.Any;
    }

    [GeneratedRegex(@"^([NnCcPpFf]\d{0,2}|[#0][#0,. %;\-()'\\€$\u00A0]*)$")]
    private static partial Regex NumberMask();

    [GeneratedRegex(@"(No|Code|Name|Text|Txt|Lbl|Caption|Reference|Description|Address)\d*_?\.Value", RegexOptions.IgnoreCase)]
    private static partial Regex TextName();

    [GeneratedRegex(@"^([dDgGtTfF]|(?=.*(?:dd|yy|MM|HH|hh))[dMyHhmst /.:\-]+)$")]
    private static partial Regex DateMask();

    private sealed class Visitor
    {
        private readonly Dictionary<string, Seen> _seen = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(string A, string B)> _same = new();


        public void Expression(string vb, Ctx ctx)
        {
            // "Fields!X" is dictionary access: parses as is. Line breaks inside an RDL expression are insignificant.
            var tree = SyntaxFactory.ParseExpression(vb.Replace("\r", " ").Replace("\n", " "), 0, false);
            Visit(tree, ctx);
        }

        private void Mark(string field, Seen s)
        {
            if (s != Seen.None) _seen[field] = _seen.GetValueOrDefault(field) | s;
        }

        private static Seen ToSeen(Ctx c) => c switch
        {
            Ctx.Bool => Seen.Bool,
            Ctx.Num => Seen.Num,
            Ctx.Int => Seen.Int,
            Ctx.Str => Seen.Str,
            Ctx.Date => Seen.Date,
            Ctx.Bytes => Seen.Bytes,
            _ => Seen.None,
        };

        /// <summary>Field name of Fields!X.Value, Fields("X").Value, optionally wrapped in First/Max/… or parentheses.</summary>
        private static string? FieldOf(ExpressionSyntax? e)
        {
            switch (e)
            {
                case ParenthesizedExpressionSyntax p: return FieldOf(p.Expression);
                case MemberAccessExpressionSyntax { Name.Identifier.ValueText: var n } m when n.Equals("Value", StringComparison.OrdinalIgnoreCase):
                    if (m.Expression is MemberAccessExpressionSyntax d && d.Kind() == SyntaxKind.DictionaryAccessExpression && IsIdent(d.Expression, "Fields")) return d.Name.Identifier.ValueText;
                    if (m.Expression is InvocationExpressionSyntax i && IsIdent(i.Expression, "Fields") && i.ArgumentList?.Arguments.FirstOrDefault()?.GetExpression() is LiteralExpressionSyntax l) return l.Token.ValueText;
                    return null;
                case InvocationExpressionSyntax inv when NameOf(inv.Expression) is "first" or "last" or "max" or "min" or "previous":
                    return FieldOf(Arg(inv, 0));
                default: return null;
            }
        }

        private static bool IsIdent(ExpressionSyntax? e, string name) => e is IdentifierNameSyntax i && i.Identifier.ValueText.Equals(name, StringComparison.OrdinalIgnoreCase);

        private static string NameOf(ExpressionSyntax? e) => e switch
        {
            IdentifierNameSyntax i => i.Identifier.ValueText.ToLowerInvariant(),
            MemberAccessExpressionSyntax m => NameOf(m.Expression) is { Length: > 0 } q ? q + "." + m.Name.Identifier.ValueText.ToLowerInvariant() : m.Name.Identifier.ValueText.ToLowerInvariant(),
            PredefinedCastExpressionSyntax c => c.Keyword.ValueText.ToLowerInvariant(),
            _ => "",
        };

        private static ExpressionSyntax? Arg(InvocationExpressionSyntax i, int n) => i.ArgumentList?.Arguments.ElementAtOrDefault(n)?.GetExpression();

        private static IEnumerable<ExpressionSyntax> Args(InvocationExpressionSyntax i) =>
            i.ArgumentList?.Arguments.Select(a => a.GetExpression()).Where(a => a != null) ?? [];

        private void Visit(ExpressionSyntax? e, Ctx ctx)
        {
            if (e == null) return;
            if (FieldOf(e) is { } field)
            {
                Mark(field, ToSeen(ctx));
                return;
            }
            switch (e)
            {
                case ParenthesizedExpressionSyntax p:
                    Visit(p.Expression, ctx);
                    break;
                case UnaryExpressionSyntax u:
                    Visit(u.Operand, u.Kind() == SyntaxKind.NotExpression ? Ctx.Bool : Ctx.Num);
                    break;
                case BinaryExpressionSyntax b:
                    Binary(b, ctx);
                    break;
                case TernaryConditionalExpressionSyntax t:
                    Visit(t.Condition, Ctx.Bool);
                    Visit(t.WhenTrue, ctx);
                    Visit(t.WhenFalse, ctx);
                    break;
                case PredefinedCastExpressionSyntax c:
                    NotBytes(c.Expression);
                    Visit(c.Expression, NameOf(c) switch { "cdbl" or "cdec" or "csng" or "cint" or "clng" or "cshort" => Ctx.Num, "cdate" => Ctx.Date, _ => Ctx.Any });
                    break;
                case InvocationExpressionSyntax i:
                    Call(i, ctx);
                    break;
                case MemberAccessExpressionSyntax m:
                    Visit(m.Expression, Ctx.Any);
                    break;
                default:
                    foreach (var child in e.ChildNodes().OfType<ExpressionSyntax>()) Visit(child, Ctx.Any);
                    break;
            }
        }

        private void Binary(BinaryExpressionSyntax b, Ctx ctx)
        {
            switch (b.Kind())
            {
                case SyntaxKind.AndExpression or SyntaxKind.OrExpression or SyntaxKind.AndAlsoExpression or SyntaxKind.OrElseExpression or SyntaxKind.ExclusiveOrExpression:
                    Visit(b.Left, Ctx.Bool);
                    Visit(b.Right, Ctx.Bool);
                    break;
                case SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression or SyntaxKind.LessThanExpression or SyntaxKind.LessThanOrEqualExpression
                    or SyntaxKind.GreaterThanExpression or SyntaxKind.GreaterThanOrEqualExpression or SyntaxKind.IsExpression or SyntaxKind.IsNotExpression:
                {
                    var l = TypeOf(b.Left);
                    var r = TypeOf(b.Right);
                    if (FieldOf(b.Left) is { } fl && FieldOf(b.Right) is { } fr) _same.Add((fl, fr));
                    Compared(b.Left, r, b.Right);
                    Compared(b.Right, l, b.Left);
                    break;
                }
                case SyntaxKind.ConcatenateExpression:
                    NotBytes(b.Left);
                    NotBytes(b.Right);
                    Visit(b.Left, Ctx.Any);
                    Visit(b.Right, Ctx.Any);
                    break;
                case SyntaxKind.AddExpression:
                {
                    var text = TypeOf(b.Left) == Ctx.Str || TypeOf(b.Right) == Ctx.Str;
                    var number = TypeOf(b.Left) is Ctx.Num or Ctx.Int || TypeOf(b.Right) is Ctx.Num or Ctx.Int || ctx is Ctx.Num or Ctx.Int;
                    if (text)
                    {
                        NotBytes(b.Left);
                        NotBytes(b.Right);
                    }
                    Visit(b.Left, number && !text ? Ctx.Num : Ctx.Any);
                    Visit(b.Right, number && !text ? Ctx.Num : Ctx.Any);
                    break;
                }
                case SyntaxKind.SubtractExpression:
                {
                    var date = TypeOf(b.Left) == Ctx.Date || TypeOf(b.Right) == Ctx.Date;
                    Visit(b.Left, date ? Ctx.Date : Ctx.Num);
                    Visit(b.Right, date ? Ctx.Any : Ctx.Num);
                    break;
                }
                case SyntaxKind.MultiplyExpression or SyntaxKind.DivideExpression or SyntaxKind.IntegerDivideExpression or SyntaxKind.ModuloExpression or SyntaxKind.ExponentiateExpression:
                    Visit(b.Left, Ctx.Num);
                    Visit(b.Right, Ctx.Num);
                    break;
                default:
                    Visit(b.Left, Ctx.Any);
                    Visit(b.Right, Ctx.Any);
                    break;
            }
        }

        private void NotBytes(ExpressionSyntax? e)
        {
            if (FieldOf(e) is { } f) Mark(f, Seen.NotBytes);
        }

        private void Compared(ExpressionSyntax e, Ctx other, ExpressionSyntax otherExpr)
        {
            if (FieldOf(e) is { } f)
            {
                // ="" is also how layouts ask "is it blank", on columns of any type.
                if (other == Ctx.Str && otherExpr is LiteralExpressionSyntax { Token.ValueText: "" }) Mark(f, Seen.EmptyStr);
                else Mark(f, ToSeen(other));
            }
            else Visit(e, other is Ctx.Str or Ctx.Bytes ? Ctx.Any : other);
        }

        private static Ctx TypeOf(ExpressionSyntax? e)
        {
            switch (e)
            {
                case ParenthesizedExpressionSyntax p: return TypeOf(p.Expression);
                case LiteralExpressionSyntax l:
                    return l.Kind() switch
                    {
                        SyntaxKind.StringLiteralExpression or SyntaxKind.CharacterLiteralExpression => Ctx.Str,
                        SyntaxKind.TrueLiteralExpression or SyntaxKind.FalseLiteralExpression => Ctx.Bool,
                        SyntaxKind.NumericLiteralExpression => l.Token.Value is int or long ? Ctx.Int : Ctx.Num,
                        SyntaxKind.DateLiteralExpression => Ctx.Date,
                        _ => Ctx.Any,
                    };
                case UnaryExpressionSyntax u: return u.Kind() == SyntaxKind.NotExpression ? Ctx.Bool : TypeOf(u.Operand) is Ctx.Int ? Ctx.Int : Ctx.Num;
                case PredefinedCastExpressionSyntax c:
                    return NameOf(c) switch { "cstr" => Ctx.Str, "cbool" => Ctx.Bool, "cdate" => Ctx.Date, "cint" or "clng" => Ctx.Int, "cdbl" or "cdec" or "csng" => Ctx.Num, _ => Ctx.Any };
                case BinaryExpressionSyntax b:
                    return b.Kind() switch
                    {
                        SyntaxKind.ConcatenateExpression => Ctx.Str,
                        SyntaxKind.AddExpression => TypeOf(b.Left) == Ctx.Str || TypeOf(b.Right) == Ctx.Str ? Ctx.Str : TypeOf(b.Left) is Ctx.Num or Ctx.Int ? Ctx.Num : TypeOf(b.Right),
                        SyntaxKind.MultiplyExpression or SyntaxKind.DivideExpression or SyntaxKind.SubtractExpression or SyntaxKind.ModuloExpression => Ctx.Num,
                        SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression or SyntaxKind.AndExpression or SyntaxKind.OrExpression => Ctx.Bool,
                        _ => Ctx.Any,
                    };
                case InvocationExpressionSyntax i:
                    switch (NameOf(i.Expression))
                    {
                        case "sum" or "avg" or "round" or "abs" or "val": return Ctx.Num;
                        case "count" or "countrows" or "countdistinct" or "rownumber" or "len" or "instr" or "year" or "month" or "day" or "datediff": return Ctx.Int;
                        case "chr" or "left" or "right" or "mid" or "trim" or "ucase" or "lcase" or "replace" or "format" or "formatnumber" or "strdup" or "space": return Ctx.Str;
                        case "now" or "today" or "dateadd" or "dateserial": return Ctx.Date;
                        case "isnothing" or "isnumeric" or "isdate": return Ctx.Bool;
                        default: return Ctx.Any;
                    }
                case IdentifierNameSyntax { Identifier.ValueText: var n }: return n.StartsWith("vb", StringComparison.OrdinalIgnoreCase) ? Ctx.Str : Ctx.Any;
                default: return Ctx.Any;
            }
        }

        private void Call(InvocationExpressionSyntax i, Ctx ctx)
        {
            var name = NameOf(i.Expression);
            switch (name)
            {
                case "iif" or "if":
                    Visit(Arg(i, 0), Ctx.Bool);
                    Visit(Arg(i, 1), ctx);
                    Visit(Arg(i, 2), ctx);
                    break;
                case "switch":
                {
                    var n = 0;
                    foreach (var a in Args(i)) Visit(a, n++ % 2 == 0 ? Ctx.Bool : ctx);
                    break;
                }
                case "sum" or "avg" or "stdev" or "var":
                    Visit(Arg(i, 0), Ctx.Num);
                    break;
                case "runningvalue":
                    Visit(Arg(i, 0), Arg(i, 1) is { } fn && NameOf(fn) is "sum" or "avg" ? Ctx.Num : Ctx.Any);
                    break;
                case "first" or "last" or "max" or "min" or "previous":
                    Visit(Arg(i, 0), ctx);
                    break;
                case "round" or "abs" or "fix" or "int" or "ceiling" or "floor" or "sign" or "sqrt" or "val" or "formatnumber" or "formatcurrency" or "formatpercent"
                    or "math.round" or "math.abs" or "math.floor" or "math.ceiling" or "code.blankzero" or "code.blankpos" or "code.blankzeroandpos" or "code.blankneg" or "code.blanknegandzero":
                    Visit(Arg(i, 0), Ctx.Num);
                    foreach (var a in Args(i).Skip(1)) Visit(a, Ctx.Any);
                    break;
                case "cdate" or "year" or "month" or "day" or "weekday" or "formatdatetime" or "hour" or "minute" or "second":
                    Visit(Arg(i, 0), Ctx.Date);
                    break;
                case "dateadd":
                    Visit(Arg(i, 1), Ctx.Num);
                    Visit(Arg(i, 2), Ctx.Date);
                    break;
                case "datediff":
                    Visit(Arg(i, 1), Ctx.Date);
                    Visit(Arg(i, 2), Ctx.Date);
                    break;
                case "format":
                    Visit(Arg(i, 0), Arg(i, 1) is LiteralExpressionSyntax m ? OfMask(m.Token.ValueText) : Ctx.Any);
                    Visit(Arg(i, 1), Ctx.Any);
                    break;
                case "len" or "left" or "right" or "mid" or "trim" or "ltrim" or "rtrim" or "ucase" or "lcase" or "replace" or "instr" or "split" or "strconv":
                    if (FieldOf(Arg(i, 0)) is { } sf && name is not ("len" or "trim")) Mark(sf, Seen.Str);
                    else NotBytes(Arg(i, 0));
                    foreach (var a in Args(i)) if (FieldOf(a) == null) Visit(a, Ctx.Any);
                    break;
                case "convert.tobase64string" or "system.convert.tobase64string" or "convert.frombase64string":
                    Visit(Arg(i, 0), Ctx.Bytes);
                    break;
                default:
                    Visit(i.Expression as MemberAccessExpressionSyntax is { } ma ? ma.Expression : null, Ctx.Any);
                    foreach (var a in Args(i))
                    {
                        if (name.StartsWith("code.", StringComparison.Ordinal)) NotBytes(a);
                        Visit(a, Ctx.Any);
                    }
                    break;
            }
        }

        public TypeHintSet Resolve()
        {
            // Fields compared with each other share their type.
            for (var pass = 0; pass < 3; pass++)
            {
                foreach (var (a, b) in _same)
                {
                    const Seen strong = Seen.Bool | Seen.Num | Seen.Int | Seen.Date;
                    var sa = _seen.GetValueOrDefault(a);
                    var sb = _seen.GetValueOrDefault(b);
                    if ((sa & strong) == 0 && (sb & strong) != 0) Mark(a, sb & strong);
                    else if ((sb & strong) == 0 && (sa & strong) != 0) Mark(b, sa & strong);
                }
            }
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (f, s) in _seen)
            {
                string? t =
                    s.HasFlag(Seen.Bytes) && !s.HasFlag(Seen.NotBytes) && !s.HasFlag(Seen.Str) ? "System.Byte[]"
                    : s.HasFlag(Seen.Str) ? "System.String"
                    : s.HasFlag(Seen.Date) && (s & (Seen.Num | Seen.Bool)) == 0 ? "System.DateTime"
                    : s.HasFlag(Seen.Num) ? "System.Decimal"
                    : s.HasFlag(Seen.Int) ? "System.Int32"
                    : s.HasFlag(Seen.Bool) ? "System.Boolean"
                    // Compared with "" only: a number or a date would make that comparison fail.
                    : s.HasFlag(Seen.EmptyStr) ? "text"
                    : s.HasFlag(Seen.NotBytes) ? "!bytes"
                    : null;
                if (t != null) d[f] = t;
            }
            return new TypeHintSet(d, _same.Distinct().ToList());
        }
    }
}
