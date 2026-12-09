using MySqlConnector;

namespace DarwinTradingMobileAPI.Services;

/// <summary>The user as the database has them right now (not as the token remembers them).</summary>
public record LiveUser(int Id, string Role, bool Active, bool Locked);

/// <summary>
/// Loads the signed-in user's current role and status on every request, so disabling, locking or
/// changing the role of someone on the desktop takes effect on their phone at once.
/// </summary>
public class CurrentUserService
{
    private readonly string _connectionString;

    public CurrentUserService(IConfiguration configuration)
    {
        _connectionString =
            configuration.GetConnectionString("Dtsims2")
            ?? throw new InvalidOperationException("Database connection string is missing.");
    }

    /// <summary>Null when the user no longer exists. Throws when the database cannot be read.</summary>
    public LiveUser? Load(int userId)
    {
        using var c = new MySqlConnection(_connectionString);
        c.Open();
        using var cmd = new MySqlCommand("SELECT id, role, is_active, is_locked FROM users WHERE id = @id", c);
        cmd.Parameters.AddWithValue("@id", userId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new LiveUser(
            Convert.ToInt32(r["id"]),
            Convert.ToString(r["role"]) ?? "",
            Convert.ToInt32(r["is_active"]) != 0,
            Convert.ToInt32(r["is_locked"]) != 0);
    }
}

/// <summary>Whether a signed-in request may go on: null = yes, otherwise the status code to answer with.</summary>
public static class SessionGate
{
    public static int? Decide(bool authenticated, string? msid, SessionState state, LiveUser? user)
    {
        if (!authenticated) return null;                        // [Authorize] deals with it
        if (string.IsNullOrEmpty(msid)) return StatusCodes.Status401Unauthorized;
        if (state == SessionState.Error) return StatusCodes.Status503ServiceUnavailable;
        if (state != SessionState.Active) return StatusCodes.Status401Unauthorized;   // Ended or Missing
        if (user is null || !user.Active || user.Locked) return StatusCodes.Status401Unauthorized;
        return null;
    }
}
