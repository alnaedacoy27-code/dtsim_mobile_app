# Plan 014: Trim the anonymous diagnostics endpoint and delete the template controller

> **Executor instructions**: Follow this plan step by step. Run every
> verification command and confirm the expected result before moving to the
> next step. If anything in the "STOP conditions" section occurs, stop and
> report — do not improvise. When done, update the status row for this plan
> in `plans/README.md`.
>
> **Drift check (run first)**: `git diff --stat c49d3cc..HEAD -- DarwinTradingMobileAPI/DarwinTradingMobileAPI/Controllers/ DarwinTradingMobileAPI/DarwinTradingMobileAPI/WeatherForecast.cs darwin_trading_mobile/lib/services/api_service.dart MobileServerSetup/Setup.ps1`

## Status

- **Priority**: P3
- **Effort**: S
- **Risk**: LOW
- **Depends on**: none
- **Category**: security
- **Planned at**: commit `c49d3cc`, 2026-12-09

## Why this matters

Two endpoints answer anyone on the network without signing in. `GET api/diagnostics/database` reports whether the database is reachable and its name (`dtsims2_db`), and opens a database connection on every call. `GET /WeatherForecast` is a leftover from the project template. Neither is needed by strangers. The diagnostics check must stay reachable without a token, because the phone's "Test connection" button and `Setup.ps1` use it before anyone is signed in. But it can answer with less detail.

## Current state

- `Controllers/DatabaseTestController.cs`: `[ApiController] [Route("api/diagnostics/database")]`, no `[Authorize]`. On success it returns `Ok(new { status = "Connected", database = "dtsims2_db" })` (around line 45-48); on failure it returns 503 `{ status = "Error", message = ... }`.
- `Controllers/WeatherForecastController.cs` and `WeatherForecast.cs`: template code with no `[Authorize]`.
- Callers of diagnostics:
  - `darwin_trading_mobile/lib/services/api_service.dart:64-105` `testConnection(url)` (GET at line ~72). Read it to see which fields it checks (likely `status`).
  - `MobileServerSetup/Setup.ps1:141`: `if ($r.status -eq 'Connected')`.

## Commands you will need

| Purpose | Command | Expected |
|---|---|---|
| Build | `dotnet build DarwinTradingMobileAPI/DarwinTradingMobileAPI.slnx` | `Build succeeded` |
| Flutter | `cd darwin_trading_mobile; flutter analyze` | clean |

## Scope

**In scope**: `Controllers/DatabaseTestController.cs`; delete `Controllers/WeatherForecastController.cs` and `WeatherForecast.cs`.
**Out of scope**: the callers. Keep the `status` field and its values, so neither the app nor Setup needs to change.

## Git workflow

Branch `advisor/014-diagnostics`. Plain-English commits. No push unless told to.

## Steps

### Step 1: Delete the template controller

Delete both files.

**Verify**: build succeeds; `git grep -n WeatherForecast` → nothing.

### Step 2: Answer with the status only

In `DatabaseTestController`, return `Ok(new { status = "Connected" })` on success and `StatusCode(503, new { status = "Error" })` on failure (keep the `_logger.LogError`). Mark the class `[AllowAnonymous]` explicitly, so it's clear this is intentional. Add `[ResponseCache(Duration = 5)]`, or a 5-second in-memory cache of the last result, so repeated calls don't each open a database connection.

**Verify**: build succeeds. `curl.exe http://127.0.0.1:5159/api/diagnostics/database` → `{"status":"Connected"}` (use https and `-k` if plan 002 has landed). The app's server settings "Test" button still reports success.

## Done criteria

- [ ] No `WeatherForecast` anywhere
- [ ] The diagnostics response has no `database` field
- [ ] The app test button and `Setup.cmd` still succeed
- [ ] `plans/README.md` row updated

## STOP conditions

- `testConnection` in the app reads the `database` field (check before Step 2). If it does, update the plan's scope to include it and report back.

## Maintenance notes

- Any future endpoint without `[Authorize]` should carry `[AllowAnonymous]` explicitly and a comment explaining why.
