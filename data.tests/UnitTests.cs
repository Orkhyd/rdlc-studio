using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RdlcStudio.Data;

namespace RdlcStudio.Data.Tests;

/// <summary>Mini test runner (no NuGet): dotnet run --project data.tests</summary>
internal static class UnitTests
{
    static int _pass, _fail;
    static readonly List<string> Failures = new();

    static void Test(string name, Action a)
    {
        try { a(); _pass++; Console.WriteLine("  ok   " + name); }
        catch (Exception ex) { _fail++; Failures.Add(name + ": " + ex.Message); Console.WriteLine("  FAIL " + name + " -> " + ex.Message); }
    }

    static void True(bool c, string msg = "assertion fausse") { if (!c) throw new Exception(msg); }
    static void Eq<T>(T expected, T actual, string? what = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"{what ?? "valeur"}: attendu <{expected}> obtenu <{actual}>");
    }

    // ---------------------------------------------------------------- RDL helpers
    static string Rdl(IEnumerable<string> fields, string body = "", string? parameters = null, IDictionary<string, string>? types = null)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?><Report xmlns=\"http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition\" xmlns:rd=\"http://schemas.microsoft.com/SQLServer/reporting/reportdesigner\">");
        sb.Append("<Body><ReportItems>").Append(body).Append("</ReportItems><Height>5cm</Height></Body><Width>10cm</Width>");
        sb.Append("<DataSets><DataSet Name=\"DataSet_Result\"><Query><DataSourceName>DataSource</DataSourceName><CommandText /></Query><Fields>");
        foreach (var f in fields)
        {
            sb.Append($"<Field Name=\"{f}\"><DataField>{f}</DataField>");
            if (types != null && types.TryGetValue(f, out var t)) sb.Append($"<rd:TypeName>{t}</rd:TypeName>");
            sb.Append("</Field>");
        }
        sb.Append("</Fields></DataSet></DataSets>");
        if (parameters != null) sb.Append(parameters);
        sb.Append("</Report>");
        return sb.ToString();
    }

    static string Tablix(string name, string filters, string fieldRefs, string groupExpr = "")
        => $"<Tablix Name=\"{name}\"><DataSetName>DataSet_Result</DataSetName>{(filters.Length > 0 ? "<Filters>" + filters + "</Filters>" : "")}" +
           $"<TablixBody><TablixRows><TablixRow><TablixCells><TablixCell><CellContents><Textbox Name=\"t{name}\"><Paragraphs><Paragraph><TextRuns><TextRun><Value>{fieldRefs}</Value></TextRun></TextRuns></Paragraph></Paragraphs></Textbox></CellContents></TablixCell></TablixCells></TablixRow></TablixRows></TablixBody>" +
           (groupExpr.Length > 0 ? $"<TablixRowHierarchy><TablixMembers><TablixMember><Group Name=\"g{name}\"><GroupExpressions><GroupExpression>{groupExpr}</GroupExpression></GroupExpressions></Group></TablixMember></TablixMembers></TablixRowHierarchy>" : "") +
           "</Tablix>";

    static string Filter(string expr, string op, string value, string? dataType = null)
        => $"<Filter><FilterExpression>{expr}</FilterExpression><Operator>{op}</Operator><FilterValues><FilterValue{(dataType != null ? $" DataType=\"{dataType}\"" : "")}>{value}</FilterValue></FilterValues></Filter>";

    static string TempDir(string tag)
    {
        var d = Path.Combine(Path.GetTempPath(), "rdlcdata_tests_" + tag + "_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(d);
        return d;
    }

    // ---------------------------------------------------------------- main
    public static int RunAll()
    {
        Console.WriteLine("RdlcStudio.Data - tests unitaires");
        Test("décimaux fr/en/invariant", DecimalFormats);
        Test("booléens oui/non/1/0", Booleans);
        Test("dates ISO/fr/en/BC", Dates);
        Test("JSON : tableau + $parameters + casse + colonnes manquantes/inconnues", JsonImport);
        Test("JSON : objet dataset -> tableau, décimaux fr, base64", JsonObjectFormats);
        Test("XML BC ReportDataSet : aplatissement, branches sœurs", XmlBcSiblings);
        Test("XML NAV plat (DataSet_Result/Result) et NewDataSet/Table", XmlFlat);
        Test("XLSX construit en mémoire", XlsxInMemory);
        Test("AL : parse colonnes imbriquées / commentaires / labels / TextConst", AlParseColumns);
        Test("AL : reportextension add/addafter/modify", AlParseExtension);
        Test("AL : FindForLayout sur dépôt factice + cache mtime", AlFindForLayout);
        Test("InferSchema : rd:TypeName > AL > RDL", SchemaPriority);
        Test("Generate : Sales Invoice 1306 (hiérarchie, cohérence, filtres, masques)", GenerateInvoice);
        Test("Generate : reportextension (convention de suffixe)", GenerateExtension);
        Test("Generate : déterminisme + aller-retour ToJson/ImportText", DeterminismAndRoundtrip);
        Test("Images : PNG logo >= 300x100 et QR carré", Images);
        Test("Generate : RDL sans dataset / invalide ne lève pas", NoThrow);
        Test("Generate : drapeaux de Hidden, préfixes, clés de groupe", LayoutHints);
        Test("XML BC : formatteurs, région, dates texte, texte dans un champ nombre", BcXmlAsPrinted);
        Console.WriteLine($"\n{_pass} OK, {_fail} KO");
        foreach (var f in Failures) Console.WriteLine("  - " + f);
        return _fail == 0 ? 0 : 1;
    }

    // ---------------------------------------------------------------- value parsing
    static void DecimalFormats()
    {
        decimal P(string s, ParseHints? h = null) { True(ValueParse.TryDecimal(s, h, out var d), "non parsé: " + s); return d; }
        Eq(1234.56m, P("1234.56")); Eq(1234.56m, P("1 234,56")); Eq(1234.56m, P("1\u00A0234,56")); Eq(1234.56m, P("1\u202F234,56"));
        Eq(1234.56m, P("1,234.56")); Eq(1234.56m, P("1.234,56")); Eq(0.5m, P("0,5")); Eq(-12.5m, P("-12,5")); Eq(-12.5m, P("12,5-"));
        Eq(20m, P("20 %")); Eq(1234m, P("1,234")); Eq(1.234m, P("1,234", new ParseHints { DecimalComma = true }));
        Eq(1234m, P("1.234", new ParseHints { DecimalComma = true })); Eq(1234567.89m, P("1,234,567.89")); Eq(99.9m, P("€ 99,90"));
        True(!ValueParse.TryDecimal("abc", null, out _)); True(!ValueParse.TryDecimal("", null, out _));
    }

    static void Booleans()
    {
        foreach (var s in new[] { "true", "True", "oui", "OUI", "1", "yes", "vrai" }) { True(ValueParse.TryBool(s, out var b) && b, s); }
        foreach (var s in new[] { "false", "non", "0", "no", "faux" }) { True(ValueParse.TryBool(s, out var b) && !b, s); }
        True(!ValueParse.TryBool("peut-être", out _));
    }

    static void Dates()
    {
        DateTime D(string s, ParseHints? h = null) { True(ValueParse.TryDate(s, h, out var d), "non parsée: " + s); return d; }
        var exp = new DateTime(2026, 11, 25);
        Eq(exp, D("2026-11-25")); Eq(exp, D("2026-11-25T00:00:00")); Eq(exp, D("25/11/2026")); Eq(exp, D("11/25/2026")); Eq(exp, D("25.11.2026"));
        Eq(exp, D("25-11-26")); Eq(exp, D("20261125")); Eq(exp, D("2026-11-25T00:00:00Z"));
        Eq(new DateTime(2026, 3, 4), D("04/03/2026", new ParseHints { DayFirst = true })); Eq(new DateTime(2026, 4, 3), D("04/03/2026", new ParseHints { DayFirst = false }));
        Eq(exp, D("25 novembre 2026"));
    }

    // ---------------------------------------------------------------- importers
    static string InvRdl() => Rdl(new[] { "DocumentNo", "Description_Line", "Quantity_Line", "Quantity_LineFormat", "Amount_Line", "Amount_LineFormat", "Posting_Date", "Show_Total", "CompanyPicture", "LineNo_Line" },
        types: new Dictionary<string, string> { ["Posting_Date"] = "System.DateTime", ["Show_Total"] = "System.Boolean", ["CompanyPicture"] = "System.Byte[]", ["LineNo_Line"] = "System.Int32", ["Amount_Line"] = "System.Decimal", ["Quantity_Line"] = "System.Decimal" });

    static void JsonImport()
    {
        var png = Convert.ToBase64String(new byte[] { 1, 2, 3, 4 });
        var json = "[{\"documentno\":\"INV-1\",\"description_line\":\"Chaise\",\"Quantity_Line\":2,\"Amount_Line\":\"1 234,56\",\"Posting_Date\":\"25/11/2026\",\"Show_Total\":\"oui\",\"CompanyPicture\":\"" + png + "\",\"LineNo_Line\":\"10000\",\"Mystery\":\"x\"}," +
                   "{\"DocumentNo\":\"INV-1\",\"Description_Line\":\"Table\",\"Quantity_Line\":1.5,\"Amount_Line\":99.9,\"Posting_Date\":\"2026-11-26\",\"Show_Total\":0}]";
        var r = ReportData.ImportText(json, InvRdl());
        Eq("json", r.Source); var rows = r.DataSets["DataSet_Result"];
        Eq(2, rows.Count);
        Eq("INV-1", (string?)rows[0]["DocumentNo"], "casse colonnes");
        Eq("Chaise", (string?)rows[0]["Description_Line"]);
        Eq(1234.56m, (decimal)rows[0]["Amount_Line"]!); Eq(2m, (decimal)rows[0]["Quantity_Line"]!);
        Eq(new DateTime(2026, 11, 25), (DateTime)rows[0]["Posting_Date"]!); Eq(new DateTime(2026, 11, 26), (DateTime)rows[1]["Posting_Date"]!);
        Eq(true, (bool)rows[0]["Show_Total"]!); Eq(false, (bool)rows[1]["Show_Total"]!);
        True(((byte[])rows[0]["CompanyPicture"]!).SequenceEqual(new byte[] { 1, 2, 3, 4 }), "base64");
        Eq(10000, (int)rows[0]["LineNo_Line"]!, "int depuis chaîne");
        Eq(1.5m, (decimal)rows[1]["Quantity_Line"]!);
        True(rows[1]["CompanyPicture"] == null, "colonne manquante -> null");
        True(r.Notes.Any(n => n.Contains("Mystery")), "note colonne inconnue");
        True(r.Notes.Any(n => n.Contains("missing")), "note colonnes manquantes");
        var withParams = ReportData.ImportText("{\"DataSet_Result\":" + json + ",\"$parameters\":{\"Page_Caption\":\"Page\",\"N\":3}}", InvRdl());
        Eq("Page", withParams.Parameters["Page_Caption"]); Eq("3", withParams.Parameters["N"]); Eq(2, withParams.DataSets["DataSet_Result"].Count);
    }

    static void JsonObjectFormats()
    {
        var rdl = InvRdl();
        var r = ReportData.ImportText("\u00EF\u00BB\u00BF".Length > 0 ? "{\"DataSet_Result\":[{\"Amount_Line\":\"12,5\",\"Posting_Date\":\"31/12/2026\"},{\"Amount_Line\":\"1 000,00\",\"Posting_Date\":\"01/01/2027\"}]}" : "", rdl);
        var rows = r.DataSets["DataSet_Result"];
        Eq(12.5m, (decimal)rows[0]["Amount_Line"]!); Eq(1000m, (decimal)rows[1]["Amount_Line"]!);
        Eq(new DateTime(2026, 12, 31), (DateTime)rows[0]["Posting_Date"]!); Eq(new DateTime(2027, 1, 1), (DateTime)rows[1]["Posting_Date"]!);
        var one = ReportData.ImportText("{\"value\":[{\"DocumentNo\":\"A\"}]}", rdl);
        Eq(1, one.DataSets["DataSet_Result"].Count);
        var bad = ReportData.ImportText("{ not json", rdl);
        True(bad.Notes.Count > 0, "JSON invalide -> note, pas d'exception");
    }

    static void XmlBcSiblings()
    {
        var rdl = Rdl(new[] { "DocumentNo", "Total", "Desc_Line", "Qty_Line", "VATBase_VATAmountLine" },
            types: new Dictionary<string, string> { ["Total"] = "System.Decimal", ["Qty_Line"] = "System.Decimal", ["VATBase_VATAmountLine"] = "System.Decimal" });
        var xml = @"<?xml version=""1.0"" encoding=""utf-8"" standalone=""yes""?>
<ReportDataSet name=""Standard Sales - Invoice"" id=""1306""><DataItems>
 <DataItem name=""Header""><Columns><Column name=""DocumentNo"">INV-1</Column><Column name=""Total"" decimalformatter=""0.00"">1234.50</Column></Columns>
  <DataItems>
   <DataItem name=""Line""><Columns><Column name=""Desc_Line"">A</Column><Column name=""Qty_Line"" decimalformatter=""x"">2</Column></Columns></DataItem>
   <DataItem name=""Line""><Columns><Column name=""Desc_Line"">B</Column><Column name=""Qty_Line"" decimalformatter=""x"">3.5</Column></Columns></DataItem>
   <DataItem name=""VATAmountLine""><Columns><Column name=""VATBase_VATAmountLine"" decimalformatter="""">100</Column></Columns></DataItem>
  </DataItems></DataItem></DataItems></ReportDataSet>";
        var r = ReportData.ImportText(xml, rdl);
        Eq("xml", r.Source); var rows = r.DataSets["DataSet_Result"];
        Eq(3, rows.Count, "une ligne par feuille");
        Eq("INV-1", (string?)rows[0]["DocumentNo"]); Eq("INV-1", (string?)rows[2]["DocumentNo"], "colonnes du parent recopiées");
        Eq(1234.5m, (decimal)rows[1]["Total"]!);
        Eq("A", (string?)rows[0]["Desc_Line"]); Eq("B", (string?)rows[1]["Desc_Line"]); Eq(3.5m, (decimal)rows[1]["Qty_Line"]!);
        True(rows[2]["Desc_Line"] == null && rows[2]["Qty_Line"] == null, "colonnes des branches sœurs vides");
        True(rows[0]["VATBase_VATAmountLine"] == null && (decimal)rows[2]["VATBase_VATAmountLine"]! == 100m, "branche TVA");
        // sibling DataItems nested one level deeper (Line -> sub items) and several top level DataItems
        var xml2 = @"<ReportDataSet><DataItems>
 <DataItem name=""H1""><Columns><Column name=""DocumentNo"">X</Column></Columns><DataItems>
   <DataItem name=""Line""><Columns><Column name=""Desc_Line"">L1</Column></Columns><DataItems>
      <DataItem name=""Ass""><Columns><Column name=""Qty_Line"">1</Column></Columns></DataItem>
      <DataItem name=""Ass""><Columns><Column name=""Qty_Line"">2</Column></Columns></DataItem></DataItems></DataItem></DataItems></DataItem>
 <DataItem name=""H2""><Columns><Column name=""DocumentNo"">Y</Column></Columns></DataItem></DataItems></ReportDataSet>";
        var rows2 = ReportData.ImportText(xml2, rdl).DataSets["DataSet_Result"];
        Eq(3, rows2.Count); Eq("L1", (string?)rows2[1]["Desc_Line"]); Eq("Y", (string?)rows2[2]["DocumentNo"]); True(rows2[2]["Desc_Line"] == null);
    }

    static void XmlFlat()
    {
        var rdl = Rdl(new[] { "No_", "Name", "Amount" }, types: new Dictionary<string, string> { ["Amount"] = "System.Decimal" });
        var nav = "<DataSet_Result><Result><No_>C1</No_><Name>Adatum</Name><Amount>1234.5</Amount></Result><Result><No_>C2</No_><Name>Fabrikam</Name><Amount>2,5</Amount></Result></DataSet_Result>";
        var r = ReportData.ImportText(nav, rdl); var rows = r.DataSets["DataSet_Result"];
        Eq(2, rows.Count); Eq("C2", (string?)rows[1]["No_"]); Eq(1234.5m, (decimal)rows[0]["Amount"]!); Eq(2.5m, (decimal)rows[1]["Amount"]!);
        var ds = "<NewDataSet><Table><No_>C1</No_><Name>A</Name></Table><Table><No_>C2</No_><Name>B</Name></Table></NewDataSet>";
        Eq(2, ReportData.ImportText(ds, rdl).DataSets["DataSet_Result"].Count);
        var enc = ReportData.ImportText("<DataSet_Result><Result><No_x002E_>Z</No_x002E_></Result></DataSet_Result>", Rdl(new[] { "No." }));
        Eq("Z", (string?)enc.DataSets["DataSet_Result"][0]["No."], "nom XML encodé");
    }

    static byte[] BuildXlsx(bool inlineStrings)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Add(string name, string content) { var e = z.CreateEntry(name); using var w = new StreamWriter(e.Open(), new UTF8Encoding(false)); w.Write(content); }
            Add("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>");
            Add("xl/workbook.xml", "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Readme\" sheetId=\"1\" r:id=\"rId1\"/><sheet name=\"Data\" sheetId=\"2\" r:id=\"rId2\"/></sheets></workbook>");
            Add("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId2\" Target=\"worksheets/sheet2.xml\"/></Relationships>");
            Add("xl/styles.xml", "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"dd/mm/yyyy\"/></numFmts><cellXfs count=\"3\"><xf numFmtId=\"0\"/><xf numFmtId=\"14\"/><xf numFmtId=\"164\"/></cellXfs></styleSheet>");
            Add("xl/sharedStrings.xml", "<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><si><t>DocumentNo</t></si><si><t>Description_Line</t></si><si><t>Quantity_Line</t></si><si><t>Amount_Line</t></si><si><t>Posting_Date</t></si><si><t>Show_Total</t></si><si><t>INV-1</t></si><si><t>Chaise &amp; table</t></si><si><t>1 234,56</t></si><si><t>Notes only</t></si></sst>");
            Add("xl/worksheets/sheet1.xml", "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData><row r=\"1\"><c r=\"A1\" t=\"s\"><v>9</v></c></row></sheetData></worksheet>");
            string S(string r, int idx, string text) => inlineStrings ? $"<c r=\"{r}\" t=\"inlineStr\"><is><t>{text}</t></is></c>" : $"<c r=\"{r}\" t=\"s\"><v>{idx}</v></c>";
            Add("xl/worksheets/sheet2.xml", "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>" +
                "<row r=\"1\">" + S("A1", 0, "DocumentNo") + S("B1", 1, "Description_Line") + S("C1", 2, "Quantity_Line") + S("D1", 3, "Amount_Line") + S("E1", 4, "Posting_Date") + S("F1", 5, "Show_Total") + "</row>" +
                "<row r=\"2\">" + S("A2", 6, "INV-1") + S("B2", 7, "Chaise &amp; table") + "<c r=\"C2\"><v>2.5</v></c>" + S("D2", 8, "1 234,56") + "<c r=\"E2\" s=\"2\"><v>46351</v></c><c r=\"F2\" t=\"b\"><v>1</v></c></row>" +
                "<row r=\"3\"><c r=\"A3\" t=\"str\"><v>INV-2</v></c><c r=\"C3\"><v>7</v></c><c r=\"D3\"><v>99.9</v></c><c r=\"E3\" s=\"1\"><v>46352</v></c><c r=\"F3\" t=\"b\"><v>0</v></c></row>" +
                "<row r=\"4\"/></sheetData></worksheet>");
        }
        return ms.ToArray();
    }

    static void XlsxInMemory()
    {
        foreach (var inline in new[] { false, true })
        {
            using var s = new MemoryStream(BuildXlsx(inline));
            var r = ReportData.ImportXlsx(s, InvRdl());
            Eq("xlsx", r.Source); var rows = r.DataSets["DataSet_Result"];
            Eq(2, rows.Count, "lignes (inline=" + inline + ")");
            Eq("INV-1", (string?)rows[0]["DocumentNo"]); Eq("Chaise & table", (string?)rows[0]["Description_Line"]);
            Eq(2.5m, (decimal)rows[0]["Quantity_Line"]!); Eq(1234.56m, (decimal)rows[0]["Amount_Line"]!, "décimal formaté fr");
            Eq(new DateTime(2026, 11, 25), (DateTime)rows[0]["Posting_Date"]!, "date sérielle (style 164)"); Eq(new DateTime(2026, 11, 26), (DateTime)rows[1]["Posting_Date"]!, "date sérielle (style 14)");
            Eq(true, (bool)rows[0]["Show_Total"]!); Eq(false, (bool)rows[1]["Show_Total"]!);
            Eq("INV-2", (string?)rows[1]["DocumentNo"]); Eq(99.9m, (decimal)rows[1]["Amount_Line"]!);
        }
        var path = Path.Combine(TempDir("xlsx"), "data.xlsx");
        File.WriteAllBytes(path, BuildXlsx(false));
        Eq(2, ReportData.ImportFile(path, InvRdl()).DataSets["DataSet_Result"].Count, "ImportFile .xlsx");
    }

    // ---------------------------------------------------------------- AL parsing
    const string AlSalesInvoice = @"
report 50100 ""Test Sales Invoice""
{
    RDLCLayout = './Layouts/SalesInvoice.rdlc';
    WordLayout = './Layouts/SalesInvoice.docx';
    // dataitem(Fake; Integer) { column(Fake; 1) { } }
    dataset
    {
        dataitem(Header; ""Sales Invoice Header"")
        {
            column(CompanyAddress1; CompanyAddr[1]) { }
            column(CompanyPicture; CompanyInfo.Picture) { }
            column(DocumentTitle_Lbl; DocumentTitleLbl) { }
            column(DocumentNo; ""No."") { }
            column(DocumentDate; Format(""Document Date"", 0, 4)) { }
            column(DueDate; Format(""Due Date"", 0, 4)) { }
            column(WeirdExpr; Format(Round(Amount * (1 + ""VAT %"" / 100), 0.01), 0, '<Precision,2:2><Standard Format,0>')) { /* nested ) ( 'quote' */ IncludeCaption = true; }
            column(Cmt; ""Text with ; semicolon (and paren"") { } // trailing comment with ) paren
            dataitem(Line; ""Sales Invoice Line"")
            {
                DataItemLink = ""Document No."" = field(""No."");
                column(LineNo_Line; ""Line No."") { }
                column(Type_Line; Type) { }
                column(Description_Line; Description) { }
                column(Quantity_Line; Quantity) { }
                column(UnitPrice; ""Unit Price"") { AutoFormatType = 2; }
                column(LineAmount_Line; ""Line Amount"") { }
                column(VATPct_Line; ""VAT %"") { }
                dataitem(AssemblyLine; ""Posted Assembly Line"")
                {
                    column(Description_AssemblyLine; Description) { }
                    column(LineNo_AssemblyLine; ""Line No."") { }
                }
            }
            dataitem(VATAmountLine; ""VAT Amount Line"")
            {
                column(VATAmount_VATAmountLine; ""VAT Amount"") { }
                column(VATBase_VATAmountLine; ""VAT Base"") { }
                column(VATPct_VATAmountLine; ""VAT %"") { }
            }
            dataitem(ReportTotalsLine; ""Report Totals Buffer"")
            {
                column(Description_ReportTotalsLine; Description) { }
                column(Amount_ReportTotalsLine; Amount) { }
                column(AmountFormatted_ReportTotalsLine; ""Amount Formatted"") { }
            }
            dataitem(Totals; Integer)
            {
                column(TotalNetAmount; TotalNetAmount) { }
                column(TotalVATAmount; TotalVATAmount) { }
                column(TotalAmountIncludingVAT; TotalAmountInclVAT) { }
            }
        }
    }
    labels
    {
        DescriptionLbl = 'Description', Comment = 'fr-FR=Désignation';
        QuantityLbl = 'Quantity';
    }
    var
        DocumentTitleLbl: Label 'Invoice', Comment = 'fr-FR=Facture';
        TotalNetAmount, TotalVATAmount, TotalAmountInclVAT: Decimal;
        Text001@1001 : TextConst 'ENU=Total;FRA=Total général';
        CompanyAddr: array[8] of Text[100];
        Counter: Integer;

    trigger OnPreReport()
    begin
        if Counter > 0 then begin
            case Counter of 1: Counter := 2; end;
        end;
    end;
}";

    static string AlLayoutRdl() => Rdl(new[]
    {
        "CompanyAddress1", "CompanyPicture", "DocumentTitle_Lbl", "DocumentNo", "DocumentDate", "DueDate", "WeirdExpr", "Cmt",
        "LineNo_Line", "Type_Line", "Description_Line", "Quantity_Line", "UnitPrice", "UnitPriceFormat", "LineAmount_Line", "LineAmount_LineFormat", "VATPct_Line",
        "Description_AssemblyLine", "LineNo_AssemblyLine", "VATAmount_VATAmountLine", "VATAmount_VATAmountLineFormat", "VATBase_VATAmountLine", "VATPct_VATAmountLine",
        "Description_ReportTotalsLine", "Amount_ReportTotalsLine", "AmountFormatted_ReportTotalsLine", "TotalNetAmount", "TotalVATAmount", "TotalAmountIncludingVAT"
    },
    body: Tablix("Lines", Filter("=Fields!LineNo_Line.Value", "NotEqual", "", "Integer") + Filter("=Fields!Type_Line.Value", "Equal", "2", "Integer"), "=Fields!Description_Line.Value", "=Fields!DocumentNo.Value") +
          Tablix("VAT", Filter("=Cstr(Len(Fields!VATBase_VATAmountLine.Value))", "NotEqual", "0"), "=Fields!VATBase_VATAmountLine.Value") +
          Tablix("Totals", Filter("=Fields!Description_ReportTotalsLine.Value", "NotEqual", ""), "=Fields!Amount_ReportTotalsLine.Value") +
          Tablix("Asm", Filter("=Fields!LineNo_AssemblyLine.Value", "GreaterThan", "0", "Integer"), "=Fields!Description_AssemblyLine.Value") +
          Tablix("Rows", "", "=Fields!DocumentNo.Value"),
    parameters: "<ReportParameters><ReportParameter Name=\"DescriptionLbl\"><DataType>String</DataType><DefaultValue><Values><Value>DescriptionLbl</Value></Values></DefaultValue><Prompt>DescriptionLbl</Prompt></ReportParameter>" +
                "<ReportParameter Name=\"WeirdExprCaption\"><DataType>String</DataType></ReportParameter>" +
                "<ReportParameter Name=\"CustomCaption\"><DataType>String</DataType><DefaultValue><Values><Value>Libellé fixe</Value></Values></DefaultValue></ReportParameter></ReportParameters>");

    static string MakeRepo(out string layout)
    {
        var root = TempDir("repo");
        Directory.CreateDirectory(Path.Combine(root, "src")); Directory.CreateDirectory(Path.Combine(root, "Layouts"));
        File.WriteAllText(Path.Combine(root, "app.json"), "{\"id\":\"00000000-0000-0000-0000-000000000001\",\"name\":\"Test\"}");
        File.WriteAllText(Path.Combine(root, "src", "SalesInvoice.Report.al"), AlSalesInvoice);
        layout = Path.Combine(root, "Layouts", "SalesInvoice.rdlc");
        File.WriteAllText(layout, AlLayoutRdl());
        return root;
    }

    static void AlParseColumns()
    {
        var root = MakeRepo(out _);
        var m = AlProject.Parse(Path.Combine(root, "src", "SalesInvoice.Report.al"))!;
        Eq("report", m.ObjectType); Eq(50100, m.ObjectId); Eq("Test Sales Invoice", m.ObjectName);
        var names = m.Columns.Select(c => c.Name).ToList();
        True(!names.Contains("Fake"), "colonne en commentaire ignorée");
        Eq(26, m.Columns.Count, "nombre de colonnes");
        var weird = m.Columns.First(c => c.Name == "WeirdExpr");
        True(weird.Expression.StartsWith("Format(Round(") && weird.Expression.EndsWith("'<Precision,2:2><Standard Format,0>')"), "expression imbriquée: " + weird.Expression);
        True(weird.IncludeCaption, "IncludeCaption");
        Eq("System.String", weird.TypeName, "Format() => String");
        Eq("\"Text with ; semicolon (and paren\"", m.Columns.First(c => c.Name == "Cmt").Expression);
        Eq("Header", m.Columns.First(c => c.Name == "DocumentNo").DataItem); Eq("Line", m.Columns.First(c => c.Name == "Type_Line").DataItem);
        Eq("AssemblyLine", m.Columns.First(c => c.Name == "LineNo_AssemblyLine").DataItem);
        var di = m.DataItems.ToDictionary(d => d.Name);
        Eq("Header", di["Line"].Parent); Eq("Line", di["AssemblyLine"].Parent); Eq("Header", di["Totals"].Parent); Eq(null, di["Header"].Parent);
        Eq("System.Decimal", m.Columns.First(c => c.Name == "TotalNetAmount").TypeName, "variable Decimal");
        Eq("System.Byte[]", m.Columns.First(c => c.Name == "CompanyPicture").TypeName, "Picture => Byte[]");
        Eq("System.String", m.Columns.First(c => c.Name == "DocumentTitle_Lbl").TypeName, "Label => String");
        Eq("Invoice", m.Labels["DocumentTitleLbl"]); Eq("Facture", m.LabelsFr["DocumentTitleLbl"]); Eq("Description", m.Labels["DescriptionLbl"]); Eq("Désignation", m.LabelsFr["DescriptionLbl"]);
        Eq("Total", m.Labels["Text001"]); Eq("Total général", m.LabelsFr["Text001"]);
        True(m.LayoutPaths.Contains("./Layouts/SalesInvoice.rdlc")); Eq(1, m.LayoutPaths.Count, "le layout Word n'est pas listé");
    }

    static void AlParseExtension()
    {
        var al = @"
reportextension 50200 ""My Ext"" extends ""Standard Sales - Invoice""
{
    dataset
    {
        add(Header)
        {
            column(X_Header; Header.""Custom Field"") { }
        }
        addafter(Line)
        {
            column(X_Line; Line.""Custom Line"") { }
        }
        addlast(Header)
        {
            dataitem(X_Extra; Integer)
            {
                column(Note_X_Extra; 'Hello') { }
            }
        }
        modify(Header) { }
    }
    rendering
    {
        layout(MyLayout)
        {
            Type = RDLC;
            LayoutFile = 'Layouts/Ext.rdlc';
        }
        layout(MyWord) { Type = Word; LayoutFile = 'Layouts/Ext.docx'; }
    }
}";
        var p = Path.Combine(TempDir("ext"), "Ext.al"); File.WriteAllText(p, al);
        var m = AlProject.Parse(p)!;
        Eq("reportextension", m.ObjectType); Eq("Standard Sales - Invoice", m.Extends); Eq(50200, m.ObjectId);
        Eq("Header", m.Columns.First(c => c.Name == "X_Header").DataItem);
        Eq(null, m.Columns.First(c => c.Name == "X_Line").DataItem, "addafter: conteneur inconnu");
        Eq("X_Extra", m.Columns.First(c => c.Name == "Note_X_Extra").DataItem);
        var extra = m.DataItems.First(d => d.Name == "X_Extra"); Eq("Header", extra.Parent); True(!extra.Placeholder);
        Eq(1, m.LayoutPaths.Count); Eq("Layouts/Ext.rdlc", m.LayoutPaths[0]);
    }

    static void AlFindForLayout()
    {
        var root = MakeRepo(out var layout);
        // decoys: must not be read / matched
        Directory.CreateDirectory(Path.Combine(root, ".alpackages")); Directory.CreateDirectory(Path.Combine(root, "node_modules", "x"));
        File.WriteAllText(Path.Combine(root, ".alpackages", "Decoy.al"), AlSalesInvoice.Replace("50100", "99999"));
        File.WriteAllText(Path.Combine(root, "node_modules", "x", "Decoy2.al"), AlSalesInvoice.Replace("50100", "99998"));
        File.WriteAllText(Path.Combine(root, "src", "Codeunit.al"), "codeunit 50000 Foo { }");
        // an extension pointing at another layout using LayoutFile (+ a Word layout)
        File.WriteAllText(Path.Combine(root, "Layouts", "Ext.rdlc"), "<Report/>");
        File.WriteAllText(Path.Combine(root, "src", "Ext.al"), "reportextension 50200 \"My Ext\" extends \"Standard Sales - Invoice\" { rendering { layout(L) { Type = RDLC; LayoutFile = 'Layouts/Ext.rdlc'; } } }");
        var link = AlProject.FindForLayout(layout);
        True(link != null, "trouvé"); Eq(50100, link!.ObjectId); Eq("report", link.ObjectType); Eq("Test Sales Invoice", link.ObjectName);
        True(link.LayoutFiles.Any(f => string.Equals(Path.GetFullPath(f), Path.GetFullPath(layout), StringComparison.OrdinalIgnoreCase)), "layout résolu en chemin absolu");
        var ext = AlProject.FindForLayout(Path.Combine(root, "Layouts", "Ext.rdlc"));
        True(ext != null, "reportextension trouvée"); Eq("reportextension", ext!.ObjectType); Eq("Standard Sales - Invoice", ext.Extends);
        var all = AlProject.FindReports(root);
        Eq(2, all.Count, "FindReports (report + reportextension, sans decoys ni codeunit)");
        True(AlProject.FindForLayout(Path.Combine(root, "Layouts", "Unknown.rdlc")) == null, "layout inconnu => null");
        // cache invalidation by mtime / size
        var alFile = Path.Combine(root, "src", "SalesInvoice.Report.al");
        File.WriteAllText(alFile, AlSalesInvoice.Replace("50100", "50101"));
        File.SetLastWriteTimeUtc(alFile, DateTime.UtcNow.AddMinutes(5));
        Eq(50101, AlProject.FindForLayout(layout)!.ObjectId, "cache invalidé par mtime");
        // a new AL file (directory touched) is picked up immediately, without waiting for the periodic full scan
        File.WriteAllText(Path.Combine(root, "Layouts", "Late.rdlc"), "<Report/>");
        File.WriteAllText(Path.Combine(root, "src", "Late.al"), "report 50300 Late { RDLCLayout = 'Layouts/Late.rdlc'; dataset { } }");
        True(AlProject.FindForLayout(Path.Combine(root, "Layouts", "Late.rdlc"))?.ObjectId == 50300, "nouveau fichier AL détecté");
        File.Delete(Path.Combine(root, "src", "Late.al"));
        True(AlProject.FindForLayout(Path.Combine(root, "Layouts", "Late.rdlc")) == null, "fichier AL supprimé => lien disparu");
        // no app.json upward => null
        var lonely = Path.Combine(TempDir("lonely"), "x.rdlc"); File.WriteAllText(lonely, "<Report/>");
        True(AlProject.FindForLayout(lonely) == null);
    }

    // ---------------------------------------------------------------- schema / generation
    static void SchemaPriority()
    {
        var root = MakeRepo(out var layout);
        var xml = File.ReadAllText(layout);
        var noAl = ReportData.InferSchema(xml).ToDictionary(f => f.Name);
        Eq("System.Int32", noAl["LineNo_Line"].TypeName, "Filter DataType Integer");
        Eq("System.Decimal", noAl["UnitPrice"].TypeName, "paire <X>Format");
        Eq("System.Decimal", noAl["LineAmount_Line"].TypeName, "paire <X>Format");
        Eq("System.String", noAl["UnitPriceFormat"].TypeName);
        Eq("System.String", noAl["DocumentTitle_Lbl"].TypeName);
        var withAl = ReportData.InferSchema(xml, layout).ToDictionary(f => f.Name);
        Eq("System.Byte[]", withAl["CompanyPicture"].TypeName, "AL Picture");
        Eq("System.Decimal", withAl["TotalNetAmount"].TypeName, "AL var Decimal");
        Eq("Line", withAl["Description_Line"].DataItem); Eq("Header", withAl["DocumentNo"].DataItem); Eq("\"No.\"", withAl["DocumentNo"].Source);
        // explicit rd:TypeName beats everything
        var typed = Rdl(new[] { "TotalNetAmount", "DocumentNo" }, types: new Dictionary<string, string> { ["TotalNetAmount"] = "System.String" });
        Eq("System.String", ReportData.InferSchema(typed, layout).First(f => f.Name == "TotalNetAmount").TypeName, "rd:TypeName > AL");
        // RDL-only signals
        var sig = Rdl(new[] { "Flag", "Img", "Cnt", "Amt", "Dt", "Plain", "OutputNo", "ShowThing" },
            body: Tablix("T", Filter("=Fields!Flag.Value", "Equal", "true", "Boolean"), "=Sum(Fields!Amt.Value) &amp; Convert.ToBase64String(Fields!Img.Value) &amp; Format(Fields!Dt.Value, \"dd/MM/yyyy\") &amp; IIF(Fields!Cnt.Value &gt; 0, 1, 0)"));
        var s = ReportData.InferSchema(sig).ToDictionary(f => f.Name);
        Eq("System.Boolean", s["Flag"].TypeName); Eq("System.Byte[]", s["Img"].TypeName); Eq("System.Decimal", s["Amt"].TypeName); Eq("System.DateTime", s["Dt"].TypeName);
        Eq("System.Decimal", s["Cnt"].TypeName, "comparaison numérique"); Eq("System.Int32", s["OutputNo"].TypeName, "convention de nom"); Eq("System.Boolean", s["ShowThing"].TypeName, "convention Show*");
    }

    static bool TablixOk(string xml, ReportDataResult res)
    {
        var info = RdlReader.Parse(xml);
        var ds = info.DataSets[0];
        foreach (var tx in info.Tablixes.Where(t => t.Filters.Count > 0))
        {
            var rows = res.DataSets[ds.Name];
            var keyed = tx.Filters.Select(s => (s, key: ds.Fields.First(f => f.Name == s.Field).DataField)).ToList();
            if (!rows.Any(r => keyed.All(p => p.s.Eval(r.TryGetValue(p.key, out var v) ? v : null)))) { Console.WriteLine("    tablix sans ligne: " + tx.Name); return false; }
        }
        return true;
    }

    static void GenerateInvoice()
    {
        var root = MakeRepo(out var layout);
        var xml = File.ReadAllText(layout);
        var res = ReportData.Generate(xml, layout, new GenerateOptions { LineCount = 5 });
        var rows = res.DataSets["DataSet_Result"];
        True(res.Notes.Any(n => n.StartsWith("AL source")), "AL trouvé: " + string.Join(" | ", res.Notes));
        // 1 header + 5 lines + 2 assembly + 1 VAT + 3 totals + 1 Totals
        Eq(11, rows.Count, "nombre de lignes");
        string? S(DataRowDict r, string k) => r[k] as string;
        bool Has(DataRowDict r, string k) => r.TryGetValue(k, out var v) && v != null && !(v is string s && s.Length == 0);
        var docNo = S(rows[0], "DocumentNo"); True(!string.IsNullOrEmpty(docNo));
        True(rows.All(r => S(r, "DocumentNo") == docNo), "même n° de document partout");
        True(Has(rows[0], "LineNo_Line") && !Has(rows[0], "VATBase_VATAmountLine"), "jointure externe : l'en-tête n'a pas de ligne à lui");
        // Outer join: a line with assembly lines under it only appears on their rows.
        var lines = rows.Where(r => Has(r, "LineNo_Line")).GroupBy(r => r["LineNo_Line"]).Select(g => g.First()).ToList();
        Eq(5, lines.Count, "lignes articles");
        True(lines.All(r => !Has(r, "VATBase_VATAmountLine") && !Has(r, "Amount_ReportTotalsLine") && !Has(r, "TotalNetAmount")), "branches sœurs vides");
        var asm = rows.Where(r => Has(r, "LineNo_AssemblyLine")).ToList();
        Eq(2, asm.Count); True(asm.All(r => Has(r, "LineNo_Line") && Has(r, "Description_Line")), "AssemblyLine hérite de la ligne parente");
        decimal net = 0;
        foreach (var l in lines)
        {
            var q = (decimal)l["Quantity_Line"]!; var up = (decimal)l["UnitPrice"]!; var la = (decimal)l["LineAmount_Line"]!;
            True(la <= q * up && la >= q * up * 0.85m, $"montant ligne cohérent q={q} pu={up} m={la}");
            net += la; Eq(2, (int)l["Type_Line"]! == 2 ? 2 : 0, "Type article (2) pour les lignes, filtre Tablix");
        }
        var vat = rows.Single(r => Has(r, "VATBase_VATAmountLine"));
        Eq(net, (decimal)vat["VATBase_VATAmountLine"]!, "base TVA = somme des lignes"); Eq(20m, (decimal)vat["VATPct_VATAmountLine"]!);
        Eq(Math.Round(net * 0.2m, 2), (decimal)vat["VATAmount_VATAmountLine"]!, "TVA 20 %");
        var tot = rows.Single(r => Has(r, "TotalNetAmount"));
        Eq(net, (decimal)tot["TotalNetAmount"]!); Eq((decimal)tot["TotalNetAmount"]! + (decimal)tot["TotalVATAmount"]!, (decimal)tot["TotalAmountIncludingVAT"]!, "HT + TVA = TTC");
        var tl = rows.Where(r => Has(r, "Description_ReportTotalsLine")).ToList(); Eq(3, tl.Count, "ReportTotalsLine : sous-total, TVA, total TTC");
        Eq(net, (decimal)tl[0]["Amount_ReportTotalsLine"]!); Eq((decimal)tot["TotalAmountIncludingVAT"]!, (decimal)tl[2]["Amount_ReportTotalsLine"]!);
        // masks, captions, images, formats
        True(rows.All(r => S(r, "LineAmount_LineFormat") == "#,##0.00"), "masque VB");
        Eq("Invoice", S(rows[0], "DocumentTitle_Lbl"), "label AL (langue EN devinée)");
        var pic = (byte[])rows[0]["CompanyPicture"]!; True(pic.Length > 100 && pic[0] == 0x89 && pic[1] == 0x50, "PNG");
        True(DateTime.TryParse(S(rows[0], "DueDate") ?? "x", CultureInfo.InvariantCulture, out var due) && due > DateTime.Parse(S(rows[0], "DocumentDate")!, CultureInfo.InvariantCulture), "échéance > date document");
        True(TablixOk(xml, res), "chaque Tablix filtré reçoit au moins une ligne");
        // the main Lines tablix filter (LineNo<>'' AND Type=2) is satisfied exactly by the 5 item lines
        Eq(5, rows.Where(r => Has(r, "LineNo_Line") && (int)r["Type_Line"]! == 2).Select(r => r["LineNo_Line"]).Distinct().Count(), "Tablix Lines");
        // parameters: RDL default equal to the name is ignored => AL label ; explicit default kept ; caption fallback readable
        Eq("Description", res.Parameters["DescriptionLbl"]); Eq("Libellé fixe", res.Parameters["CustomCaption"]);
        True(res.Parameters["WeirdExprCaption"].Length > 0 && res.Parameters["WeirdExprCaption"] != "WeirdExprCaption", "caption lisible: " + res.Parameters["WeirdExprCaption"]);
        // French
        var fr = ReportData.Generate(xml, layout, new GenerateOptions { LineCount = 3, Language = "fr" });
        var frows = fr.DataSets["DataSet_Result"];
        Eq(9, frows.Count, "3 lignes dont une avec 2 lignes d'assemblage, TVA, 3 totaux, Totals"); Eq("Total TTC", frows.Last(r => Has(r, "Description_ReportTotalsLine"))["Description_ReportTotalsLine"] as string);
        True(Regex.IsMatch(S(frows[0], "DocumentDate")!, @"^\d{2}/\d{2}/\d{4}$"), "date fr");
        Eq("Facture", S(frows[0], "DocumentTitle_Lbl"), "Comment fr-FR de l'AL");
        var amt = frows.First(r => Has(r, "Amount_ReportTotalsLine") == false && Has(r, "AmountFormatted_ReportTotalsLine") == false);
        var fmtd = frows.Where(r => Has(r, "AmountFormatted_ReportTotalsLine")).Select(r => S(r, "AmountFormatted_ReportTotalsLine")!).ToList();
        True(fmtd.Count == 3 && fmtd.All(s => Regex.IsMatch(s, @"^\d{1,3}([\u00A0 ]\d{3})*,\d{2}$")), "texte numérique fr: " + string.Join("|", fmtd));
        var en = ReportData.Generate(xml, layout, new GenerateOptions { LineCount = 3, Language = "en" }).DataSets["DataSet_Result"];
        var enf = en.Where(r => Has(r, "AmountFormatted_ReportTotalsLine")).Select(r => S(r, "AmountFormatted_ReportTotalsLine")!).ToList();
        True(enf.All(s => Regex.IsMatch(s, @"^\d{1,3}(,\d{3})*\.\d{2}$")), "texte numérique en: " + string.Join("|", enf));
    }

    static void GenerateExtension()
    {
        // Base-report columns are NOT in the repo: groups come from suffix conventions + RDL hints
        var root = TempDir("extgen");
        File.WriteAllText(Path.Combine(root, "app.json"), "{}");
        Directory.CreateDirectory(Path.Combine(root, "src")); Directory.CreateDirectory(Path.Combine(root, "Layouts"));
        File.WriteAllText(Path.Combine(root, "src", "Ext.al"), @"reportextension 50200 ""My Ext"" extends ""Standard Sales - Invoice""
{
    dataset { add(Header) { column(X_Header; Header.""Custom"") { } } add(Line) { column(X_Line; Line.""Custom Line"") { } } }
    rendering { layout(L) { Type = RDLC; LayoutFile = 'Layouts/Ext.rdlc'; } }
}");
        var fields = new[] { "DocumentNo", "X_Header", "No_Header", "Description_Line", "LineNo_Line", "Quantity_Line", "Quantity_LineFormat", "LineAmount_Line", "LineAmount_LineFormat", "X_Line",
            "VATAmount_VATAmountLine", "VATBase_VATAmountLine", "VATAmount_VATAmountLineFormat", "VATIdentifier_VATAmountLine", "Description_ReportTotalsLine", "Amount_ReportTotalsLine", "DescriptionLbl", "TotalAmountIncludingVAT_Lbl" };
        var rdl = Rdl(fields, body:
            Tablix("Lines", Filter("=Fields!LineNo_Line.Value", "NotEqual", "", "Integer"), "=Fields!Description_Line.Value", "=Fields!LineNo_Line.Value") +
            Tablix("VAT", Filter("=Cstr(Len(Fields!VATIdentifier_VATAmountLine.Value))", "NotEqual", "0"), "=Fields!VATBase_VATAmountLine.Value"));
        var layout = Path.Combine(root, "Layouts", "Ext.rdlc"); File.WriteAllText(layout, rdl);
        var res = ReportData.Generate(rdl, layout, new GenerateOptions { LineCount = 4 });
        True(res.Notes.Any(n => n.Contains("reportextension")), "note reportextension: " + string.Join(" | ", res.Notes));
        var rows = res.DataSets["DataSet_Result"];
        bool Has(DataRowDict r, string k) => r.TryGetValue(k, out var v) && v != null && !(v is string s && s.Length == 0);
        Eq(4, rows.Count(r => Has(r, "LineNo_Line")), "lignes d'articles");
        Eq(1, rows.Count(r => Has(r, "VATBase_VATAmountLine")), "une seule ligne TVA (pas de totaux dupliqués)");
        True(rows.Where(r => Has(r, "VATBase_VATAmountLine")).All(r => !Has(r, "LineNo_Line") && !Has(r, "Description_Line")), "branches sœurs");
        Eq(3, rows.Count(r => Has(r, "Amount_ReportTotalsLine")), "ReportTotalsLine");
        True(rows.All(r => Has(r, "DescriptionLbl")), "labels sur toutes les lignes");
        var sc = ReportData.InferSchema(rdl, layout).ToDictionary(f => f.Name);
        Eq("Header", sc["X_Header"].DataItem); Eq("Line", sc["Description_Line"].DataItem);
        True(TablixOk(rdl, res));
    }

    static void DeterminismAndRoundtrip()
    {
        var root = MakeRepo(out var layout); var xml = File.ReadAllText(layout);
        var a = ReportData.ToJson(ReportData.Generate(xml, layout, new GenerateOptions()));
        var b = ReportData.ToJson(ReportData.Generate(xml, layout, new GenerateOptions()));
        Eq(a, b, "déterminisme");
        var res = ReportData.Generate(xml, layout, new GenerateOptions());
        var back = ReportData.ImportText(ReportData.ToJson(res), xml);
        Eq(res.DataSets["DataSet_Result"].Count, back.DataSets["DataSet_Result"].Count);
        for (int i = 0; i < res.DataSets["DataSet_Result"].Count; i++)
            foreach (var kv in res.DataSets["DataSet_Result"][i])
                True(CorpusRun.Eq(kv.Value, back.DataSets["DataSet_Result"][i][kv.Key]), $"aller-retour ligne {i} colonne {kv.Key}");
        foreach (var kv in res.Parameters) Eq(kv.Value, back.Parameters[kv.Key]);
        using var doc = JsonDocument.Parse(a);
        True(doc.RootElement.TryGetProperty("DataSet_Result", out _) && doc.RootElement.TryGetProperty("$parameters", out _), "forme JSON");
        // generated data survives even when the importer only knows the RDL (no AL): ISO dates and base64 are re-typed from $types
        var plain = ReportData.ImportText(a, xml);
        True(plain.DataSets["DataSet_Result"][0]["CompanyPicture"] is byte[], "byte[] restauré");
    }

    static void Images()
    {
        foreach (var (name, minW, minH, square) in new[] { ("logo", 300, 100, false), ("qr", 100, 100, true) })
        {
            var rdl = Rdl(new[] { name == "logo" ? "CompanyPicture" : "QRCode_Picture" }, types: new Dictionary<string, string> { [name == "logo" ? "CompanyPicture" : "QRCode_Picture"] = "System.Byte[]" });
            var img = (byte[])ReportData.Generate(rdl, null, new GenerateOptions()).DataSets["DataSet_Result"][0].Values.First()!;
            True(img.Length > 8 && img[0] == 0x89 && img[1] == 0x50 && img[2] == 0x4E && img[3] == 0x47, "signature PNG");
            int w = (img[16] << 24) | (img[17] << 16) | (img[18] << 8) | img[19], h = (img[20] << 24) | (img[21] << 16) | (img[22] << 8) | img[23];
            True(w >= minW && h >= minH, $"{name}: {w}x{h}"); if (square) Eq(w, h, "QR carré");
            // zlib stream decodes
            using var ms = new MemoryStream(img); ms.Position = 8; // chunks: find IDAT
            var idat = new MemoryStream();
            while (ms.Position < ms.Length)
            {
                var hdr = new byte[8]; if (ms.Read(hdr, 0, 8) < 8) break; int len = (hdr[0] << 24) | (hdr[1] << 16) | (hdr[2] << 8) | hdr[3];
                var data = new byte[len]; ms.Read(data, 0, len); ms.Position += 4;
                if (Encoding.ASCII.GetString(hdr, 4, 4) == "IDAT") idat.Write(data);
            }
            idat.Position = 0; using var z = new ZLibStream(idat, CompressionMode.Decompress); var outp = new MemoryStream(); z.CopyTo(outp);
            Eq(h * (1 + w * 3), (int)outp.Length, "taille décompressée");
        }
    }

    static void LayoutHints()
    {
        static string Box(string name, string hidden) => $"<Textbox Name=\"{name}\"><Paragraphs><Paragraph><TextRuns><TextRun><Value>x</Value></TextRun></TextRuns></Paragraph></Paragraphs><Hidden>{hidden}</Hidden></Textbox>";
        var body = Box("a", "=IIF(Fields!RecordLinkExist_G.Value = TRUE, FALSE, TRUE)") + Box("b", "=Fields!SkipTotals.Value") + Box("c", "=Not Fields!Extra.Value")
                   + Box("d", "=IIF(Max(Fields!Alt.Value), TRUE, FALSE)") + Box("e", "=Fields!Both.Value") + Box("f", "=Not Fields!Both.Value")
                   + Tablix("T", "", "=Fields!No.Value", "=Fields!IdPicture.Value");
        var fields = new[] { "RecordLinkExist_G", "SkipTotals", "Extra", "Alt", "Both", "No", "IdPicture", "L2G_GBooAdrNonVide" };
        var row = ReportData.Generate(Rdl(fields, body), null, new GenerateOptions()).DataSets["DataSet_Result"][0];
        Eq(true, row["RecordLinkExist_G"], "IIF(X = TRUE, FALSE, TRUE) : visible si vrai");
        Eq(false, row["SkipTotals"], "=X : visible si faux");
        Eq(true, row["Extra"], "=Not X : visible si vrai");
        Eq(false, row["Alt"], "IIF(Max(X), TRUE, FALSE) : visible si faux");
        var schema = ReportData.InferSchema(Rdl(fields, body)).ToDictionary(f => f.Name, f => f.TypeName);
        Eq("System.Boolean", schema["L2G_GBooAdrNonVide"], "préfixe court + GBoo");
        True(schema["IdPicture"] != "System.Byte[]", "une clé de groupe n'est pas une image: " + schema["IdPicture"]);
    }

    static void BcXmlAsPrinted()
    {
        var rdl = Rdl(new[] { "LineAmount", "LineAmountFormat", "OrderDate", "VATAmountTotal", "Qty" });
        const string xml = """
            <?xml version="1.0" standalone="yes"?>
            <ReportDataSet name="Test" id="1" language="fr-FR" formatRegion="en-US">
              <DataItems><DataItem name="Header"><Columns>
                <Column name="OrderDate">03/11/2026</Column>
                <Column name="VATAmountTotal">Montant TVA</Column>
              </Columns>
              <DataItems><DataItem name="Line"><Columns>
                <Column name="LineAmount" decimalformatter="#,##0.00">1890</Column>
                <Column name="Qty" decimalformatter="#,##0.#####">2</Column>
              </Columns></DataItem></DataItems>
              </DataItem></DataItems>
            </ReportDataSet>
            """;
        var r = ReportData.ImportText(xml, rdl);
        var row = r.DataSets["DataSet_Result"][0];
        Eq("en-US", r.Culture, "région d'impression");
        Eq(1890m, row["LineAmount"]);
        Eq("#,##0.00", row["LineAmountFormat"], "<X>Format depuis decimalformatter");
        Eq("03/11/2026", row["OrderDate"], "date envoyée en texte : gardée telle qu'imprimée");
        Eq("Montant TVA", row["VATAmountTotal"], "texte dans un champ deviné nombre : gardé");
        var again = ReportData.ImportText(ReportData.ToJson(r), rdl);
        Eq("en-US", again.Culture, "la région survit à <layout>.data.json");
        Eq("03/11/2026", again.DataSets["DataSet_Result"][0]["OrderDate"], "texte toujours texte après aller-retour");
        Eq("Montant TVA", again.DataSets["DataSet_Result"][0]["VATAmountTotal"]);
    }

    static void NoThrow()
    {
        var r1 = ReportData.Generate("<Report xmlns=\"http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition\"/>", null, new GenerateOptions());
        True(r1.Notes.Count > 0);
        var r2 = ReportData.Generate("pas du xml", null, new GenerateOptions());
        True(r2.DataSets.Count == 0);
        Eq(0, ReportData.InferSchema("???").Count);
        var r3 = ReportData.Generate(Rdl(new[] { "A" }), "C:\\does\\not\\exist.rdlc", new GenerateOptions { LineCount = 0, AlPath = "Z:\\nope.al" });
        True(r3.DataSets["DataSet_Result"].Count >= 1);
    }
}
