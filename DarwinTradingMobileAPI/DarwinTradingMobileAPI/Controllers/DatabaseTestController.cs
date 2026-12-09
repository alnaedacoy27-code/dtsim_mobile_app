using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace DarwinTradingMobileAPI.Controllers;

/// <summary>
/// "Can the server reach its database?" Open without signing in on purpose: the phone's
/// "Test connection" button and MobileServerSetup's Setup.ps1 use it before anyone is signed in.
/// So it says only Connected / Error (no database name or details), and it answers from a
/// 5-second memory, so repeated calls do not each open a database connection.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/diagnostics/database")]
public class DatabaseTestController : ControllerBase
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(5);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTime _checkedAt = DateTime.MinValue;
    private static bool _lastOk;

    private readonly IConfiguration _configuration;
    private readonly ILogger<DatabaseTestController> _logger;

    public DatabaseTestController(
        IConfiguration configuration,
        ILogger<DatabaseTestController> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    [HttpGet]
    public async Task<IActionResult> TestConnection()
    {
        await Gate.WaitAsync();
        try
        {
            if (DateTime.UtcNow - _checkedAt > CacheFor)
            {
                _lastOk = await CanConnect();
                _checkedAt = DateTime.UtcNow;
            }
        }
        finally
        {
            Gate.Release();
        }

        return _lastOk
            ? Ok(new { status = "Connected" })
            : StatusCode(503, new { status = "Error" });
    }

    private async Task<bool> CanConnect()
    {
        var connectionString = _configuration.GetConnectionString("Dtsims2");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            _logger.LogError("Database connection settings are missing.");
            return false;
        }

        try
        {
            await using var connection = new MySqlConnection(connectionString);
            await connection.OpenAsync();
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Database connection test failed.");
            return false;
        }
    }
}
