# Darwin Trading — mobile server and phone app

The phone side of DTSIMS2 (Darwin Trading Sales and Inventory Management System). Staff use the phone
app for deliveries, products and suppliers; it talks to a small server on the shop's main PC, which reads
and writes the same MySQL database as the desktop app (repo `DTSIMS2`).

## What is in here

| Folder | What it is |
|---|---|
| `DarwinTradingMobileAPI/` | The server (ASP.NET Core, .NET 10) and its tests (`DarwinTradingMobileAPI.Tests`) |
| `darwin_trading_mobile/` | The phone app (Flutter) |
| `MobileServerSetup/` | Scripts that build the server and install it as a Windows service on the shop PC |

## Build and check

```powershell
.\verify.ps1
```

Runs the server tests, `flutter analyze` and `flutter test`; the last line says `VERIFY OK`.

## Install the server on the shop PC

1. On the developer PC: `MobileServerSetup\Build.ps1` publishes the server into `MobileServerSetup\app`.
2. Copy `MobileServerSetup` to the shop PC (the one with the database) and run `Setup.cmd`. It:
   - installs the Windows service `DarwinMobileServer` (port 5159), which starts with Windows;
   - writes `appsettings.Local.json` next to the server: the database login is copied from the desktop
     app's saved login, and a new random sign-in key is made (never commit this file);
   - opens the firewall for the shop network and Tailscale;
   - prints the addresses the phones can use.
3. `Remove.cmd` uninstalls the service.

Run `Setup.cmd` again after the database password changes.

## The phone app

```powershell
cd darwin_trading_mobile
flutter run                       # on a connected phone
flutter build apk --release       # the Android install file
```

The server address is set in the app under "Server connection" (the network icon on the sign-in screen,
or Settings), with a "Test" button. Users sign in with their desktop username and password; they need the
"Mobile App" permission in the desktop's Permission Maintenance.

## For developers and AI agents

Read `AGENTS.md` first. Planned improvements live in `plans/`.
