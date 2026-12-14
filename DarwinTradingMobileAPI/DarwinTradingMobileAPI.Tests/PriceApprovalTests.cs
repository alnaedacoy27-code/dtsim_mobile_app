using DarwinTradingMobileAPI.Services;

namespace DarwinTradingMobileAPI.Tests;

/// <summary>Who may approve a supplier price change, and when one is needed.</summary>
public class PriceApprovalTests
{
    [Theory]
    [InlineData("admin", true)]
    [InlineData(" Superadmin ", true)]
    [InlineData("ADMIN", true)]
    [InlineData("cashier", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsApproverRole_OnlyAdminAndSuperadmin(string? role, bool expected) =>
        Assert.Equal(expected, PriceApproval.IsApproverRole(role));

    [Fact]
    public void NeedsApproval_FirstDeliveryFromSupplier_No() =>
        Assert.False(PriceApproval.NeedsApproval(12.5m, null, null));

    [Fact]
    public void NeedsApproval_SameAsLastTime_No() =>
        Assert.False(PriceApproval.NeedsApproval(12.5m, 12.50001m, null));

    [Fact]
    public void NeedsApproval_DifferentFromLastTime_Yes() =>
        Assert.True(PriceApproval.NeedsApproval(13m, 12.5m, null));

    [Fact]
    public void NeedsApproval_LineKeepsItsApprovedCost_No() =>
        Assert.False(PriceApproval.NeedsApproval(13m, 12.5m, 13m));

    [Fact]
    public void NeedsApproval_LineCostChangedAgain_Yes() =>
        Assert.True(PriceApproval.NeedsApproval(14m, 12.5m, 13m));

    // ---- by weight: compared like with like (price per kilo), the same as the desktop's SaveItem ----

    [Fact]
    public void KeptValue_SameKind_UsesTheKindCorrectValue()
    {
        // a by-weight line is kept at its price per kilo, not its cost per piece
        Assert.Equal(60m, PriceApproval.KeptValue("kilo", "kilo", 432m, 60m));
        // a pack line is kept at its cost per piece, not the pack price
        Assert.Equal(17m, PriceApproval.KeptValue("piece", "pack", 17m, 850m));
    }

    [Fact]
    public void KeptValue_KindChanged_Null()
    {
        Assert.Null(PriceApproval.KeptValue("kilo", "piece", 432m, 432m));
        Assert.Null(PriceApproval.KeptValue("pack", "kilo", 432m, 60m));
    }

    [Fact]
    public void ByWeight_SamePricePerKiloDifferentWeight_NoApproval()
    {
        // last time 72 kg for 10 pieces at 60/kg (432 per piece); now 70 kg at 60/kg (420 per piece)
        decimal now = PriceLockRules.ComparedValue("kilo", WeightCost.UnitCost(10m, 70m, 60m), 60m);
        decimal last = PriceLockRules.ComparedValue("kilo", 432m, 60m);
        Assert.False(PriceApproval.NeedsApproval(now, last, null));
    }

    [Fact]
    public void ByWeight_NewPricePerKilo_NeedsApproval()
    {
        decimal now = PriceLockRules.ComparedValue("kilo", WeightCost.UnitCost(10m, 72m, 62m), 62m);
        decimal last = PriceLockRules.ComparedValue("kilo", 432m, 60m);
        Assert.True(PriceApproval.NeedsApproval(now, last, null));
        // the line already in the batch was approved at 62 per kilo: no second approval
        Assert.False(PriceApproval.NeedsApproval(now, last, PriceApproval.KeptValue("kilo", "kilo", 446.4m, 62m)));
    }
}
