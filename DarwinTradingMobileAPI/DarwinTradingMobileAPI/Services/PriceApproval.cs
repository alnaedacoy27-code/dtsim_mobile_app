namespace DarwinTradingMobileAPI.Services;

/// <summary>
/// A supplier's cost price is locked to what it charged last time. Changing it needs an Admin or the
/// Superadmin, the same as on the desktop (DeliveryForm, PriceChangeApproval in PosDialogs.vb).
/// </summary>
public static class PriceApproval
{
    /// <summary>Only an Admin or the Superadmin may approve a supplier price change.</summary>
    public static bool IsApproverRole(string? role)
    {
        var r = (role ?? "").Trim().ToLowerInvariant();
        return r == "admin" || r == "superadmin";
    }

    /// <summary>Two costs per piece / kilo (4 decimals) are different.</summary>
    public static bool Differs(decimal a, decimal b) => Math.Abs(a - b) > 0.00005m;

    /// <summary>
    /// The new cost needs an approval when it differs from what the supplier charged last time (lastCost) and
    /// is not the cost this line already has in the batch (keptCost, approved when it was saved).
    /// No last cost means a first delivery from this supplier: any cost may be typed.
    /// </summary>
    public static bool NeedsApproval(decimal unitCost, decimal? lastCost, decimal? keptCost)
    {
        if (lastCost is null || !Differs(unitCost, lastCost.Value)) return false;
        return keptCost is null || Differs(unitCost, keptCost.Value);
    }

    /// <summary>
    /// What the line already in the batch is compared with, like with like (PriceLockRules): its price per kilo when
    /// both it and the new entry are bought by weight, its cost per piece when neither is. null when the kind changed
    /// (by weight to per piece / pack, or back), so an approval kept for one kind never lets the other through.
    /// </summary>
    public static decimal? KeptValue(string newCostMode, string? keptCostMode, decimal keptCostPrice, decimal keptEnteredCost)
    {
        if (PriceLockRules.Kind(newCostMode) != PriceLockRules.Kind(keptCostMode)) return null;
        return PriceLockRules.ComparedValue(keptCostMode, keptCostPrice, keptEnteredCost);
    }
}
