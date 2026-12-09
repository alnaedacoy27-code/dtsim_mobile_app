using DarwinTradingMobileAPI.Services;

namespace DarwinTradingMobileAPI.Tests;

/// <summary>The server must accept hashes made by the desktop app (it only verifies; the desktop creates them).</summary>
public class PasswordHasherTests
{
    // made by the desktop app's PasswordHasher.Hash("test-only-123"); a test value, never a real account
    private const string DesktopHash =
        "PBKDF2-SHA256$120000$4XI5xBByHTod7FDy4zddWg==$TucIuIp0PDDbPbJiw5J1sroz1iu9Upwh3UoJ2AtLKVY=";

    [Fact]
    public void Verify_AcceptsADesktopHash() => Assert.True(PasswordHasher.Verify("test-only-123", DesktopHash));

    [Fact]
    public void Verify_RejectsAWrongPassword() => Assert.False(PasswordHasher.Verify("test-only-124", DesktopHash));

    [Theory]
    [InlineData("")]
    [InlineData("not-a-hash")]
    [InlineData("PBKDF2-SHA256$0$4XI5xBByHTod7FDy4zddWg==$TucIuIp0PDDbPbJiw5J1sroz1iu9Upwh3UoJ2AtLKVY=")]
    [InlineData("SHA1$120000$4XI5xBByHTod7FDy4zddWg==$TucIuIp0PDDbPbJiw5J1sroz1iu9Upwh3UoJ2AtLKVY=")]
    public void Verify_RejectsBrokenStoredValues(string stored) => Assert.False(PasswordHasher.Verify("test-only-123", stored));
}
