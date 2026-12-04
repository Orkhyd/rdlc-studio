namespace RdlcStudio.Data;

/// <summary>CLR-typed rows for one dataset. Values are null | string | bool | int | long | decimal | DateTime | byte[].</summary>
public sealed class DataRowDict : Dictionary<string, object?>
{
    public DataRowDict() : base(StringComparer.OrdinalIgnoreCase) { }
    public DataRowDict(IDictionary<string, object?> src) : base(src, StringComparer.OrdinalIgnoreCase) { }
}

public sealed class ReportDataResult
{
    /// <summary>Dataset name -> rows. Keys of a row are the RDL DataField names.</summary>
    public Dictionary<string, List<DataRowDict>> DataSets { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Report parameter name -> value (BC passes captions/labels this way).</summary>
    public Dictionary<string, string> Parameters { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Human readable remarks: "AL source not found, rows were inferred from field names", unknown columns, etc.</summary>
    public List<string> Notes { get; } = new();

    /// <summary>generated | json | xml | xlsx</summary>
    public string Source { get; set; } = "generated";

    /// <summary>Format region of the print the data comes from (BC's formatRegion): what =User!Language stands for.</summary>
    public string? Culture { get; set; }

    /// <summary>Fields the imported data fills with text although the layout suggested another type.</summary>
    public HashSet<string> TextColumns { get; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class FieldSchema
{
    public required string DataSet { get; init; }
    public required string Name { get; init; }
    public required string DataField { get; init; }
    /// <summary>System.String | System.Decimal | System.Int32 | System.Int64 | System.Boolean | System.DateTime | System.Byte[]</summary>
    public required string TypeName { get; init; }
    /// <summary>AL data item that owns the column when known, else the inferred group.</summary>
    public string? DataItem { get; init; }
    /// <summary>AL source expression when known, e.g. Header."No." or DesignationLbl.</summary>
    public string? Source { get; init; }
}

public sealed class GenerateOptions
{
    /// <summary>Number of detail lines for the main line data item.</summary>
    public int LineCount { get; set; } = 5;
    /// <summary>Top-level records (customers of a statement, invoices of a batch), each with its own lines.</summary>
    public int Documents { get; set; } = 1;
    /// <summary>"fr" or "en": language used for sample captions/values. Null = guess from AL/labels.</summary>
    public string? Language { get; set; }
    public string? AlPath { get; set; }
}

/// <summary>What the syntax of the expressions says about fields. "!bytes" = anything but a blob.</summary>
public sealed record TypeHintSet(IReadOnlyDictionary<string, string> Types, IReadOnlyList<(string A, string B)> SameType)
{
    public static readonly TypeHintSet Empty = new(new Dictionary<string, string>(), []);
}

public sealed class AlReportLink
{
    public required string AlPath { get; init; }
    /// <summary>report | reportextension</summary>
    public required string ObjectType { get; init; }
    public int ObjectId { get; init; }
    public required string ObjectName { get; init; }
    public string? Extends { get; init; }
    /// <summary>Layout files referenced by the AL object, resolved to absolute paths when they exist.</summary>
    public List<string> LayoutFiles { get; init; } = new();
}
