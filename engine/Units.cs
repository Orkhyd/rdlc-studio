using System.Globalization;
using System.Text.RegularExpressions;

namespace RdlcStudio.Engine;

public sealed record Measure(string Raw, double Px, string Unit);

public static partial class Units
{
    [GeneratedRegex(@"^\s*(-?(?:\d+(?:[.,]\d*)?|[.,]\d+))\s*(cm|mm|in|pt|pc)?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Rx();

    public static double PxPer(string unit) => unit switch
    {
        "in" => 96.0,
        "mm" => 96.0 / 25.4,
        "pt" => 96.0 / 72.0,
        "pc" => 16.0,
        _ => 96.0 / 2.54,
    };

    public static Measure Parse(string? raw, string unit)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new Measure("0" + unit, 0, unit);
        var m = Rx().Match(raw);
        if (!m.Success) return new Measure(raw.Trim(), 0, unit);
        var v = double.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
        var u = m.Groups[2].Success ? m.Groups[2].Value.ToLowerInvariant() : unit;
        return new Measure(raw.Trim(), Math.Round(v * PxPer(u), 4), u);
    }

    /// <summary>Same precision as Report Builder (5 decimals), trailing zeros dropped.</summary>
    public static string Format(double px, string unit)
    {
        var u = string.IsNullOrEmpty(unit) ? "cm" : unit;
        var v = Math.Round(px / PxPer(u), 5);
        // Dragging works on a pixel lattice: snap values that are a hair away from 0.001.
        var nice = Math.Round(v, 3);
        if (Math.Abs(v - nice) < 0.00004) v = nice;
        if (v == 0) v = 0;
        return v.ToString("0.#####", CultureInfo.InvariantCulture) + u;
    }

    /// <summary>Normalises input such as "1,5" or "2 cm" to a valid RDL size, keeping the unit typed or the fallback.</summary>
    public static string Normalize(string input, string unit)
    {
        var m = Rx().Match(input);
        if (!m.Success) throw new EditException($"'{input}' is not a size. Use a number with cm, mm, in or pt.");
        var v = double.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
        var u = m.Groups[2].Success ? m.Groups[2].Value.ToLowerInvariant() : unit;
        return v.ToString("0.#####", CultureInfo.InvariantCulture) + u;
    }
}

/// <summary>An edit that cannot be applied; the message is shown to the user as is.</summary>
public sealed class EditException(string message) : Exception(message);
