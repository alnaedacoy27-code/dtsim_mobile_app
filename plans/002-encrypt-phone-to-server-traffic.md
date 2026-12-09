# Plan 002: Encrypt the phone ↔ mobile server connection (HTTPS with a pinned certificate)

> **Executor instructions**: Follow this plan step by step. Run every
> verification command and confirm the expected result before moving to the
> next step. If anything in the "STOP conditions" section occurs, stop and
> report — do not improvise. When done, update the status row for this plan
> in `plans/README.md`.
>
> **Drift check (run first)**: `git diff --stat c49d3cc..HEAD -- MobileServerSetup/ DarwinTradingMobileAPI/DarwinTradingMobileAPI/Program.cs darwin_trading_mobile/lib/services/api_service.dart darwin_trading_mobile/lib/screens/server_settings_sheet.dart darwin_trading_mobile/android/app/src/main/AndroidManifest.xml darwin_trading_mobile/pubspec.yaml`

## Status

- **Priority**: P1
- **Effort**: M-L
- **Risk**: MED (phones must be set up again once)
- **Depends on**: none. Owner choice first, see Step 0.
- **Category**: security
- **Planned at**: commit `c49d3cc`, 2026-12-09

## Why this matters

The phone app talks to the mobile server on the shop PC over plain `http://` on port 5159. On the shop Wi-Fi, every username, password (including the Superadmin's) and 8-hour sign-in token crosses the air unencrypted. Anyone on that Wi-Fi who captures a token can use the server as that person until it expires. Traffic through Tailscale is already encrypted; the shop-Wi-Fi path is not.

## Current state

- `MobileServerSetup/Setup.ps1`:
  - Line 116: Kestrel listens on `Urls = "http://0.0.0.0:$port"` (port 5159), written into `appsettings.Local.json` next to the server exe. Lines 108-128 write that JSON; the file ACL is set first (lines 126-127). **The JSON also holds the DB password and JWT key: never print or log it.**
  - Lines 131-133: a firewall rule allowing `LocalSubnet` and `100.64.0.0/10` (Tailscale).
  - Lines 139-143: a health check against `http://127.0.0.1:$port/api/diagnostics/database`.
  - Lines 155-159: prints the `http://` addresses to type into the phone.
- `DarwinTradingMobileAPI/DarwinTradingMobileAPI/Program.cs:78-81`: `app.UseHttpsRedirection()` outside Development, but no HTTPS endpoint is configured, so it does nothing.
- `darwin_trading_mobile/lib/services/api_service.dart`:
  - Line 11: `static const _defaultUrl = 'http://192.168.1.2:5159';`
  - Lines 26-38: `normalizeUrl` adds `http://` and port 5159 when they're missing.
  - Lines 276-306: `_send` uses `package:http` (`http.post` and similar) with a 20 s timeout. `getJson` (line 189) does the same for GET.
- `darwin_trading_mobile/android/app/src/main/AndroidManifest.xml:11`: `android:usesCleartextTraffic="true"`.
- `darwin_trading_mobile/pubspec.yaml`: `http: ^1.2.2`, `shared_preferences`, `mobile_scanner`, `url_launcher`. No TLS pinning package.
- `lib/screens/server_settings_sheet.dart`: where the user types and tests server addresses (it calls `ApiService.testConnection`, line 64 of api_service.dart).

## Commands you will need

| Purpose | Command | Expected |
|---|---|---|
| API build | `dotnet build DarwinTradingMobileAPI/DarwinTradingMobileAPI.slnx` | `Build succeeded` |
| Server package | `powershell -File MobileServerSetup/Build.ps1` | `Ready: ...\app` |
| Flutter checks | `cd darwin_trading_mobile; flutter analyze; flutter test` | `No issues found!`; tests pass |
| Android build | `cd darwin_trading_mobile; flutter build apk --release` | `Built build/app/outputs/flutter-apk/app-release.apk` |

## Scope

**In scope**: `MobileServerSetup/Setup.ps1`, `MobileServerSetup/Remove.cmd` (to remove the certificate), `Program.cs`, `lib/services/api_service.dart`, `lib/services/local_store.dart` (to store the pinned fingerprint), `lib/screens/server_settings_sheet.dart`, `AndroidManifest.xml`.
**Out of scope**: login logic and controllers; iOS (note it in the report).

## Git workflow

Branch `advisor/002-https`. Plain-English commit messages (repo example: `Start the mobile server with Windows`). No push unless told to.

## Steps

### Step 0: Confirm the approach with the owner (STOP until answered)

There are two options. Ask the owner which one, and record the answer in the PR description:
- **A. HTTPS with a pinned self-signed certificate** (Steps 1-5). Phones work on shop Wi-Fi and Tailscale.
- **B. Tailscale only.** Change the firewall rule to `-RemoteAddress '100.64.0.0/10'` only, install Tailscale on every phone, and remove the cleartext flag once Tailscale addresses are used. Much smaller, but every phone needs Tailscale. If B is chosen, do only that firewall change plus Step 5, and skip 1-4.

### Step 1: Setup creates a certificate and an HTTPS endpoint

In `Setup.ps1`, before writing the JSON:
- If `Cert:\LocalMachine\My` has no certificate with FriendlyName `DarwinMobileServer`, create one: `New-SelfSignedCertificate -DnsName 'darwin-mobile' -FriendlyName 'DarwinMobileServer' -CertStoreLocation Cert:\LocalMachine\My -KeyAlgorithm RSA -KeyLength 2048 -NotAfter (Get-Date).AddYears(10)`.
- Give the service account read access to the private key. Find the key file and grant `NT SERVICE\DarwinMobileServer` read with `icacls`, the same way the script already does for the config file.
- Change `Urls` to `"https://0.0.0.0:$port"` and add a Kestrel certificate setting: `Kestrel = @{ Certificates = @{ Default = @{ Subject = 'darwin-mobile'; Store = 'My'; Location = 'LocalMachine'; AllowInvalid = $true } } }`.
- Compute the certificate's SHA-256 fingerprint: `($cert.GetCertHash('SHA256') | ForEach-Object ToString X2) -join ''`. Print it at the end, under the addresses, as `Server fingerprint: AB12...`, split into groups of 4 characters for easy comparison.
- Change the printed addresses and the health check to `https://`. The health check must skip certificate validation for localhost: `Invoke-RestMethod -SkipCertificateCheck` needs PowerShell 7. On Windows PowerShell 5.1, use `[System.Net.ServicePointManager]::ServerCertificateValidationCallback = { $true }` for that call only.

In `Remove.cmd`/its script, also remove the certificate with that FriendlyName.

**Verify**: run `Build.ps1`, then `Setup.cmd` on a test PC → it prints `https://` addresses and a fingerprint. `curl.exe -k https://127.0.0.1:5159/api/diagnostics/database` → `{"status":"Connected",...}`.

### Step 2: Remove the useless redirect

In `Program.cs`, delete the `if (!app.Environment.IsDevelopment()) { app.UseHttpsRedirection(); }` block (the server is now HTTPS-only).

**Verify**: `dotnet build ...` → succeeded.

### Step 3: The app pins the server's certificate

- `local_store.dart`: add `pinnedFingerprint` (per saved server URL; store a map in prefs under `server_pins`).
- `api_service.dart`:
  - `normalizeUrl`: default to `https://`.
  - Create one `http.Client` built from `IOClient(HttpClient()..badCertificateCallback = _accept)`. Use `package:http/io_client.dart`, which ships with `http`, so no new dependency is needed. `_accept(cert, host, port)` computes the SHA-256 of `cert.der` (add the `crypto` package) and returns true only if it equals the pinned fingerprint for the current base URL.
  - Use this client in `_send`, `getJson`, `login` and `testConnection` instead of the top-level `http.post` / `http.get`.
- `server_settings_sheet.dart`: when testing a new address, if there's no pin yet, read the certificate fingerprint and show `"Check that this matches the fingerprint shown on the PC: AB12 CD34 ..."` with *Trust* / *Cancel*. On Trust, save the pin. This is trust on first use, confirmed by eye.

**Verify**: `flutter analyze` → no issues. Manual: on a phone, add the server → the fingerprint prompt appears and matches the PC → *Trust* → login works. Change the pin in the code to a wrong value → every request fails with "Cannot reach the server".

### Step 4: Unit test the fingerprint check

Move the "does this cert match the pin" logic into a pure function, `bool fingerprintMatches(List<int> der, String pinHex)`, in `lib/services/tls_pin.dart`. Test it in `test/tls_pin_test.dart`: match, mismatch, and pins with spaces or lower case.

**Verify**: `flutter test` → passes.

### Step 5: Turn off cleartext on Android

In `AndroidManifest.xml`, remove `android:usesCleartextTraffic="true"` and update the comment above it.

**Verify**: `flutter build apk --release` succeeds; the release APK still connects over HTTPS.

## Done criteria

- [ ] Option A: Setup prints `https://` and a fingerprint; `curl.exe -k` works; the app pins and connects
- [ ] `git grep -n "usesCleartextTraffic" -- darwin_trading_mobile/android` → nothing
- [ ] `git grep -n "'http://" -- darwin_trading_mobile/lib` → nothing (the default URL uses https)
- [ ] `flutter analyze` clean, `flutter test` passes, `dotnet build` succeeds
- [ ] `plans/README.md` row updated

## STOP conditions

- Step 0 is not answered.
- Kestrel can't load the certificate from the store under the service account (the service fails to start; check the Windows Application log, source `DarwinTradingMobileAPI`). Report the error text.
- `badCertificateCallback` isn't called on a platform you test (for example web). Report it; web isn't a target.

## Maintenance notes

- Re-running `Setup.cmd` keeps the existing certificate, so phones keep working. If the certificate is deleted, every phone must re-trust the new fingerprint.
- Plan 003 (token checks) and plan 004 (login rate limit) reduce the damage if a token leaks anyway.
