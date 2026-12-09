using DarwinTradingMobileAPI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

namespace DarwinTradingMobileAPI.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AuthController : ControllerBase
{
    private readonly AuthService _authService;
    private readonly SessionService _sessions;
    private readonly IConfiguration _configuration;

    public AuthController(
        AuthService authService,
        SessionService sessions,
        IConfiguration configuration)
    {
        _authService = authService;
        _sessions = sessions;
        _configuration = configuration;
    }

    public class UnlockRequest
    {
        public string Username { get; set; } = "";
        /// <summary>"sms" or "email".</summary>
        public string Channel { get; set; } = "";
    }

    public class UnlockConfirm
    {
        public string Username { get; set; } = "";
        public string Code { get; set; } = "";
    }

    /// <summary>After too many wrong passwords: send a 6-digit unlock code by text or email.</summary>
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [HttpPost("unlock/request")]
    public IActionResult RequestUnlock([FromBody] UnlockRequest request, [FromServices] UnlockService unlock)
    {
        var r = unlock.RequestCode(request.Username, request.Channel);
        return r.Ok ? Ok(new { message = r.Message }) : BadRequest(new { message = r.Message });
    }

    /// <summary>Checks the typed code; when it is right the wait ends and the person can sign in again.</summary>
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [HttpPost("unlock/confirm")]
    public IActionResult ConfirmUnlock([FromBody] UnlockConfirm request, [FromServices] UnlockService unlock)
    {
        var r = unlock.ConfirmCode(request.Username, request.Code);
        return r.Ok ? Ok(new { message = r.Message }) : BadRequest(new { message = r.Message });
    }

    public class LoginRequest
    {
        public string Username { get; set; } = "";
        public string Password { get; set; } = "";
        public string? DeviceName { get; set; }
    }

    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [HttpPost("login")]
    public IActionResult Login([FromBody] LoginRequest request)
    {
        var result = _authService.Login(
            request.Username,
            request.Password);

        if (!result.Success)
        {
            return Unauthorized(new { message = result.Message });
        }
        var permissions = _authService.GetPermissions(
            result.UserId,
            result.Role);

        // The user logged in correctly, but must be allowed to use the phone app:
        // the "Mobile App" permission from Permission Maintenance, and at least one of
        // the modules the app is built on (Products, Delivery Management).
        bool hasMobileAccess = MobileAccess.CanUseApp(permissions, result.Role);

        if (!hasMobileAccess)
        {
            _authService.LogAccessDenied(result.UserId, result.Username);

            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                code = "NO_ACCESS",
                message = "You don't have access to this application."
            });
        }

        var jwtKey = _configuration["Jwt:Key"]!;
        var issuer = _configuration["Jwt:Issuer"]!;
        var audience = _configuration["Jwt:Audience"]!;

        // Record this login in user_sessions so the desktop's User Monitoring
        // can see who is using the mobile app.
        var device = "Mobile App" +
            (string.IsNullOrWhiteSpace(request.DeviceName) ? "" : " (" + request.DeviceName.Trim() + ")");

        var sessionId = _sessions.StartSession(
            result.UserId,
            result.Username,
            device,
            HttpContext.Connection.RemoteIpAddress?.MapToIPv4().ToString());

        // A token without a recorded session could never be ended from User Monitoring: refuse instead.
        if (sessionId == null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                code = "TRY_AGAIN",
                message = "Could not start your session. Try again in a moment."
            });
        }

        // The role here is only for the app's display: every request reads the live role from the database.
        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, result.UserId.ToString()),
            new Claim(ClaimTypes.Name, result.Username),
            new Claim(ClaimTypes.Role, result.Role),
            new Claim("msid", sessionId)
        };

        var key = new SymmetricSecurityKey(
            Encoding.UTF8.GetBytes(jwtKey));

        var credentials = new SigningCredentials(
            key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            expires: DateTime.UtcNow.AddHours(8),
            signingCredentials: credentials);

        return Ok(new
        {
            message = result.Message,
            token = new JwtSecurityTokenHandler().WriteToken(token),
            user = new
            {
                id = result.UserId,
                username = result.Username,
                fullName = result.FullName,
                role = result.Role
            },
            permissions = permissions
        });
    }
}