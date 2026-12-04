using System.Diagnostics;
using System.Text;
using RdlcStudio.Engine;
using RdlcStudio.Data;

// Usage:
//   engine.tests                       unit tests on the bundled sample
//   engine.tests corpus <folder>       lossless round trip + structural fuzzing on real reports
//   engine.tests render <folder> [n]   renders every report (or n of them) before and after edits
var failures = 0;
var checks = 0;
var gate = new object();

void Check(bool ok, string what)
{
    Interlocked.Increment(ref checks);
    if (ok) return;
    lock (gate)
    {
        failures++;
        if (failures <= 40) Console.WriteLine("FAIL " + what);
    }
}

static string ReadText(string path) => File.ReadAllText(path); // strips the BOM, like an editor buffer

static (int Removed, int Added) LineDiff(string a, string b)
{
    // Multiset difference: enough to count touched lines when edits land in several places.
    var counts = new Dictionary<string, int>(StringComparer.Ordinal);
    foreach (var l in a.Split('\n')) counts[l] = counts.GetValueOrDefault(l) + 1;
    var added = 0;
    foreach (var l in b.Split('\n'))
    {
        if (counts.GetValueOrDefault(l) > 0) counts[l]--;
        else added++;
    }
    return (counts.Values.Sum(), added);
}

static void Walk(IEnumerable<ItemModel> items, Action<ItemModel> f)
{
    foreach (var i in items)
    {
        f(i);
        if (i.Children != null) Walk(i.Children, f);
        if (i.Tablix != null)
        {
            Walk(i.Tablix.Rows.SelectMany(r => r.Cells).Where(c => c.Item != null).Select(c => c.Item!), f);
            Walk(i.Tablix.HeaderCells.Where(c => c.Item != null).Select(c => c.Item!), f);
        }
    }
}

static List<ItemModel> All(ReportModel m)
{
    var l = new List<ItemModel>();
    Walk(m.Bands.SelectMany(b => b.Items), l.Add);
    return l;
}

// A table is sound when tracks, cells, spans and members agree.
static string? TableProblem(string xml, string id)
{
    var r = new Report(xml);
    var t = r.Find(id);
    if (t == null) return "missing";
    var cols = t.El("TablixBody", "TablixColumns")!.Els("TablixColumn").Count();
    var rows = t.El("TablixBody", "TablixRows")!.Els("TablixRow").ToList();
    for (var i = 0; i < rows.Count; i++)
    {
        var cells = rows[i].El("TablixCells")!.Els("TablixCell").ToList();
        if (cells.Count != cols) return $"row {i}: {cells.Count} cells for {cols} columns";
        for (var c = 0; c < cells.Count;)
        {
            var span = int.TryParse(cells[c].El("CellContents")?.Text("ColSpan"), out var s) ? s : 1;
            if (c + span > cols) return $"row {i}: span overflows";
            for (var k = c + 1; k < c + span; k++) if (cells[k].El("CellContents") != null) return $"row {i}: covered cell {k} has content";
            c += span;
        }
    }
    static int Leaves(Elem? h)
    {
        var kids = h?.El("TablixMembers")?.Els("TablixMember").ToList() ?? [];
        return kids.Sum(k => k.El("TablixMembers")?.Els("TablixMember").Any() == true ? Leaves(k) : 1);
    }
    if (Leaves(t.El("TablixColumnHierarchy")) != cols) return $"column members {Leaves(t.El("TablixColumnHierarchy"))} != {cols}";
    if (Leaves(t.El("TablixRowHierarchy")) != rows.Count) return $"row members {Leaves(t.El("TablixRowHierarchy"))} != {rows.Count}";
    return null;
}

string Apply(string xml, params Op[] ops) => Editor.Apply(xml, ops).Xml;

void Unit()
{
    var sample = ReadText(Path.Combine(FindRoot(), "samples", "SalesInvoice.rdlc"));
    foreach (var eol in new[] { "\r\n", "\n" })
    {
        var xml = sample.Replace("\r\n", "\n").Replace("\n", eol);
        Check(new Report(xml).Doc.ToXml() == xml, "round trip " + eol.Length);
        var m = new Report(xml).ToModel();
        var all = All(m);
        var tb = all.First(i => i.Type == "Textbox" && !i.InCell);

        var moved = Apply(xml, new Op { Type = "geometry", Boxes = [new Box { Id = tb.Id, X = tb.Left.Px + 37.795275590551 }] });
        Check(LineDiff(xml, moved) == (1, 1), "moving changes one line");
        Check(!moved.Replace(eol, "").Contains('\n') || eol == "\n", "eol kept");
        Check(Apply(xml, new Op { Type = "geometry", Boxes = [new Box { Id = tb.Id, X = tb.Left.Px, Y = tb.Top.Px, W = tb.Width.Px, H = tb.Height.Px }] }) == xml, "no-op geometry is a no-op");
        Check(Apply(xml, new Op { Type = "text", Id = tb.Id, Text = string.Join("\n", tb.Paragraphs!.Select(p => string.Concat(p.Runs.Select(r => r.Value)))) }) == xml || tb.Paragraphs!.Any(p => p.Runs.Count != 1), "no-op text is a no-op");

        var styled = Apply(xml, new Op { Type = "set", Ids = [tb.Id], Style = new() { ["FontWeight"] = "Bold", ["Color"] = "#ff0000", ["TextAlign"] = "Center", ["BackgroundColor"] = "Yellow", ["Border.Style"] = "Solid" } });
        var st = All(new Report(styled).ToModel()).First(i => i.Id == tb.Id);
        Check(st.Paragraphs!.All(p => p.Runs.All(r => r.Style["FontWeight"] == "Bold" && r.Style["Color"] == "#ff0000")), "run styles on runs");
        Check(st.Paragraphs!.All(p => p.Style["TextAlign"] == "Center"), "align on paragraphs");
        Check(st.Style["BackgroundColor"] == "Yellow" && st.Style["Border.Style"] == "Solid", "box styles on box");

        var multi = Apply(xml, new Op { Type = "text", Id = tb.Id, Text = "a < b & c\nsecond" });
        var mt = All(new Report(multi).ToModel()).First(i => i.Id == tb.Id);
        Check(mt.Paragraphs!.Count == 2 && mt.Paragraphs[0].Runs[0].Value == "a < b & c" && mt.Paragraphs[1].Runs[0].Value == "second", "multi line text");

        var (added, ids) = Editor.Apply(xml, [new Op { Type = "add", ItemType = "Textbox", Parent = "body", X = 10, Y = 10, Text = "=Fields!X.Value & \"a\"" }]);
        Check(All(new Report(added).ToModel()).Any(i => i.Id == ids[0] && i.Paragraphs![0].Runs[0].Value == "=Fields!X.Value & \"a\""), "add textbox");
        Check(LineDiff(xml, added).Removed <= 1, "add only inserts (" + LineDiff(xml, added) + ")");
        var back = Apply(added, new Op { Type = "delete", Ids = ids });
        Check(back == xml, "add then delete restores the text");

        var lines = Apply(xml, new Op { Type = "add", ItemType = "Textbox", Parent = "body", Text = "=\"a\" &\n\"b\"" });
        Check(eol == "\n" ? !lines.Contains('\r') : !System.Text.RegularExpressions.Regex.IsMatch(lines, "(?<!\\r)\\n"), "new multi line text uses the file's line ending");
        Check(System.Text.RegularExpressions.Regex.IsMatch("a\nb", "(?<!\\r)\\n"), "the line ending check itself works");

        var (tab, tids) = Editor.Apply(xml, [new Op { Type = "add", ItemType = "Tablix", Parent = "body", X = 0, Y = 900, Fields = ["Description_Line", "Quantity_Line"] }]);
        Check(TableProblem(tab, tids[0]) == null, "new table is sound: " + TableProblem(tab, tids[0]));
        var dup = Editor.Apply(tab, [new Op { Type = "duplicate", Ids = tids }]);
        Check(TableProblem(dup.Xml, dup.Ids[0]) == null && !new Report(dup.Xml).Items.Any(k => k.Key.Contains('~')), "duplicate table keeps names unique");

        var frag = Editor.Copy(tab, tids);
        var pasted = Editor.Apply(xml, [new Op { Type = "paste", Fragments = frag, Parent = "body", X = 50, Y = 60 }]);
        Check(TableProblem(pasted.Xml, pasted.Ids[0]) == null, "paste table in another report");

        var renamed = Editor.Apply(xml, [new Op { Type = "rename", Id = tb.Id, Name = "Renamed_1" }]);
        Check(renamed.Ids[0] == "Renamed_1" && new Report(renamed.Xml).Find("Renamed_1") != null, "rename");

        foreach (var band in new[] { "header", "footer" })
        {
            var off = Apply(xml, new Op { Type = "toggleBand", Id = band, Enabled = false });
            var on = Apply(off, new Op { Type = "toggleBand", Id = band, Enabled = true });
            Check(new Report(off).Band(band) == null && new Report(on).Band(band) != null, "toggle " + band);
        }

        var tid = all.First(i => i.Type == "Tablix").Id;
        var filt = Apply(xml, new Op { Type = "tablix", Id = tid, Filters = [new FilterModel { Expression = "=Fields!A.Value", Operator = "GreaterThan", Values = ["=0"], DataType = "Integer" }], Sort = [new SortModel { Expression = "=Fields!A.Value", Descending = true }] });
        var fm = All(new Report(filt).ToModel()).First(i => i.Id == tid).Tablix!;
        Check(fm.Filters.Count == 1 && fm.Filters[0].DataType == "Integer" && fm.Sort[0].Descending, "filters and sort");

        // Row groups: a header row before and a subtotal row after the detail rows, nested on the second call.
        var g1 = Editor.ApplyDetailed(tab, [new Op { Type = "group", Id = tids[0], Expression = "=Fields!Description_Line.Value", Footer = true }]);
        Check(TableProblem(g1.Xml, tids[0]) == null && g1.Created.Count >= 2 && g1.Log.Count == 1, "group adds a header and a footer row: " + TableProblem(g1.Xml, tids[0]));
        var g2 = Editor.ApplyDetailed(g1.Xml, [new Op { Type = "group", Id = tids[0], Expression = "=Fields!Quantity_Line.Value", Footer = true }]);
        var gr = new Report(g2.Xml);
        var outline = Outline.Describe(gr, gr.ToModel(), new Outline.Options { Item = tids[0], Fields = false, Styles = false });
        Check(TableProblem(g2.Xml, tids[0]) == null && outline.Contains("on =Fields!Description_Line.Value") && outline.Contains("on =Fields!Quantity_Line.Value") && outline.Contains("once per"), "nested groups: " + outline);
        var gt = gr.Find(tids[0])!;
        Check(gt.El("TablixBody", "TablixRows")!.Els("TablixRow").Count() == 6, "two groups give six rows (header, header, header, detail, footer, footer)");
    }

    // Agents send what they mean: sizes with units, booleans and numbers as values, slightly wrong operation names.
    {
        var ops = Editor.ParseOps(System.Text.Json.JsonDocument.Parse("""[{"type":"set","ids":["x"],"x":"2.54cm","y":"10mm","w":96,"h":"12","props":{"Hidden":true,"ZIndex":3},"fields":"A"}]""").RootElement);
        Check(Math.Abs(ops[0].X!.Value - 96) < 0.01 && Math.Abs(ops[0].Y!.Value - 37.795) < 0.01 && ops[0].W == 96 && ops[0].H == 12, "lengths with units or in px");
        Check(ops[0].Props!["Hidden"] == "true" && ops[0].Props!["ZIndex"] == "3" && ops[0].Fields is ["A"], "booleans, numbers and single values");
        var bad = false;
        try { Editor.ParseOps(System.Text.Json.JsonDocument.Parse("""[{"type":"set","x":"wide"}]""").RootElement); } catch (System.Text.Json.JsonException) { bad = true; }
        Check(bad, "a length that is not one is refused");
        string Error(string json, params Op[] o) { try { Editor.Apply(json, o); return ""; } catch (EditException e) { return e.Message; } }
        var typo = Error(sample, new Op { Type = "adGroup", Id = "x" });
        Check(typo.Contains("did you mean") && typo.Contains("Operations:"), "unknown operation lists the right ones: " + typo);
        var second = Error(sample, new Op { Type = "rename", Id = all0(sample), Name = "Ok_1" }, new Op { Type = "frobnicate" });
        Check(second.StartsWith("Operation 2 (frobnicate") && second.Contains("Nothing was saved"), "batch error names the operation: " + second);
        static string all0(string x) => All(new Report(x).ToModel()).First(i => i.Type == "Textbox").Id;
    }

    // A body taller than the page around content that fits: the empty bottom would print a blank page.
    {
        static bool Flagged(string x) => new Report(x).ToModel().Issues.Any(i => i.Message.Contains("blank page"));
        var tall = Editor.Apply(sample, [new Op { Type = "band", Id = "body", H = 2000 }]).Xml;
        Check(!Flagged(sample) && Flagged(tall), "body taller than the page is flagged");
        var group = Editor.ApplyDetailed(sample, [new Op { Type = "group", Id = All(new Report(sample).ToModel()).First(i => i.Type == "Tablix").Id, Expression = "=Fields!No_Line.Value" }]);
        Check(!group.Xml.Contains("<SortExpressions>") || sample.Contains("<SortExpressions>"), "group keeps the data order");
        string Error(Op o) { try { Editor.Apply(sample, [o]); return ""; } catch (EditException e) { return e.Message; } }
        Check(Error(new Op()).Contains("needs a \"type\""), "an operation without type says so");
    }

    // Round 3 of the agent frictions: regions, moves that keep the page, statement groups, repeat warnings, trace bands.
    {
        static string Mini(string items, string fields = "Cust,Month,Amt,Posting_DateCaption,Entry__Posting_Date_", string footer = "") => $"""
            <?xml version="1.0" encoding="utf-8"?>
            <Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition" xmlns:rd="http://schemas.microsoft.com/SQLServer/reporting/reportdesigner">
              <DataSources><DataSource Name="DataSource"><ConnectionProperties><DataProvider>SQL</DataProvider><ConnectString /></ConnectionProperties></DataSource></DataSources>
              <DataSets><DataSet Name="DataSet_Result"><Query><DataSourceName>DataSource</DataSourceName><CommandText /></Query><Fields>{string.Concat(fields.Split(',').Select(f => $"<Field Name=\"{f}\"><DataField>{f}</DataField><rd:TypeName>System.String</rd:TypeName></Field>"))}</Fields></DataSet></DataSets>
              <ReportSections><ReportSection><Body><ReportItems>{items}</ReportItems><Height>8cm</Height><Style /></Body><Width>19cm</Width>
              <Page>{footer}<PageHeight>29.7cm</PageHeight><PageWidth>21cm</PageWidth><LeftMargin>1cm</LeftMargin><RightMargin>1cm</RightMargin><TopMargin>1cm</TopMargin><BottomMargin>1cm</BottomMargin><Style /></Page>
              </ReportSection></ReportSections><rd:ReportUnitType>Cm</rd:ReportUnitType>
            </Report>
            """;
        static string Box(string name, string top, string left = "1cm", string text = "x") =>
            $"<Textbox Name=\"{name}\"><CanGrow>true</CanGrow><KeepTogether>true</KeepTogether><Paragraphs><Paragraph><TextRuns><TextRun><Value>{text}</Value><Style /></TextRun></TextRuns><Style /></Paragraph></Paragraphs><Top>{top}</Top><Left>{left}</Left><Height>0.5cm</Height><Width>3cm</Width><Style /></Textbox>";
        double Cm(string xml, string id, string what) => new Report(xml).Size(new Report(xml).Get(id), what).Px / 96 * 2.54;
        var mini = Mini(Box("A", "1cm") + Box("B", "3cm") + Box("C", "6cm"));

        var region = Editor.ApplyDetailed(mini, [new Op { Type = "delete", Region = new Region { Top = 2 / 2.54 * 96, Bottom = 5 / 2.54 * 96 } }]);
        var left = new Report(region.Xml);
        Check(left.Find("A") != null && left.Find("B") == null && left.Find("C") != null, "delete a region removes only what lies inside");
        Check(Editor.ApplyDetailed(mini, [new Op { Type = "delete", Ids = ["A", "Nope"] }]).Log[0].Contains("'Nope' does not exist"), "deleting an unknown id says so");

        var moved = Editor.ApplyDetailed(mini, [
            new Op { Type = "add", ItemType = "Rectangle", Name = "R", X = 2 / 2.54 * 96, Y = 2 / 2.54 * 96, W = 10 / 2.54 * 96, H = 5 / 2.54 * 96 },
            new Op { Type = "geometry", Boxes = [new Box { Id = "B", X = 3 / 2.54 * 96, Y = 3 / 2.54 * 96 }] },
            new Op { Type = "move", Ids = ["B"], Parent = "R" }]).Xml;
        Check(Math.Abs(Cm(moved, "B", "Left") - 1) < 0.01 && Math.Abs(Cm(moved, "B", "Top") - 1) < 0.01, "move into a rectangle keeps the place on the page");
        var back = Editor.Apply(moved, [new Op { Type = "geometry", Boxes = [new Box { Id = "B", Parent = "body" }] }]).Xml;
        Check(Math.Abs(Cm(back, "B", "Left") - 3) < 0.01 && Math.Abs(Cm(back, "B", "Top") - 3) < 0.01, "geometry with a parent and no position keeps the place too");

        // Round 9: a region drawn around the target rectangle leaves it out, and the reply says where the block went.
        var into = Editor.ApplyDetailed(mini, [
            new Op { Type = "add", ItemType = "Rectangle", Name = "Holder", X = 0, Y = 5 / 2.54 * 96, W = 10 / 2.54 * 96, H = 2 / 2.54 * 96 },
            new Op { Type = "move", Region = new Region { Top = 0, Bottom = 8 / 2.54 * 96 }, Parent = "Holder" }]);
        Check(new Report(into.Xml).Get("A").Parent!.Parent!.Name == "Rectangle" && into.Log[1].Contains("left out Holder") && into.Log[1].Contains("top-left corner is at") && into.Log[1].Contains("moved"),
            "move: a region holding the target leaves it out; the reply says where the block went: " + into.Log[1]);
        // Rows added in the details: named by row number (stable), described as printed for each record, text by cell id.
        var sub = Editor.ApplyDetailed(Mini(""), [
            new Op { Type = "add", ItemType = "Tablix", Name = "L", Fields = ["Amt", "Cust"] },
            new Op { Type = "insertRow", Id = "L", Row = 1, Mode = "below" },
            new Op { Type = "member", Id = "L", Row = 2, Props = new() { ["Hidden"] = "=IsNothing(Fields!Cust.Value)" } },
            new Op { Type = "text", Id = "L@2,0", Text = "second line" }]);
        var subOutline = Outline.Describe(new Report(sub.Xml), new Report(sub.Xml).ToModel());
        Check(subOutline.Contains("each record, line 2 of 2") && sub.Xml.Contains("<Hidden>=IsNothing(Fields!Cust.Value)</Hidden>") && sub.Xml.Contains("second line"),
            "member by row number, text by cell id, a row in the details printed for each record");

        // The statement recipe: four operations, column headers repeating on every page of every customer.
        var stmt = Editor.ApplyDetailed(Mini(""), [
            new Op { Type = "add", ItemType = "Tablix", Name = "T", Fields = ["Entry__Posting_Date_", "Amt"] },
            new Op { Type = "group", Id = "T", Expression = "=Fields!Month.Value", Header = true, Footer = true },
            new Op { Type = "group", Id = "T", Path = "1", Expression = "=Fields!Cust.Value", Header = true, Footer = true },
            new Op { Type = "group", Id = "T", Path = "", Expression = "=Fields!Cust.Value", Header = true, Footer = true, Props = new() { ["PageBreak"] = "Between" } }]);
        Check(stmt.Log[3].Contains("group of its own"), "a group around every row keeps the repeating row apart: " + stmt.Log[3]);
        Check(stmt.Xml.Contains("=Fields!Posting_DateCaption.Value") && !stmt.Xml.Contains("LightGrey"), "new table: caption field as title, no cell borders");
        Check(!new Report(stmt.Xml).ToModel().Issues.Any(i => i.Message.Contains("RepeatOnNewPage")), "statement structure raises no repeat warning");
        var rows = new List<DataRowDict>();
        foreach (var c in new[] { "C1", "C2" }) for (var i = 0; i < 70; i++) rows.Add(new DataRowDict { ["Cust"] = c, ["Month"] = "M" + i / 25, ["Amt"] = $"{c}-{i}", ["Posting_DateCaption"] = "PostingDate", ["Entry__Posting_Date_"] = "d" });
        var stmtData = new ReportDataResult();
        stmtData.DataSets["DataSet_Result"] = rows;
        var stmtPdf = Renderer.Render(stmt.Xml, stmtData, ReportData.InferSchema(stmt.Xml), "PDF");
        if (stmtPdf.Ok)
        {
            using var d = UglyToad.PdfPig.PdfDocument.Open(stmtPdf.Files[0]);
            var heads = d.GetPages().Select(p => p.GetWords().Count(w => w.Text == "PostingDate")).ToList();
            Check(heads.Count >= 4 && heads.All(h => h == 1), "column headers on every page: " + string.Join(",", heads));
        }
        else Check(false, "statement structure renders: " + string.Join(" | ", stmtPdf.Errors.Select(e => e.Message)));
        var byName = Editor.Apply(stmt.Xml, [new Op { Type = "member", Id = "T", Group = "MonthGroup", Props = new() { ["PageBreak"] = "End" } }]).Xml;
        var monthGroup = new Report(byName).Get("T").Descendants("Group").First(g => g.Attr("Name") == "MonthGroup");
        Check(monthGroup.El("PageBreak") != null, "member by group name");
        var lone = Editor.Apply(stmt.Xml, [new Op { Type = "member", Id = "T", Axis = "row", Path = "0.1", Props = new() { ["KeepWithGroup"] = "" } }]).Xml;
        Check(new Report(lone).ToModel().Issues.Any(i => i.Message.Contains("has RepeatOnNewPage but no KeepWithGroup")), "repeating row without KeepWithGroup is flagged");

        // A table inside a merged group row fills it; moving items into an empty cell makes it a rectangle.
        var nested = Editor.ApplyDetailed(stmt.Xml, [
            new Op { Type = "mergeCells", Id = "T", Row = 0, Col = 0, Count = 2 },
            new Op { Type = "cellItem", Id = "T@2,0", ItemType = "Tablix", Name = "Inner", Fields = ["Amt", "Cust", "Month"] }]);
        var outerWidth = new Report(nested.Xml).Get("T").El("TablixBody", "TablixColumns")!.Els("TablixColumn").ToList();
        var innerCols = new Report(nested.Xml).Get("Inner").El("TablixBody", "TablixColumns")!.Els("TablixColumn").ToList();
        var nr = new Report(nested.Xml);
        Check(innerCols.Count == 3 && Math.Abs(nr.Size(nr.Get("Inner"), "Width").Px - nr.Size(outerWidth[0], "Width").Px) < 0.5, "cellItem Tablix takes fields and fills its cell");
        var withBox = Editor.ApplyDetailed(Mini(Box("Note", "6cm")) , [
            new Op { Type = "add", ItemType = "Tablix", Name = "T", Fields = ["Amt", "Cust"], Y = 0 },
            new Op { Type = "group", Id = "T", Expression = "=Fields!Cust.Value", Header = true },
            new Op { Type = "text", Id = "Textbox1", Text = "" },
            new Op { Type = "move", Ids = ["Note"], Parent = "T@1,0" }]);
        Check(withBox.Log[3].Contains("became rectangle") && new Report(withBox.Xml).Get("Note").Parent!.Parent!.Name == "Rectangle", "move into an empty cell: " + withBox.Log[3]);

        // Trace: a bar above the text goes to the page header, "Page 1 / 1" below the content to the footer.
        var printedPage = Mini(
            "<Rectangle Name=\"Bar\"><Top>0cm</Top><Left>0cm</Left><Height>0.4cm</Height><Width>19cm</Width><Style><BackgroundColor>#5b2a4f</BackgroundColor></Style></Rectangle>"
            + Box("Title", "1.5cm", "1cm", "Statement of account") + Box("Line1", "3cm", "1cm", "Opening balance") + Box("Legal", "26.5cm", "1cm", "ACME SAS RCS 123") + Box("Pg", "26.5cm", "15cm", "Page 1 / 1"));
        var printedPdf = Renderer.Render(printedPage, new ReportDataResult(), [], "PDF");
        var bands = PdfTrace.Trace(printedPdf.Files[0]);
        var bandModel = new Report(bands.Xml).ToModel();
        Check(bandModel.Bands.Any(b => b.Id == "header" && b.Items.Count == 1) && bandModel.Bands.Any(b => b.Id == "footer" && b.Items.Count >= 2 && b.Items.All(i => i.Type == "Textbox")), "trace: bar to the page header, legal line and page number to the footer: "
            + string.Join(", ", bandModel.Bands.Select(b => $"{b.Id} {b.Items.Count} ({string.Join(" ", b.Items.Select(i => i.Name + "@" + i.Top.Raw))})")) + " | " + string.Join(" | ", bands.Notes));
        Check(bands.Xml.Contains("Globals!PageNumber") && bands.Xml.Contains("Globals!TotalPages") && !bandModel.Issues.Any(i => i.Message.Contains("blank page")), "trace: page number expression, body sized to its content");

        // Generated data for a statement: several customers, balances that add up, BC-like dates and filters.
        var model = Path.Combine(FindRoot(), "agent-run2", "model", "CustomerDetailTrialBalance.rdl");
        if (File.Exists(model))
        {
            var xml = File.ReadAllText(model);
            var gen = ReportData.Generate(xml, model, new GenerateOptions { LineCount = 4, Documents = 2 }).DataSets["DataSet_Result"];
            var custs = gen.GroupBy(r => r["Customer__No__"]).ToList();
            Check(custs.Count == 2, "documents: 2 gives two customers");
            Check(custs.All(c => Equals(c.Last()["BalanceLCY"], c.First()["DebitPeriodAmount_PreviousDebitAmountLCY___CreditPeriodAmount_PreviousCreditAmountLCY_"])), "closing balance equals the last running balance");
            Check(gen.All(r => !Equals(r["Detailed_Cust__Ledg__Entry__Document_No__"], r["OriginalLedgerEntry__External_Document_No__"])), "external document number differs from the document number");
            Check(!$"{gen[0]["FORMAT_TODAY_0_4_"]}".Contains("Format") && $"{gen[0]["Customer_Date_Filter"]}".Contains(".."), $"today and date filter: {gen[0]["FORMAT_TODAY_0_4_"]}, {gen[0]["Customer_Date_Filter"]}");

            // A layout that does not show BalanceLCY yet, with the customer's name next to sums of the entries.
            var pdfPath = Path.Combine(FindRoot(), "agent-run2", "statement.pdf");
            var draft = PdfTrace.Trace(File.ReadAllBytes(pdfPath), 1, xml).Xml;
            draft = Editor.Apply(draft, [
                new Op { Type = "add", ItemType = "Tablix", Name = "L", Y = 1000, Fields = ["Detailed_Cust__Ledg__Entry__Posting_Date_"] },
                new Op { Type = "group", Id = "L", Expression = "=Fields!Customer__No__.Value", Header = true },
                new Op { Type = "insertColumn", Id = "L", Col = 0, Mode = "after" }]).Xml;
            var header = All(new Report(draft).ToModel()).Where(i => i.Parent.StartsWith("L@1,")).OrderBy(i => i.Parent).ToList();
            draft = Editor.Apply(draft, [
                new Op { Type = "text", Id = header[0].Id, Text = "=Fields!Customer_Name.Value" },
                new Op { Type = "text", Id = header[1].Id, Text = "=Sum(Fields!Detailed_Cust__Ledg__Entry__Debit_Amount__LCY__.Value) - Sum(Fields!Detailed_Cust__Ledg__Entry__Credit_Amount__LCY__.Value)" }]).Xml;
            var drafted = ReportData.Generate(draft, null, new GenerateOptions { LineCount = 4 }).DataSets["DataSet_Result"];
            Check(drafted.Select(r => r["BalanceLCY"]).Distinct().Count() == 4, "an unbound balance column runs with the entries");
            Check(drafted.Select(r => r["Customer_Name"]).Distinct().Count() == 1, "a name next to sums of the entries stays the customer's");
        }

        // Round 5, from the invoice run: page numbers per document, table settings at creation, region offsets, hints.
        {
            var pager = "<PageFooter><Height>1cm</Height><PrintOnFirstPage>true</PrintOnFirstPage><PrintOnLastPage>true</PrintOnLastPage><ReportItems>"
                + Box("Pg", "0cm", "1cm", "=\"p\" &amp; Globals!PageNumber &amp; \"of\" &amp; Globals!TotalPages") + "</ReportItems><Style /></PageFooter>";
            var docs = Editor.ApplyDetailed(Mini("", footer: pager), [
                new Op { Type = "add", ItemType = "Tablix", Name = "T", Fields = ["Amt"], Props = new() { ["DataSetName"] = "DataSet_Result", ["NoRowsMessage"] = "none" },
                         Filters = [new FilterModel { Expression = "=Fields!Amt.Value", Operator = "NotEqual", Values = [""] }] },
                new Op { Type = "group", Id = "T", Path = "", Expression = "=Fields!Cust.Value", Header = true, Props = new() { ["PageBreak"] = "Between", ["ResetPageNumber"] = "true" } }]);
            var tx = new Report(docs.Xml).Get("T");
            Check(tx.Text("DataSetName") == "DataSet_Result" && tx.Text("NoRowsMessage") == "none" && tx.El("Filters") != null, "add Tablix takes its dataset, settings and filters");
            Check(docs.Xml.Contains("<ResetPageNumber>true</ResetPageNumber>"), "group props ResetPageNumber");
            var docsPdf = Renderer.Render(docs.Xml, stmtData, ReportData.InferSchema(docs.Xml), "PDF");
            if (docsPdf.Ok)
            {
                using var d = UglyToad.PdfPig.PdfDocument.Open(docsPdf.Files[0]);
                var feet = d.GetPages().Select(p => p.GetWords().Select(w => w.Text).FirstOrDefault(w => w.StartsWith('p') && w.Contains("of")) ?? "?").ToList();
                Check(feet.Count(f => f.StartsWith("p1of")) == 2 && feet.All(f => f != "?"), "each document counts its pages from 1: " + string.Join(" ", feet));
            }
            else Check(false, "documents with page numbers render: " + string.Join(" | ", docsPdf.Errors.Select(e => e.Message)));
            string Fails(string xml, Op o) { try { Editor.Apply(xml, [o]); return ""; } catch (EditException e) { return e.Message; } }
            Check(Fails(stmt.Xml, new Op { Type = "member", Id = "T", Path = "0.1.0", Props = new() { ["ResetPageNumber"] = "true" } }).Length > 0, "ResetPageNumber without a page break is refused");

            var offset = Editor.Apply(Mini(Box("Coupon", "10cm")), [
                new Op { Type = "add", ItemType = "Rectangle", Name = "R", X = 1 / 2.54 * 96, Y = 2 / 2.54 * 96, W = 10 / 2.54 * 96, H = 3 / 2.54 * 96 },
                new Op { Type = "move", Region = new Region { Top = 9.5 / 2.54 * 96, Bottom = 11 / 2.54 * 96 }, Parent = "R" }]).Xml;
            Check(Math.Abs(Cm(offset, "Coupon", "Top") - 0.5) < 0.01 && Math.Abs(Cm(offset, "Coupon", "Left")) < 0.01, "a block from outside keeps its distance from the region's corner");

            // The engine adds a page to the right once an item passes the body edge by about 0.0015cm (19cm body here).
            bool Overflows(string left) => new Report(Mini(Box("Wide", "0cm", left))).ToModel().Issues.Any(i => i.Message.Contains("past the body width"));
            Check(Overflows("16.004cm") && !Overflows("16.001cm") && !Overflows("16cm"), "an item 0.004cm past the body is flagged, 0.001cm is not");

            // Round 6: outline indentation and page number resets, dry run lists, regions without tables, trace margins.
            var nestedOutline = Outline.Describe(new Report(withBox.Xml), new Report(withBox.Xml).ToModel());
            var lines = nestedOutline.Split('\n');
            int Indent(string l) => l.Length - l.TrimStart().Length;
            var cellLine = lines.First(l => l.Contains("col 0") && l.Contains("Rectangle"));
            var noteLine = lines.First(l => l.Contains("Textbox Note"));
            Check(Indent(noteLine) > Indent(cellLine), "outline: what a cell's rectangle holds is indented under the cell");
            var docsOutline = Outline.Describe(new Report(docs.Xml), new Report(docs.Xml).ToModel());
            Check(docsOutline.Contains("page numbers restart"), "outline shows that page numbers restart");
            var many = Mini(string.Concat(Enumerable.Range(1, 25).Select(k => Box("B" + k, $"{k * 0.6:0.0}cm"))));
            var all25 = Editor.ApplyDetailed(many, [new Op { Type = "delete", Region = new Region { Top = 0 } }], 2000).Log[0];
            Check(all25.Contains("B25") && !all25.Contains("more"), "a dry run can list every removed id");
            var withTable = Editor.ApplyDetailed(Mini(Box("Free", "1cm")), [
                new Op { Type = "add", ItemType = "Tablix", Name = "Kept", Fields = ["Amt"], Y = 2 / 2.54 * 96 },
                new Op { Type = "delete", Region = new Region { Top = 0 } }]);
            Check(new Report(withTable.Xml).Find("Kept") != null && new Report(withTable.Xml).Find("Free") == null && withTable.Log[1].Contains("left out Kept"), "a region leaves tables out and says so");
            Check(!bands.Xml.Contains("<LeftMargin>0cm</LeftMargin>"), "trace: side margins from the content");

            var invModel = Path.Combine(FindRoot(), "agent-run4", "model", "SalesInvoice.rdl");
            if (File.Exists(invModel))
            {
                var inv = File.ReadAllText(invModel);
                var invOutline = Outline.Describe(new Report(inv), new Report(inv).ToModel(ReportData.InferSchema(inv, invModel)));
                Check(invOutline.Contains("Rows of several data items") && invOutline.Contains("LineNo_Line.Value GreaterThan 0") && invOutline.Contains("=Len(Fields!VATIdentifier") && !invOutline.Contains("NotEqual \"\";"), "inspect says how to tell the data items' rows apart, with Len for text");
                var invRow = ReportData.Generate(inv, invModel, new GenerateOptions { LineCount = 2 }).DataSets["DataSet_Result"][0];
                Check(Equals(invRow["Remaining_Amount"], invRow["TotalAmountIncludingVAT"]) && !$"{invRow["TxtGBankInfo1"]}".Contains("Txt"), $"remaining amount and bank lines: {invRow["Remaining_Amount"]}, {invRow["TxtGBankInfo1"]}");
                var invPdf = Path.Combine(FindRoot(), "agent-run4", "invoice.pdf");
                var tracedInv = PdfTrace.Trace(File.ReadAllBytes(invPdf), 1, inv).Xml;
                var typed = ReportData.InferSchema(tracedInv).First(f => f.Name == "TotalAmountIncludingVAT").TypeName;
                Check(typed == "System.Decimal" && tracedInv.Contains("<rd:TypeName>"), "a traced layout keeps the model's field types: " + typed);

                // Round 9: the invoice lines are found as a table, and the batch the trace writes builds it.
                var tr = PdfTrace.Trace(File.ReadAllBytes(invPdf), 1, inv);
                var tableNote = tr.Notes.FirstOrDefault(n => n.Contains("look like a table")) ?? "";
                Check(tableNote.Contains("RÉF. | DÉSIGNATION | QTÉ | UNITÉ | PU HT") && tr.Notes.Any(n => n.Contains("split at the column edge")) && tr.Notes.Any(n => n.Contains("fill pieces were joined"))
                    && tr.Notes.Count(n => n.Contains("look like a table")) == 1, "trace: the invoice lines are one table, merged texts split, bar pieces joined: " + string.Join(" | ", tr.Notes.Select(n => n.Length > 120 ? n[..120] : n)));
                var batch = System.Text.RegularExpressions.Regex.Match(tableNote, @"batch[^:\[]*: (\[.*\])\. Then").Groups[1].Value;
                var real = new Queue<string>(["ItemReferenceNo_Line", "Description_Line", "Quantity_Line", "Unit", "UnitPrice", "Discount", "LineAmount_Line"]);
                batch = System.Text.RegularExpressions.Regex.Replace(batch, "\"<field for [^>]*>\"", _ => "\"" + real.Dequeue() + "\"");
                var built = Editor.ApplyDetailed(tr.Xml, System.Text.Json.JsonSerializer.Deserialize<Op[]>(batch, Json.Options)!);
                var builtPdf = Renderer.Render(built.Xml, ReportData.Generate(built.Xml, invModel, new GenerateOptions { LineCount = 9 }), ReportData.InferSchema(built.Xml, invModel), "PDF");
                Check(builtPdf.Ok && new Report(built.Xml).Find("Table") != null && built.Log[0].Contains("removed"), "the trace's table batch builds a table that prints: " + string.Join(" | ", builtPdf.Errors.Select(e => e.Message).Take(2)));
            }
        }
    }

    // Images: the page count is known, and any page can be asked for.
    {
        var data = ReportData.Generate(sample, null, new GenerateOptions { LineCount = 90 });
        var schema = ReportData.InferSchema(sample);
        var pdf = Renderer.Render(sample, data, schema, "PDF");
        var png = Renderer.Render(sample, data, schema, "PNG", maxPages: 1);
        var last = Renderer.Render(sample, data, schema, "PNG", maxPages: 1, firstPage: png.Pages);
        Check(pdf.Pages > 1 && png.Pages == pdf.Pages && png.Files.Count == 1 && last.Files.Count == 1 && last.Files[0].Length > 1000, $"page count {png.Pages} (PDF {pdf.Pages}), last page rendered");
    }

    foreach (var (t, bad) in new[] { ("<Report", true), ("<a></a>", true) })
    {
        var threw = false;
        try { _ = new Report(t); } catch (Exception) { threw = true; }
        Check(threw == bad, "rejects " + t);
    }
    Check(Xml.Decode("a&lt;&#233;&#xE9;&amp;&quot;") == "a<éé&\"", "entities");
    Check(Units.Format(37.7952755905512, "cm") == "1cm" && Units.Format(96, "in") == "1in" && Units.Normalize("1,5", "cm") == "1.5cm" && Units.Normalize("12 pt", "cm") == "12pt", "units");

    // PDF -> layout: a printed page traced back gives a layout that prints the same words at the same places.
    {
        var data = ReportData.Generate(sample, null, new GenerateOptions());
        var schema = ReportData.InferSchema(sample);
        var printed = Renderer.Render(sample, data, schema, "PDF");
        Check(printed.Ok, "sample prints");
        var traced = PdfTrace.Trace(printed.Files[0], 1, sample);
        Check(traced.Texts > 10 && traced.Xml.Contains("<DataSet Name=", StringComparison.Ordinal), $"trace: {traced.Texts} texts, dataset of the model kept");
        var again = Renderer.Render(traced.Xml, data, schema, "PDF");
        Check(again.Ok, "traced layout prints: " + string.Join(" | ", again.Errors.Select(e => e.Message).Take(2)));
        static List<(string Text, double X, double Y)> Words(byte[] pdf)
        {
            using var d = UglyToad.PdfPig.PdfDocument.Open(pdf);
            var page = d.GetPage(1);
            return page.GetWords().Select(w => (w.Text, w.BoundingBox.Left, page.Height - w.BoundingBox.Top)).ToList();
        }
        if (again.Ok)
        {
            var before = Words(printed.Files[0]);
            var after = Words(again.Files[0]);
            var placed = before.Count(w => after.Any(o => o.Text == w.Text && Math.Abs(o.X - w.X) < 2.5 && Math.Abs(o.Y - w.Y) < 2.5));
            Check(before.Count > 20 && placed >= before.Count * 0.9, $"traced words in place: {placed}/{before.Count}");
        }
    }
}

void Corpus(string dir)
{
    var files = Directory.GetFiles(dir);
    var sw = Stopwatch.StartNew();
    double parseMs = 0, applyMs = 0;
    var ops = 0;
    Parallel.ForEach(files, f =>
    {
        var name = Path.GetFileName(f);
        var rnd = new Random(name.Aggregate(unchecked((int)2166136261), (h, c) => unchecked((h ^ c) * 16777619)));  // stable across runs
        var xml = ReadText(f);
        Report r;
        ReportModel m;
        try
        {
            var t0 = Stopwatch.GetTimestamp();
            r = new Report(xml);
            m = r.ToModel();
            var ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            lock (gate) parseMs += ms;
        }
        catch (Exception e)
        {
            Check(false, name + " parse: " + e.Message);
            return;
        }
        Check(r.Doc.ToXml() == xml, name + " round trip");

        void Try(string what, Func<(string, List<string>)> act, Func<string, List<string>, string?> verify)
        {
            Interlocked.Increment(ref ops);
            try
            {
                var t0 = Stopwatch.GetTimestamp();
                var (x, ids) = act();
                var ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                lock (gate) applyMs += ms;
                var again = new Report(x);
                Check(again.Doc.ToXml() == x, $"{name} {what}: output is stable");
                Check(x.Contains("\r\n") == xml.Contains("\r\n") && !(xml.Contains("\r\n") && System.Text.RegularExpressions.Regex.IsMatch(x, "(?<!\r)\n") && !System.Text.RegularExpressions.Regex.IsMatch(xml, "(?<!\r)\n")), $"{name} {what}: line endings");
                Check(!x.Contains("<ReportItems />") && !x.Contains("<ReportItems/>"), $"{name} {what}: empty ReportItems");
                Check(!again.Items.Any(k => k.Key.Contains('~')), $"{name} {what}: unique names");
                var p = verify(x, ids);
                Check(p == null, $"{name} {what}: {p}");
            }
            catch (EditException e) when (e.Message.Contains("Unmerge") || e.Message.Contains("own group") || e.Message.Contains("at least one") || e.Message.Contains("not merged") || e.Message.Contains("first cell") || e.Message.Contains("not allowed"))
            {
            }
            catch (Exception e)
            {
                Check(false, $"{name} {what}: {e.GetType().Name} {e.Message}");
            }
        }

        var all = All(m);
        var free = all.Where(i => !i.InCell).ToList();
        foreach (var it in free.OrderBy(_ => rnd.Next()).Take(3))
        {
            Try("move " + it.Id, () => Editor.Apply(xml, [new Op { Type = "geometry", Boxes = [new Box { Id = it.Id, X = it.Left.Px + 19 }] }]),
                (x, _) => LineDiff(xml, x) is { Removed: <= 1, Added: <= 2 } ? null : "diff " + LineDiff(xml, x));
            Try("noop " + it.Id, () => Editor.Apply(xml, [new Op { Type = "geometry", Boxes = [new Box { Id = it.Id, X = it.Left.Px, Y = it.Top.Px, W = it.Width.Px, H = it.Height.Px }] }]),
                (x, _) => x == xml ? null : "no-op changed " + LineDiff(xml, x));
            Try("dup " + it.Id, () => Editor.Apply(xml, [new Op { Type = "duplicate", Ids = [it.Id] }]),
                // Sizes that grow to fit the copy may change too: container, cell row, table, band.
                (x, ids) => LineDiff(xml, x).Removed <= 6 ? null : "diff " + LineDiff(xml, x));
            Try("delete " + it.Id, () => Editor.Apply(xml, [new Op { Type = "delete", Ids = [it.Id] }]), (x, _) => new Report(x).Find(it.Id) == null ? null : "still there");
            Try("copy/paste " + it.Id, () => Editor.Apply(xml, [new Op { Type = "paste", Parent = "body", Fragments = Editor.Copy(xml, [it.Id]), X = 5, Y = 5 }]), (x, ids) => ids.Count == 1 ? null : "ids");
        }
        foreach (var it in all.Where(i => i.Type == "Textbox").OrderBy(_ => rnd.Next()).Take(3))
        {
            Try("text " + it.Id, () => Editor.Apply(xml, [new Op { Type = "text", Id = it.Id, Text = "=Fields!A.Value & \"<x>\" & vbCrLf" }]),
                (x, _) => All(new Report(x).ToModel()).First(i => i.Id == it.Id).Paragraphs![0].Runs[0].Value == "=Fields!A.Value & \"<x>\" & vbCrLf" ? null : "value");
            Try("style " + it.Id, () => Editor.Apply(xml, [new Op { Type = "set", Ids = [it.Id], Style = new() { ["FontSize"] = "7.5", ["PaddingLeft"] = "3pt", ["TopBorder.Style"] = "Solid" } }]),
                (x, _) => All(new Report(x).ToModel()).First(i => i.Id == it.Id).Paragraphs!.All(p => p.Runs.All(q => q.Style["FontSize"] == "7.5pt")) ? null : "style");
        }
        foreach (var t in all.Where(i => i.Type == "Tablix").OrderBy(_ => rnd.Next()).Take(2))
        {
            var problem = TableProblem(xml, t.Id);
            Check(problem == null, $"{name} {t.Id} initial: {problem}");
            var cols = t.Tablix!.Columns.Count;
            var rows = t.Tablix.Rows.Count;
            var c = rnd.Next(cols);
            var rr = rnd.Next(rows);
            foreach (var mode in new[] { "before", "after" })
                Try($"{t.Id} insertColumn {mode} {c}", () => Editor.Apply(xml, [new Op { Type = "insertColumn", Id = t.Id, Col = c, Mode = mode }]), (x, _) => TableProblem(x, t.Id));
            foreach (var mode in new[] { "above", "below", "outsideAbove", "outsideBelow" })
                Try($"{t.Id} insertRow {mode} {rr}", () => Editor.Apply(xml, [new Op { Type = "insertRow", Id = t.Id, Row = rr, Mode = mode }]), (x, _) => TableProblem(x, t.Id));
            Try($"{t.Id} deleteColumn {c}", () => Editor.Apply(xml, [new Op { Type = "deleteColumn", Id = t.Id, Col = c }]), (x, _) => TableProblem(x, t.Id));
            Try($"{t.Id} deleteRow {rr}", () => Editor.Apply(xml, [new Op { Type = "deleteRow", Id = t.Id, Row = rr }]), (x, _) => TableProblem(x, t.Id));
            Try($"{t.Id} ins+del column", () => Editor.Apply(xml, [new Op { Type = "insertColumn", Id = t.Id, Col = c, Mode = "after" }, new Op { Type = "deleteColumn", Id = t.Id, Col = c + 1 }]), (x, _) => LineDiff(xml, x) is { Removed: <= 1, Added: <= 1 } ? null : "did not restore " + LineDiff(xml, x));
            if (cols > 1)
            {
                Try($"{t.Id} merge", () => Editor.Apply(xml, [new Op { Type = "mergeCells", Id = t.Id, Row = rr, Col = 0, Count = 2 }]), (x, _) => TableProblem(x, t.Id));
                Try($"{t.Id} merge+split", () => Editor.Apply(xml, [new Op { Type = "mergeCells", Id = t.Id, Row = rr, Col = 0, Count = 2 }, new Op { Type = "splitCell", Id = t.Id, Row = rr, Col = 0 }]), (x, _) => TableProblem(x, t.Id));
                Try($"{t.Id} moveColumn", () => Editor.Apply(xml, [new Op { Type = "moveColumn", Id = t.Id, Col = c, Count = (c + 1) % cols }]), (x, _) => TableProblem(x, t.Id));
            }
            Try($"{t.Id} track", () => Editor.Apply(xml, [new Op { Type = "track", Id = t.Id, Col = c, W = t.Tablix.Columns[c].Px + 10 }]), (x, _) => TableProblem(x, t.Id) ?? (LineDiff(xml, x).Removed == LineDiff(xml, x).Added ? null : "lines added"));
            Try($"{t.Id} track noop", () => Editor.Apply(xml, [new Op { Type = "track", Id = t.Id, Col = c, W = t.Tablix.Columns[c].Px }]), (x, _) => x == xml ? null : "noop " + LineDiff(xml, x));
            Try($"{t.Id} rect in cell", () => Editor.Apply(xml, [new Op { Type = "cellItem", Id = $"{t.Id}@{rr},0", ItemType = "Rectangle" }]), (x, _) => TableProblem(x, t.Id));
            Try($"{t.Id} wrap", () => Editor.Apply(xml, [new Op { Type = "wrapGroup", Id = t.Id, Path = "0", Expressions = ["=Fields!A.Value"] }]), (x, _) => TableProblem(x, t.Id));
        }
    });
    Console.WriteLine($"{files.Length} reports, {ops} edits, parse+model {parseMs / files.Length:0.0} ms avg, apply {applyMs / Math.Max(1, ops):0.0} ms avg, total {sw.Elapsed.TotalSeconds:0.0}s");
}

void RenderAll(string dir, int slice, int of)
{
    var files = Directory.GetFiles(dir).OrderBy(f => f).Where((_, i) => i % of == slice).ToList();
    var d = new Dispatcher();
    var ok = 0;
    var edited = 0;
    var editedOk = 0;
    var times = new List<long>();
    var rnd = new Random(11);
    foreach (var f in files)
    {
        var xml = ReadText(f);
        RenderResult res;
        RdlcStudio.Data.ReportDataResult data;
        List<RdlcStudio.Data.FieldSchema> schema;
        try
        {
            data = RdlcStudio.Data.ReportData.Generate(xml, f, new RdlcStudio.Data.GenerateOptions());
            schema = d.Schema(xml, f, null);
            res = Renderer.Render(xml, data, schema, "PDF");
        }
        catch (Exception e)
        {
            Console.WriteLine($"CRASH {Path.GetFileName(f)}: {e.Message}");
            continue;
        }
        times.Add(res.DurationMs);
        if (res.Ok) ok++;
        else Console.WriteLine($"ERR {Path.GetFileName(f)}: {string.Join(" | ", res.Errors.Take(2).Select(x => x.Message))}");
        if (!res.Ok) continue;

        // Structural edits must still produce a definition the real engine accepts.
        var tab = All(new Report(xml).ToModel()).Where(i => i.Type == "Tablix").OrderBy(_ => rnd.Next()).FirstOrDefault();
        var ops = new List<Op> { new() { Type = "add", ItemType = "Textbox", Parent = "body", X = 2, Y = 2, Text = "x" }, new() { Type = "add", ItemType = "Rectangle", Parent = "body", X = 2, Y = 40 }, new() { Type = "add", ItemType = "Line", Parent = "body", X = 2, Y = 40 } };
        if (tab != null)
        {
            ops.Add(new Op { Type = "insertColumn", Id = tab.Id, Col = rnd.Next(tab.Tablix!.Columns.Count), Mode = "after" });
            ops.Add(new Op { Type = "insertRow", Id = tab.Id, Row = rnd.Next(tab.Tablix.Rows.Count), Mode = rnd.Next(2) == 0 ? "below" : "outsideAbove" });
            ops.Add(new Op { Type = "duplicate", Ids = [tab.Id] });
            if (tab.InCell) ops.RemoveAt(ops.Count - 1);
        }
        edited++;
        try
        {
            var (x, _) = Editor.Apply(xml, ops);
            var r2 = Renderer.Render(x, data, schema, "PDF");
            if (r2.Ok) editedOk++;
            else Console.WriteLine($"EDIT-ERR {Path.GetFileName(f)} [{tab?.Id}]: {string.Join(" | ", r2.Errors.Take(2).Select(m => m.Message))}");
        }
        catch (EditException e)
        {
            Console.WriteLine($"EDIT-REFUSED {Path.GetFileName(f)}: {e.Message}");
        }
    }
    times.Sort();
    Console.WriteLine($"rendered {ok}/{files.Count}; after structural edits {editedOk}/{edited}; median {times[times.Count / 2]} ms, p95 {times[(int)(times.Count * .95)]} ms, max {times[^1]} ms; memory {Process.GetCurrentProcess().WorkingSet64 / 1048576} MB");
    Check(ok == files.Count, $"rendered {ok}/{files.Count}");
    Check(editedOk == edited, $"edited renders {editedOk}/{edited}");
}

static string FindRoot()
{
    var d = new DirectoryInfo(AppContext.BaseDirectory);
    while (d != null && !Directory.Exists(Path.Combine(d.FullName, "samples"))) d = d.Parent;
    return d?.FullName ?? Directory.GetCurrentDirectory();
}

try { Console.OutputEncoding = Encoding.UTF8; }
catch (IOException) { }
if (args.Length == 0) Unit();
else if (args[0] == "corpus") Corpus(args[1]);
else if (args[0] == "render") RenderAll(args[1], args.Length > 3 ? int.Parse(args[2]) : 0, args.Length > 3 ? int.Parse(args[3]) : 1);
Console.WriteLine($"{checks - failures}/{checks} checks passed");
return failures == 0 ? 0 : 1;
