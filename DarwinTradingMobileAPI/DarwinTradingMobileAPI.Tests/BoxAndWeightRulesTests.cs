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
}
