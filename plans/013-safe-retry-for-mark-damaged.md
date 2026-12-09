# Plan 013: Make "Mark damaged" safe to retry after a timeout

> **Executor instructions**: Follow this plan step by step. Run every
> verification command and confirm the expected result before moving to the
> next step. If anything in the "STOP conditions" section occurs, stop and
> report — do not improvise. When done, update the status row for this plan
> in `plans/README.md`.
>
> **Drift check (run first)**: `git diff --stat c49d3cc..HEAD -- DarwinTradingMobileAPI/DarwinTradingMobileAPI/Services/SupplierReturnService.cs DarwinTradingMobileAPI/DarwinTradingMobileAPI/Controllers/ProductsController.cs darwin_trading_mobile/lib/screens/mark_damaged_sheet.dart`

## Status

- **Priority**: P3
- **Effort**: S
- **Risk**: LOW
- **Depends on**: **DTSIMS2 plan 008** (database version 12 adds `supplier_returns.client_request_id` with a unique key). Do not start until the database is at version 12: `SELECT MAX(version) FROM schema_version;` → 12.
- **Category**: bug
- **Planned at**: commit `c49d3cc`, 2026-12-09

## Why this matters

On slow Wi-Fi, the phone gives up after 20 seconds and says "Connection timed out... try again", even though the server may already have saved the change. If the user marks the same items damaged again, the stock is reduced twice and two supplier-return rows are created. Sending a delivery batch is already protected (it moves from draft to sent only once); marking damaged is not. A request id that the phone keeps for the whole attempt lets the server recognise a retry.

## Current state

- `darwin_trading_mobile/lib/screens/mark_damaged_sheet.dart:132-141`:
  ```dart
  setState(() { _saving = true; _error = null; });
  try {
    await ApiService.postJson('/api/Products/${widget.product.id}/damaged', {
      'deliveryItemId': _from >= 0 ? _batches[_from].itemId : 0,
      'supplierId': _from >= 0 ? 0 : _supplierId,
      'qty': parseQty(_qty.text),
      'reason': _reason,
      'note': _note.text.trim(),
    });
    if (mounted) Navigator.pop(context, true);
  ```
- `lib/services/api_service.dart:283-306`: a POST times out after 20 s and throws `ApiException('Connection timed out...')`.
- `DarwinTradingMobileAPI/DarwinTradingMobileAPI/Controllers/ProductsController.cs`:
  - Lines ~38-47: the `DamagedRequest` class (DeliveryItemId, SupplierId, Qty, Reason, Note).
  - Lines 132-137: `[HttpPost("{id:int}/damaged")] MarkDamaged(int id, [FromBody] DamagedRequest r)` → `_returns.MarkDamaged(id, r.DeliveryItemId, r.SupplierId, r.Qty, r.Reason, r.Note, CurrentUserId())`.
- `Services/SupplierReturnService.cs:100-240`: `MarkDamaged(...)` locks the product `FOR UPDATE`, checks stock, reduces it, and inserts into `supplier_returns` (lines 205-211):
  ```csharp
  INSERT INTO supplier_returns (product_id, supplier_id, delivery_id, delivery_item_id, qty, unit_cost, reason, note, status, created_by)
  VALUES (@p, @s, @d, @i, @q, @c, @r, @n, 'pending', @u)
  ```
  It returns `ReturnOutcome(ReturnResult, int id, string message)`.

## Commands you will need

| Purpose | Command | Expected |
|---|---|---|
| Build | `dotnet build DarwinTradingMobileAPI/DarwinTradingMobileAPI.slnx` | `Build succeeded` |
| Flutter | `cd darwin_trading_mobile; flutter analyze` | `No issues found!` |

## Scope

**In scope**: `SupplierReturnService.cs` (`MarkDamaged`), `ProductsController.cs` (`DamagedRequest`, `MarkDamaged`), `mark_damaged_sheet.dart`.
**Out of scope**: the schema (it comes from DTSIMS2 plan 008), other POST endpoints.

## Git workflow

Branch `advisor/013-damaged-retry`. Plain-English commits. No push unless told to.

## Steps

### Step 1: Accept a request id

Add `public string? RequestId { get; set; }` to `DamagedRequest` and pass it to `MarkDamaged` as a new last parameter, `string? requestId`. Accept only 32 hex characters. Treat anything else as null, so older apps keep working.

**Verify**: build succeeds.

### Step 2: Recognise a retry in MarkDamaged

Inside the transaction, before locking the product: if `requestId != null`, run `SELECT id FROM supplier_returns WHERE client_request_id = @rq`. If a row is found, roll back and return `new ReturnOutcome(ReturnResult.Ok, existingId, "Already saved.")`. Add `client_request_id` (`@rq`) to the INSERT. Also catch `MySqlException` with `Number == 1062` around the INSERT: another request with the same id won the race, so roll back and return Ok with that row's id.

**Verify**: build succeeds. Call the endpoint twice with the same body and the same `requestId` (curl, with a token) → both return 200; `SELECT COUNT(*) FROM supplier_returns WHERE client_request_id = '<id>'` = 1; stock is reduced once.

### Step 3: The phone keeps one id per attempt

In `_MarkDamagedSheetState`, add `final String _requestId = _newId();`, created once when the sheet opens. A retry from the same sheet reuses it; opening the sheet again creates a new one. `_newId()` can be 16 bytes from `Random.secure()` written as hex. Send `'requestId': _requestId` in the body.

**Verify**: `flutter analyze` → no issues.

## Done criteria

- [ ] The Step 2 double-call check shows one row and one stock change
- [ ] Build and analyze are clean
- [ ] `plans/README.md` row updated

## STOP conditions

- The database is not at version 12, or `supplier_returns` has no `client_request_id` column.
- `ReturnResult` has no `Ok` member, or the controller maps results differently than assumed. Read `ProductsController.Fail` (around line 180) first.

## Maintenance notes

- Use the same pattern (an id per user attempt plus a unique column) for any other phone POST that changes stock.
