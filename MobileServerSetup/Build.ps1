# Developer's PC only: makes the 'app' folder that Setup.cmd installs.
# Run it again after changing the mobile server's code, then run Setup.cmd to update.
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '..\DarwinTradingMobileAPI\DarwinTradingMobileAPI\DarwinTradingMobileAPI.csproj'
$app = Join-Path $PSScriptRoot 'app'
if (Test-Path $app) { Remove-Item $app -Recurse -Force }
# self-contained: the main PC does not need .NET installed
dotnet publish $project -c Release -r win-x64 --self-contained true -o $app -v q -nologo
if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }
Remove-Item (Join-Path $app 'appsettings.Development.json') -ErrorAction SilentlyContinue
"Ready: $app"
