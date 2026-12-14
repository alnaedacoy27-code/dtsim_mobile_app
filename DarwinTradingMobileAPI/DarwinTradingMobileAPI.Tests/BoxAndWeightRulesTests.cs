using DarwinTradingMobileAPI.Services;

namespace DarwinTradingMobileAPI.Tests;

/// <summary>Buying by the kilo and selling by the box: the pure rules (same numbers as the desktop tests).</summary>
public class BoxAndWeightRulesTests
{
    [Fact]
    public void WeightCost_TubularExample()
    {
        Assert.Equal(4320m, WeightCost.LineCost(72m, 60m));
        Assert.Equal(432m, WeightCost.UnitCost(10m, 72m, 60m));
        Assert.Equal(111.1m, WeightCost.UnitCost(3m, 10m, 33.33m));
        Assert.Equal(1.4286m, WeightCost.UnitCost(7m, 1m, 10m));
    }

    [Fact]
    public void WeightCost_RoundsHalfAwayFromZero_SameAsThePhone()
    {
        // the same cases as darwin_trading_mobile/test/units_test.dart ("bought by weight")
        Assert.Equal(0.03m, WeightCost.LineCost(0.125m, 0.25m));
        Assert.Equal(0.13m, WeightCost.LineCost(0.5m, 0.25m));
        Assert.Equal(4398.90m, WeightCost.LineCost(72.125m, 60.99m));
        Assert.Equal(0.0013m, WeightCost.UnitCost(8m, 1m, 0.01m));
        Assert.Equal(0m, WeightCost.UnitCost(0m, 72m, 60m));
    }

    [Fact]
    public void WeightCost_Problems()
    {
        Assert.NotEqual("", WeightCost.Problem(2.5m, 72m, 60m));
        Assert.NotEqual("", WeightCost.Problem(10m, 0m, 60m));
        Assert.NotEqual("", WeightCost.Problem(10m, 72.1234m, 60m));
        Assert.NotEqual("", WeightCost.Problem(10m, 72m, 0m));
        Assert.Equal("", WeightCost.Problem(10m, 72.125m, 60m));
    }

    [Fact]
    public void WeightCost_PricePerKiloHasAtMost2Decimals()
    {
        // the same message as the desktop's WeightCost.Problem
        Assert.Equal("Use at most 2 decimals (centavos) for the price per kilo.", WeightCost.Problem(10m, 72m, 60.005m));
        Assert.Equal("", WeightCost.Problem(10m, 72m, 60.99m));
        Assert.Equal("", WeightCost.Problem(10m, 72m, 60.5m));
    }

    [Fact]
    public void PriceLock_ComparesLikeWithLike()
    {
        Assert.Equal("kilo", PriceLockRules.Kind("kilo"));
        Assert.Equal("each", PriceLockRules.Kind("pack"));
        Assert.Equal("each", PriceLockRules.Kind("piece"));
        Assert.Equal("each", PriceLockRules.Kind(null));
        Assert.Equal(60m, PriceLockRules.ComparedValue("kilo", 432m, 60m));
        Assert.Equal(17m, PriceLockRules.ComparedValue("pack", 17m, 850m));
    }

    [Fact]
    public void BoxRules_Size()
    {
        Assert.Equal("", BoxRules.SizeProblem(50m, "piece"));
        Assert.NotEqual("", BoxRules.SizeProblem(1m, "piece"));
        Assert.NotEqual("", BoxRules.SizeProblem(2.5m, "piece"));
        Assert.NotEqual("", BoxRules.SizeProblem(0m, "piece"));
        Assert.NotEqual("", BoxRules.SizeProblem(50m, "kilo"));
        Assert.Equal("", BoxRules.SizeProblem(null, "piece"));
    }

    [Fact]
    public void BoxRules_Price()
    {
        Assert.Equal("", BoxRules.PriceProblem(850m, 50m, 38m));
        Assert.Equal("", BoxRules.PriceProblem(1900m, 50m, 38m));
        Assert.NotEqual("", BoxRules.PriceProblem(1900.01m, 50m, 38m));
        Assert.NotEqual("", BoxRules.PriceProblem(0m, 50m, 38m));
        Assert.NotEqual("", BoxRules.PriceProblem(850.005m, 50m, 38m));
    }

    [Fact]
    public void BoxRules_AtOrBelowCost()
    {
        Assert.True(BoxRules.AtOrBelowCost(850m, 50m, 17m));
        Assert.False(BoxRules.AtOrBelowCost(850.01m, 50m, 17m));
    }

    [Fact]
    public void BoxRules_DearerThanPieces()
    {
        Assert.True(BoxRules.DearerThanPieces(850m, 50m, 16m));
        Assert.False(BoxRules.DearerThanPieces(850m, 50m, 17m));
        Assert.False(BoxRules.DearerThanPieces(null, 50m, 16m));
    }

    [Fact]
    public void WeightCost_Problem_Messages()
    {
        Assert.Equal("Type the number of pieces received as a whole number.", WeightCost.Problem(2.5m, 72m, 60m));
        Assert.Equal("The weight must be more than 0 kg.", WeightCost.Problem(10m, 0m, 60m));
        Assert.Equal("Weigh to the gram at most: 3 decimals (0.125 kg).", WeightCost.Problem(10m, 72.1234m, 60m));
        Assert.Equal("Type the price per kilo above zero.", WeightCost.Problem(10m, 72m, 0m));
    }

    [Fact]
    public void BoxRules_Messages()
    {
        Assert.Equal("Only items sold per piece can be sold by the box.", BoxRules.SizeProblem(50m, "kilo"));
        Assert.Equal("Type how many pieces are in a box as a whole number, at least 2.", BoxRules.SizeProblem(1m, "piece"));
        Assert.Equal("That box size is too large.", BoxRules.SizeProblem(1000000m, "piece"));
        Assert.Equal("Type a box price above zero.", BoxRules.PriceProblem(0m, 50m, 38m));
        Assert.Equal("Use at most 2 decimals (centavos).", BoxRules.PriceProblem(850.005m, 50m, 38m));
        Assert.Equal("The box price cannot be more than buying the same pieces one by one.", BoxRules.PriceProblem(1900.01m, 50m, 38m));
    }

    [Fact]
    public void BoxRules_AuditText_SameAsTheDesktop()
    {
        Assert.Equal("Box price of rod 3.2mm (box of 50): not set -> ₱850.00, approved by Ana",
            BoxRules.AuditText("rod 3.2mm", 50m, null, 850m, "Ana"));
        Assert.Equal("Box price of rod (box of 50): ₱850.00 -> ₱1,200.50, approved by Ana",
            BoxRules.AuditText("rod", 50m, 850m, 1200.5m, "Ana"));
    }

    [Fact]
    public void BoxRules_SizeToSave_NullKeeps_ZeroRemoves_KiloNever()
    {
        Assert.Equal(50m, BoxRules.SizeToSave(null, 50m, "piece"));    // an older phone app sends none
        Assert.Null(BoxRules.SizeToSave(0m, 50m, "piece"));            // "not sold by the box"
        Assert.Equal(24m, BoxRules.SizeToSave(24m, 50m, "piece"));
        Assert.Null(BoxRules.SizeToSave(24m, 50m, "kilo"));
        Assert.Null(BoxRules.SizeToSave(null, 50m, "kilo"));
        Assert.Null(BoxRules.SizeToSave(0m, null, "piece"));
    }

    [Fact]
    public void BoxRules_SizeChanged_ClearsThePriceOnlyWhenTheSizeMoves()
    {
        Assert.False(BoxRules.SizeChanged(50m, 50m));
        Assert.False(BoxRules.SizeChanged(50m, 50.000m));
        Assert.False(BoxRules.SizeChanged(null, null));
        Assert.True(BoxRules.SizeChanged(50m, 24m));
        Assert.True(BoxRules.SizeChanged(50m, null));
        Assert.True(BoxRules.SizeChanged(null, 50m));
    }

    [Fact]
    public void BoxRules_MovedMeanwhile_ComparesSizeAndPriceNullSafe()
    {
        Assert.False(BoxRules.MovedMeanwhile(50m, 850m, 50m, 850m));
        Assert.False(BoxRules.MovedMeanwhile(50m, null, 50m, null));
        Assert.True(BoxRules.MovedMeanwhile(null, null, 50m, null));    // box size removed meanwhile
        Assert.True(BoxRules.MovedMeanwhile(24m, null, 50m, null));     // box size changed meanwhile
        Assert.True(BoxRules.MovedMeanwhile(50m, 800m, 50m, 850m));     // box price changed meanwhile
        Assert.True(BoxRules.MovedMeanwhile(50m, 850m, 50m, null));     // box price set meanwhile
        Assert.True(BoxRules.MovedMeanwhile(50m, null, 50m, 850m));     // box price cleared meanwhile
    }
}
