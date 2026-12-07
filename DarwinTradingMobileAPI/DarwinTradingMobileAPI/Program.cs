using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;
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
builder.Services.AddScoped<ProductService>();
builder.Services.AddScoped<SupplierReturnService>();
builder.Services.AddScoped<SupplierService>();
builder.Services.AddSingleton<SessionService>();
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

if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseAuthentication();

// Mobile session tracking: refresh "last seen" on every request and reject a
// session an administrator ended in the desktop's User Monitoring.
app.Use(async (context, next) =>
{
    var sid = context.User.FindFirst("msid")?.Value;

    if (context.User.Identity?.IsAuthenticated == true && !string.IsNullOrEmpty(sid))
    {
        var sessions = context.RequestServices.GetRequiredService<SessionService>();

        if (sessions.Touch(sid) == SessionState.Ended)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new
            {
                code = "SESSION_ENDED",
                message = "Your session was ended. Please sign in again."
            });
            return;
        }
    }

    await next();
});

app.UseAuthorization();

app.MapControllers();

app.Run();