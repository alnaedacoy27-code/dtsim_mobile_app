using DarwinTradingMobileAPI.Services;

namespace DarwinTradingMobileAPI.Tests;

/// <summary>Whether a signed-in phone request may go on (null) or is refused (401 sign in again, 503 try again).</summary>
public class SessionGateTests
{
    private static readonly LiveUser Good = new(7, "admin", Active: true, Locked: false);

    [Fact] public void NoSessionId_401() => Assert.Equal(401, SessionGate.Decide(true, null, SessionState.Active, Good));
    [Fact] public void Ended_401() => Assert.Equal(401, SessionGate.Decide(true, "mobile-x", SessionState.Ended, Good));
    [Fact] public void Missing_401() => Assert.Equal(401, SessionGate.Decide(true, "mobile-x", SessionState.Missing, Good));
    [Fact] public void DatabaseError_503() => Assert.Equal(503, SessionGate.Decide(true, "mobile-x", SessionState.Error, Good));
    [Fact] public void UserRemoved_401() => Assert.Equal(401, SessionGate.Decide(true, "mobile-x", SessionState.Active, null));
    [Fact] public void UserDisabled_401() => Assert.Equal(401, SessionGate.Decide(true, "mobile-x", SessionState.Active, Good with { Active = false }));
    [Fact] public void UserLocked_401() => Assert.Equal(401, SessionGate.Decide(true, "mobile-x", SessionState.Active, Good with { Locked = true }));
    [Fact] public void GoodUser_GoesOn() => Assert.Null(SessionGate.Decide(true, "mobile-x", SessionState.Active, Good));
}
