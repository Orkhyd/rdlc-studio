using System.Globalization;
using System.Text.RegularExpressions;

namespace RdlcStudio.Data;

internal sealed class Rec
{
    public Group G = null!;
    public Rec? Parent;
    public int Idx;            // index among siblings under the same parent
    public int GIdx;           // index within the group (global)
    public Dictionary<string, object?> V = new(StringComparer.OrdinalIgnoreCase);
    public List<Rec> Kids = new();
}

/// <summary>Value synthesis for one dataset: turns (field, record) into a realistic value.</summary>
internal sealed class Synth
{
    readonly Doc _d;
    readonly AlReportModel? _al;
    readonly bool _fr;
    readonly RdlInfo _info;
    readonly BuiltDataSet _b;
    readonly HashSet<string> _plainFlags = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Debit and credit columns: a ledger (statement, trial balance), whose totals must add up with its entries.</summary>
    readonly bool _ledger;

    public Synth(Doc d, AlReportModel? al, RdlInfo info, BuiltDataSet b)
    {
        _d = d; _al = al; _fr = d.Fr; _info = info; _b = b;
        _ledger = b.Fields.Any(f => Has(f.Stem, "debit")) && b.Fields.Any(f => Has(f.Stem, "credit") && !Has(f.Stem, "limit"));
    }

    string L(string fr, string en) => _fr ? fr : en;

    // ------------ captions -------------
    public string CaptionText(FieldInfo f)
    {
        // 1. AL: column expression is a Label variable / labels{} entry
        if (_al != null)
        {
            string? ex = f.Al?.Expression?.Trim();
            if (ex != null && LabelFromAl(ex) is { } t) return t;
            if (LabelFromAl(f.Name) is { } t2) return t2;
            // the column name sometimes differs from the label variable only by case/underscore
            var key = Names.Key(f.Name);
            foreach (var kv in _al.Labels) if (Names.Key(kv.Key) == key) return LabelFor(kv.Key);
        }
        var text = Names.Humanize(f.StemRaw, _d.Lang);
        // In a ledger, credit is the column facing debit, not a credit memo.
        return _ledger && _fr && !Has(Names.Key(f.Name), "memo") ? text.Replace("Avoir", "Crédit") : text;
    }

    string? LabelFromAl(string name)
    {
        if (_al == null) return null;
        if (_al.Labels.ContainsKey(name)) return LabelFor(name);
        return null;
    }

    string LabelFor(string name)
    {
        if (_fr && _al!.LabelsFr.TryGetValue(name, out var fr)) return fr;
        return _al!.Labels[name];
    }

    public string ParamText(RdlParam p)
    {
        var dv = p.DefaultValue?.Trim();
        if (!string.IsNullOrEmpty(dv) && !dv.Equals(p.Name, StringComparison.OrdinalIgnoreCase) && !dv.Equals(p.Prompt, StringComparison.OrdinalIgnoreCase)) return dv;
        if (_al != null)
        {
            if (LabelFromAl(p.Name) is { } t) return t;
            var baseName = Regex.Replace(p.Name, @"(Caption|Lbl)$", "", RegexOptions.IgnoreCase);
            if (LabelFromAl(baseName + "Lbl") is { } t1) return t1;
            if (LabelFromAl(baseName + "Caption") is { } t3) return t3;
            var col = _al.Columns.FirstOrDefault(c => c.IncludeCaption && (c.Name + "Caption").Equals(p.Name, StringComparison.OrdinalIgnoreCase));
            if (col != null)
            {
                // caption of the source field: Header."Posting Date" -> Posting Date
                var m = Regex.Match(col.Expression, @"""([^""]+)""\s*$|\.(\w+)\s*$");
                var fld = m.Success ? (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) : col.Name;
                return Names.Humanize(fld.Replace('.', ' ').Replace("(", " ").Replace(")", " "), _d.Lang);
            }
        }
        var s = Regex.Replace(p.Name, @"Caption$", "");
        if (Regex.IsMatch(p.Name, @"PAGENO", RegexOptions.IgnoreCase)) return L("Page", "Page");
        if (Regex.IsMatch(p.Name, @"^web", RegexOptions.IgnoreCase)) return L("Site web", "Web");
        if (Regex.IsMatch(p.Name, @"^FooterTextLine\d", RegexOptions.IgnoreCase)) return "";
        return Names.Humanize(s.Replace("__", "_"), _d.Lang);
    }

    // ------------ number format masks -------------
    string MaskFor(FieldInfo f)
    {
        var target = f.MaskOf != null && _b.ByName.TryGetValue(f.MaskOf, out var tf) ? tf : null;
        var s = target?.Stem ?? f.Stem;
        if (Regex.IsMatch(s, @"(qty|quantity|qte)")) return "#,##0.##";
        if (Regex.IsMatch(s, @"(pct|percent|rate|factor)")) return "#,##0.0#";
        if (Regex.IsMatch(s, @"price|cost")) return "#,##0.00##";
        return "#,##0.00";
    }

    // ------------ main entry -------------
    public object? Value(FieldInfo f, Rec rec)
    {
        if (f.IsCaption) return f.Type == "System.String" ? CaptionText(f) : TypedDefault(f);
        if (f.IsMask) return MaskFor(f);
        var kind = rec.G.Kind;
        var s = f.Stem;
        var full = Names.Key(f.Name);
        switch (f.Type)
        {
            case "System.Byte[]": return Img(s, full);
            case "System.Boolean": return Bool(f, s, full, rec);
            case "System.DateTime": return Date(s, full, rec);
            case "System.Int32": return Convert.ToInt32(IntVal(f, s, full, rec, kind));
            case "System.Int64": return IntVal(f, s, full, rec, kind);
            case "System.Decimal": return Dec(f, s, full, rec);
            default: return Str(f, s, full, rec);
        }
    }

    object? TypedDefault(FieldInfo f) => f.Type switch
    {
        "System.Decimal" => 0m, "System.Int32" => 0, "System.Int64" => 0L, "System.Boolean" => false, "System.DateTime" => _d.DocDate, _ => null
    };

    static bool Has(string s, params string[] needles) { foreach (var n in needles) if (s.Contains(n, StringComparison.Ordinal)) return true; return false; }

    // ------------ images -------------
    object? Img(string s, string full)
    {
        if (Has(s, "qr", "barcode", "bar", "ean", "code39", "datamatrix", "epc")) return Png.Qr();
        return Png.Logo();
    }

    // ------------ booleans -------------
    object? Bool(FieldInfo f, string s, string full, Rec rec)
    {
        // The layout says which value shows the parts it hides: show them, so they can be seen and designed.
        if (_info.Usage.TryGetValue(f.Name, out var u) && u.ShowsWhenTrue != u.ShowsWhenFalse) return u.ShowsWhenTrue;
        // NAV's classic-to-RDLC transformation flags every exported row: rows without it print nothing.
        if (Has(full, "visible") || full.EndsWith("exported")) return true;
        if (Has(s, "internal", "logint", "archive", "workdescription", "showcomment", "isprepmt", "prepmt", "isnegative", "negative", "isassembly", "hasassembly", "copy", "duplicate", "reprint", "test", "preview", "isdiscount", "ismissing", "unposted", "isbold", "hidden")) return false;
        if (s.StartsWith("hide") || s.StartsWith("no") && s.Length > 2 && !s.StartsWith("note")) return false;
        if (Regex.IsMatch(s, @"^(show|print|display|use|with|enable|allow)")) return true;
        if (s.StartsWith("is") || s.StartsWith("has")) return rec.G.Kind == GKind.ReportTotalsLine && rec.Idx == 2 || false;
        return false;
    }

    // ------------ dates -------------
    /// <summary>Records of a line-like group are spread over about three months, oldest first, so period groups show.</summary>
    bool Dated(Rec rec) => Line(rec) != null && (rec.G.Kind != GKind.Root || _b.FlatMode);

    DateTime RowDate(Rec rec)
    {
        var n = Math.Max(1, _d.Lines.Count);
        var step = Math.Max(3, 80 / n);
        return _d.DocDate.AddDays(-Math.Max(0, n - 1 - rec.GIdx) * step);
    }

    /// <summary>Every third record is a payment: credit instead of debit.</summary>
    static bool IsCredit(Rec rec) => rec.GIdx % 3 == 1;

    decimal Running(Rec rec)
    {
        var total = _d.Opening;
        for (var i = 0; i <= rec.GIdx; i++)
        {
            var l = _d.Lines[Math.Min(i, _d.Lines.Count - 1)];
            total += i % 3 == 1 ? -l.Incl : l.Incl;
        }
        return total;
    }

    /// <summary>Months the ledger entries fall in: from the first day of the first one to the end of the last one.</summary>
    (DateTime Start, DateTime End) Period()
    {
        var n = Math.Max(1, _d.Lines.Count);
        var first = _d.DocDate.AddDays(-Math.Max(0, n - 1) * Math.Max(3, 80 / n));
        return (new DateTime(first.Year, first.Month, 1), new DateTime(_d.DocDate.Year, _d.DocDate.Month, 1).AddMonths(1).AddDays(-1));
    }

    decimal SumDebit => _d.Lines.Where((_, i) => i % 3 != 1).Sum(l => l.Incl);
    decimal SumCredit => _d.Lines.Where((_, i) => i % 3 == 1).Sum(l => l.Incl);

    /// <summary>Totals of a ledger: opening balance, movements of the period, closing balance, as debit/credit/net.</summary>
    decimal? LedgerTotal(string s)
    {
        bool deb = Has(s, "debit"), cred = Has(s, "credit") && !Has(s, "limit"), bal = Has(s, "balance", "solde");
        if (!deb && !cred && !bal) return null;
        bool prev = Has(s, "previous", "prev", "opening", "start", "begin", "initial", "brought", "before");
        bool period = Has(s, "period", "movement", "netchange");
        decimal od = Math.Max(0, _d.Opening), oc = Math.Max(0, -_d.Opening);
        var net = deb && cred || !deb && !cred;
        if (period && !prev) return net ? SumDebit - SumCredit : deb ? SumDebit : SumCredit;
        if (prev && !period) return net ? _d.Opening : deb ? od : oc;
        // Up to the end of the period: what came before, plus the period.
        return net ? _d.Opening + SumDebit - SumCredit : deb ? od + SumDebit : oc + SumCredit;
    }

    object? Date(string s, string full, Rec rec)
    {
        if (Dated(rec) && !Has(s, "due", "expir", "valid", "end", "ship", "deliver", "receipt", "order", "start", "begin", "from", "previous", "prev", "today", "print"))
            return RowDate(rec);
        if (_ledger && !Has(s, "due", "expir", "ship", "deliver", "today", "print"))
        {
            // A statement covers the months of its entries: "Balance at 31/08" is the day before they start.
            var (start, end) = Period();
            if (Has(s, "previous", "prev") && Has(s, "end", "to")) return start.AddDays(-1);
            if (Has(s, "previous", "prev")) return start.AddMonths(-1);
            if (Has(s, "start", "begin", "from")) return start;
            if (Has(s, "end", "to")) return end;
        }
        if (Has(s, "due", "expir", "valid", "end")) return _d.DueDate;
        if (Has(s, "ship", "deliver", "receipt")) return _d.ShipDate;
        if (Has(s, "order")) return _d.OrderDate;
        if (Has(s, "start", "begin", "from")) return _d.DocDate.AddMonths(-1);
        return _d.DocDate;
    }

    string DateStr(string s, string full, Rec rec) => Names.FormatDate((DateTime)Date(s, full, rec)!, _d.Lang);

    // ------------ integers -------------
    long IntVal(FieldInfo f, string s, string full, Rec rec, GKind kind)
    {
        if (Has(s, "outputno")) return 1;
        if (Has(s, "lineno", "entryno", "rowno", "sortorder", "positionno")) return (rec.GIdx + 1) * 10000L;
        if (Has(s, "noofcopies", "numberofcopies", "copies", "copy")) return 0;
        if (Has(s, "noofvat", "nooftax", "noofrecords", "nooflines", "noofline"))
            return Has(s, "line") ? _d.Lines.Count : 1;
        if (Has(s, "pageno", "pagenumber", "page")) return 1;
        if (Regex.IsMatch(s, @"^(line)?type$|^type") && kind != GKind.Root) return rec.G == _b.MainLine && rec.GIdx == _d.Lines.Count ? 0 : 2;
        if (Regex.IsMatch(s, @"type")) return 2;
        if (Has(s, "count", "number", "level", "index", "position")) return rec.GIdx + 1;
        if (s.EndsWith("no") || s == "no") return rec.GIdx + 1;
        return rec.GIdx + 1;
    }

    // ------------ decimals -------------
    DocLine? Line(Rec rec)
    {
        var g = rec.G;
        if (g.Kind is GKind.Line or GKind.Other || g == _b.MainLine || (_b.FlatMode && g.Kind == GKind.Root))
            return _d.Lines[Math.Min(Math.Max(rec.GIdx, 0), _d.Lines.Count - 1)];
        if (g.Kind == GKind.AssemblyLine || g.Kind == GKind.ShipmentLine || g.Kind == GKind.LineFee)
            return _d.Lines[Math.Min(rec.GIdx, _d.Lines.Count - 1)];
        return null;
    }

    decimal Dec(FieldInfo f, string s, string full, Rec rec)
    {
        var kind = rec.G.Kind;
        bool pct = Regex.IsMatch(s, @"(pct|percent|percentage|rate)$|pct|percent|%") ;
        // VAT / ReportTotals / US totals groups
        if (kind == GKind.VatAmountLine || kind == GKind.VatClauseLine)
        {
            if (Has(s, "pct", "percent", "rate")) return _d.VatPct;
            if (Has(s, "inclvat", "includingvat", "ttc", "amountincl", "totalamount") ) return _d.Gross;
            if (Has(s, "vatbase", "base", "linebaseamt", "linebase", "linesamount", "lineamount", "amtexcl", "baseamt", "invdiscbaseamt", "invdiscbase", "subtotal", "excl")) return _d.Net;
            if (Has(s, "vatamount", "vatamt", "amount", "amt", "tax")) return _d.Vat;
            if (Has(s, "discount", "invdisc", "pmtdisc")) return 0m;
            return _d.Net;
        }
        if (kind == GKind.ReportTotalsLine || kind == GKind.UsReportTotalsLine)
        {
            if (Has(s, "pct", "percent")) return _d.VatPct;
            if (Has(s, "bold")) return 0m;
            var v = new[] { _d.Net, _d.Vat, _d.Gross }[Math.Min(rec.Idx, 2)];
            return v;
        }
        var line = Line(rec);
        if (line != null)
        {
            if (Has(s, "debit")) return IsCredit(rec) ? 0m : line.Incl;
            if (Has(s, "credit") && !Has(s, "limit")) return IsCredit(rec) ? line.Incl : 0m;
            if (Has(s, "balance", "solde") && Dated(rec)) return Running(rec);
            if (Has(s, "inclvat", "includingvat", "ttc", "amountincl", "linegross")) return line.Incl;
            if (Has(s, "exclvat", "excludingvat", "excltax", "amountexcl", "netamount")) return line.LineAmt;
            if (Has(s, "vatamount", "vatamt", "vat") && !pct) return line.VatAmt;
            if (Has(s, "vatpct", "vatpercent", "vatrate", "taxpct") || (pct && Has(s, "vat", "tax"))) return _d.VatPct;
            if (Has(s, "discountpct", "discpct", "disc%", "discountpercent", "lineidscount", "linediscount") && (pct || Has(s, "pct", "percent"))) return line.DiscPct;
            if (pct && Has(s, "disc")) return line.DiscPct;
            if (Has(s, "discountamount", "discamt", "linediscountamount", "invdiscamount", "invoicediscount")) return line.Gross - line.LineAmt;
            if (Has(s, "netprice", "pricenet", "unitnet", "punet", "prixnet", "netunit")) return Math.Round(line.Price * (1 - line.DiscPct / 100m), 2);
            if (Has(s, "disc", "remise") && !Has(s, "amount", "amt")) return line.DiscPct;
            if (Has(s, "unitprice", "price", "unitcost", "cost")) return line.Price;
            if (Has(s, "quantity", "qty", "qte")) return line.Qty;
            if (Has(s, "weight")) return line.Weight;
            if (Has(s, "grossamount", "amountbeforediscount", "lineamountbefore")) return line.Gross;
            if (Has(s, "amount", "amt", "netamount", "total", "value", "balance", "base")) return line.LineAmt;
            return line.LineAmt;
        }
        // header/totals level
        if (_ledger && LedgerTotal(s) is { } total) return total;
        if (Has(s, "remaining", "outstanding", "restant", "openamount")) return _d.Gross;
        if (Has(s, "inclvat", "includingvat", "ttc", "amountincl", "grandtotal", "totalamount", "nettopay", "amountdue", "totaldue", "amounttopay", "topay")) return _d.Gross;
        if (Has(s, "exclvat", "excludingvat", "totalnet", "netamount", "subtotal", "basis", "vatbase", "totalht", "amountexcl")) return _d.Net;
        if (Has(s, "vatamount", "vatamt", "totalvat", "vatsum", "taxamount", "totaltax", "vat") && !pct) return _d.Vat;
        if (Has(s, "vatpct", "vatpercent", "vatrate", "taxpct") || (pct && Has(s, "vat", "tax"))) return _d.VatPct;
        if (Has(s, "invdisc", "invoicediscount", "discount", "pmtdisc", "paymentdiscount")) return pct ? 0m : 0m;
        if (Has(s, "exchrate", "currencyfactor", "exchangerate", "currfactor")) return 1m;
        if (Has(s, "quantity", "qty")) return _d.Lines.Sum(l => l.Qty);
        if (Has(s, "weight")) return _d.Lines.Sum(l => l.Weight);
        if (Has(s, "total", "amount", "amt", "balance", "sum")) return Has(s, "total") && !Has(s, "amount") ? _d.Gross : _d.Net;
        if (pct) return _d.VatPct;
        if (Has(s, "unitprice", "price")) return _d.Lines[0].Price;
        return Math.Round(100m * (rec.GIdx + 1), 2);
    }

    // ------------ strings -------------
    string Idx(string full, string[] arr)
    {
        var m = Regex.Match(full, @"(\d+)$");
        if (!m.Success) return string.Join(", ", arr.Where(x => x.Length > 0));
        int n = int.Parse(m.Groups[1].Value);
        return n >= 1 && n <= arr.Length ? arr[n - 1] : "";
    }

    string Num(decimal d, int dec = 2) => Names.FormatDecimal(d, _d.Lang, dec);

    object? Str(FieldInfo f, string s, string full, Rec rec)
    {
        var kind = rec.G.Kind;
        var line = Line(rec);
        // --- ledger entries: the month for "group by month" layouts, journal and document of each entry ---
        if (Dated(rec))
        {
            if (Has(s, "periodname", "month", "mois") || Has(s, "period") && !Has(s, "type", "start", "end"))
            {
                var month = RowDate(rec).ToString("MMMM yyyy", _fr ? CultureInfo.GetCultureInfo("fr-FR") : CultureInfo.InvariantCulture);
                return char.ToUpperInvariant(month[0]) + month[1..];
            }
            if (_ledger && Has(s, "journal", "sourcecode")) return IsCredit(rec) ? "BQE" : "VTE";
            // The customer's own reference: their order for an invoice, their transfer for a payment.
            if (_ledger && Has(s, "externaldoc", "extdoc", "yourref"))
                return IsCredit(rec) ? $"VIR {600 + (rec.GIdx + _d.Variant * 31) * 13 % 400:0000}" : $"CMD {4471 + (rec.GIdx + _d.Variant * 31) * 17:0000}";
            if (_ledger && (Has(s, "documentno", "docno") && kind != GKind.Root || _b.FlatMode && Has(s, "documentno", "docno")))
                return $"{(IsCredit(rec) ? "RG" : _d.Prefix)}-{RowDate(rec):yy}-{1000 + rec.GIdx * 7 + _d.Variant * 3:0000}";
        }
        // --- FORMAT(TODAY, 0, 4) and the like: the print date as BC writes it ---
        if (Has(s, "today", "workdate"))
            return Regex.IsMatch(full, @"(today|workdate)0?4$")
                ? _d.DocDate.ToString(_fr ? "d MMMM yyyy" : "MMMM d, yyyy", _fr ? CultureInfo.GetCultureInfo("fr-FR") : CultureInfo.InvariantCulture)
                : Names.FormatDate(_d.DocDate, _d.Lang);
        if (Has(s, "time") && Has(s, "format")) return "14:32";
        // --- request page filters: what the user filtered the report on ---
        if (s.EndsWith("filter", StringComparison.Ordinal))
        {
            var (start, end) = Period();
            if (Has(s, "date", "period")) return $"{Names.FormatDate(start, _d.Lang)}..{Names.FormatDate(end, _d.Lang)}";
            if (Has(s, "dimension", "dim", "currency", "location", "global")) return "";
            var table = Regex.Match(f.Name, @"^(.*?)_*TABLECAPTION", RegexOptions.IgnoreCase) is { Success: true } t && t.Groups[1].Value.Length > 0
                ? Names.Humanize(t.Groups[1].Value, _d.Lang) + L(" : ", ": ") : "";
            return table + L("N° : 10000..50000", "No.: 10000..50000");
        }
        if (Has(s, "periodtype")) return Has(s, "int") ? "2" : L("Mois", "Month");
        if (Has(s, "underline", "italic") && !Has(s, "caption", "label")) return "false";
        // An option of the request page sent as text: "ExcludeBalanceOnly", "IncludeClosed".
        if (Regex.IsMatch(s, "^(exclude|include)|only$")) return "False";
        // --- ReportTotalsLine texts ---
        if (kind == GKind.ReportTotalsLine || kind == GKind.UsReportTotalsLine)
        {
            if (Has(s, "description", "label", "text", "caption", "name"))
                return new[] { L("Sous-total HT", "Subtotal"), L($"TVA {_d.VatPct:0} %", $"VAT {_d.VatPct:0}%"), L("Total TTC", "Total Incl. VAT") }[Math.Min(rec.Idx, 2)];
            if (Has(s, "amount", "amt", "value")) return Num(new[] { _d.Net, _d.Vat, _d.Gross }[Math.Min(rec.Idx, 2)]);
            if (Has(s, "bold", "style")) return rec.Idx == 2 ? "true" : "false";
            if (Has(s, "underline", "italic")) return "false";
        }
        if (kind == GKind.VatAmountLine || kind == GKind.VatClauseLine)
        {
            if (Has(s, "identifier")) return $"TVA{_d.VatPct:0}";
            if (Has(s, "clausecode", "code")) return "TVA20";
            if (Has(s, "description2")) return "";
            if (Has(s, "description", "clause")) return L("TVA acquittée sur les débits - taux normal", "Standard VAT - 20%");
            if (Has(s, "base", "linebase", "amountline")) return Num(_d.Net);
            if (Has(s, "pct", "percent")) return $"{_d.VatPct:0}";
            if (Has(s, "vatamount", "amount", "vatamt")) return Num(_d.Vat);
        }

        // --- addresses ---
        if (Regex.IsMatch(full, @"(addr|address)\d*$") && !Has(full, "email", "mail"))
        {
            if (Has(full, "company", "comp", "our", "sender", "from")) return Idx(full, _d.CompanyAddr);
            if (Has(full, "shipto", "ship", "deliver")) return Idx(full, _d.ShipAddr);
            if (Has(full, "vend", "buyfrom", "payto", "supplier")) return Idx(full, _d.VendAddr);
            return Idx(full, _d.CustAddr);
        }
        if (Has(s, "companyname") || s == "companyinfoname" || s == "companyinfo1") return _d.CompanyName;
        if (Regex.IsMatch(s, @"^company(info)?(name|name2)?$")) return _d.CompanyName;
        // Numbered information lines a report fills from its own setup: bank details, legal mentions.
        if (Has(s, "bank") && Regex.IsMatch(full, @"\d$") && !Has(s, "no", "account", "code", "branch"))
            return Idx(full, new[] { _d.BankName, $"IBAN {_d.Iban}", $"BIC {_d.Swift}", "", "", "" });
        if (Has(s, "infosoc", "companyinfo", "compinfo") && Regex.IsMatch(full, @"\d$"))
            return Idx(full, new[] { $"{_d.CompanyName} · {_d.LegalForm}", $"SIRET {_d.Siret}", L($"TVA {_d.VatReg}", $"VAT {_d.VatReg}"), _d.Web, "", "" });
        if (Has(s, "iban")) return _d.Iban;
        if (Has(s, "swift", "bic")) return _d.Swift;
        if (Has(s, "bankname")) return _d.BankName;
        if (Has(s, "bankbranch")) return _d.BankBranch;
        if (Has(s, "bankaccount", "bankacc", "accountno") ) return _d.BankAcc;
        if (Has(s, "giro")) return "123456-7";
        if (Has(s, "vatregistration", "vatregno", "vatno", "vatnumber", "tvanum", "intracom", "vatid")) return Has(s, "cust", "billto", "sellto") ? "FR98765432109" : _d.VatReg;
        if (Has(s, "registration", "siret", "siren", "rcs", "companyid", "regno", "registrationno")) return _d.Siret;
        if (Has(s, "legal", "capital", "legalform")) return _d.LegalForm;
        if (Has(s, "homepage", "website", "web", "url")) return _d.Web;
        if (Has(s, "email", "mail")) return Has(s, "cust", "billto", "sellto", "contact") ? "compta@adatum.example" : _d.Email;
        if (Has(s, "fax")) return _d.Fax;
        if (Has(s, "phone", "tel", "mobile")) return Has(s, "cust", "billto", "sellto", "contact") ? "+33 4 72 00 00 00" : _d.Phone;
        if (Has(s, "salesperson", "slsp", "salespurch", "purchaser", "seller", "buyer")) return _d.Salesperson;
        if (Has(s, "yourref")) return _d.YourRef;
        if (Has(s, "externaldoc", "extdoc", "customerorder", "yourorder")) return _d.ExtDocNo;
        if (Has(s, "paymentterm", "pmtterm")) return _d.PaymentTerms;
        if (Has(s, "paymentmethod", "pmtmethod")) return _d.PaymentMethod;
        if (Has(s, "shipmentmethod", "shptmethod", "shippingagent", "incoterm")) return _d.ShipMethod;
        if (Has(s, "currencycode", "currcode", "currency") && !Has(s, "factor", "caption")) return _d.Currency;
        if (Has(s, "documenttitle", "doctitle", "banner", "reporttitle", "headertitle")) return _d.Title;
        if (s == "title" || s.EndsWith("title") && kind == GKind.Root) return _d.Title;
        if (Has(s, "postcode", "zip")) return "75002";
        if (s == "city" || s.EndsWith("city")) return "Paris";
        if (Has(s, "country")) return "France";
        if (Has(s, "contact")) return _d.ContactName;

        // --- ids ---
        bool rootLike = kind == GKind.Root;
        if (Has(s, "customerno", "custno", "billtocustomerno", "billtocustno", "selltocustomerno", "selltocustno", "billtono", "selltono", "customernumber", "customerid"))
            return _d.CustNo;
        if (Has(s, "vendorno", "vendno", "buyfromvendor", "paytovendor", "supplierno")) return _d.VendNo;
        if (Has(s, "orderno") && !Has(s, "sales") || s == "orderno") return _d.OrderNo;
        if (Has(s, "shipmentno", "shptno", "deliveryno")) return _d.ShptNo;
        if (Has(s, "documentno", "docno", "invoiceno", "invno", "quoteno", "creditmemono", "postedno", "number") && rootLike) return _d.DocNo;
        if (Has(s, "documentno", "docno", "invoiceno", "quoteno", "creditmemono") ) return _d.DocNo;
        if (s == "no" || s == "documentno" || s == "docno" || s == "number")
        {
            if (kind == GKind.Root) return _d.DocNo;
            if (line != null) return line.ItemNo;
            return (rec.GIdx + 1).ToString(CultureInfo.InvariantCulture);
        }
        if (Has(s, "itemreference", "vendoritem", "crossref", "customerpart"))
            return line != null ? "REF-" + line.ItemNo : "";
        if (Has(s, "itemno", "itemnumber", "partno", "sku", "productno", "articleno", "itemcode"))
            return line?.ItemNo ?? _d.Lines[0].ItemNo;
        if (Has(s, "unitofmeasure", "uom", "unitcode", "unit") && !Has(s, "price", "cost")) return line?.Uom ?? L("PCE", "PCS");
        if (Regex.IsMatch(s, @"^(line)?type$")) return line != null && kind != GKind.Root ? L("Article", "Item") : "";
        if (Has(s, "vatidentifier", "vatprodpost", "vatbusiness")) return $"TVA{_d.VatPct:0}";
        if (Has(s, "description2", "desc2")) return "";
        if (Has(s, "description", "desc", "itemname", "designation", "name") && line != null && kind != GKind.Root)
            return kind switch
            {
                GKind.AssemblyLine => L("Composant ", "Component ") + (rec.GIdx + 1),
                GKind.ShipmentLine => L("Expédition ", "Shipment ") + _d.ShptNo,
                GKind.LineFee => L("Frais de dossier", "Handling fee"),
                _ => line.Desc
            };
        if (Has(s, "shipto") && Has(s, "name")) return _d.ShipName;
        if (Has(s, "name") && Has(s, "cust", "billto", "sellto")) return _d.CustName;
        if (Has(s, "name") && Has(s, "vend", "buyfrom")) return _d.VendAddr[0];
        if (Has(s, "name") && Has(s, "company")) return _d.CompanyName;
        if (s == "name" || s.EndsWith("name")) return rootLike ? _d.CustName : (line?.Desc ?? _d.CustName);
        if (s == "description" || s == "desc") return rootLike ? _d.Title : (line?.Desc ?? "");

        // --- dates as text ---
        if (Regex.IsMatch(s, @"date$|^date|datum") && !Has(s, "update")) return DateStr(s, full, rec);
        // --- amounts as text ---
        if (Regex.IsMatch(s, @"(amount|amt|total|price|vat|ttc|subtotal|balance|base|cost|discount)"))
        {
            var v = Dec(f, s, full, rec);
            if (Has(s, "pct", "percent", "%")) return $"{v:0.##} %".Replace('.', _fr ? ',' : '.');
            return Num(v);
        }
        if (Has(s, "quantity", "qty")) return Num(Dec(f, s, full, rec), 0).TrimEnd();
        if (Has(s, "pct", "percent")) return $"{_d.VatPct:0} %";
        if (Has(s, "text") && Has(s, "total")) return L("Total", "Total");
        if (Has(s, "comment", "note", "remark", "message", "freetext")) return rootLike ? L("Merci pour votre confiance.", "Thank you for your business.") : "";
        if (Has(s, "reference") ) return _d.YourRef;
        if (Has(s, "status")) return L("Validé", "Released");
        if (Has(s, "position", "align")) return "Left";
        if (Has(s, "language", "lang")) return _fr ? "FRA" : "ENU";
        if (Has(s, "location")) return "MAIN";
        if (Regex.IsMatch(s, @"(no|code|id|nr)$")) return (line != null ? line.ItemNo : "A-" + (rec.GIdx + 1).ToString("0000", CultureInfo.InvariantCulture));
        // generic readable fallback so the field is visible in the preview
        var h = Names.Humanize(f.StemRaw, _d.Lang);
        return h + (rec.G.Kind == GKind.Root ? "" : " " + (rec.GIdx + 1));
    }
}
