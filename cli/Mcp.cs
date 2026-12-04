using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RdlcStudio.Data;
using RdlcStudio.Engine;

namespace RdlcStudio.Cli;

/// <summary>Model Context Protocol server: lets an AI agent see what it draws. Newline-delimited JSON-RPC on stdio.</summary>
internal static class Mcp
{
    // What an agent needs to know about RDLC to avoid dead ends. Sent with the server instructions and repeated where it
    // matters (edit, check).
    private const string Recipes = """
        RDLC rules that trip agents:
        - Page header and footer cannot read Fields!. A value that is the same for the whole report (company name, filters): =First(Fields!COMPANYNAME.Value, "DataSet_Result"). A value that changes per document or customer: a hidden text box (props Hidden "true") in a table row that prints on every page of that document (a header row with RepeatOnNewPage), shown with =ReportItems!Name.Value. A text box outside tables exists only on the page where it prints: on the other pages the header or footer shows nothing. Classic BC layouts pass many values this way (Code.SetData / Code.GetData).
        - Outside a table, a field needs an aggregate with its dataset: =First(Fields!X.Value, "DataSet_Result"). Inside a table, =Fields!X.Value.
        - Items below a table that grows are pushed down; they are printed once, after it. To print a block once per group (a customer address block, a total, a coupon), put it in a group header or footer row: merge the row's cells (mergeCells), turn the cell into a Rectangle (cellItem), then add items with parent "Table@row,col" or the rectangle's id.
        - Group a table with the 'group' operation (header and footer rows come with it); call it again to nest a second group inside (customer, then month).
        - Static rows next to a group (column headers, an opening balance, a closing total) must agree on RepeatOnNewPage and KeepWithGroup, or the engine refuses the table. A row printed once per group belongs inside the group (group header or footer); a row printed once for the table goes outside with insertRow outsideAbove / outsideBelow.
        - RepeatOnNewPage only works on a static row with a group right beside it and KeepWithGroup After (Before below the group); elsewhere it silently prints once. rdlc_check warns about it.
        - Statement (per customer: letterhead, column headers repeated on every page, opening balance, month groups with subtotals, closing balance, coupon), in one table, 4 operations: add Tablix {fields} (row 0 = column headers, set to repeat), group {expression: month, header, footer} (month header and subtotal rows), group {path: "1", expression: customer, header, footer} (opening and closing balance around the months), group {path: "", expression: customer, header, footer, props: {PageBreak: "Between"}} (letterhead and coupon rows around everything; they get groups of their own so the column headers keep repeating). Then mergeCells + cellItem Rectangle on the letterhead and coupon rows, and move the traced items into them with move {region, parent: "Table@row,0"}.
        - insertRow above/below a detail row adds a row repeated for every record (a second description line, a comment line); hide it per record with member {row: its row number (from the cell ids insertRow returns), props: {Hidden: "=..."}}.
        - One dataset carries the rows of every data item (an invoice: lines, VAT lines, totals lines): a line row leaves the VAT columns empty. Each table filters on a column of its own data item: tablix {filters: [{expression: "=Fields!LineNo_Line.Value", operator: "GreaterThan", values: ["0"], dataType: "Integer"}]}. rdlc_inspect names a column per data item. A text column: {expression: "=Len(Fields!X.Value)", operator: "GreaterThan", values: ["0"], dataType: "Integer"}; NotEqual "" lets the rows where the column is missing through. A filter on the table applies to all its rows; a filter on a group (member) to that group.
        - Several documents in one print (invoices, statements): group the table on the document number with props {PageBreak: "Between", ResetPageNumber: "true"}: each document starts a page and counts its pages from 1 (Globals!PageNumber / Globals!TotalPages per document). rdlc_render and rdlc_check take documents: 2 to see it.
        - A table among other items of a block (a VAT breakdown next to totals): add itemType Tablix with parent = the block's rectangle; a table filling a cell on its own: cellItem Tablix.
        - Blank instead of 0: Format "#,##0.00;-#,##0.00;''" (an empty third section still prints 0).
        - Hidden takes an expression that is true to hide: =Fields!Amount.Value = 0.
        - A table that grows pushes down every item below its top in the same container, also items beside it: blocks side by side under or next to a table (a VAT table and the totals) each need a rectangle of their own.
        - Font weights: RDLC prints FontWeight SemiBold as bold and Medium as regular. Semibold or light text takes the family of that weight with FontWeight Normal: FontFamily "Segoe UI Semibold", "Segoe UI Light".
        - Data: previews use generated sample data, or <layout>.data.json next to the layout when it exists: CustomerInvoice.data.json for CustomerInvoice.rdl (JSON, BC dataset XML or BC data-only XLSX). rdlc_sample_data shows it; full:true gives the file format. With such a file, render, check and compare take data: "generated" to use generated data (lines, documents).
        """;

    private const string EditDoc = """
        Applies a batch of operations to a layout and saves it once; if one operation fails, nothing is saved. dryRun: true reports what the batch would do (the items a region selects, what is created and removed) without saving. Untouched XML stays byte-identical. The reply lists, per operation, what it created or removed, and where each created item is.
        Each operation is an object whose "type" names it: [{"type": "text", "id": "Textbox3", "text": "=Fields!No.Value"}, {"type": "delete", "ids": ["Line2"]}].
        Ids are the item names rdlc_inspect shows. Lengths (x, y, w, h): "2.5cm", "12pt", "1in", or numbers in px at 96 dpi; positions are relative to the parent. Property and style values are strings or numbers/booleans ("9pt", "true").
        Instead of ids, set, delete, move, duplicate and order take a region (tables in it are left out: name them in ids): {"region": {"parent": "body", "top": "8cm", "bottom": "17cm", "left": "0cm", "right": "12cm"}} selects the items of that container lying entirely inside (missing edges are open), e.g. {"type": "delete", "region": {"top": "8cm", "bottom": "17cm"}}.

        Items:
        - add {parent: "body"|"header"|"footer"|rectangle id|"Table@row,col", itemType: "Textbox"|"Rectangle"|"Line"|"Image"|"Tablix", x, y, w, h, text, name, props, style}. A Tablix takes fields: [names] (one column each, a header row that repeats on every page and a detail row, no borders), w sets its width, and the table settings of 'tablix' at once: dataSet (or props DataSetName), filters, sort.
        - set {ids: [], props: {Left, Top, Width, Height, Hidden, CanGrow, CanShrink, KeepTogether, PageBreak, ResetPageNumber, ToolTip, Hyperlink, Source, Value, MIMEType, Sizing, ZIndex}, style: {FontFamily, FontSize, FontWeight, FontStyle, TextDecoration, Color, BackgroundColor, TextAlign, VerticalAlign, Format, LineHeight, PaddingLeft/Right/Top/Bottom, "Border.Style", "Border.Color", "Border.Width", "TopBorder.Style" (Top/Bottom/Left/Right)…}}; null removes a value. Text styles apply to every run, or to one with paragraph and run.
        - text {id, text}: plain text or an expression starting with "="; "\n" separates lines.
        - run {id, paragraph, run, text}: one part of a text box mixing formats (rdlc_inspect shows "[n runs]").
        - delete {ids or region}; duplicate {ids, x, y (offset)}; rename {id, name}; order {ids, mode: "front"|"back"|"forward"|"backward"}.
        - move {ids or region, parent, x, y}: moves the items as one block, keeping how they sit relative to each other. With parent, into that container (band, rectangle, or a table cell: an empty cell becomes a rectangle). Without x, y the block keeps its place on the page across (pulled inside the container where it sticks out), and down when that lies inside the container; else it keeps its distance from the region's top edge, else it goes to the top. x, y place the block's top-left corner in the container. The reply says where the block went and how far it moved on the page. A region leaves out the container the items go into. Without parent, x, y shift the items.
        - geometry {boxes: [{id, x, y, w, h, parent}]}: move or resize; with parent and no x/y, the item keeps its place on the page.
        - paste {parent, fragments: [item XML], x, y}.

        Tables (id = the Tablix name; rows and columns count from 0, as rdlc_inspect lists them):
        - group {id, expression: "=Fields!X.Value" (or expressions: []), header: true, footer: false, name, props: {PageBreak: "Between"|"Start"|"End", ResetPageNumber: "true"}, sort: [{expression, descending}] (without it the rows keep the dataset's order), path or row}: the rows repeat per value, with a header row and/or footer row printed once per value. Without path/row it groups the detail rows; call it again to nest a group inside; path "" puts the group around every row of the table. Returns the new rows' cell ids.
        - insertRow {id, row, mode: "above"|"below" (repeats like that row) | "outsideAbove"|"outsideBelow" (printed once, outside the row's group)}; deleteRow {id, row, count}.
        - insertColumn {id, col, mode: "before"|"after", w}; deleteColumn {id, col, count}; moveColumn {id, col, count: target index}.
        - mergeCells {id, row, col, count}; splitCell {id, row, col}.
        - cellItem {id: "Table@row,col", itemType: "Rectangle"|"Textbox"|"Image"|"Tablix", fields}: replaces the item of a cell. A Rectangle keeps the previous item inside and can hold more (add or move with parent = the rectangle or the cell). A Tablix (a table inside a group row, scoped to that group's rows) takes fields like add and fills the cell's width.
        - track {id, col or row, value: "2.5cm"}: column width or row height.
        - member {id, axis: "row"|"column", group | row | col | path, props: {Hidden, ToggleItem, KeepWithGroup: "After"|"Before"|"", RepeatOnNewPage, KeepTogether, PageBreak, ResetPageNumber, GroupName}, expressions, filters, sort}: change one row or column member. Name it by group (a group's name: PageBreak, filters, expressions), or by row (the row number of the cell ids, e.g. 3 for Table@3,0: Hidden on that row, per record in a details group); both stay valid when rows are added, paths (in rdlc_inspect) may not. Filters here apply to that group's rows.
        - wrapGroup {id, axis, group | row | path, expressions, name}: a parent group with no header row.
        - tablix {id, props: {DataSetName, NoRowsMessage, KeepTogether, RepeatColumnHeaders}, filters (on every row of the table): [{expression, operator: "Equal"|"NotEqual"|"GreaterThan"|"GreaterThanOrEqual"|"LessThan"|"LessThanOrEqual"|"Like"|"In"|"Between", values: [], dataType}], sort: [{expression, descending}]}.

        Page and report:
        - band {id: "header"|"body"|"footer", props: {Height, PrintOnFirstPage, PrintOnLastPage}, style}; toggleBand {id: "header"|"footer", enabled}.
        - page {props: {PageWidth, PageHeight, LeftMargin, RightMargin, TopMargin, BottomMargin, BodyWidth, Columns}, style: {BackgroundColor}}.
        - report {props: {Language, Code, Description}}.
        - addField {dataSet, fields: [names], value: "System.Decimal"}; removeField {dataSet, name}; parameter {name, value, enabled: false removes}.
        - addImage {name, mimeType, data (base64)}; removeImage {name}.
        """;

    private static readonly JsonArray Tools = new(
        Tool("rdlc_inspect",
            "Outline of an RDLC/RDL layout (Business Central / NAV): page, dataset fields, bands, every item with its id, position, size, text or expression, style {font size weight colour alignment fill borders} and line number. Tables list their columns, row groups (member paths) and every cell, empty ones included. Call it before editing.",
            new JsonObject
            {
                ["path"] = Prop("string", "Absolute path of the .rdlc or .rdl file"),
                ["fields"] = Prop("boolean", "List the dataset fields (default true; false once you know them)"),
                ["item"] = new JsonObject { ["type"] = new JsonArray("string", "array"), ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Only this item and what it contains; a list of ids reads several in one call, with their styles" },
                ["styles"] = Prop("boolean", "Show styles (default true)"),
            }, readOnly: true),
        Tool("rdlc_render",
            "Renders the layout with the real RDLC engine and returns pages as images, the page count, the data used, errors and warnings. No Business Central needed. Call it after editing to see the result.",
            new JsonObject
            {
                ["path"] = Prop("string"),
                ["data"] = Prop("string", "Dataset file to use (JSON, BC dataset XML or data-only XLSX), or \"generated\" to leave <layout>.data.json aside; default: <layout>.data.json if present, else generated"),
                ["page"] = Prop("integer", "First page to return (default 1)"),
                ["pages"] = Prop("integer", "Number of pages to return (default 2)"),
                ["lines"] = Prop("integer", "Detail lines of generated sample data (ignored when a data file is used)"),
                ["documents"] = Prop("integer", "Documents of generated sample data, each with its own lines: several customers of a statement, several invoices (default 1)"),
                ["dpi"] = Prop("integer", "Default 90"),
            }, readOnly: true),
        Tool("rdlc_check",
            "Compiles and renders the layout: errors (with item and line), warnings, layout issues (items past an edge, missing images) and the page count. A short pass/fail for each change.",
            new JsonObject
            {
                ["path"] = Prop("string"), ["data"] = Prop("string", "Dataset file to use, or \"generated\" to leave <layout>.data.json aside"),
                ["lines"] = Prop("integer", "Detail lines of generated sample data"),
                ["documents"] = Prop("integer", "Documents of generated sample data (customers, invoices)"),
            }, readOnly: true),
        Tool("rdlc_edit", EditDoc + "\n" + Recipes,
            new JsonObject
            {
                ["path"] = Prop("string"), ["ops"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "object" } },
                ["dryRun"] = Prop("boolean", "Report what the operations would do without saving"),
            }),
        Tool("rdlc_trace_pdf",
            "Drafts a new RDLC layout from a printed page (a PDF a client sends as the model): every text, fill, rule and picture at its place, with its font, size and colour; rules drawn in pieces are joined, dashed lines stay one dashed line, amounts are right-aligned. Bars above every text go to the page header, a strip of text below the content (legal line, page number) to the page footer, with the page number as an expression; the body is as tall as its content. Fill pieces of one colour are joined into one box. The texts are static: next, replace the repeated lines by a table, bind values (text) and delete the static leftovers (delete with a region). For each table it finds (the lines of an invoice), the reply gives one rdlc_edit batch that deletes its static copy and adds a table at its place with the PDF's columns, row heights, header and fonts: put fields in it and send it. Give 'like' (an existing layout of the same BC report) to start with its dataset, parameters and code. Returns the PDF page itself as an image (the design to reproduce), an overlay of the draft on it, and what the draft misses or places differently. Then rdlc_compare after your changes.",
            new JsonObject
            {
                ["pdf"] = Prop("string", "Absolute path of the PDF"),
                ["path"] = Prop("string", "Absolute path of the .rdl/.rdlc to create"),
                ["like"] = Prop("string", "Optional existing layout whose dataset, parameters and code are copied"),
                ["page"] = Prop("integer", "Page of the PDF to trace (default 1)"),
                ["header"] = Prop("string", "Items lying within this distance from the top of the paper go to the page header, e.g. \"3cm\"; \"0\" for none. Default: detected"),
                ["footer"] = Prop("string", "Same from the bottom of the paper, e.g. \"1.5cm\"; \"0\" for none. Default: detected"),
                ["overwrite"] = Prop("boolean"),
            }, required: ["pdf", "path"]),
        Tool("rdlc_compare",
            "Compares the layout with the PDF a client sent as the model: both drawn by the same renderer at the same scale. Returns the PDF and the layout side by side, an overlay (grey = the same, red = only in the PDF, cyan = only in the layout, numbered frames) and the list of differences in cm with the layout's item ids: text to move (by how much), text only on one side or different, text style (size, bold, font, colour), fills, rules, borders and pictures only on one side, with their colours. Texts from data match only when the data has the PDF's values (a <layout>.data.json). Use region to zoom on a part at a higher resolution.",
            new JsonObject
            {
                ["path"] = Prop("string", "Absolute path of the .rdl/.rdlc"),
                ["pdf"] = Prop("string", "Absolute path of the PDF the layout should look like"),
                ["page"] = Prop("integer", "Page of the PDF (default 1)"),
                ["layoutPage"] = Prop("integer", "Page of the layout's print (default: the same as page)"),
                ["data"] = Prop("string", "Dataset file to use, or \"generated\" to leave <layout>.data.json aside; default: <layout>.data.json if present, else generated"),
                ["lines"] = Prop("integer", "Detail lines of generated sample data"),
                ["documents"] = Prop("integer", "Documents of generated sample data"),
                ["region"] = new JsonObject { ["type"] = "object", ["description"] = "Only this part of the page, in cm from the paper's top-left corner: {left, top, right, bottom}, e.g. {\"left\": 10, \"top\": 20, \"right\": 21, \"bottom\": 29.7}. Default dpi 150 then." },
                ["view"] = Prop("string", "\"both\" (default), \"overlay\" or \"side\": the images to return"),
                ["dpi"] = Prop("integer", "Default 75 (150 with a region)"),
            }, readOnly: true, required: ["path", "pdf"]),
        Tool("rdlc_sample_data",
            "The data used for previews, and how its rows divide between the report's data items (one row per record, the document's values on every row). By default a compact view: values that are the same on every row once, then the columns that vary, row by row. full: true returns the JSON file format. save: true writes it as <layout>.data.json next to the layout (CustomerInvoice.data.json for CustomerInvoice.rdl), with the columns the layout reads: put your values in that file (a client's PDF: its values) and renders, checks and compares use it from then on.",
            new JsonObject
            {
                ["path"] = Prop("string"),
                ["lines"] = Prop("integer", "Detail lines of generated data"),
                ["documents"] = Prop("integer", "Documents of generated data, each with its own lines (several customers, invoices)"),
                ["fields"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Only fields whose name contains one of these (with save: these columns too)" },
                ["rows"] = Prop("integer", "Only the first n rows of each data item"),
                ["full"] = Prop("boolean", "The dataset as importable JSON: the columns the layout reads, or those of 'fields'"),
                ["save"] = Prop("boolean", "Write the dataset as <layout>.data.json next to the layout, to fill with your values"),
                ["overwrite"] = Prop("boolean", "With save: replace an existing data file"),
            }));

    private static JsonObject Prop(string type, string? description = null)
    {
        var o = new JsonObject { ["type"] = type };
        if (description != null) o["description"] = description;
        return o;
    }

    private static JsonObject Tool(string name, string description, JsonObject props, bool readOnly = false, string[]? required = null)
    {
        var t = new JsonObject
        {
            ["name"] = name,
            ["description"] = description,
            ["inputSchema"] = new JsonObject { ["type"] = "object", ["properties"] = props, ["required"] = new JsonArray((required ?? ["path"]).Select(r => (JsonNode)r).ToArray()) },
        };
        if (readOnly) t["annotations"] = new JsonObject { ["readOnlyHint"] = true };
        return t;
    }

    public static int Run()
    {
        var stdout = Console.OpenStandardOutput();
        Console.SetOut(Console.Error);
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        while (input.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonNode? msg;
            try { msg = JsonNode.Parse(line); }
            catch (JsonException) { continue; }
            var id = msg?["id"]?.DeepClone();
            var method = msg?["method"]?.GetValue<string>();
            if (id == null || method == null) continue; // notification
            var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id };
            try
            {
                reply["result"] = method switch
                {
                    "initialize" => new JsonObject
                    {
                        ["protocolVersion"] = msg!["params"]?["protocolVersion"]?.GetValue<string>() ?? "2025-06-18",
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                        ["serverInfo"] = new JsonObject { ["name"] = "rdlc-studio", ["version"] = Dispatcher.Version },
                        ["instructions"] = "Tools to read, edit and render Business Central RDLC layouts. Typical loop: rdlc_inspect, rdlc_edit (or plain text edits), rdlc_render or rdlc_check, repeat. When a client's PDF is the model: rdlc_trace_pdf to start, rdlc_compare to see the layout against the PDF and what still differs.\n" + Recipes,
                    },
                    "ping" => new JsonObject(),
                    "tools/list" => new JsonObject { ["tools"] = Tools.DeepClone() },
                    "tools/call" => Call(msg!["params"]!),
                    _ => throw new NotSupportedException(),
                };
            }
            catch (NotSupportedException)
            {
                reply["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found: " + method };
            }
            catch (Exception e)
            {
                reply["error"] = new JsonObject { ["code"] = -32603, ["message"] = e.Message };
            }
            stdout.Write(Encoding.UTF8.GetBytes(reply.ToJsonString(Json.Options) + "\n"));
            stdout.Flush();
        }
        return 0;
    }

    private static JsonObject Text(string s, bool error = false)
    {
        var r = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = s }) };
        if (error) r["isError"] = true;
        return r;
    }

    private static JsonObject Png(byte[] png) => new() { ["type"] = "image", ["mimeType"] = "image/png", ["data"] = Convert.ToBase64String(png) };

    private static T? Arg<T>(JsonNode a, string name)
    {
        var v = a[name];
        if (v == null) return default;
        try { return v.GetValue<T>(); }
        catch (Exception e) when (e is InvalidOperationException or FormatException)
        {
            // "2" for 2, "true" for true: agents send either.
            var s = v.ToString();
            if (typeof(T) == typeof(int) && int.TryParse(s, out var i)) return (T)(object)i;
            if (typeof(T) == typeof(bool) && bool.TryParse(s, out var b)) return (T)(object)b;
            throw new InvalidOperationException($"'{name}' should be a {typeof(T).Name.ToLowerInvariant()}.");
        }
    }

    private static JsonObject Call(JsonNode p)
    {
        var name = p["name"]!.GetValue<string>();
        var a = p["arguments"] ?? new JsonObject();
        try
        {
            var path = Path.GetFullPath(Arg<string>(a, "path") ?? throw new InvalidOperationException("Missing 'path'."));
            switch (name)
            {
                case "rdlc_inspect":
                {
                    var xml = TextFile.Read(path).Text;
                    var r = new Report(xml);
                    var model = r.ToModel(ReportData.InferSchema(xml, path));
                    var styles = Arg<bool?>(a, "styles");
                    // Several items in one call: reading twenty boxes one by one costs twenty calls.
                    if (a["item"] is JsonArray several)
                    {
                        var sb = new StringBuilder();
                        foreach (var id in several.Select(x => x?.ToString()).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
                        {
                            try { sb.Append(Outline.Describe(r, model, new Outline.Options { Fields = false, Styles = styles ?? true, Item = id }).TrimEnd()).Append('\n'); }
                            catch (Exception e) when (e is EditException or InvalidOperationException) { sb.AppendLine($"{id}: {e.Message}"); }
                        }
                        return Text(sb.Length > 0 ? sb.ToString().TrimEnd() : "Give item ids: item: [\"Box1\", \"Box2\"].");
                    }
                    var options = new Outline.Options { Fields = Arg<bool?>(a, "fields") ?? true, Styles = styles ?? true, Item = Arg<string>(a, "item") };
                    var outline = Outline.Describe(r, model, options);
                    // A big layout read in full costs more than it tells: the structure first, styles on request.
                    if (styles == null && options.Item == null && outline.Length > 24000)
                    {
                        var full = outline.Length;
                        outline = $"Long layout ({full / 1000} KB with styles): styles are left out. Ask styles: true, or item: [\"Box1\", \"Rule2\", ...] for the styles of those items in one call.\n"
                            + Outline.Describe(r, model, new Outline.Options { Fields = options.Fields, Styles = false });
                    }
                    return Text(outline);
                }
                case "rdlc_check":
                {
                    var data = Arg<string>(a, "data");
                    int? lines = Arg<int?>(a, "lines"), docs = Arg<int?>(a, "documents");
                    var (res, r) = Commands.RenderFile(path, "PDF", data, lines, null, 96, documents: docs);
                    var summary = res.Ok ? $"ok: {res.Pages} page(s), rendered in {res.DurationMs} ms." : "failed: the engine refuses the layout.";
                    return Text(summary + "\n" + Commands.DataNote(path, data, lines, docs) + "\n" + Messages(res, r, infos: true), !res.Ok);
                }
                case "rdlc_render":
                {
                    var data = Arg<string>(a, "data");
                    var lines = Arg<int?>(a, "lines");
                    var docs = Arg<int?>(a, "documents");
                    var first = Math.Max(1, Arg<int?>(a, "page") ?? 1);
                    var count = Math.Clamp(Arg<int?>(a, "pages") ?? 2, 1, 20);
                    var (res, r) = Commands.RenderFile(path, "PNG", data, lines, null, Arg<int?>(a, "dpi") ?? 90, first, count, docs);
                    string summary;
                    if (!res.Ok) summary = "failed: the engine refuses the layout.";
                    else if (res.Files.Count == 0) summary = $"The report has {res.Pages} page(s): there is no page {first}.";
                    else summary = $"Page{(res.Files.Count > 1 ? "s" : "")} {first}{(res.Files.Count > 1 ? "-" + (first + res.Files.Count - 1) : "")} of {res.Pages}{(first + res.Files.Count - 1 < res.Pages ? $" (ask page: {first + res.Files.Count} for more)" : "")}.";
                    var reply = Text(summary + "\n" + Commands.DataNote(path, data, lines, docs) + "\n" + Messages(res, r), !res.Ok);
                    foreach (var f in res.Files)
                        reply["content"]!.AsArray().Add(new JsonObject { ["type"] = "image", ["mimeType"] = "image/png", ["data"] = Convert.ToBase64String(f) });
                    return reply;
                }
                case "rdlc_edit":
                {
                    var ops = a["ops"].Deserialize<Op[]>(Json.Options) ?? [];
                    if (ops.Length == 0) throw new InvalidOperationException("Give at least one operation in 'ops'.");
                    var f = TextFile.Read(path);
                    var dry = Arg<bool?>(a, "dryRun") == true;
                    var result = Editor.ApplyDetailed(f.Text, ops, dry ? 2000 : 20);
                    if (!dry && result.Xml != f.Text) TextFile.Write(path, result.Xml, f.Bom);
                    var sb = new StringBuilder(dry ? "Dry run: nothing saved.\n" : result.Xml == f.Text ? "No change.\n" : "Saved.\n");
                    foreach (var l in result.Log) sb.AppendLine(l);
                    if (result.Created.Count > 0)
                    {
                        var model = new Report(result.Xml).ToModel();
                        sb.AppendLine("Created:");
                        foreach (var id in result.Created.Take(60)) sb.AppendLine($"  {id}: {Outline.Locate(model, id)}");
                        if (result.Created.Count > 60) sb.AppendLine($"  and {result.Created.Count - 60} more");
                    }
                    return Text(sb.ToString().TrimEnd());
                }
                case "rdlc_trace_pdf":
                {
                    if (File.Exists(path) && Arg<bool?>(a, "overwrite") != true) throw new InvalidOperationException("This file already exists; pass overwrite: true to replace it.");
                    var pdf = Path.GetFullPath(Arg<string>(a, "pdf") ?? throw new InvalidOperationException("Missing 'pdf'."));
                    var like = Arg<string>(a, "like") is { } l ? TextFile.Read(Path.GetFullPath(l)).Text : null;
                    double? Zone(string key) => Arg<string>(a, key) is { } v ? Units.Parse(v, "cm").Px * 72 / 96 : null;
                    var page = Arg<int?>(a, "page") ?? 1;
                    var bytes = File.ReadAllBytes(pdf);
                    var t = PdfTrace.Trace(bytes, page, like, Zone("header"), Zone("footer"));
                    TextFile.Write(path, t.Xml, bom: true);
                    page = Math.Clamp(page, 1, Math.Max(1, t.Pages));
                    var summary = $"Created {path}: {t.Texts} text(s), {t.Boxes} box(es), {t.Rules} rule(s), {t.Images} picture(s).\n"
                        + string.Concat(t.Notes.Select(n => "note: " + n + "\n"));
                    if (!PdfRaster.Available)
                    {
                        // No PDFium here: the draft as the engine draws it, as before.
                        var (dres, dr) = Commands.RenderFile(path, "PNG", null, null, null, 90, 1, 1);
                        var plain = Text(summary + Messages(dres, dr) + "The image is the draft (the PDF itself cannot be drawn on this system). Next: compare it with the PDF, then replace the repeated lines by a table, bind values to fields, and delete the static leftovers (rdlc_inspect lists them).", !dres.Ok);
                        foreach (var f in dres.Files.Take(1)) plain["content"]!.AsArray().Add(Png(f));
                        return plain;
                    }
                    var (cmp, res, r) = Commands.Compare(path, pdf, page, 1, null, null, null, new PageCompare.Options { Side = false, MaxEntries = 20 });
                    summary += Messages(res, r);
                    if (cmp != null)
                        summary += $"Image 1: page {page} of the PDF, the design to reproduce. The draft against it:\n" + cmp.Report.Replace("Image 1: both overlaid", "Image 2: the draft and the PDF overlaid") + "\n";
                    summary += "Next: fix what the draft misses, replace the repeated lines by a table, bind values to fields, and delete the static leftovers (rdlc_inspect lists them); rdlc_compare shows where you stand.";
                    var reply = Text(summary, !res.Ok);
                    if (cmp != null)
                    {
                        reply["content"]!.AsArray().Add(Png(PdfRaster.Render(bytes, page, 90).ToPng()));
                        reply["content"]!.AsArray().Add(Png(cmp.Overlay!));
                    }
                    return reply;
                }
                case "rdlc_compare":
                {
                    var pdf = Path.GetFullPath(Arg<string>(a, "pdf") ?? throw new InvalidOperationException("Missing 'pdf'."));
                    var data = Arg<string>(a, "data");
                    int? lines = Arg<int?>(a, "lines"), docs = Arg<int?>(a, "documents");
                    PageCompare.Box? region = null;
                    if (a["region"] is JsonObject reg)
                    {
                        double Cm(string k) => reg[k] is { } v ? Units.Parse(v.ToString(), "cm").Px * 2.54 / 96 : throw new InvalidOperationException($"region needs left, top, right and bottom (missing '{k}').");
                        region = new PageCompare.Box(Cm("left"), Cm("top"), Cm("right"), Cm("bottom"));
                        if (region.Width <= 0 || region.Height <= 0) throw new InvalidOperationException("region: right must be past left and bottom below top.");
                    }
                    else if (a["region"] is JsonValue rv) region = Commands.Region(rv.ToString());
                    var view = (Arg<string>(a, "view") ?? "both").ToLowerInvariant();
                    var options = new PageCompare.Options { Dpi = Math.Clamp(Arg<int?>(a, "dpi") ?? (region != null ? 150 : 75), 30, 300), Region = region, Side = view is "both" or "side", Overlay = view is "both" or "overlay" };
                    var (cmp, res, r) = Commands.Compare(path, pdf, Arg<int?>(a, "page") ?? 1, Arg<int?>(a, "layoutPage"), data, lines, docs, options);
                    if (cmp == null) return Text("failed: the engine refuses the layout.\n" + Messages(res, r), true);
                    var hint = "";
                    if (cmp.TextDiffers > 0 && (Commands.Generated(data) || data == null && Commands.Sidecar(path) == null))
                        hint = $"\nThe data is generated, so the texts bound to fields differ from the PDF's. To compare them too, save the PDF's values as {Path.GetFileNameWithoutExtension(path)}.data.json next to the layout (rdlc_sample_data full: true gives the format and the columns the layout reads), then compare again; renders use it from then on, and data: \"generated\" still gives generated data.";
                    var reply = Text(Commands.DataNote(path, data, lines, docs) + $"; the layout prints {res.Pages} page(s).\n" + cmp.Report + hint + (res.Warnings.Count > 0 || res.Errors.Count > 0 ? "\n" + Messages(res, r) : ""));
                    if (cmp.Side != null) reply["content"]!.AsArray().Add(Png(cmp.Side));
                    if (cmp.Overlay != null) reply["content"]!.AsArray().Add(Png(cmp.Overlay));
                    return reply;
                }
                case "rdlc_sample_data":
                {
                    var xml = TextFile.Read(path).Text;
                    var lines = Arg<int?>(a, "lines");
                    var docs = Arg<int?>(a, "documents");
                    var data = Commands.LoadData(path, xml, null, lines, docs);
                    var model = new Report(xml).ToModel(ReportData.InferSchema(xml, path));
                    var filter = a["fields"] is JsonArray arr ? arr.Select(x => x!.ToString()).Where(x => x.Length > 0).ToList() : null;
                    var save = Arg<bool?>(a, "save") == true;
                    // Said before columns are dropped: which data item each row belongs to.
                    var shape = Shape(data, model, Arg<int?>(a, "rows"));
                    var used = System.Text.RegularExpressions.Regex.Matches(xml, @"Fields!(\w+)\.").Select(m => m.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    bool Picked(string k) => filter != null && filter.Any(f => k.Contains(f, StringComparison.OrdinalIgnoreCase));
                    // A saved file needs every column the layout reads (fields adds others); a view shows what fields asks.
                    if (save || filter != null)
                        foreach (var row in data.DataSets.Values.SelectMany(x => x))
                            foreach (var k in row.Keys.Where(k => save ? !used.Contains(k) && !Picked(k) : !Picked(k)).ToList()) row.Remove(k);
                    var note = Commands.DataNote(path, null, lines, docs) + "\n" + shape;
                    if (save || Arg<bool?>(a, "full") == true)
                    {
                        // A data file needs only the columns the layout reads: the rest is noise in the reply.
                        if (!save && filter == null && used.Count > 0)
                        {
                            var all = data.DataSets.Values.SelectMany(x => x).SelectMany(r => r.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                            foreach (var row in data.DataSets.Values.SelectMany(x => x))
                                foreach (var k in row.Keys.Where(k => !used.Contains(k)).ToList()) row.Remove(k);
                            note += $"\nThe {used.Count} column(s) the layout reads (of {all}): a data file needs no others. fields: [...] picks other columns.";
                        }
                        foreach (var row in data.DataSets.Values.SelectMany(x => x))
                            foreach (var k in row.Where(x => x.Value is byte[]).Select(x => x.Key).ToList()) row[k] = null;
                        var json = ReportData.ToJson(data);
                        if (save)
                        {
                            var target = Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path) + ".data.json");
                            if (File.Exists(target) && Arg<bool?>(a, "overwrite") != true)
                                throw new InvalidOperationException($"{Path.GetFileName(target)} already exists: edit it, or pass overwrite: true to replace it.");
                            File.WriteAllText(target, json, new UTF8Encoding(false));
                            return Text($"Saved {target}: the columns the layout reads{(filter != null ? " and those of 'fields'" : "")}, {data.DataSets.Values.Sum(x => x.Count)} row(s).\n{shape}\n"
                                + "Next: put the values to preview in it (a client's PDF: its values, so that rdlc_compare compares texts too); keep one row per record, the header values on every row. Renders, checks and compares use it from now on; data: \"generated\" leaves it aside. Pictures are null: put a picture as base64.");
                        }
                        return Text(note + "\n" + (json.Length > 80000 ? json[..80000] + "\n... truncated: use fields or rows to narrow" : json));
                    }
                    return Text(note + "\n" + Compact(data));
                }
                default:
                    throw new InvalidOperationException("Unknown tool " + name);
            }
        }
        catch (Exception e) when (e is EditException or IOException or InvalidOperationException or System.Xml.XmlException or JsonException or UnauthorizedAccessException or FormatException)
        {
            return Text("error: " + e.Message, true);
        }
    }

    /// <summary>
    /// How the rows divide between the data items: BC sends the records of every data item in one table, each row with
    /// the document's header values. With keep, only that many rows of each data item stay.
    /// </summary>
    private static string Shape(ReportDataResult data, ReportModel model, int? keep)
    {
        static bool Has(DataRowDict r, string c) => r.TryGetValue(c, out var v) && v is not null && !(v is string s && s.Length == 0);
        var sb = new StringBuilder();
        foreach (var (name, rows) in data.DataSets)
        {
            var ds = model.DataSets.FirstOrDefault(d => d.Name == name) ?? model.DataSets.FirstOrDefault();
            var groups = ds?.Fields.Where(f => f.DataItem != null && !System.Text.RegularExpressions.Regex.IsMatch(f.Name, "(Caption|Lbl|Label|Format)$"))
                .GroupBy(f => f.DataItem!).Select(g => (Item: g.Key, Cols: g.Select(f => f.Name).ToList())).ToList() ?? [];
            if (groups.Count < 2)
            {
                sb.AppendLine($"{name}: {rows.Count} row(s).");
                if (keep is { } k && rows.Count > k) rows.RemoveRange(k, rows.Count - k);
                continue;
            }
            // The first data item is the document; a row belongs to the deepest other data item it has values for.
            var header = groups[0].Item;
            var itemOf = rows.Select(r => groups.Skip(1).Where(g => g.Cols.Any(c => Has(r, c))).Select(g => g.Item).LastOrDefault() ?? header).ToList();
            var counts = itemOf.GroupBy(x => x).Select(g => $"{g.Count()} of {g.Key}");
            sb.AppendLine($"{name}: {rows.Count} rows, one per record of a data item ({string.Join(", ", counts)}). Every row also carries the {header} columns (the document's values, the same on all rows of a document); a row leaves the columns of the other data items null. A data file keeps that shape: one array of rows per dataset, and \"$parameters\" for the report's parameters (captions).");
            if (keep is { } n)
            {
                var seen = new Dictionary<string, int>();
                var kept = rows.Where((r, i) => (seen[itemOf[i]] = seen.GetValueOrDefault(itemOf[i]) + 1) <= n).ToList();
                if (kept.Count < rows.Count) sb.AppendLine($"Shown: the first {n} row(s) of each data item.");
                rows.Clear();
                rows.AddRange(kept);
            }
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>Same-on-every-row values once, then the varying columns as a table: an agent reads it at a glance.</summary>
    private static string Compact(ReportDataResult data)
    {
        static string Show(object? v) => v switch
        {
            null => "null",
            byte[] => "(image)",
            DateTime d => d.ToString("yyyy-MM-dd"),
            string s => s.Length > 60 ? JsonSerializer.Serialize(s[..57] + "...") : JsonSerializer.Serialize(s),
            bool b => b ? "true" : "false",
            IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
            _ => v.ToString() ?? "",
        };
        var sb = new StringBuilder();
        foreach (var (name, rows) in data.DataSets)
        {
            var cols = rows.SelectMany(r => r.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var constant = cols.Where(c => rows.Select(r => Show(r.GetValueOrDefault(c))).Distinct().Count() == 1).ToList();
            var varying = cols.Except(constant).ToList();
            sb.AppendLine($"{name}: {rows.Count} row(s), {cols.Count} column(s), {varying.Count} varying.");
            if (constant.Count > 0) sb.AppendLine("Same on every row: " + string.Join(", ", constant.Select(c => $"{c}={Show(rows.FirstOrDefault()?.GetValueOrDefault(c))}")));
            if (varying.Count == 0) continue;
            sb.AppendLine("Varying: " + string.Join(" | ", varying));
            for (var i = 0; i < Math.Min(rows.Count, 60); i++)
                sb.AppendLine($"{i + 1}: " + string.Join(" | ", varying.Select(c => Show(rows[i].GetValueOrDefault(c)))));
            if (rows.Count > 60) sb.AppendLine($"... {rows.Count - 60} more row(s)");
        }
        foreach (var n in data.Notes.Take(8)) sb.AppendLine("note: " + n);
        var text = sb.ToString();
        return text.Length > 40000 ? text[..40000] + "\n... truncated: use fields to narrow" : text;
    }

    private static string Messages(RenderResult res, Report r, bool infos = false)
    {
        var sb = new StringBuilder();
        foreach (var e in res.Errors) sb.AppendLine("error: " + Commands.Format(e, r));
        foreach (var w in res.Warnings) sb.AppendLine("warning: " + Commands.Format(w, r));
        foreach (var i in r.ToModel().Issues.Where(i => infos || i.Severity != "info").Take(20)) sb.AppendLine($"{i.Severity}: {(i.ItemId != null ? i.ItemId + ": " : "")}{i.Message}");
        return sb.ToString();
    }
}
