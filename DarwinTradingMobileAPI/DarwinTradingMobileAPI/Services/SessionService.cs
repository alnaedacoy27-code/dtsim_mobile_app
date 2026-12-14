using MySqlConnector;

namespace DarwinTradingMobileAPI.Services;

/// <summary>
/// Active: the session goes on. Ended: an administrator (or a newer phone) ended it. Missing: no such session.
/// Error: the database could not be read, so we cannot tell (the request is refused, not let through).
/// </summary>
public enum SessionState { Active, Ended, Missing, Error }

/// <summary>
/// Records mobile logins in the same user_sessions table the desktop system
/// uses, so the desktop's User Monitoring shows who is on the phone app and
/// which module they are in, and an administrator can end their session.
/// </summary>
public class SessionService
{
    private readonly string _connectionString;
    private readonly ILogger<SessionService> _log;

    // The text the desktop shows under "Current module".
    // Change a label here if you want it to match the desktop wording.
    public static readonly Dictionary<string, string> ModuleLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["dashboard"] = "Dashboard",
        ["delivery"] = "Deliveries",
        ["products"] = "Products",
        ["suppliers"] = "Suppliers",
        ["settings"] = "Settings"
    };

    public SessionService(IConfiguration configuration, ILogger<SessionService> log)
    {
        _log = log;
        _connectionString =
            configuration.GetConnectionString("Dtsims2")
            ?? throw new InvalidOperationException("Database connection string is missing.");
    }

    private MySqlConnection Open()
    {
        var c = new MySqlConnection(_connectionString);
        c.Open();
        return c;
    }

    // ---------------------------------------------------------------
    // Start: called right after a successful login. Returns the session id
    // (put in the token), or null if it could not be recorded. Then the login is
    // refused ("try again"): a token without a session could never be ended.
    // ---------------------------------------------------------------
    public string? StartSession(int userId, string username, string? deviceName, string? ip)
    {
        try
        {
            string sid = "mobile-" + Guid.NewGuid().ToString("N");

            using var c = Open();
            using var cmd = new MySqlCommand("""
                INSERT INTO user_sessions
                    (session_id, user_id, username, device_name, ip_address)
                VALUES (@s, @u, @n, @d, @ip)
                """, c);
            cmd.Parameters.AddWithValue("@s", sid);
            cmd.Parameters.AddWithValue("@u", userId);
            cmd.Parameters.AddWithValue("@n", username);
            cmd.Parameters.AddWithValue("@d", Trim(deviceName, 100) ?? "Mobile App");
            cmd.Parameters.AddWithValue("@ip", (object?)Trim(ip, 45) ?? DBNull.Value);
            cmd.ExecuteNonQuery();
            EndOtherPhones(c, cmd.LastInsertedId, userId, username);
            // user_sessions has no trigger: "Online now" and User Monitoring update straight away
            ChangeSignal.Send(c, "user_sessions");
            return sid;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Could not record a phone session");
            return null;
        }
    }

    // One account may be on one computer AND one phone. The newest phone wins: older phone
    // sessions of this account end; the desktop's sessions (no "mobile-" in front) are left alone.
    // A sleeping phone ("Connection lost") is ended too, or it would come back when it wakes up;
    // its log-out time stays as it was, so the duty records stay right.
    private void EndOtherPhones(MySqlConnection c, long newId, int userId, string username)
    {
        try
        {
            int ended = Run(c, """
                UPDATE user_sessions
                SET logout_at = COALESCE(logout_at, IF(last_seen >= DATE_SUB(NOW(), INTERVAL 30 SECOND), NOW(), last_seen)),
                    is_active = 0, end_reason = 'other_login|another phone'
                WHERE user_id = @u AND id < @id AND session_id LIKE 'mobile-%'
                  AND (is_active = 1
                       OR (end_reason = 'Connection lost' AND login_at >= DATE_SUB(NOW(), INTERVAL 1 DAY)))
                """, ("@u", userId), ("@id", newId));
            if (ended > 0)
                Audit(userId, username, "LOGOUT", $"'{username}' was logged off the previous phone: the account logged in on a phone again");
        }
        catch { }
    }

    // ---------------------------------------------------------------
    // Called on every request: keeps "last seen" fresh and tells us if an
    // administrator ended this session on the desktop.
    // Most requests only read: "last seen" is written at most every 10 seconds (the desktop counts a
    // phone as online for 30), so the live check every 5 seconds does not write to the database each time.
    // ---------------------------------------------------------------
    public SessionState Touch(string sessionId)
    {
        try
        {
            using var c = Open();

            using (var look = new MySqlCommand(
                "SELECT is_active, last_seen >= DATE_SUB(NOW(), INTERVAL 10 SECOND) FROM user_sessions WHERE session_id = @s", c))
            {
                look.Parameters.AddWithValue("@s", sessionId);
                using var r = look.ExecuteReader();
                if (r.Read() && Convert.ToInt32(r.GetValue(0)) == 1 && !r.IsDBNull(1) && Convert.ToInt32(r.GetValue(1)) == 1)
                    return SessionState.Active;
            }

            if (Run(c, "UPDATE user_sessions SET last_seen = NOW() WHERE session_id = @s AND is_active = 1",
                    ("@s", sessionId)) > 0)
                return SessionState.Active;

            // Ended only because the phone went quiet (screen locked, no signal)?
            // Then it simply came back: reopen it.
            if (Run(c, """
                    UPDATE user_sessions
                    SET is_active = 1, logout_at = NULL, end_reason = NULL, last_seen = NOW()
                    WHERE session_id = @s AND is_active = 0 AND end_reason = 'Connection lost'
                    """, ("@s", sessionId)) > 0)
            {
                ChangeSignal.Send(c, "user_sessions");
                return SessionState.Active;
            }

            using var cmd = new MySqlCommand(
                "SELECT is_active FROM user_sessions WHERE session_id = @s", c);
            cmd.Parameters.AddWithValue("@s", sessionId);
            var v = cmd.ExecuteScalar();
            return v == null ? SessionState.Missing : SessionState.Ended;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Could not check a phone session");
            return SessionState.Error;
        }
    }

    // Which module / maintenance the user is in now. Like the desktop, opening a screen (not the dashboard,
    // the phone's home) is also written in the activity feed, and User Monitoring is told straight away.
    public void SetModule(string sessionId, string moduleLabel)
    {
        try
        {
            using var c = Open();
            int changed = Run(c, """
                UPDATE user_sessions
                SET current_module = @m, module_since = NOW(), last_seen = NOW()
                WHERE session_id = @s AND is_active = 1
                  AND (current_module IS NULL OR current_module <> @m)
                """, ("@m", moduleLabel), ("@s", sessionId));
            if (changed == 0) return;
            if (moduleLabel != ModuleLabels["dashboard"])
            {
                Run(c, """
                    INSERT INTO audit_trail (user_id, username, action, module, description, device_name)
                    SELECT user_id, username, 'OPEN', @m, @d, COALESCE(device_name, 'Mobile App')
                    FROM user_sessions WHERE session_id = @s
                    """, ("@m", moduleLabel), ("@d", "Opened " + moduleLabel + " on the mobile app"), ("@s", sessionId));
            }
            ChangeSignal.Send(c, "audit_trail");
        }
        catch { }
    }

    public void EndSession(string sessionId, string reason)
    {
        try
        {
            using var c = Open();
            if (Run(c, """
                UPDATE user_sessions
                SET is_active = 0, logout_at = NOW(), end_reason = @r
                WHERE session_id = @s AND is_active = 1
                """, ("@r", reason), ("@s", sessionId)) > 0)
                ChangeSignal.Send(c, "user_sessions");
        }
        catch { }
    }

    // Phones that closed the app or lost signal never say goodbye, so close
    // their sessions after a few quiet minutes.
    public int ExpireStale(int minutes)
    {
        try
        {
            using var c = Open();
            int n = Run(c, """
                UPDATE user_sessions
                SET is_active = 0, logout_at = last_seen, end_reason = 'Connection lost'
                WHERE is_active = 1
                  AND session_id LIKE 'mobile-%'
                  AND last_seen < DATE_SUB(NOW(), INTERVAL @m MINUTE)
                """, ("@m", minutes));
            if (n > 0) ChangeSignal.Send(c, "user_sessions");
            return n;
        }
        catch { return 0; }
    }

    // Same audit_trail the desktop reads.
    public void Audit(int userId, string username, string action, string description)
    {
        try
        {
            using var c = Open();
            using var cmd = new MySqlCommand("""
                INSERT INTO audit_trail
                    (user_id, username, action, module, description, device_name)
                VALUES (@u, @n, @a, 'Login', @d, 'Mobile API')
                """, c);
            cmd.Parameters.AddWithValue("@u", userId > 0 ? (object)userId : DBNull.Value);
            cmd.Parameters.AddWithValue("@n", username);
            cmd.Parameters.AddWithValue("@a", action);
            cmd.Parameters.AddWithValue("@d", description);
            cmd.ExecuteNonQuery();
            ChangeSignal.Send(c, "audit_trail");
        }
        catch { }
    }

    private static int Run(MySqlConnection c, string sql, params (string, object)[] p)
    {
        using var cmd = new MySqlCommand(sql, c);
        foreach (var (n, v) in p) cmd.Parameters.AddWithValue(n, v);
        return cmd.ExecuteNonQuery();
    }

    private static string? Trim(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        return s.Length <= max ? s : s[..max];
    }
}