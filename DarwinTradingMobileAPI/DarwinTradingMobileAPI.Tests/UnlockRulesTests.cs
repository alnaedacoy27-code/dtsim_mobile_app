using DarwinTradingMobileAPI.Services;
using Xunit;

namespace DarwinTradingMobileAPI.Tests;

/// <summary>The unlock-code rules: the same as the desktop's UnlockRulesTests.</summary>
public class UnlockRulesTests
{
    [Fact]
    public void NewCode_IsAlwaysSixDigits()
    {
        for (int i = 0; i < 200; i++)
            Assert.True(UnlockRules.IsWellFormed(UnlockRules.NewCode()));
    }

    [Theory]
    [InlineData("012345", true)]
    [InlineData(" 999999 ", true)]
    [InlineData("12345", false)]
    [InlineData("1234567", false)]
    [InlineData("12a456", false)]
    [InlineData(null, false)]
    public void IsWellFormed_OnlySixDigits(string? code, bool ok) => Assert.Equal(ok, UnlockRules.IsWellFormed(code));

    [Fact]
    public void CanResend_AfterTwoMinutes()
    {
        Assert.True(UnlockRules.CanResend(null, null, "email"));
        Assert.False(UnlockRules.CanResend(119, "sms", "sms"));
        Assert.True(UnlockRules.CanResend(120, "sms", "sms"));
        // no load on the modem: email can be tried right after a text, and the other way round
        Assert.True(UnlockRules.CanResend(10, "sms", "email"));
        Assert.True(UnlockRules.CanResend(10, "email", "sms"));
    }

    [Fact]
    public void CodeUsable_UntilExpiredOrFiveTries()
    {
        Assert.True(UnlockRules.CodeUsable(600, 0));
        Assert.True(UnlockRules.CodeUsable(1, 4));
        Assert.False(UnlockRules.CodeUsable(0, 0));
        Assert.False(UnlockRules.CodeUsable(600, 5));
    }

    [Fact]
    public void Channels()
    {
        Assert.Equal("sms", UnlockRules.NormalizeChannel(" SMS "));
        Assert.Equal("sms", UnlockRules.NormalizeChannel("text"));
        Assert.Equal("email", UnlockRules.NormalizeChannel("Email"));
        Assert.Equal("", UnlockRules.NormalizeChannel("fax"));
        Assert.Equal(UnlockRules.NoEmailMessage, UnlockRules.MissingContactMessage("email"));
        Assert.Equal(UnlockRules.SentSmsMessage, UnlockRules.SentMessage("sms"));
    }

    [Fact]
    public void CodeHash_RoundTrips()
    {
        var h = PasswordHasher.Hash("123456");
        Assert.StartsWith("PBKDF2-SHA256$120000$", h);
        Assert.True(PasswordHasher.Verify("123456", h));
        Assert.False(PasswordHasher.Verify("123457", h));
    }
    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, 0)]
    [InlineData(3, 60)]
    [InlineData(4, 0)]
    [InlineData(5, 0)]
    [InlineData(6, 300)]
    [InlineData(9, 600)]
    [InlineData(12, 1800)]
    [InlineData(15, 3600)]
    [InlineData(18, 3600)]
    [InlineData(30, 3600)]
    public void Wait_GrowsEachRoundOfThreeWrongPasswords(int wrongInARow, int seconds) =>
        Assert.Equal(seconds, UnlockRules.WaitSecondsAfter(wrongInARow));

    [Fact]
    public void Wait_StartsAgainAtOneMinuteAfterARightPasswordOrUnlockCode()
    {
        // a right password or an unlock code sets the count back to 0, so the next 3 wrong ones are round 1 again
        Assert.Equal(3600, UnlockRules.WaitSecondsAfter(15));
        Assert.Equal(60, UnlockRules.WaitSecondsAfter(3));
    }

    [Fact]
    public void WaitSql_MatchesTheDesktop() =>
        Assert.Equal("(CASE WHEN failed_attempts < 3 OR failed_attempts MOD 3 <> 0 THEN 0 " +
                     "WHEN failed_attempts DIV 3 = 1 THEN 60 WHEN failed_attempts DIV 3 = 2 THEN 300 " +
                     "WHEN failed_attempts DIV 3 = 3 THEN 600 WHEN failed_attempts DIV 3 = 4 THEN 1800 ELSE 3600 END)",
                     UnlockRules.WaitSecondsSql("failed_attempts"));
}
