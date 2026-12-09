using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace DarwinTradingMobileAPI.Controllers;

/// <summary>
/// A tiny "has anything changed?" check. The desktop system writes straight to
/// the database, so the phone asks every few seconds and reloads a screen only
/// when its stamp changes.
/// </summary>
[ApiController]
[Authorize]
[Route("api/[controller]")]
public class LiveController : ControllerBase
{
    private readonly string _connectionString;

    public LiveController(IConfiguration configuration)
    {
        _connectionString =
            configuration.GetConnectionString("Dtsims2")
            ?? throw new InvalidOperationException("Database connection string is missing.");
    }

    // GET api/Live/changes?since=123  ->  { top: 130, modules: ["products","suppliers"] }
    // The same feed the desktop uses: database triggers write the changed table's name into change_log.
    // since < 0 (first call): only returns top. top < since (log reset / database restored): modules = ["*"].
    [HttpGet("changes")]
    public IActionResult Changes([FromQuery] long since = -1)
    {
        using var c = new MySqlConnection(_connectionString);
        c.Open();

        long top;
        using (var cmd = new MySqlCommand("SELECT COALESCE(MAX(id), 0) FROM change_log", c))
        {
            top = Convert.ToInt64(cmd.ExecuteScalar());
        }

        var modules = new List<string>();
        if (since >= 0 && top < since)
        {
            modules.Add("*");
        }
        else if (since >= 0 && top > since)
        {
            using var cmd = new MySqlCommand(
                "SELECT DISTINCT module FROM change_log WHERE id > @since AND id <= @top", c);
            cmd.Parameters.AddWithValue("@since", since);
            cmd.Parameters.AddWithValue("@top", top);
            using var r = cmd.ExecuteReader();
            while (r.Read()) modules.Add(Convert.ToString(r[0]) ?? "");
        }

        return Ok(new { top, modules });
    }

    // GET api/Live/stamp
    // Obsolete: kept only for phones still running an older app (they use it every 5 seconds).
    // Delete it once every phone uses "changes".
    [HttpGet("stamp")]
    public IActionResult Stamp()
    {
        using var c = new MySqlConnection(_connectionString);
        c.Open();

        using var cmd = new MySqlCommand("""
            SELECT
                (SELECT CONCAT_WS('|', COUNT(*), COALESCE(MAX(updated_at), 0),
                                  COALESCE(SUM(qty_on_hand), 0), COALESCE(SUM(selling_price), 0))
                 FROM products),
                (SELECT CONCAT_WS('|', COUNT(*), COALESCE(MAX(id), 0)) FROM categories),
                (SELECT CONCAT_WS('|', COUNT(*), COALESCE(MAX(id), 0), COALESCE(SUM(status = 'sent'), 0),
                                  COALESCE(SUM(total_cost), 0), COALESCE(SUM(supplier_id), 0),
                                  COALESCE(SUM(TO_DAYS(delivery_date)), 0))
                 FROM deliveries),
                (SELECT CONCAT_WS('|', COUNT(*), COALESCE(SUM(qty), 0), COALESCE(SUM(cost_price), 0))
                 FROM delivery_items)
            """, c);

        using var r = cmd.ExecuteReader();
        r.Read();

        return Ok(new
        {
            products = Convert.ToString(r[0]) + "#" + Convert.ToString(r[1]),
            deliveries = Convert.ToString(r[2]) + "#" + Convert.ToString(r[3])
        });
    }
}