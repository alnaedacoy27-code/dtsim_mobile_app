# Runs the server tests, then checks and tests the phone app. The last line says VERIFY OK.
# 'Continue': Windows PowerShell 5.1 treats a tool's normal notes on stderr as errors; the exit codes below decide
$ErrorActionPreference = 'Continue'
Set-Location $PSScriptRoot
dotnet test DarwinTradingMobileAPI/DarwinTradingMobileAPI.slnx
if ($LASTEXITCODE -ne 0) { throw 'API TESTS FAILED' }
Push-Location darwin_trading_mobile
try {
    flutter analyze --no-fatal-infos
    if ($LASTEXITCODE -ne 0) { throw 'FLUTTER ANALYZE FAILED' }
    flutter test
    if ($LASTEXITCODE -ne 0) { throw 'FLUTTER TESTS FAILED' }
} finally {
    Pop-Location
}
'VERIFY OK'
