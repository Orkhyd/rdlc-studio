using System.Globalization;
using System.Text.RegularExpressions;

namespace RdlcStudio.Data;

/// <summary>Per-import hints about the number/date conventions used by the file (decided once on a sample of the values).</summary>
internal sealed class ParseHints
{
    public bool? DecimalComma;      // true: 1 234,56 ; false: 1,234.56 ; null: unknown
    public bool? DayFirst;          // true: 25/11/2026 ; false: 11/25/2026
}

internal static partial class ValueParse
{
    [GeneratedRegex(@"^-?\d{1,3}([   ]\d{3})*,\d+-?$|^-?\d+,\d{1,2}-?$|^-?\d{1,3}(\.\d{3})+,\d+-?$")]
    private static partial Regex CommaDecimalRx();
    [GeneratedRegex(@"^-?\d{1,3}(,\d{3})+\.\d+-?$|^-?\d+\.\d+-?$")]
    private static partial Regex DotDecimalRx();
    [GeneratedRegex(@"^(\d{1,2})[/.\-](\d{1,2})[/.\-](\d{2,4})(?:[ T](\d{1,2}):(\d{2})(?::(\d{2}))?)?$")]
    private static partial Regex DmyRx();

    public static void Learn(ParseHints h, string? s)
    {
        if (string.IsNullOrEmpty(s) || s.Length > 40) return;
        var t = s.Trim();
        if (h.DecimalComma == null)
        {
            if (CommaDecimalRx().IsMatch(t) && t.Contains(',') ) h.DecimalComma = true;
            else if (DotDecimalRx().IsMatch(t)) h.DecimalComma = false;
        }
        if (h.DayFirst == null)
        {
            var m = DmyRx().Match(t);
            if (m.Success && m.Groups[3].Value.Length >= 2 && !t.StartsWith("20") )
            {
                int a = int.Parse(m.Groups[1].Value), b = int.Parse(m.Groups[2].Value);
                if (a > 12 && b <= 12) h.DayFirst = true;
                else if (b > 12 && a <= 12) h.DayFirst = false;
            }
        }
    }

    public static bool TryDecimal(string? s, ParseHints? h, out decimal d)
    {
        d = 0;
        if (s == null) return false;
        var t = s.Trim();
        if (t.Length == 0) return false;
        bool neg = false;
        if (t.StartsWith('(') && t.EndsWith(')')) { neg = true; t = t[1..^1]; }
        if (t.EndsWith('-') && t.Length > 1) { neg = !neg; t = t[..^1]; }
        t = t.Replace("%", "").Replace("€", "").Replace("$", "").Replace("£", "").Replace("EUR", "").Replace("USD", "").Trim();
        t = t.Replace(" ", "").Replace(" ", "").Replace(" ", "").Replace("'", "");
        if (t.Length == 0) return false;
        if (t.StartsWith('+')) t = t[1..];
        // reject things that are obviously not numbers
        if (!Regex.IsMatch(t, @"^[-+]?[\d.,]+(?:[eE][-+]?\d+)?$")) return false;
        int lastDot = t.LastIndexOf('.'), lastComma = t.LastIndexOf(',');
        string norm;
        if (lastDot >= 0 && lastComma >= 0)
            norm = lastDot > lastComma ? t.Replace(",", "") : t.Replace(".", "").Replace(',', '.');
        else if (lastComma >= 0)
        {
            int count = t.Count(c => c == ',');
            int after = t.Length - lastComma - 1;
            bool thousands;
            if (count > 1) thousands = true;
            else if (after != 3) thousands = false;
            else if (h?.DecimalComma == true) thousands = false;
            else if (h?.DecimalComma == false) thousands = true;
            else { var intPart = t.Substring(0, lastComma).TrimStart('-', '+'); thousands = intPart.Length is >= 1 and <= 3 && intPart != "0"; }
            norm = thousands ? t.Replace(",", "") : t.Replace(',', '.');
        }
        else if (lastDot >= 0)
        {
            int count = t.Count(c => c == '.');
            int after = t.Length - lastDot - 1;
            bool thousands = count > 1 || (after == 3 && h?.DecimalComma == true);
            norm = thousands ? t.Replace(".", "") : t;
        }
        else norm = t;
        if (!decimal.TryParse(norm, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return false;
        if (neg) d = -d;
        return true;
    }

    public static bool TryBool(string? s, out bool b)
    {
        b = false;
        if (s == null) return false;
        switch (s.Trim().ToLowerInvariant())
        {
            case "true" or "1" or "yes" or "oui" or "vrai" or "y" or "o" or "ja" or "x" or "-1" or "sí" or "si": b = true; return true;
            case "false" or "0" or "no" or "non" or "faux" or "n" or "nein" or "" or "f": b = false; return true;
        }
        return false;
    }

    public static bool TryDate(string? s, ParseHints? h, out DateTime d)
    {
        d = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        var t = s.Trim();
        // ISO
        if (Regex.IsMatch(t, @"^\d{4}-\d{2}-\d{2}"))
        {
            if (DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto) && (t.EndsWith('Z') || Regex.IsMatch(t, @"[+-]\d{2}:\d{2}$")))
            { d = DateTime.SpecifyKind(dto.UtcDateTime, DateTimeKind.Unspecified); return true; }
            if (DateTime.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) { d = DateTime.SpecifyKind(d, DateTimeKind.Unspecified); return true; }
        }
        if (Regex.IsMatch(t, @"^\d{8}$") && DateTime.TryParseExact(t, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return true;
        if (Regex.IsMatch(t, @"^\d{6}$") && DateTime.TryParseExact(t, "ddMMyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return true;
        var m = DmyRx().Match(t);
        if (m.Success)
        {
            int a = int.Parse(m.Groups[1].Value), b = int.Parse(m.Groups[2].Value), y = int.Parse(m.Groups[3].Value);
            if (m.Groups[3].Value.Length == 2) y += y < 70 ? 2000 : 1900;
            bool dayFirst = h?.DayFirst ?? (a > 12 ? true : b > 12 ? false : true);
            int day = dayFirst ? a : b, mon = dayFirst ? b : a;
            if (a > 12 && b <= 12) { day = a; mon = b; }
            else if (b > 12 && a <= 12) { day = b; mon = a; }
            int hh = m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 0, mm = m.Groups[5].Success ? int.Parse(m.Groups[5].Value) : 0, ss = m.Groups[6].Success ? int.Parse(m.Groups[6].Value) : 0;
            try { d = new DateTime(y, mon, day, hh, mm, ss); return true; } catch { return false; }
        }
        foreach (var cn in new[] { "fr-FR", "en-US", "en-GB", "de-DE" })
            if (DateTime.TryParse(t, CultureInfo.GetCultureInfo(cn), DateTimeStyles.None, out d)) return true;
        return false;
    }

    public static DateTime FromSerial(double serial)
    {
        // Excel 1900 date system incl. the 1900 leap-year bug
        if (serial >= 60) serial -= 1;
        return DateTime.SpecifyKind(new DateTime(1899, 12, 31).AddDays(serial), DateTimeKind.Unspecified);
    }

    /// <summary>Convert an arbitrary imported cell (string / double / bool / DateTime / decimal / long / null) to the CLR type of the field.</summary>
    public static object? Coerce(object? raw, string typeName, ParseHints h, List<string>? notes = null, string? fieldName = null)
    {
        if (raw == null) return null;
        if (raw is string rs && typeName != "System.String" && rs.Trim().Length == 0) return null;
        try
        {
            switch (typeName)
            {
                case "System.String":
                    return raw switch
                    {
                        string s => s,
                        bool b => b ? "true" : "false",
                        DateTime dt => dt.TimeOfDay == TimeSpan.Zero ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : dt.ToString("s", CultureInfo.InvariantCulture),
                        decimal dec => dec.ToString(CultureInfo.InvariantCulture),
                        double dbl => FormatDouble(dbl),
                        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                        byte[] bytes => Convert.ToBase64String(bytes),
                        _ => raw.ToString()
                    };
                case "System.Decimal":
                    if (raw is decimal) return raw;
                    if (raw is double dd) return (decimal)dd;
                    if (raw is int or long or short) return Convert.ToDecimal(raw, CultureInfo.InvariantCulture);
                    if (raw is bool bb) return bb ? 1m : 0m;
                    if (raw is string s1) { if (TryDecimal(s1, h, out var d1)) return d1; if (TryBool(s1, out var b1) && s1.Trim().Length > 0 && false) return b1 ? 1m : 0m; notes?.Add($"{fieldName}: '{Trunc(s1)}' is not a number"); return null; }
                    return null;
                case "System.Int32":
                case "System.Int64":
                {
                    decimal v;
                    if (raw is int i0) v = i0;
                    else if (raw is long l0) v = l0;
                    else if (raw is decimal d0) v = d0;
                    else if (raw is double d2) v = (decimal)d2;
                    else if (raw is bool b2) v = b2 ? 1 : 0;
                    else if (raw is string s2) { if (!TryDecimal(s2, h, out v)) { notes?.Add($"{fieldName}: '{Trunc(s2)}' is not a number"); return null; } }
                    else return null;
                    v = Math.Round(v, 0);
                    return typeName == "System.Int32" && v >= int.MinValue && v <= int.MaxValue ? (object)(int)v : (long)v;
                }
                case "System.Boolean":
                    if (raw is bool b3) return b3;
                    if (raw is string s3) { if (TryBool(s3, out var b4)) return b4; notes?.Add($"{fieldName}: '{Trunc(s3)}' is not a boolean"); return null; }
                    if (raw is int or long or decimal or double) return Convert.ToDecimal(raw, CultureInfo.InvariantCulture) != 0m;
                    return null;
                case "System.DateTime":
                    if (raw is DateTime d3) return d3;
                    if (raw is double ser) return FromSerial(ser);
                    if (raw is decimal dser) return FromSerial((double)dser);
                    if (raw is int or long) return FromSerial(Convert.ToDouble(raw, CultureInfo.InvariantCulture));
                    if (raw is string s4)
                    {
                        if (TryDate(s4, h, out var d4)) return d4;
                        if (double.TryParse(s4, NumberStyles.Float, CultureInfo.InvariantCulture, out var ser2) && ser2 > 1 && ser2 < 100000) return FromSerial(ser2);
                        notes?.Add($"{fieldName}: date non reconnue '{Trunc(s4)}'");
                        return null;
                    }
                    return null;
                case "System.Byte[]":
                    if (raw is byte[]) return raw;
                    if (raw is string s5)
                    {
                        var t = s5.Trim();
                        if (t.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) { var ix = t.IndexOf(','); if (ix >= 0) t = t[(ix + 1)..]; }
                        try { return Convert.FromBase64String(t); } catch { notes?.Add($"{fieldName}: image base64 invalide"); return null; }
                    }
                    return null;
            }
        }
        catch { }
        return raw;
    }

    static string Trunc(string s) => s.Length > 24 ? s[..24] + "…" : s;

    public static string FormatDouble(double d)
    {
        if (d == Math.Floor(d) && Math.Abs(d) < 1e15) return ((long)d).ToString(CultureInfo.InvariantCulture);
        return d.ToString("R", CultureInfo.InvariantCulture);
    }

    /// <summary>Decode NAV-escaped XML element names (_x0020_ → space).</summary>
    public static string DecodeXmlName(string n)
        => n.Contains("_x", StringComparison.Ordinal) ? Regex.Replace(n, @"_x([0-9A-Fa-f]{4})_", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString()) : n;
}
