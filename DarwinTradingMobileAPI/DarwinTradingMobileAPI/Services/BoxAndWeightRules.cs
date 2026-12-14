namespace DarwinTradingMobileAPI.Services;

/// <summary>
/// Cost of an item bought by the kilo (the supplier charges per kilo, the shop sells by the piece).
/// Same results as the desktop Modules/BoxAndWeightRules.vb. No database here.
/// </summary>
public static class WeightCost
{
    /// <summary>What the supplier charges for the whole weight, to the centavo.</summary>
    public static decimal LineCost(decimal weightKg, decimal pricePerKg) =>
        Math.Round(weightKg * pricePerKg, 2, MidpointRounding.AwayFromZero);

    /// <summary>Cost of one piece: the line cost shared over all the pieces, to 4 decimals.</summary>
    public static decimal UnitCost(decimal pieces, decimal weightKg, decimal pricePerKg)
    {
        if (pieces <= 0m) return 0m;
        return Math.Round(LineCost(weightKg, pricePerKg) / pieces, 4, MidpointRounding.AwayFromZero);
    }

    /// <summary>"" when the numbers can be used; otherwise what is wrong, in plain words.</summary>
    public static string Problem(decimal pieces, decimal weightKg, decimal pricePerKg)
    {
        if (pieces <= 0m || pieces != Math.Truncate(pieces)) return "Type the number of pieces received as a whole number.";
        if (weightKg <= 0m) return "The weight must be more than 0 kg.";
        if (weightKg != Math.Round(weightKg, 3)) return "Weigh to the gram at most: 3 decimals (0.125 kg).";
        if (pricePerKg <= 0m) return "Type the price per kilo above zero.";
        return "";
    }
}

/// <summary>
/// The price lock must compare like with like: a by-weight line is compared by its price per kilo,
/// every other line by its cost per piece.
/// </summary>
public static class PriceLockRules
{
    /// <summary>"kilo" for a line bought by weight, otherwise "each" (piece and pack).</summary>
    public static string Kind(string? costMode) =>
        string.Equals((costMode ?? "").Trim(), "kilo", StringComparison.OrdinalIgnoreCase) ? "kilo" : "each";

    /// <summary>The price per kilo for a kilo line, otherwise the cost per piece.</summary>
    public static decimal ComparedValue(string? costMode, decimal unitCost, decimal enteredCost) =>
        Kind(costMode) == "kilo" ? enteredCost : unitCost;
}

/// <summary>Selling a piece item by the whole box at a box price. No database here.</summary>
public static class BoxRules
{
    /// <summary>"" when the box size can be saved (or there is none); otherwise what is wrong.</summary>
    public static string SizeProblem(decimal? boxSize, string? unit)
    {
        if (boxSize is null) return "";
        if (Units.IsKilo(unit)) return "Only items sold per piece can be sold by the box.";
        var s = boxSize.Value;
        if (s < 2m || s != Math.Truncate(s)) return "Type how many pieces are in a box as a whole number, at least 2.";
        if (s > Units.MaxQty) return "That box size is too large.";
        return "";
    }

    /// <summary>"" when the box price can be saved; otherwise what is wrong.</summary>
    public static string PriceProblem(decimal boxPrice, decimal boxSize, decimal piecePrice)
    {
        if (boxPrice <= 0m) return "Type a box price above zero.";
        if (boxPrice != Math.Round(boxPrice, 2)) return "Use at most 2 decimals (centavos).";
        if (boxPrice > Math.Round(boxSize * piecePrice, 2, MidpointRounding.AwayFromZero))
            return "The box price cannot be more than buying the same pieces one by one.";
        return "";
    }

    /// <summary>True when the box price would not make a profit on the cost of the pieces in the box (ask first).</summary>
    public static bool AtOrBelowCost(decimal boxPrice, decimal boxSize, decimal costPerPiece) =>
        costPerPiece > 0m && boxPrice <= boxSize * costPerPiece;

    /// <summary>True when the box costs more than the same pieces one by one (warning on Inventory).</summary>
    public static bool DearerThanPieces(decimal? boxPrice, decimal? boxSize, decimal piecePrice)
    {
        if (boxPrice is null || boxSize is null) return false;
        return boxPrice.Value > boxSize.Value * piecePrice;
    }
}
