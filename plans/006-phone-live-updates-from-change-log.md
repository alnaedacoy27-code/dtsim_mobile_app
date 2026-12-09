# Plan 006: Drive the phone's live updates from the `change_log` feed (and fix supplier updates)

> **Executor instructions**: Follow this plan step by step. Run every
> verification command and confirm the expected result before moving to the
> next step. If anything in the "STOP conditions" section occurs, stop and
> report — do not improvise. When done, update the status row for this plan
> in `plans/README.md`.
>
> **Drift check (run first)**: `git diff --stat c49d3cc..HEAD -- DarwinTradingMobileAPI/DarwinTradingMobileAPI/Controllers/LiveController.cs darwin_trading_mobile/lib/services/live_sync.dart`

## Status

- **Priority**: P2
- **Effort**: S
- **Risk**: LOW
- **Depends on**: none (005 recommended for the test)
- **Category**: bug / perf
- **Planned at**: commit `c49d3cc`, 2026-12-09

## Why this matters

1. **Suppliers never refresh.** The phone waits for a `suppliers` value from `GET /api/Live/stamp`, but the server never sends one. A supplier added or edited on the desktop never appears on an open phone screen.
2. **It gets more expensive as data grows.** Every 5 seconds, every phone makes the server run `COUNT`/`SUM`/`MAX` over the whole `products`, `categories`, `deliveries` and `delivery_items` tables.

The desktop already has a cheap change feed: database triggers write the changed table's name into `change_log`, and each laptop asks "what changed after id N?". The phone should ask the same question.

## Current state

- `DarwinTradingMobileAPI/DarwinTradingMobileAPI/Controllers/LiveController.cs` (55 lines): `[Authorize]`, `GET api/Live/stamp` runs one big SELECT of aggregates (lines 33-45) and returns:
  ```csharp
  return Ok(new
  {
      products = Convert.ToString(r[0]) + "#" + Convert.ToString(r[1]),
      deliveries = Convert.ToString(r[2]) + "#" + Convert.ToString(r[3])
  });
  ```
- `darwin_trading_mobile/lib/services/live_sync.dart` (72 lines): three `ValueNotifier<int>`s (`productsChanged`, `deliveriesChanged`, `suppliersChanged`). `_poll()` every 5 s reads `data['products']`, `data['deliveries']` and `data['suppliers']` (the last is always null), and bumps a notifier when its value changes. `reset()` clears the stamps on sign-out; `stop()` keeps them.
- The desktop's feed (`DTSIMS2/Modules/LiveSync.vb:103-127`):
  ```vb
  Dim maxId As Long = Convert.ToInt64(Db.Scalar("SELECT COALESCE(MAX(id), 0) FROM change_log"))
  ...
  ElseIf maxId < _lastId Then  ' log was reset / database restored
      changed.Add("*")
  ElseIf maxId > _lastId Then
      "SELECT DISTINCT module FROM change_log WHERE id > @last AND id <= @max"
  ```
  The module names equal the table names. The desktop screens watch `products`, `categories`, `suppliers`, `deliveries`, `delivery_items` and `supplier_returns`, which shows the triggers or manual inserts exist for these. `'*'` means "everything" (written after a restore).
- `change_log` rows older than 1 day are deleted by the desktop (`LiveSync.vb:203`).

## Commands you will need

| Purpose | Command | Expected |
|---|---|---|
| Build | `dotnet build DarwinTradingMobileAPI/DarwinTradingMobileAPI.slnx` | `Build succeeded` |
| Flutter | `cd darwin_trading_mobile; flutter analyze; flutter test` | clean; tests pass |

## Scope

**In scope**: `Controllers/LiveController.cs`, `lib/services/live_sync.dart`, a new `test/live_sync_test.dart`.
**Out of scope**: the screens that listen to the notifiers (they don't change), the desktop.

## Git workflow

Branch `advisor/006-live-change-log`. Plain-English commits. No push unless told to.

## Steps

### Step 1: New endpoint `GET api/Live/changes?since=N`

In `LiveController`, add the following (keep `stamp` for phones still running the old app; mark it obsolete in a comment):

```csharp
// GET api/Live/changes?since=123  ->  { top: 130, modules: ["products","suppliers"] }
// since < 0 (first call): just returns top. top < since (log reset / restore): modules = ["*"].
[HttpGet("changes")]
public IActionResult Changes([FromQuery] long since = -1)
```

Logic: `top = SELECT COALESCE(MAX(id),0) FROM change_log`. If `since < 0` → modules = []. If `top < since` → `["*"]`. If `top > since` → `SELECT DISTINCT module FROM change_log WHERE id > @since AND id <= @top`. Otherwise → []. Use parameters for both values.

**Verify**: build succeeds. `curl` the endpoint with a valid token: `?since=-1` returns `top`. Edit a supplier on the desktop, then call it with `?since=<that top>` → `modules` contains `"suppliers"`.

### Step 2: The phone uses it

In `live_sync.dart`, replace the three stamp strings with `static int? _since;`. In `_poll()`:
- Call `/api/Live/changes?since=${_since ?? -1}`.
- If `_since != null`, map the modules:
  - `products`, `categories` or `supplier_returns` → `productsChanged.value++`
  - `deliveries` or `delivery_items` → `deliveriesChanged.value++`
  - `suppliers` → `suppliersChanged.value++`
  - `*` → bump all three

  Bump each notifier at most once per poll.
- Set `_since = data['top']`.
- `reset()` sets `_since = null`.

Put the mapping in a pure top-level function, `Set<String> notifiersFor(List<String> modules)`, returning a subset of `{'products','deliveries','suppliers'}`, so it can be tested.

**Verify**: `flutter analyze` → no issues.

### Step 3: Test the mapping

`test/live_sync_test.dart`: `["suppliers"]` → {suppliers}; `["delivery_items","categories"]` → {deliveries, products}; `["*"]` → all three; `["sales"]` → {}; `[]` → {}.

**Verify**: `flutter test` → passes.

### Step 4: End-to-end check

Run the server and the app. On the desktop, add a supplier; within about 5 s, an open Suppliers screen on the phone shows it. Edit a product price → the product screens refresh. Send a delivery → the delivery list refreshes.

## Done criteria

- [ ] Build and `flutter analyze`/`flutter test` pass, with the 5 new mapping tests
- [ ] `git grep -n "data\['suppliers'\]" -- darwin_trading_mobile/lib` → nothing
- [ ] The Step 4 manual checks pass (in the PR)
- [ ] `plans/README.md` row updated

## STOP conditions

- Editing a supplier on the desktop writes no `change_log` row (`SELECT * FROM change_log ORDER BY id DESC LIMIT 5;`). Then the trigger is missing; report it. Don't add triggers in this plan.
- The database user of the mobile server can't read `change_log`.

## Maintenance notes

- After all phones run the new app, delete the old `stamp` endpoint.
- Any new phone screen should listen to one of the three notifiers; add its table to `notifiersFor`.
