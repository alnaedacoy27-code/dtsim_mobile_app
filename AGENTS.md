# AGENTS.md — working on the mobile server and phone app

Rules that are not obvious from the code. Keep this file short; update it when a rule changes.

## Check before every commit

- `.\verify.ps1` (server tests, `flutter analyze`, `flutter test`) must end with `VERIFY OK`.
- Server tests: `DarwinTradingMobileAPI/DarwinTradingMobileAPI.Tests` (xUnit). Phone tests: `darwin_trading_mobile/test`.
- Put new pure logic where it can be tested without a database (see `SessionGate`, `notifiersFor`).

## The database belongs to the desktop app

- The server shares MySQL with the desktop app (repo `DTSIMS2`). The desktop owns the schema:
  `Modules/SchemaUpgrade.vb` and `Db.RequiredSchemaVersion`. Never change tables from here; add a
  schema version on the desktop side first.
- Tables without a database trigger must signal changes by hand, inside the same transaction:
  `INSERT INTO change_log (module) VALUES ('<table>')` inside the same transaction.
  Phones follow that feed through `GET api/Live/changes`. `audit_trail` and `user_sessions` have no trigger:
  after writing them call `ChangeSignal.Send`, or the desktop's User Monitoring waits for its 30-second refresh.

## Logic that must match the desktop (change both together)

| Here | Desktop (`DTSIMS2`) |
|---|---|
| Delivery methods in `Services/AuthService.cs` (incl. deliveries bought by the kilo) | `Modules/DeliveryData.vb` (incl. deliveries bought by the kilo) |
| `Services/PasswordHasher.cs` (hash and verify) | `Modules/PasswordHasher.vb` |
| `Services/Units.cs` and `lib/services/units.dart` | the `Units` module in `Modules/InventoryData.vb` |
| `Services/MobileAccess.cs` | `Modules/Permissions.vb` defaults |
| Wait after wrong passwords (1, 5, 10, 30 min, then 1 h) in `AuthService.Login`, `UnlockRules.WaitSecondsAfter` | `AuthService.RecordWrongPassword`, `UnlockRules.WaitSecondsAfter` |
| `Services/UnlockRules.cs`, `Services/UnlockService.cs` (unlock code by text or email; tables `unlock_codes`, `users.email`, settings `smtp_*`) | `Modules/UnlockRules.vb`, `Modules/UnlockService.vb`, `Modules/EmailService.vb` |
| Supplier price change needs an Admin's approval: `Services/PriceApproval.cs`, `AuthService.VerifySupervisor` | `PriceChangeApproval` in `Forms/Process/PosDialogs.vb`, `SupervisorAuth` in `Modules/PosData.vb` |
| Box and weight rules: `WeightCost`, `PriceLockRules`, `BoxRules` in `Services/BoxAndWeightRules.cs`; `lib/services/box_rules.dart`; weight cost in `lib/services/units.dart` | `WeightCost`, `PriceLockRules`, `BoxRules` in `Modules/BoxAndWeightRules.vb` |
| Box size and box price change: `ProductService.UpdateProduct` / `ChangeBoxPrice`, Admin approval via `AppControllerBase.Approve` | `ProductData.ChangeBoxPrice`, `ProductRepository.UpdateProduct`, `BoxPriceDialog` |

## Server rules

- Every phone controller inherits `Controllers/AppControllerBase`: the user's role and status are read
  from the database on every request (`CurrentUserService`), never from the token.
- When the session or the user cannot be checked, the request is refused (503 "try again"), never let through.
- An endpoint open without signing in must say `[AllowAnonymous]` and why, in a comment.
- Money is `decimal` on the server; the phone only displays it.
- Never commit `appsettings.Local.json`, passwords, the sign-in (JWT) key or database dumps.

## Plans

Improvement plans live in `plans/`; follow `plans/README.md` (order, dependencies, STOP conditions).
