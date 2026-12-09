# Plan 005: Add tests for the mobile server and the phone app, and a CI check

> **Executor instructions**: Follow this plan step by step. Run every
> verification command and confirm the expected result before moving to the
> next step. If anything in the "STOP conditions" section occurs, stop and
> report — do not improvise. When done, update the status row for this plan
> in `plans/README.md`.
>
> **Drift check (run first)**: `git diff --stat c49d3cc..HEAD -- DarwinTradingMobileAPI/ darwin_trading_mobile/test darwin_trading_mobile/lib/services/units.dart darwin_trading_mobile/pubspec.yaml .github/`

## Status

- **Priority**: P1 (it unblocks safe changes in 003, 006 and 013)
- **Effort**: M
- **Risk**: LOW
- **Depends on**: none
- **Category**: tests / dx
- **Planned at**: commit `c49d3cc`, 2026-12-09

## Why this matters

Neither the mobile server nor the phone app has a single real test: `darwin_trading_mobile/test/widget_test.dart` is an empty file, and there's no test project or CI. The unit rules (pieces vs kilos, rounding) are written three times, in VB on the desktop, `Services/Units.cs` and `lib/services/units.dart`, and must agree, but nothing checks that. Tests for these pure rules, plus a CI run on every push, are the cheapest way to catch the three copies drifting apart.

## Current state

- `DarwinTradingMobileAPI/DarwinTradingMobileAPI.slnx` lists only `DarwinTradingMobileAPI/DarwinTradingMobileAPI.csproj` (net10.0).
- `DarwinTradingMobileAPI/DarwinTradingMobileAPI/Services/Units.cs` (71 lines): static helpers `Normalize`, `IsKilo`, `Number`, `Format`, `Round`, `LineTotal`, `Problem` and `ThresholdProblem`, plus constants `Piece` and `Kilo`.
- `DarwinTradingMobileAPI/DarwinTradingMobileAPI/Services/PasswordHasher.cs`: PBKDF2-SHA256; must stay compatible with the desktop's `PasswordHasher.vb`.
- `darwin_trading_mobile/lib/services/units.dart` (55 lines): `normalizeUnit`, `isKiloUnit`, `qtyNumber`, `formatQty`, `perUnit`, `qtyProblem` and `parseQty`, with the header comment "the same rules as the desktop and the API".
- `darwin_trading_mobile/test/widget_test.dart` is 0 bytes. `pubspec.yaml` already has `flutter_test` and `flutter_lints: ^5.0.0`, and `environment: sdk: '>=3.4.0 <4.0.0'`.
- There is no `.github/` folder in the GitHub copy. **The owner's PC copy has a `.github` folder that isn't on GitHub yet. Look at it before creating a workflow and reuse what's there.**

## Commands you will need

| Purpose | Command | Expected |
|---|---|---|
| API tests | `dotnet test DarwinTradingMobileAPI/DarwinTradingMobileAPI.slnx` | `Passed!` |
| Flutter | `cd darwin_trading_mobile; flutter analyze; flutter test` | `No issues found!`; all tests pass |

## Scope

**In scope (create)**: `DarwinTradingMobileAPI/DarwinTradingMobileAPI.Tests/` (an xUnit project), `darwin_trading_mobile/test/units_test.dart`, `.github/workflows/ci.yml`, `verify.ps1` at the repo root. **Edit**: `DarwinTradingMobileAPI.slnx` (add the test project); `darwin_trading_mobile/test/widget_test.dart` (delete the empty file).
**Out of scope**: any production code. If something can't be tested without changes, report it.

## Git workflow

Branch `advisor/005-tests-ci`. Plain-English commits. No push unless told to.

## Steps

### Step 1: xUnit project

`dotnet new xunit -o DarwinTradingMobileAPI/DarwinTradingMobileAPI.Tests -f net10.0`, then `dotnet add DarwinTradingMobileAPI/DarwinTradingMobileAPI.Tests reference DarwinTradingMobileAPI/DarwinTradingMobileAPI/DarwinTradingMobileAPI.csproj`, and add it to the `.slnx`. Delete the template `UnitTest1.cs`.

**Verify**: `dotnet test DarwinTradingMobileAPI/DarwinTradingMobileAPI.slnx` → builds; "No test is available" or 0 tests is fine at this point.

### Step 2: Characterization tests for Units.cs and PasswordHasher.cs

Read `Units.cs` first, then write `UnitsTests.cs` asserting **today's** behaviour: `Normalize` (null, "KILO", "piece"), `IsKilo`, `Round` (pieces → whole numbers, kilos → 3 decimals), `Problem` (0, negative, a fraction of a piece, 1,000,000 → messages; valid values → null), and `LineTotal(0.5m, 120m)` = 60.00m.

Write `PasswordHasherTests.cs`: a round trip; a wrong password is rejected; and **one fixed vector**. Create it by hashing `"test-only-123"` with the desktop app's hasher, take the stored string, and assert that `Verify("test-only-123", thatString)` is true. That proves the two hashers are compatible. If you can't run the desktop, skip the fixed vector and say so.

**Verify**: `dotnet test ...` → all pass, at least 10 tests.

### Step 3: Flutter tests for units.dart

Delete the empty `widget_test.dart`. Create `test/units_test.dart` with `package:flutter_test`. Use the same cases as Step 2, so a reader can compare the C# and Dart results line by line: `normalizeUnit`, `isKiloUnit`, `qtyNumber(1250)` → "1,250", `qtyNumber(2.5)` → "2.5", `formatQty(1, 'piece')` → "1 pc", `formatQty(0.125, 'kilo')` → "0.125 kg", `qtyProblem` for the same invalid values as the C# `Problem` cases, and `parseQty` cases.

**Verify**: `flutter test` → all pass.

### Step 4: One script and CI

`verify.ps1` at the repo root: `dotnet test DarwinTradingMobileAPI/DarwinTradingMobileAPI.slnx`, then `cd darwin_trading_mobile; flutter analyze; flutter test`. Throw on any non-zero exit code, and print `VERIFY OK` at the end.

`.github/workflows/ci.yml` (on push and pull_request), with two jobs:
- `api` on `ubuntu-latest`: `actions/setup-dotnet` with `10.0.x`, then `dotnet test DarwinTradingMobileAPI/DarwinTradingMobileAPI.slnx`.
- `app` on `ubuntu-latest`: `subosito/flutter-action` (channel stable), then in `darwin_trading_mobile`: `flutter pub get`, `flutter analyze`, `flutter test`.

**Verify**: `.\verify.ps1` → `VERIFY OK` locally. After the owner pushes the branch, the Actions tab shows both jobs green.

## Done criteria

- [ ] `.\verify.ps1` → `VERIFY OK`
- [ ] At least 10 C# tests and 8 Dart tests pass
- [ ] `git diff --stat c49d3cc -- DarwinTradingMobileAPI/DarwinTradingMobileAPI darwin_trading_mobile/lib` is empty
- [ ] `plans/README.md` row updated

## STOP conditions

- `flutter analyze` reports existing issues in `lib/`. Don't fix them here; list them, and make CI run `flutter analyze --no-fatal-infos` only if the owner agrees.
- A C# result differs from the Dart result for the same input. That's a real finding: report it, and don't change either implementation.

## Maintenance notes

- Database-backed tests (deliveries, returns) need a test MySQL. The `DTSIMS2` repo's plan 009 commits a schema baseline that a CI MySQL service can load.
