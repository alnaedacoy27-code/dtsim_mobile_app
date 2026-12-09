# Plan 003: Check the user's current role and status on every request, and fail closed

> **Executor instructions**: Follow this plan step by step. Run every
> verification command and confirm the expected result before moving to the
> next step. If anything in the "STOP conditions" section occurs, stop and
> report — do not improvise. When done, update the status row for this plan
> in `plans/README.md`.
>
> **Drift check (run first)**: `git diff --stat c49d3cc..HEAD -- DarwinTradingMobileAPI/DarwinTradingMobileAPI/Program.cs DarwinTradingMobileAPI/DarwinTradingMobileAPI/Services/ DarwinTradingMobileAPI/DarwinTradingMobileAPI/Controllers/`

## Status

- **Priority**: P1
- **Effort**: M
- **Risk**: MED (a database hiccup now signs phones out instead of letting requests through)
- **Depends on**: none (005 adds the test project; do 005 first if you can)
- **Category**: security
- **Planned at**: commit `c49d3cc`, 2026-12-09

## Why this matters

When a phone signs in, the server writes the user's role into the token. That token lasts 8 hours, and every later permission check trusts that role. So if the owner disables, locks or demotes someone on the desktop, that person keeps their phone access, with the *old* role, until the token expires. A demoted Superadmin keeps every permission. Also, when recording the phone session fails, the token is issued without a session id and can never be ended from User Monitoring. And when the session check hits a database error, the request is let through. This plan makes every request look up the user's current state and refuses when it can't.

## Current state

- `Services/AuthController.cs` (it is a controller, despite the folder):
  - Lines 81-93: `var sessionId = _sessions.StartSession(...)`; claims are `NameIdentifier`, `Name` and `Role` (`result.Role`); `if (sessionId != null) claims.Add(new Claim("msid", sessionId));`
  - Line 105: `expires: DateTime.UtcNow.AddHours(8)`.
- `Services/SessionService.cs`:
  - Lines 44-69: `StartSession` returns null on any exception (`catch { return null; // monitoring must never block a login }`).
  - Lines ~96-125: `Touch(sessionId)` returns `Active`, `Ended`, or `Unknown` when the row is missing **or** on an exception (`catch { return SessionState.Unknown; }`).
- `Program.cs:84-106`: middleware that only rejects `SessionState.Ended`:
  ```csharp
  var sid = context.User.FindFirst("msid")?.Value;
  if (context.User.Identity?.IsAuthenticated == true && !string.IsNullOrEmpty(sid))
  {
      var sessions = context.RequestServices.GetRequiredService<SessionService>();
      if (sessions.Touch(sid) == SessionState.Ended) { ... 401 SESSION_ENDED ... return; }
  }
  ```
- The same `HasAccess` is copied into three controllers. Example, `Controllers/ProductsController.cs:211-229`:
  ```csharp
  var role = User.FindFirstValue(ClaimTypes.Role) ?? User.FindFirstValue("role") ?? "";
  var userId = CurrentUserId();
  if (userId <= 0) return false;
  var permissions = _service.GetPermissions(userId, role);
  if (!MobileAccess.CanUseApp(permissions, role)) return false;
  return permissions.TryGetValue(module, out var allowed) && allowed;
  ```
  Copies: `DeliveriesController.cs:184-200`, `SuppliersController.cs:99-107`. Each controller also has its own `NoAccess()` and `CurrentUserId()`.
- `Services/AuthService.cs:202-255`: `GetPermissions(userId, role)` grants every module when `role` is superadmin.
- `users` columns: `id, username, role, is_active, is_locked, locked_until, failed_attempts, ...`.
- Services are registered in `Program.cs:27-33` (`AddScoped<AuthService>()` and so on).

## Commands you will need

| Purpose | Command | Expected |
|---|---|---|
| Build | `dotnet build DarwinTradingMobileAPI/DarwinTradingMobileAPI.slnx` | `Build succeeded` |
| Tests (after plan 005) | `dotnet test DarwinTradingMobileAPI.Tests` | all pass |

## Scope

**In scope**: `Program.cs`; `Services/SessionService.cs` (`Touch`); `Services/AuthController.cs` (`Login`); a new `Services/CurrentUser.cs`; `Controllers/ProductsController.cs`, `DeliveriesController.cs`, `SuppliersController.cs` (only `HasAccess`, `CurrentUserId` and `NoAccess`).
**Out of scope**: the Flutter app (it already handles a 401 by signing out: `SessionExpiredException`), the desktop.

## Git workflow

Branch `advisor/003-recheck-user`. Plain-English commits. No push unless told to.

## Steps

### Step 1: One service that loads the live user

Create `Services/CurrentUser.cs`:

```csharp
public record LiveUser(int Id, string Role, bool Active, bool Locked);

public class CurrentUserService
{
    // reads: SELECT id, role, is_active, is_locked FROM users WHERE id = @id
    public LiveUser? Load(int userId) { ... }   // null when the row is gone; throws on DB error
}
```

Register it with `builder.Services.AddScoped<CurrentUserService>();`. Use the same connection-string lookup as the other services (`configuration.GetConnectionString("Dtsims2")`).

**Verify**: build succeeds.

### Step 2: Refuse a token when the session can't be recorded

In `AuthController.Login`, if `sessionId == null`, return `StatusCode(503, new { code = "TRY_AGAIN", message = "Could not start your session. Try again in a moment." })` instead of issuing a token. Update the comment in `SessionService.StartSession` to match.

**Verify**: build succeeds; `git grep -n 'if (sessionId != null)' -- DarwinTradingMobileAPI` → nothing.

### Step 3: Fail closed in the middleware

- Split `SessionState.Unknown` into `Missing` (no row) and `Error` (exception). Log the exception with an injected `ILogger<SessionService>`.
- In `Program.cs`'s middleware, for an authenticated request:
  - no `msid` claim → 401 `SESSION_ENDED`;
  - `Touch` → `Ended` or `Missing` → 401 `SESSION_ENDED`;
  - `Error` → 503 `{ code = "TRY_AGAIN" }`.
- After the session check, load `CurrentUserService.Load(userId)`. If null, not `Active`, or `Locked` → 401 `SESSION_ENDED`. Store the `LiveUser` in `context.Items["LiveUser"]`.

**Verify**: build succeeds. Manual check with a test database:
1. Sign in on the phone.
2. On the desktop, disable that user.
3. The phone's next action returns to the login screen.
4. Repeat with "lock".
5. Repeat with changing the role from Admin to Cashier: the phone loses Delivery if cashiers don't have it.

### Step 4: Controllers use the live role

Replace the three copies of `HasAccess`. Add a small base class `Controllers/AppControllerBase.cs : ControllerBase` with `protected LiveUser Me => (LiveUser)HttpContext.Items["LiveUser"]!;`, `protected bool HasAccess(string module)` (using `Me.Id` and `Me.Role` with the existing `GetPermissions` + `MobileAccess.CanUseApp` logic) and `protected IActionResult NoAccess(string what)`. Make the three controllers inherit it. Keep each controller's current 403 message text by passing it in.

**Verify**: build succeeds. `git grep -n "FindFirstValue(ClaimTypes.Role)" -- DarwinTradingMobileAPI/DarwinTradingMobileAPI/Controllers` → nothing.

## Test plan

If plan 005 has landed, add `DarwinTradingMobileAPI.Tests/SessionMiddlewareTests.cs`. Extract the middleware's decision into a pure function, `static int? Decide(bool authenticated, string? msid, SessionState state, LiveUser? user)`, that returns a status code or null. Test every row of this table: no msid → 401; Ended → 401; Missing → 401; Error → 503; Active with an inactive user → 401; Active with a locked user → 401; Active with a good user → null.

## Done criteria

- [ ] `dotnet build` succeeds
- [ ] The manual disable/lock/demote checks pass (written in the PR)
- [ ] No controller reads the role from claims
- [ ] `plans/README.md` row updated

## STOP conditions

- The desktop's User Monitoring "end session" stops working after this change. It should still produce `Ended`.
- Phones get signed out during normal use. That would mean `Missing` happens for live sessions: check whether the desktop's `LiveSync.Prune` deletes rows of active phone sessions, and report.

## Maintenance notes

- This adds one small `users` query per request. At shop scale that's fine. If it ever matters, cache it per request id, never across requests.
- Any new controller must inherit `AppControllerBase`.
