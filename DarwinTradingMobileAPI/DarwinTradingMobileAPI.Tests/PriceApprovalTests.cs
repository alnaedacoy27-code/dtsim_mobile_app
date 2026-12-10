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
}
