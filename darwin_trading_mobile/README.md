# Darwin Trading Mobile (phone app)

The Flutter app staff use on their phones. It works through the mobile server in
`../DarwinTradingMobileAPI` (never straight to the database).

## What it does

- Sign in with the desktop username and password (needs the "Mobile App" permission)
- Dashboard
- Products with categories: add, edit, stock and low-stock levels, per piece or per kilo
- Suppliers: list, details with their last deliveries, add and edit
- Delivery batches: draft, add items with costs per piece, per pack or per kilo, send to inventory
- Mark items damaged or rusted for return to the supplier
- Live refresh: screens reload when something changes on the desktop or another phone
- One phone per account: signing in on a new phone ends the old phone's session

## Run and build

```powershell
flutter pub get
flutter run                       # on a connected phone
flutter test                      # unit tests (test/)
flutter build apk --release       # the Android install file
```

Set the server address under "Server connection" (the network icon on the sign-in screen, or Settings) and press "Test".
