using DarwinTradingMobileAPI.Services;

namespace DarwinTradingMobileAPI.Tests;

/// <summary>How long a text may be (same numbers as the desktop's TextLimitsTests).</summary>
public class TextLimitsTests
{
    [Fact]
    public void Problem_OnlyWhenLongerThanTheLimit()
    {
        Assert.Equal("", TextLimits.Problem("product name", new string('a', 60), TextLimits.ProductName));
        Assert.Equal("The product name is too long (60 characters at most).",
            TextLimits.Problem("product name", new string('a', 61), TextLimits.ProductName));
    }

    [Fact]
    public void Limits_AreTheDesktopsNumbers()
    {
        Assert.Equal(new[] { 60, 30, 20, 40, 150, 60, 80, 150 }, new[]
        {
            TextLimits.ProductName, TextLimits.Measurement, TextLimits.Barcode, TextLimits.CategoryName,
            TextLimits.CategoryDescription, TextLimits.PersonName, TextLimits.CompanyName, TextLimits.Address
        });
    }
}
