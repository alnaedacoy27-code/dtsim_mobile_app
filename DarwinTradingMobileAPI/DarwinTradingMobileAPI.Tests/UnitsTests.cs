using DarwinTradingMobileAPI.Services;

namespace DarwinTradingMobileAPI.Tests;

/// <summary>Pieces vs kilos. The same cases are in darwin_trading_mobile/test/units_test.dart and the desktop's UnitsTests.vb.</summary>
public class UnitsTests
{
    [Theory]
    [InlineData(null, "piece")]
    [InlineData("KILO", "kilo")]
    [InlineData(" Kilo ", "kilo")]
    [InlineData("piece", "piece")]
    [InlineData("box", "piece")]
    public void Normalize_ReadsKiloInAnyCase_DefaultsToPiece(string? unit, string expected) =>
        Assert.Equal(expected, Units.Normalize(unit));

    [Fact]
    public void Normalize_DbNullIsPiece() => Assert.Equal("piece", Units.Normalize(DBNull.Value));

    [Fact]
    public void IsKilo_OnlyForKilo()
    {
        Assert.True(Units.IsKilo("kilo"));
        Assert.False(Units.IsKilo("piece"));
        Assert.False(Units.IsKilo(null));
    }

    [Fact]
    public void Round_PiecesToWholeNumbersAwayFromZero()
    {
        Assert.Equal(3m, Units.Round(2.5m, "piece"));
        Assert.Equal(2m, Units.Round(2.4m, "piece"));
    }

    [Fact]
    public void Round_KilosToGrams() => Assert.Equal(1.235m, Units.Round(1.23456m, "kilo"));

    [Theory]
    [InlineData(0, "piece", "The quantity must be at least 1.")]
    [InlineData(-1, "piece", "The quantity must be at least 1.")]
    [InlineData(0, "kilo", "The weight must be more than 0 kg.")]
    [InlineData(1.5, "piece", "This item is sold per piece: use a whole number.")]
    [InlineData(0.1234, "kilo", "Weigh to the gram at most: 3 decimals (0.125 kg).")]
    [InlineData(1000000, "piece", "The quantity can be at most 999,999.")]
    public void Problem_ExplainsWhatIsWrong(double qty, string unit, string expected) =>
        Assert.Equal(expected, Units.Problem((decimal)qty, unit));

    [Theory]
    [InlineData(1, "piece")]
    [InlineData(999999, "piece")]
    [InlineData(0.125, "kilo")]
    [InlineData(2.5, "kilo")]
    public void Problem_NullForValidQuantities(double qty, string unit) =>
        Assert.Null(Units.Problem((decimal)qty, unit));

    [Fact]
    public void LineTotal_RoundsToTheCentavo()
    {
        Assert.Equal(60.00m, Units.LineTotal(0.5m, 120m));
        Assert.Equal(33.30m, Units.LineTotal(0.333m, 100m));
    }

    [Fact]
    public void Number_And_Format()
    {
        Assert.Equal("1,250", Units.Number(1250m));
        Assert.Equal("2.5", Units.Number(2.5m));
        Assert.Equal("1 pc", Units.Format(1m, "piece"));
        Assert.Equal("12 pcs", Units.Format(12m, "piece"));
        Assert.Equal("0.125 kg", Units.Format(0.125m, "kilo"));
    }

    [Fact]
    public void ThresholdProblem_AllowsZero_RejectsFractionOfAPiece()
    {
        Assert.Null(Units.ThresholdProblem(0m, "piece"));
        Assert.NotNull(Units.ThresholdProblem(1.5m, "piece"));
        Assert.NotNull(Units.ThresholdProblem(-1m, "kilo"));
    }
}
