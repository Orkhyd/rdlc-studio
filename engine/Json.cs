using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RdlcStudio.Engine;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>A JSON scalar as the text RDL stores: true → "true", 2.5 → "2.5".</summary>
    internal static string? Scalar(ref Utf8JsonReader r) => r.TokenType switch
    {
        JsonTokenType.String => r.GetString(),
        JsonTokenType.True => "true",
        JsonTokenType.False => "false",
        JsonTokenType.Number => r.GetDouble().ToString(CultureInfo.InvariantCulture),
        JsonTokenType.Null => null,
        _ => throw new JsonException("Expected a text, number or true/false value."),
    };
}

/// <summary>
/// A length: a number is pixels at 96 dpi (what the designer sends), a string carries its unit ("2.5cm", "12pt", "1in").
/// A string without unit is pixels too.
/// </summary>
public sealed class LengthConverter : JsonConverter<double?>
{
    public override double? Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
    {
        if (r.TokenType == JsonTokenType.Null) return null;
        if (r.TokenType == JsonTokenType.Number) return r.GetDouble();
        var s = r.GetString()?.Trim() ?? "";
        if (s.Length == 0) return null;
        if (double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var px)) return px;
        var m = Units.Parse(s, "cm");
        if (m.Px == 0 && !s.TrimStart('-').StartsWith('0')) throw new JsonException($"'{s}' is not a length. Use \"2.5cm\", \"12pt\", \"1in\" or a number of pixels.");
        return m.Px;
    }

    public override void Write(Utf8JsonWriter w, double? v, JsonSerializerOptions o)
    {
        if (v is { } d) w.WriteNumberValue(d);
        else w.WriteNullValue();
    }
}

/// <summary>Property maps whose values may be given as JSON true/false or numbers.</summary>
public sealed class LooseStringMapConverter : JsonConverter<Dictionary<string, string?>>
{
    public override Dictionary<string, string?> Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
    {
        if (r.TokenType != JsonTokenType.StartObject) throw new JsonException("Expected an object of properties.");
        var d = new Dictionary<string, string?>();
        while (r.Read() && r.TokenType != JsonTokenType.EndObject)
        {
            var key = r.GetString()!;
            r.Read();
            d[key] = Json.Scalar(ref r);
        }
        return d;
    }

    public override void Write(Utf8JsonWriter w, Dictionary<string, string?> v, JsonSerializerOptions o) => JsonSerializer.Serialize(w, v);
}

/// <summary>Lists of texts that may hold numbers or true/false.</summary>
public sealed class LooseStringListConverter : JsonConverter<List<string>>
{
    public override List<string> Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
    {
        // A single value where a list is expected is a list of one.
        if (r.TokenType != JsonTokenType.StartArray) return [Json.Scalar(ref r) ?? ""];
        var l = new List<string>();
        while (r.Read() && r.TokenType != JsonTokenType.EndArray) l.Add(Json.Scalar(ref r) ?? "");
        return l;
    }

    public override void Write(Utf8JsonWriter w, List<string> v, JsonSerializerOptions o)
    {
        w.WriteStartArray();
        foreach (var s in v) w.WriteStringValue(s);
        w.WriteEndArray();
    }
}
