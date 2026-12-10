namespace DarwinTradingMobileAPI.Services;

/// <summary>
/// The arithmetic of checking a delivery against a purchase order. The same rules as the desktop's
/// PurchaseOrderMath (Modules/PurchaseOrderMath.vb). No database here, so every rule is tested.
/// </summary>
public static class OrderMath
{
    /// <summary>The good quantity of a delivery line: what arrived minus what goes back to the supplier.</summary>
    public static decimal Good(decimal arrived, decimal over, decimal damaged, decimal wrong) =>
        arrived - over - damaged - wrong;

    /// <summary>null when the checked quantities make sense for the unit; otherwise what is wrong.</summary>
    public static string? CheckProblem(decimal arrived, decimal over, decimal damaged, decimal wrong, object? unit)
    {
        var p = Units.Problem(arrived, unit);
        if (p != null) return "Arrived: " + p;
        foreach (var (name, value) in new[] { ("Over", over), ("Damaged", damaged), ("Wrong item", wrong) })
        {
            if (value < 0m) return name + ": cannot be below 0.";
            if (value > 0m)
            {
                p = Units.Problem(value, unit);
                if (p != null) return name + ": " + p;
            }
        }
        if (over + damaged + wrong > arrived)
        {
            return "Over, damaged and wrong items together (" + Units.Format(over + damaged + wrong, unit) +
                   ") cannot be more than what arrived (" + Units.Format(arrived, unit) + ").";
        }
        return null;
    }

    /// <summary>The cost of one piece / kilo. byPack: enteredCost is the cost of one pack of packSize.</summary>
    public static decimal UnitCost(bool byPack, decimal enteredCost, decimal packSize) =>
        !byPack || packSize <= 0m
            ? enteredCost
            : Math.Round(enteredCost / packSize, 4, MidpointRounding.AwayFromZero);

    /// <summary>The cost of a line of qty pieces / kilos, to the centavo. A pack line need not be whole packs.</summary>
    public static decimal LineCost(decimal qty, bool byPack, decimal enteredCost, decimal packSize) =>
        byPack && packSize > 0m
            ? Math.Round(qty * enteredCost / packSize, 2, MidpointRounding.AwayFromZero)
            : Math.Round(qty * enteredCost, 2, MidpointRounding.AwayFromZero);

    /// <summary>What the supplier still has to send for an order line (never below 0).</summary>
    public static decimal Owed(decimal ordered, decimal received, decimal writtenOff) =>
        Math.Max(0m, ordered - received - writtenOff);

    /// <summary>'draft' or 'checking': not sent to inventory yet, so it can still change.</summary>
    public static bool IsOpenStatus(string? status) => status == "draft" || status == "checking";
}
