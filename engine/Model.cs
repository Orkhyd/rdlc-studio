using System.Text.Json.Serialization;

namespace RdlcStudio.Engine;

// What the UI needs to draw and edit a report. Serialised as camelCase JSON; nulls are omitted.

public sealed class ReportModel
{
    public string Schema { get; set; } = "";
    public string Unit { get; set; } = "cm";
    public string Hash { get; set; } = "";
    public string? Language { get; set; }
    public PageModel Page { get; set; } = new();
    public Measure BodyWidth { get; set; } = new("0cm", 0, "cm");
    public List<BandModel> Bands { get; set; } = new();
    public List<DataSetModel> DataSets { get; set; } = new();
    public List<ParameterModel> Parameters { get; set; } = new();
    public List<ImageModel> Images { get; set; } = new();
    public string? Code { get; set; }
    public List<VariableModel> Variables { get; set; } = new();
    public List<Issue> Issues { get; set; } = new();
    public bool HasMultipleSections { get; set; }
}

public sealed class PageModel
{
    public Measure Width { get; set; } = null!;
    public Measure Height { get; set; } = null!;
    public Measure Left { get; set; } = null!;
    public Measure Right { get; set; } = null!;
    public Measure Top { get; set; } = null!;
    public Measure Bottom { get; set; } = null!;
    public int Columns { get; set; } = 1;
    public Dictionary<string, string> Style { get; set; } = new();
}

public sealed class BandModel
{
    /// <summary>header | body | footer. Also the parent id of the items it holds.</summary>
    public string Id { get; set; } = "body";
    public Measure Height { get; set; } = null!;
    public bool PrintOnFirstPage { get; set; } = true;
    public bool PrintOnLastPage { get; set; } = true;
    public Dictionary<string, string> Style { get; set; } = new();
    public List<ItemModel> Items { get; set; } = new();
}

public sealed class ItemModel
{
    /// <summary>Report item name: unique in a valid RDL. Duplicates get a "~n" suffix.</summary>
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Band id, rectangle id, or "tablix@r,c" / "tablix@rowhead:i" style cell id.</summary>
    public string Parent { get; set; } = "";
    public bool InCell { get; set; }
    public Measure Left { get; set; } = null!;
    public Measure Top { get; set; } = null!;
    public Measure Width { get; set; } = null!;
    public Measure Height { get; set; } = null!;
    public int ZIndex { get; set; }
    /// <summary>Own Style element, flattened: "Color", "Border.Style", "TopBorder.Width"...</summary>
    public Dictionary<string, string> Style { get; set; } = new();
    public string? Hidden { get; set; }
    public string? ToggleItem { get; set; }
    public string? ToolTip { get; set; }
    public string? Hyperlink { get; set; }
    public string? DocumentMapLabel { get; set; }

    // Textbox
    public bool? CanGrow { get; set; }
    public bool? CanShrink { get; set; }
    public bool? KeepTogether { get; set; }
    public List<ParagraphModel>? Paragraphs { get; set; }

    // Image
    public string? Source { get; set; }
    public string? Value { get; set; }
    public string? MimeType { get; set; }
    public string? Sizing { get; set; }

    // Containers
    public string? PageBreak { get; set; }
    /// <summary>Page numbers restart at this item's page break.</summary>
    public bool ResetPageNumber { get; set; }
    public string? RepeatWith { get; set; }
    public string? DataSet { get; set; }
    public List<ItemModel>? Children { get; set; }
    public TablixModel? Tablix { get; set; }
}

public sealed class ParagraphModel
{
    public Dictionary<string, string> Style { get; set; } = new();
    public List<RunModel> Runs { get; set; } = new();
}

public sealed class RunModel
{
    public string Value { get; set; } = "";
    public Dictionary<string, string> Style { get; set; } = new();
    public string? MarkupType { get; set; }
}

public sealed class TablixModel
{
    public List<Measure> Columns { get; set; } = new();
    public List<TablixRowModel> Rows { get; set; } = new();
    public List<MemberModel> RowMembers { get; set; } = new();
    public List<MemberModel> ColumnMembers { get; set; } = new();
    /// <summary>Corner and group header cells, placed in px from the tablix origin.</summary>
    public List<HeaderCellModel> HeaderCells { get; set; } = new();
    /// <summary>Where the body cells start (room taken by row / column headers).</summary>
    public double BodyX { get; set; }
    public double BodyY { get; set; }
    public List<FilterModel> Filters { get; set; } = new();
    public List<SortModel> Sort { get; set; } = new();
    public string? NoRowsMessage { get; set; }
    public bool RepeatColumnHeaders { get; set; }
    public bool RepeatRowHeaders { get; set; }
    public bool KeepTogether { get; set; }
}

public sealed class TablixRowModel
{
    public Measure Height { get; set; } = null!;
    public List<TablixCellModel> Cells { get; set; } = new();
}

public sealed class TablixCellModel
{
    public int Col { get; set; }
    public int ColSpan { get; set; } = 1;
    public ItemModel? Item { get; set; }
}

public sealed class HeaderCellModel
{
    public string Id { get; set; } = "";
    /// <summary>corner | row | column</summary>
    public string Area { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
    public ItemModel? Item { get; set; }
}

public sealed class MemberModel
{
    /// <summary>Path of indexes from the hierarchy root, e.g. "1.0".</summary>
    public string Path { get; set; } = "";
    public string? Group { get; set; }
    public List<string> GroupExpressions { get; set; } = new();
    public List<FilterModel> Filters { get; set; } = new();
    public List<SortModel> Sort { get; set; } = new();
    public string? PageBreak { get; set; }
    /// <summary>Page numbers restart at each break of this group.</summary>
    public bool ResetPageNumber { get; set; }
    public string? Hidden { get; set; }
    public string? ToggleItem { get; set; }
    public string? KeepWithGroup { get; set; }
    public bool RepeatOnNewPage { get; set; }
    public bool KeepTogether { get; set; }
    public bool HasHeader { get; set; }
    /// <summary>First body row/column and how many it covers.</summary>
    public int First { get; set; }
    public int Count { get; set; }
    public List<MemberModel> Members { get; set; } = new();
}

public sealed class FilterModel
{
    public string Expression { get; set; } = "";
    public string Operator { get; set; } = "Equal";
    [JsonConverter(typeof(LooseStringListConverter))] public List<string> Values { get; set; } = new();
    public string? DataType { get; set; }
}

public sealed class SortModel
{
    public string Expression { get; set; } = "";
    public bool Descending { get; set; }
}

public sealed class DataSetModel
{
    public string Name { get; set; } = "";
    public List<FieldModel> Fields { get; set; } = new();
}

public sealed class FieldModel
{
    public string Name { get; set; } = "";
    public string DataField { get; set; } = "";
    public string Type { get; set; } = "String";
    public string? DataItem { get; set; }
    public string? Source { get; set; }
}

public sealed class ParameterModel
{
    public string Name { get; set; } = "";
    public string DataType { get; set; } = "String";
    public string? Default { get; set; }
    public string? Prompt { get; set; }
    public bool MultiValue { get; set; }
}

public sealed class ImageModel
{
    public string Name { get; set; } = "";
    public string MimeType { get; set; } = "image/png";
    public int Bytes { get; set; }
    /// <summary>Content key: the UI asks for the data only when it does not have this hash yet.</summary>
    public string Hash { get; set; } = "";
}

public sealed class VariableModel
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
}

public sealed class Issue
{
    /// <summary>error | warning | info</summary>
    public string Severity { get; set; } = "warning";
    public string Message { get; set; } = "";
    public string? ItemId { get; set; }
}

public sealed class Snippet
{
    public string Id { get; set; } = "";
    public int Start { get; set; }
    public int End { get; set; }
    public int StartLine { get; set; }
    public int StartColumn { get; set; }
    public int EndLine { get; set; }
    public int EndColumn { get; set; }
    public string Xml { get; set; } = "";
}
