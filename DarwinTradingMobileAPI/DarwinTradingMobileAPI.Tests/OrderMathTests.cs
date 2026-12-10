using DarwinTradingMobileAPI.Services;

namespace DarwinTradingMobileAPI.Tests;

/// <summary>Checking a delivery against an order. The same cases as the desktop's PurchaseOrderMathTests.vb.</summary>
public class OrderMathTests
{
    [Fact]
    public void Good_IsArrivedMinusWhatGoesBack()
    {
        Assert.Equal(50m, OrderMath.Good(56m, 6m, 0m, 0m));
        Assert.Equal(37m, OrderMath.Good(40m, 0m, 3m, 0m));
        Assert.Equal(100m, OrderMath.Good(200m, 0m, 0m, 100m));
        Assert.Equal(1.25m, OrderMath.Good(2.5m, 0.75m, 0.5m, 0m));
    }

    [Fact]
    public void CheckProblem_AcceptsAValidLine()
    {
        Assert.Null(OrderMath.CheckProblem(56m, 6m, 0m, 0m, "piece"));
        Assert.Null(OrderMath.CheckProblem(12.5m, 0m, 0.25m, 0m, "kilo"));
        Assert.Null(OrderMath.CheckProblem(10m, 4m, 3m, 3m, "piece"));
    }

    [Fact]
    public void CheckProblem_RefusesMoreBackThanArrived() =>
        Assert.NotNull(OrderMath.CheckProblem(10m, 5m, 3m, 3m, "piece"));

    [Fact]
    public void CheckProblem_RefusesBadQuantities()
    {
        Assert.NotNull(OrderMath.CheckProblem(0m, 0m, 0m, 0m, "piece"));
        Assert.NotNull(OrderMath.CheckProblem(10.5m, 0m, 0m, 0m, "piece"));
        Assert.NotNull(OrderMath.CheckProblem(10m, -1m, 0m, 0m, "piece"));
        Assert.NotNull(OrderMath.CheckProblem(10m, 0m, 1.5m, 0m, "piece"));
        Assert.NotNull(OrderMath.CheckProblem(10m, 0m, 0m, 0.0001m, "kilo"));
    }

    [Fact]
    public void UnitCost_PerPackIsSharedOverThePack()
    {
        Assert.Equal(360m, OrderMath.UnitCost(true, 3600m, 10m));
        Assert.Equal(1.25m, OrderMath.UnitCost(true, 125m, 100m));
        Assert.Equal(33.3333m, OrderMath.UnitCost(true, 100m, 3m));
        Assert.Equal(78m, OrderMath.UnitCost(false, 78m, 1m));
    }

    [Fact]
    public void LineCost_WholeAndPartPacks()
    {
        Assert.Equal(14400m, OrderMath.LineCost(40m, true, 3600m, 10m));
        Assert.Equal(12600m, OrderMath.LineCost(35m, true, 3600m, 10m));
        Assert.Equal(100m, OrderMath.LineCost(3m, true, 100m, 3m));
        Assert.Equal(1700m, OrderMath.LineCost(25m, false, 68m, 1m));
        Assert.Equal(41.65m, OrderMath.LineCost(0.49m, false, 85m, 1m));
    }

    [Fact]
    public void Owed_NeverBelowZero()
    {
        Assert.Equal(8m, OrderMath.Owed(20m, 12m, 0m));
        Assert.Equal(0m, OrderMath.Owed(50m, 56m, 0m));
        Assert.Equal(0m, OrderMath.Owed(40m, 37m, 3m));
    }

    [Theory]
    [InlineData("draft", true)]
    [InlineData("checking", true)]
    [InlineData("sent", false)]
    [InlineData(null, false)]
    public void IsOpenStatus_DraftOrChecking(string? status, bool expected) =>
        Assert.Equal(expected, OrderMath.IsOpenStatus(status));
}
