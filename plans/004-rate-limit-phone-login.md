# Plan 004: Rate-limit phone sign-in and slow down Superadmin guessing

> **Executor instructions**: Follow this plan step by step. Run every
> verification command and confirm the expected result before moving to the
> next step. If anything in the "STOP conditions" section occurs, stop and
> report — do not improvise. When done, update the status row for this plan
> in `plans/README.md`.
>
> **Drift check (run first)**: `git diff --stat c49d3cc..HEAD -- DarwinTradingMobileAPI/DarwinTradingMobileAPI/Program.cs DarwinTradingMobileAPI/DarwinTradingMobileAPI/Services/AuthService.cs DarwinTradingMobileAPI/DarwinTradingMobileAPI/Services/AuthController.cs`

## Status

- **Priority**: P1
- **Effort**: S
- **Risk**: LOW
- **Depends on**: none. The desktop gets the same Superadmin rule in plan 004 of the `DTSIMS2` repo; keep the two in step.
- **Category**: security
- **Planned at**: commit `c49d3cc`, 2026-12-09

## Why this matters

`POST /api/Auth/login` accepts unlimited attempts from anyone on the shop Wi-Fi or Tailscale. The Superadmin's wrong passwords are never counted (by design, "the Superadmin is never locked out"), so that password can be guessed without limit. For everyone else, five bad tries lock the account for 15 minutes, so anyone on the network can keep every staff account locked by sending bad passwords. The login also reveals whether a username exists and its state ("This account is locked", "disabled") before the password is checked.

## Current state

- `Services/AuthController.cs:36-38`: `[AllowAnonymous] [HttpPost("login")] public IActionResult Login([FromBody] LoginRequest request)`.
- `Services/AuthService.cs` `Login` (lines 46-200):
  - Lines 107-126: before checking the password, it returns "Too many failed attempts. Try again in about N minute(s).", "This account is locked. Ask an administrator to unlock it." or "This account is disabled." The first two are skipped for the Superadmin.
  - Lines 128-163: on a wrong password, non-Superadmins get the counter UPDATE (5 tries → `locked_until = NOW() + 15 min`). The Superadmin gets no update.
  - Lines 192-198: a bare `catch` returns "Unable to connect to the database." and logs nothing.
- `Program.cs`: no rate limiter is registered.
- The desktop (repo `DTSIMS2`, plan 004) adds a Superadmin backoff using the same `users.failed_attempts` / `locked_until` columns: after the 3rd wrong password the wait is `LEAST(900, 30 * 2^(n-3))` seconds. Use exactly the same formula here.

## Commands you will need

| Purpose | Command | Expected |
|---|---|---|
| Build | `dotnet build DarwinTradingMobileAPI/DarwinTradingMobileAPI.slnx` | `Build succeeded` |

## Scope

**In scope**: `Program.cs`, `Services/AuthController.cs`, `Services/AuthService.cs` (`Login` only).
**Out of scope**: the Flutter login screen (it already shows the server's `message`), the desktop.

## Git workflow

Branch `advisor/004-login-rate-limit`. Plain-English commits. No push unless told to.

## Steps

### Step 1: ASP.NET Core rate limiter on login

In `Program.cs`, add `using System.Threading.RateLimiting;` and:

```csharp
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});
```

Add `app.UseRateLimiter();` after `app.UseAuthentication();`. Put `[EnableRateLimiting("login")]` on `AuthController.Login`. Set an `OnRejected` handler that writes `{ "message": "Too many sign-in attempts. Wait a minute and try again." }`.

**Verify**: build succeeds. `for ($i=0; $i -lt 12; $i++) { curl.exe -s -o NUL -w "%{http_code}\n" -X POST http://127.0.0.1:5159/api/Auth/login -H "Content-Type: application/json" -d '{\"username\":\"x\",\"password\":\"y\"}' }` → ten `401`s, then `429`. Use https and `-k` if plan 002 has landed.

### Step 2: Superadmin backoff (same rule as the desktop)

In `Login`:
- For the Superadmin, if `temp_locked` is true, return "Invalid username or password." without checking the password.
- On a wrong Superadmin password, run:
  ```sql
  UPDATE users SET failed_attempts = failed_attempts + 1,
    locked_until = IF(failed_attempts >= 3, DATE_ADD(NOW(), INTERVAL LEAST(900, 30 * POW(2, failed_attempts - 3)) SECOND), locked_until)
  WHERE id = @id
  ```
  MySQL applies SET in order, so `failed_attempts` in the second expression is already the new value. Confirm on a test database that 3 wrong passwords give a wait of about 30 s.
- A successful login already resets both columns.

**Verify**: build succeeds. Manual check: 3 wrong Superadmin passwords from the phone → `SELECT failed_attempts, locked_until FROM users WHERE role='superadmin';` shows 3 and about 30 s ahead.

### Step 3: Check the password before revealing the account state

Reorder `Login`:
1. Look up the user. If not found → the generic message.
2. If temporarily locked, return the generic "Invalid username or password." (non-Superadmin: keep the counter as is).
3. Verify the password. If wrong → update the counters and return the generic message. For the 5th wrong try of a normal user, keep the "locked for 15 minutes" message: they own the account, and the attempt count isn't leaked to others.
4. Only after a **correct** password: if `!isActive` → "This account is disabled."; if `isLocked` and not Superadmin → "This account is locked. Ask an administrator to unlock it."

**Verify**: build succeeds. Unknown user, a disabled user with a wrong password, and a locked user with a wrong password → all return exactly "Invalid username or password.".

### Step 4: Log instead of hiding errors

Inject `ILogger<AuthService>` into `AuthService` (constructor). In the final `catch (Exception ex)`, call `_logger.LogError(ex, "Login failed")` and keep the user-facing message.

**Verify**: build succeeds.

## Done criteria

- [ ] Build succeeds; the 12-request curl loop shows `429` at the end
- [ ] Superadmin backoff columns behave as in Step 2
- [ ] The messages in Step 3 are identical for unknown, disabled and locked users with a wrong password
- [ ] `plans/README.md` row updated

## STOP conditions

- The phones of a whole shop share one public IP (for example, all through one Tailscale exit node) and 10 per minute would block normal use. Report it; consider raising the limit.
- The desktop's plan 004 uses a different backoff formula. Match it, and report the difference.

## Maintenance notes

- Keep the backoff formula identical in `DTSIMS2/Modules/AuthService.vb` and here.
