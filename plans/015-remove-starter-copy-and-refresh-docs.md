# Plan 015: Remove the old starter copy, refresh the READMEs and add AGENTS.md

> **Executor instructions**: Follow this plan step by step. Run every
> verification command and confirm the expected result before moving to the
> next step. If anything in the "STOP conditions" section occurs, stop and
> report — do not improvise. When done, update the status row for this plan
> in `plans/README.md`.
>
> **Drift check (run first)**: `git diff --stat c49d3cc..HEAD -- DarwinTradingMobileAPI/DarwinTradingMobile darwin_trading_mobile/README.md README.md AGENTS.md`

## Status

- **Priority**: P3
- **Effort**: S
- **Risk**: LOW
- **Depends on**: none (best after 005, so the test commands can be documented)
- **Category**: docs / dx
- **Planned at**: commit `c49d3cc`, 2026-12-09

## Why this matters

`DarwinTradingMobileAPI/DarwinTradingMobile/` is an old "starter milestone" copy of both the API and the Flutter app. It has its own `Program.cs`, `.csproj`, `appsettings.json`, `mobile/lib/main.dart` and a `README-FIRST.txt` with outdated ports and URLs. Someone could easily edit the wrong copy. `darwin_trading_mobile/README.md` still says "Milestone 1... figures are sample placeholders... no inventory posting", which is no longer true. There's also no top-level README explaining how the server is built and installed (`MobileServerSetup`), and no AGENTS.md telling an AI agent the rules that aren't obvious from the code.

## Current state

- `DarwinTradingMobileAPI/DarwinTradingMobile/`: `README-FIRST.txt`, `.gitignore`, `api/DarwinTradingMobileAPI/{Program.cs, DarwinTradingMobileAPI.csproj, appsettings.json}`, `mobile/{pubspec.yaml, lib/main.dart}`. It's not referenced by `DarwinTradingMobileAPI.slnx` (which lists only `DarwinTradingMobileAPI/DarwinTradingMobileAPI.csproj`).
- `.../DarwinTradingMobile/api/DarwinTradingMobileAPI/appsettings.json` lines 2-3 contain a connection string with a password field and a JWT key field. They look like placeholders, but **do not print them**: check them as described in Step 1.
- `darwin_trading_mobile/README.md`: the outdated Milestone 1 text.
- Real flow, from the code:
  - Developer PC: `MobileServerSetup/Build.ps1` → `dotnet publish` into `MobileServerSetup/app`.
  - Shop PC: `Setup.cmd` installs the Windows service `DarwinMobileServer` on port 5159, writes `appsettings.Local.json` (DB login copied from the desktop's saved login, plus a random JWT key), adds a firewall rule for the LAN and Tailscale, and prints the addresses for the phones. `Remove.cmd` uninstalls.
  - Phone app: `cd darwin_trading_mobile; flutter run` / `flutter build apk --release`.
- Rules to put in AGENTS.md:
  - The API shares the database with the desktop app (`DTSIMS2` repo), which owns the schema (`Modules/SchemaUpgrade.vb`, `Db.RequiredSchemaVersion`).
  - Twin logic that must match the desktop: the delivery methods in `Services/AuthService.cs` ↔ `DTSIMS2/Modules/DeliveryData.vb`; `Services/SupplierReturnService.cs` ↔ `SupplierReturnData.vb`; `Services/PasswordHasher.cs` ↔ `PasswordHasher.vb`; `Services/Units.cs` and `lib/services/units.dart` ↔ the desktop `Units` module.
  - Tables without a database trigger must be signalled with `INSERT INTO change_log (module) VALUES ('<table>')` (example: `SupplierReturnService.cs:226`).
  - Money is `decimal` on the server; the phone only displays it.

## Scope

**In scope**: delete `DarwinTradingMobileAPI/DarwinTradingMobile/`; rewrite `darwin_trading_mobile/README.md`; create `README.md` and `AGENTS.md` at the repo root.
**Out of scope**: all code.

## Git workflow

Branch `advisor/015-docs-cleanup`. Plain-English commits. No push unless told to.

## Steps

### Step 1: Check the starter's config values without printing them

Run `Select-String -Path DarwinTradingMobileAPI\DarwinTradingMobile\api\DarwinTradingMobileAPI\appsettings.json -Pattern 'YOUR_|CHANGE|REPLACE' | Measure-Object`. If both secret fields contain a placeholder word, continue. If not, STOP and tell the owner that a real key or password may be in git history and must be rotated. Name the file and line only.

### Step 2: Delete the starter folder

`git rm -r DarwinTradingMobileAPI/DarwinTradingMobile`

**Verify**: `dotnet build DarwinTradingMobileAPI/DarwinTradingMobileAPI.slnx` → succeeds.

### Step 3: Write the docs

- Root `README.md`: what the three folders are, the build/install flow above, and where the phone's server address is set.
- `darwin_trading_mobile/README.md`: replace the milestone text with the current features (sign in, dashboard, products with categories, suppliers, delivery batches with per-piece/pack/kilo costs, mark damaged/rusted, live refresh) and how to run and build it.
- `AGENTS.md`: the rules listed above plus the verify commands (`.\verify.ps1` if plan 005 has landed). Keep it under about 80 lines.

**Verify**: `git grep -n -i "milestone 1" -- darwin_trading_mobile/README.md` → nothing; no IP addresses or secrets in any new file (`git grep -nE "[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+" -- README.md AGENTS.md darwin_trading_mobile/README.md` → only `100.64.0.0/10`, if it's mentioned at all).

## Done criteria

- [ ] The starter folder is gone; the build still succeeds
- [ ] The three docs are written; no secrets or IPs
- [ ] `plans/README.md` row updated

## STOP conditions

- Step 1 finds a value that isn't a placeholder.
- Anything outside the starter folder references it (`git grep -n "DarwinTradingMobile/api"`).

## Maintenance notes

- Update AGENTS.md whenever logic is duplicated between the desktop and this repo.
