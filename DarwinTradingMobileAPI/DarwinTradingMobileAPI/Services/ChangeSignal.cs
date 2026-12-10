using MySqlConnector;

namespace DarwinTradingMobileAPI.Services;

/// <summary>
/// Tells the laptops and phones that a table without a database trigger changed (audit_trail, user_sessions ...),
/// so the desktop's User Monitoring and dashboard update within a second instead of at their 30-second backup
/// refresh. The same as the desktop's ChangeSignal.Send. Never throws: the screens still catch up later.
/// </summary>
public static class ChangeSignal
{
    public static void Send(MySqlConnection c, string table, MySqlTransaction? tx = null)
    {
        try
        {
            using var cmd = new MySqlCommand("INSERT INTO change_log (module) VALUES (@m)", c, tx);
            cmd.Parameters.AddWithValue("@m", table);
            cmd.ExecuteNonQuery();
        }
        catch (MySqlException)
        {
            // ignore
        }
    }
}
