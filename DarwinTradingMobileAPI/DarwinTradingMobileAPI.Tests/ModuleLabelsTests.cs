using DarwinTradingMobileAPI.Services;

namespace DarwinTradingMobileAPI.Tests;

// Every tab of the phone app (home_shell.dart) must be known here, or User Monitoring
// keeps showing the previous screen when the user switches to it.
public class ModuleLabelsTests
{
    [Theory]
    [InlineData("dashboard", "Dashboard")]
    [InlineData("delivery", "Deliveries")]
    [InlineData("products", "Products")]
    [InlineData("suppliers", "Suppliers")]
    [InlineData("settings", "Settings")]
    public void EveryPhoneTabHasALabel(string key, string label)
    {
        Assert.True(SessionService.ModuleLabels.TryGetValue(key, out var shown));
        Assert.Equal(label, shown);
    }
}
