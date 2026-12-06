using System.Globalization;

namespace DarwinTradingMobileAPI.Services;

/// <summary>
/// Pieces or kilos: the same rules as the desktop's Units module.
/// Pieces are whole numbers; kilos keep 3 decimals (grams). Money is rounded to the centavo.
/// </summary>
public static class Units
{
    public const string Piece = "piece";
    public const string Kilo = "kilo";

    /// <summary>The largest quantity on one line or in stock (DECIMAL(12,3)).</summary>
    public const decimal MaxQty = 999999m;

    public static string Normalize(object? unit)
    {
        var u = unit is null or DBNull ? "" : unit.ToString()!.Trim().ToLowerInvariant();
        return u == Kilo ? Kilo : Piece;
    }

    public static bool IsKilo(object? unit) => Normalize(unit) == Kilo;

    public static string Number(decimal qty) => qty.ToString("#,##0.###", CultureInfo.InvariantCulture);

    /// <summary>"12 pcs" / "1 pc" / "2.5 kg".</summary>
    public static string Format(decimal qty, object? unit) =>
        IsKilo(unit) ? Number(qty) + " kg" : Number(qty) + (qty == 1m ? " pc" : " pcs");

    public static decimal Round(decimal qty, object? unit) =>
        IsKilo(unit)
            ? Math.Round(qty, 3, MidpointRounding.AwayFromZero)
            : Math.Round(qty, 0, MidpointRounding.AwayFromZero);

    /// <summary>Price x quantity, rounded to the centavo.</summary>
    public static decimal LineTotal(decimal qty, decimal unitPrice) =>
        Math.Round(qty * unitPrice, 2, MidpointRounding.AwayFromZero);

    /// <summary>null when the quantity fits the unit; otherwise what is wrong.</summary>
    public static string? Problem(decimal qty, object? unit)
    {
        bool kilo = IsKilo(unit);
        if (qty <= 0m) return kilo ? "The weight must be more than 0 kg." : "The quantity must be at least 1.";
        if (qty > MaxQty) return "The quantity can be at most " + Number(MaxQty) + ".";
        if (kilo)
        {
            if (qty != Math.Round(qty, 3)) return "Weigh to the gram at most: 3 decimals (0.125 kg).";
        }
        else if (qty != Math.Truncate(qty))
        {
            return "This item is sold per piece: use a whole number.";
        }
        return null;
    }

    /// <summary>A low-stock alert level: 0 is allowed (no alert).</summary>
    public static string? ThresholdProblem(decimal value, object? unit)
    {
        if (value < 0m || value > 1_000_000m) return "The low-stock alert must be between 0 and 1,000,000.";
        if (IsKilo(unit))
        {
            if (value != Math.Round(value, 3)) return "The low-stock alert can have at most 3 decimals (grams).";
        }
        else if (value != Math.Truncate(value))
        {
            return "This item is counted per piece: the low-stock alert must be a whole number.";
        }
        return null;
    }
}
