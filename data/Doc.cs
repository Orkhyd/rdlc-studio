using System.Text.RegularExpressions;

namespace RdlcStudio.Data;

internal sealed class DocLine
{
    public int No;                 // 1-based
    public string ItemNo = "", Desc = "", Uom = "";
    public decimal Qty, Price, DiscPct, LineAmt, VatAmt, Incl, Gross;
    public decimal Weight;
    public bool Comment;
}

/// <summary>A consistent fictional sales/purchase document that all synthesized values are derived from.</summary>
internal sealed class Doc
{
    public string Lang = "fr";
    public bool Fr => Lang == "fr";
    public string Prefix = "FA";
    public string Title = "FACTURE";
    public string DocNo = "", OrderNo = "", ExtDocNo = "", YourRef = "", ShptNo = "", CustNo = "10000", VendNo = "20000", ContactName = "";
    public DateTime DocDate = new(2026, 11, 25), DueDate = new(2026, 12, 25), ShipDate = new(2026, 11, 24), OrderDate = new(2026, 11, 20);
    public string Currency = "EUR";
    public decimal VatPct = 20m;
    public List<DocLine> Lines = new();
    public decimal Net, Vat, Gross, TotalDisc;

    public string CompanyName = "CRONUS France S.A.";
    public string[] CompanyAddr = Array.Empty<string>();
    public string[] CustAddr = Array.Empty<string>();
    public string[] ShipAddr = Array.Empty<string>();
    public string[] VendAddr = Array.Empty<string>();
    public string Phone = "+33 1 42 00 00 00", Fax = "+33 1 42 00 00 01", Email = "contact@cronus.example", Web = "www.cronus.example";
    public string Iban = "FR76 3000 6000 0112 3456 7890 189", Swift = "AGRIFRPP", BankName = "Banque Exemple", BankAcc = "01234567890", BankBranch = "30006";
    public string VatReg = "FR12345678901", Siret = "123 456 789 00012", LegalForm = "S.A. au capital de 250 000 EUR";
    public string Salesperson = "Camille Martin";
    public string PaymentTerms, PaymentMethod, ShipMethod;
    public string CustName = "", ShipName = "";
    /// <summary>Balance before the first ledger entry: statements start from it.</summary>
    public decimal Opening = 1250m;
    /// <summary>Which document of the sample this is (0 for the first): numbers of the next ones follow on.</summary>
    public int Variant;

    static readonly (string Name, string Street, string City)[] Customers =
    {
        ("Adatum SARL", "45 avenue des Champs", "69003 Lyon"),
        ("Trey Research", "3 quai des Chartrons", "33000 Bordeaux"),
        ("Litware Distribution", "18 rue Nationale", "59000 Lille"),
        ("Coho Vineyard", "7 chemin des Vignes", "21200 Beaune"),
        ("Alpine Ski House", "112 route du Mont-Blanc", "74400 Chamonix"),
    };

    static readonly (string No, string Fr, string En, string UomFr, string UomEn, decimal Price, decimal Qty, decimal Disc, decimal W)[] Items =
    {
        ("1896-S", "ATHENS Bureau", "ATHENS Desk", "PCE", "PCS", 780.00m, 4m, 5m, 28m),
        ("1900-S", "PARIS Chaise visiteur, noire", "PARIS Guest Chair, black", "PCE", "PCS", 165.50m, 12m, 0m, 6m),
        ("1964-W", "TOKYO Table de réunion", "TOKYO Conference Table", "PCE", "PCS", 245.00m, 1m, 10m, 35m),
        ("1928-S", "AMSTERDAM Lampe de bureau", "AMSTERDAM Lamp", "PCE", "PCS", 21.00m, 6m, 0m, 1.2m),
        ("1996-S", "ATLANTA Tableau blanc, base", "ATLANTA Whiteboard, base", "PCE", "PCS", 49.50m, 2m, 0m, 9m),
        ("1906-S", "ROME Fauteuil de direction", "ROME Executive Chair", "PCE", "PCS", 390.00m, 3m, 5m, 11m),
        ("1920-S", "MUNICH Caisson mobile", "MUNICH Mobile Pedestal", "PCE", "PCS", 120.00m, 5m, 0m, 14m),
        ("1936-S", "BERLIN Étagère", "BERLIN Shelf", "PCE", "PCS", 88.00m, 2m, 0m, 8m),
    };

    static string? KindOfText(string h, bool strict)
    {
        h = h.ToLowerInvariant();
        if (Regex.IsMatch(h, @"credit|avoir|cr_?memo|crmemo")) return "cr";
        if (Regex.IsMatch(h, @"quote|devis|offer|offre")) return "qt";
        if (Regex.IsMatch(h, strict ? @"shipment|shpt|livraison|delivery|bon de liv|bl" : @"bl")) return "sh";
        if (Regex.IsMatch(h, @"purch|achat|fournisseur|vendor")) return "po";
        if (Regex.IsMatch(h, @"remind|relance")) return "rm";
        if (Regex.IsMatch(h, strict ? @"statement|relev|trial ?bal|detail ?trial|ledger" : @"statement")) return "st";
        if (Regex.IsMatch(h, @"invoice|facture|inv")) return "inv";
        if (Regex.IsMatch(h, @"order|commande|confirmation")) return "so";
        return null;
    }

    /// <param name="nameHint">report / AL object / file name (reliable)</param>
    /// <param name="fieldHint">field names (weak evidence)</param>
    /// <param name="variant">0 for the first document; the next ones get another customer, number, lines and balance.</param>
    public static Doc Create(string lang, int lineCount, string nameHint, string fieldHint = "", int variant = 0)
    {
        var d = new Doc { Lang = lang };
        // Debit and credit columns make a ledger, not a credit memo.
        var ledger = Regex.IsMatch(fieldHint, "debit", RegexOptions.IgnoreCase) && Regex.IsMatch(fieldHint, "credit", RegexOptions.IgnoreCase);
        string kind = KindOfText(nameHint, true) ?? (ledger ? null : KindOfText(Regex.Replace(fieldHint, @"[A-Za-z]*(Shipment|Shpt)Line[A-Za-z_]*", ""), false)) ?? (ledger ? "st" : "inv");
        (d.Prefix, d.Title) = (kind, lang) switch
        {
            ("cr", "fr") => ("AV", "AVOIR"), ("cr", _) => ("CM", "CREDIT MEMO"),
            ("qt", "fr") => ("DEV", "DEVIS"), ("qt", _) => ("SQ", "SALES QUOTE"),
            ("sh", "fr") => ("BL", "BON DE LIVRAISON"), ("sh", _) => ("SH", "SHIPMENT"),
            ("po", "fr") => ("CA", "COMMANDE D'ACHAT"), ("po", _) => ("PO", "PURCHASE ORDER"),
            ("so", "fr") => ("CMD", "CONFIRMATION DE COMMANDE"), ("so", _) => ("SO", "ORDER CONFIRMATION"),
            ("rm", "fr") => ("REL", "RELANCE"), ("rm", _) => ("RM", "REMINDER"),
            ("st", "fr") => ("FA", "RELEVÉ DE COMPTE"), ("st", _) => ("INV", "STATEMENT"),
            (_, "fr") => ("FA", "FACTURE"), _ => ("INV", "INVOICE")
        };
        d.DocNo = $"{d.Prefix}-2026-{42 + variant:00000}";
        d.OrderNo = (kind == "po" ? "CA" : "CMD") + "-2026-00017";
        d.ShptNo = "BL-2026-00031";
        d.ExtDocNo = $"PO-{88421 + variant * 37}";
        d.YourRef = "REF-7788";
        d.ContactName = "Julien Moreau";
        d.PaymentTerms = lang == "fr" ? "30 jours net" : "Net 30 days";
        d.PaymentMethod = lang == "fr" ? "Virement bancaire" : "Bank transfer";
        d.ShipMethod = lang == "fr" ? "Départ usine (EXW)" : "Ex Works (EXW)";
        d.CompanyAddr = new[] { d.CompanyName, "12 rue de la Paix", "75002 Paris", lang == "fr" ? "France" : "France" };
        var c = Customers[variant % Customers.Length];
        d.CustName = c.Name + (variant >= Customers.Length ? " " + (variant / Customers.Length + 1) : "");
        d.CustNo = (10000 + variant * 10000).ToString(System.Globalization.CultureInfo.InvariantCulture);
        d.CustAddr = new[] { d.CustName, c.Street, c.City, "France" };
        d.ShipName = d.CustName + (lang == "fr" ? " - Entrepôt Nord" : " - North Warehouse");
        d.Opening = 1250m + variant * 730m;
        d.Variant = variant;
        d.ShipAddr = new[] { d.ShipName, "8 zone industrielle des Trois Ponts", "69800 Saint-Priest", "France" };
        d.VendAddr = new[] { "Fabrikam SA", "27 boulevard Haussmann", "75009 Paris", "France" };
        if (kind == "po") { d.CustAddr = d.VendAddr; d.CustName = "Fabrikam SA"; d.CustNo = "20000"; }
        if (kind == "sh") d.DocNo = "BL-2026-00031";
        if (kind == "qt") d.DueDate = d.DocDate.AddDays(30);

        // The next documents differ a little in length too, as real ones do.
        var n = Math.Max(1, lineCount + (variant % 3 == 1 ? -1 : variant % 3 == 2 ? 1 : 0));
        for (int i = 0; i < n; i++)
        {
            var it = Items[(i + variant * 3) % Items.Length];
            var qty = it.Qty + (i / Items.Length);
            var l = new DocLine
            {
                No = i + 1, ItemNo = i < Items.Length ? it.No : it.No + "-" + (i / Items.Length + 1),
                Desc = lang == "fr" ? it.Fr : it.En, Uom = lang == "fr" ? it.UomFr : it.UomEn,
                Qty = qty, Price = it.Price, DiscPct = it.Disc, Weight = it.W * qty
            };
            l.LineAmt = Math.Round(l.Qty * l.Price * (1 - l.DiscPct / 100m), 2);
            l.VatAmt = Math.Round(l.LineAmt * d.VatPct / 100m, 2);
            l.Incl = l.LineAmt + l.VatAmt;
            l.Gross = Math.Round(l.Qty * l.Price, 2);
            d.Lines.Add(l);
        }
        d.Net = d.Lines.Sum(l => l.LineAmt);
        d.Vat = Math.Round(d.Net * d.VatPct / 100m, 2);
        d.Gross = d.Net + d.Vat;
        d.TotalDisc = d.Lines.Sum(l => l.Gross - l.LineAmt);
        return d;
    }
}
