using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using System.Threading.RateLimiting;
using DarwinTradingMobileAPI.Services;
using Microsoft.Extensions.Hosting.WindowsServices;

// Windows starts a service in System32, so a service must be told where its files are.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = WindowsServiceHelpers.IsWindowsService() ? AppContext.BaseDirectory : null
});

// Lets the server start by itself with Windows (see MobileServerSetup).
builder.Services.AddWindowsService(options => options.ServiceName = "DarwinMobileServer");

// The installed server keeps its database login, sign-in key and port here.
// Visual Studio and "dotnet run" keep using the user secrets.
if (!builder.Environment.IsDevelopment())
{
    builder.Configuration.AddJsonFile(
        Path.Combine(AppContext.BaseDirectory, "appsettings.Local.json"),
        optional: true);
}

builder.Services.AddControllers();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<UnlockService>();
builder.Services.AddScoped<ProductService>();
builder.Services.AddScoped<SupplierReturnService>();
builder.Services.AddScoped<SupplierService>();
builder.Services.AddSingleton<SessionService>();
builder.Services.AddScoped<CurrentUserService>();

// Sign-in: at most 10 tries a minute from one address, so nobody on the network can guess passwords
// quickly or keep staff accounts locked by sending wrong ones.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));
    o.OnRejected = async (context, token) =>
    {
        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            message = "Too many sign-in attempts. Wait a minute and try again."
        }, token);
    };
});
builder.Services.AddHostedService<DarwinTradingMobileAPI.MobileSessionCleaner>();
builder.Services.AddOpenApi();
builder.Services.AddSwaggerGen();

var jwtKey = builder.Configuration["Jwt:Key"];

if (string.IsNullOrWhiteSpace(jwtKey) ||
    Encoding.UTF8.GetByteCount(jwtKey) < 32)
{
    throw new InvalidOperationException(
        "JWT signing key must be configured and at least 32 bytes long.");
}

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],

            ValidateAudience = true,
            ValidAudience = builder.Configuration["Jwt:Audience"],

            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,

            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(jwtKey)),

            ClockSkew = TimeSpan.FromSeconds(30)
        };
    });

builder.Services.AddAuthorization();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwagger();
    app.UseSwaggerUI();
}

// The installed server listens on HTTPS only (MobileServerSetup gives it its own certificate),
// so there is nothing to redirect.

app.UseAuthentication();
app.UseRateLimiter();

// Every signed-in request: refresh "last seen", reject a session an administrator ended in the
// desktop's User Monitoring, and load the user as they are NOW (a disabled, locked or removed user
// is signed out; the controllers use the live role, not the one in the token).
// When the database cannot be read the request is refused ("try again"), never let through.
app.Use(async (context, next) =>
{
    bool authenticated = context.User.Identity?.IsAuthenticated == true;
    bool anonymousEndpoint = context.GetEndpoint()?.Metadata
        .GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() != null;

    if (!authenticated || anonymousEndpoint)
    {
        await next();
        return;
    }

    var sid = context.User.FindFirst("msid")?.Value;
    var state = SessionState.Missing;
    LiveUser? user = null;

    if (!string.IsNullOrEmpty(sid))
    {
        state = context.RequestServices.GetRequiredService<SessionService>().Touch(sid);
        if (state == SessionState.Active)
        {
            var idText = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                         ?? context.User.FindFirst("nameid")?.Value
                         ?? context.User.FindFirst("sub")?.Value;
            if (int.TryParse(idText, out var userId))
            {
                try
                {
                    user = context.RequestServices.GetRequiredService<CurrentUserService>().Load(userId);
                }
                catch (Exception ex)
                {
                    context.RequestServices.GetRequiredService<ILogger<CurrentUserService>>()
                        .LogError(ex, "Could not load the signed-in user");
                    state = SessionState.Error;
                }
            }
        }
    }

    var refuse = SessionGate.Decide(authenticated, sid, state, user);
    if (refuse == StatusCodes.Status503ServiceUnavailable)
    {
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await context.Response.WriteAsJsonAsync(new
        {
            code = "TRY_AGAIN",
            message = "The server cannot reach the database right now. Try again in a moment."
        });
        return;
    }
    if (refuse != null)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new
        {
            code = "SESSION_ENDED",
            message = "Your session was ended. Please sign in again."
        });
        return;
    }

    context.Items["LiveUser"] = user;
    await next();
});

app.UseAuthorization();

app.MapControllers();

app.Run();