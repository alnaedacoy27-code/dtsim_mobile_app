# Installs (or updates) the Darwin Trading mobile server as a Windows service,
# so it starts by itself when the main PC turns on. Run it with Setup.cmd.
# To remove it: Remove.cmd
param([switch]$Remove)

$ErrorActionPreference = 'Stop'
$name   = 'DarwinMobileServer'
$title  = 'Darwin Trading Mobile Server'
$port   = 5159
$target = Join-Path $env:ProgramFiles 'DarwinMobileServer'
$exe    = Join-Path $target 'DarwinTradingMobileAPI.exe'
$config = Join-Path $target 'appsettings.Local.json'
$source = Join-Path $PSScriptRoot 'app'

# ---- ask Windows for administrator rights
$me = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $a = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    if ($Remove) { $a += ' -Remove' }
    try { Start-Process powershell.exe -Verb RunAs -ArgumentList $a }
    catch { Write-Host 'Nothing was changed. Windows needs you to click Yes.' -ForegroundColor Yellow; Start-Sleep 5 }
    return
}

function Stop-MobileServer {
    $s = Get-Service $name -ErrorAction SilentlyContinue
    if ($s -and $s.Status -ne 'Stopped') {
        Stop-Service $name -Force
        $s.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(40))
    }
}

# The database login the desktop system saved on this PC (password is encrypted for this Windows user).
function Read-DesktopLogin {
    Add-Type -AssemblyName System.Security
    $r = @{ Server = 'localhost'; Port = '3306'; Database = 'dtsims2_db'; User = 'darwin_server'; Password = '' }
    $file = Join-Path $env:APPDATA 'DTSIMS2\connection.cfg'
    if (Test-Path $file) {
        foreach ($line in Get-Content $file) {
            $k, $v = $line -split '=', 2
            if ($k -eq 'PasswordProtected') {
                try {
                    $raw = [Security.Cryptography.ProtectedData]::Unprotect([Convert]::FromBase64String($v),
                        [Text.Encoding]::UTF8.GetBytes('DTSIMS2-connection'), 'CurrentUser')
                    $r.Password = [Text.Encoding]::UTF8.GetString($raw)
                } catch { }
            }
            elseif ($v -and $r.ContainsKey($k)) { $r[$k] = $v.Trim() }
        }
    }
    $local = @('localhost', '127.0.0.1', '::1', '.', $env:COMPUTERNAME) + @(Get-NetIPAddress | ForEach-Object { $_.IPAddress })
    if ($local -notcontains $r.Server) {
        throw "This PC gets its data from $($r.Server), so it is not the main PC. Run this on the main PC."
    }
    if (-not $r.Password) {
        $p = Read-Host "Type the database password for '$($r.User)'" -AsSecureString
        $r.Password = (New-Object Net.NetworkCredential('', $p)).Password
    }
    return $r
}

$log = Join-Path $env:TEMP 'DarwinMobileServerSetup.log'
try { Start-Transcript $log -Force | Out-Null } catch { }

try {
    if ($Remove) {
        Write-Host "Removing $title..."
        Stop-MobileServer
        if (Get-Service $name -ErrorAction SilentlyContinue) { & sc.exe delete $name | Out-Null }
        Get-NetFirewallRule -Name $name -ErrorAction SilentlyContinue | Remove-NetFirewallRule
        if (Test-Path $target) { Remove-Item $target -Recurse -Force }
        Write-Host 'Removed. The shop records were not touched.' -ForegroundColor Green
        return
    }

    Write-Host "Setting up $title..."
    if (-not (Test-Path (Join-Path $source 'DarwinTradingMobileAPI.exe'))) {
        throw "The 'app' folder is missing. Run Build.ps1 on the developer's PC first, then copy this whole folder."
    }

    $db = $null
    if (-not (Test-Path $config)) { $db = Read-DesktopLogin }

    Stop-MobileServer
    $busy = Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($busy) {
        $p = (Get-Process -Id $busy.OwningProcess -ErrorAction SilentlyContinue).ProcessName
        throw "Port $port is already used by '$p'. If the server is running in Visual Studio or a command window, stop it, then run Setup again."
    }

    # ---- program files (the settings file is kept when updating)
    New-Item -ItemType Directory $target -Force | Out-Null
    Get-ChildItem $target | Where-Object { $_.FullName -ne $config } | Remove-Item -Recurse -Force
    Copy-Item (Join-Path $source '*') $target -Recurse -Force

    # ---- the service: starts with Windows, restarts if it stops, runs with a limited account
    if (-not (Get-Service $name -ErrorAction SilentlyContinue)) {
        New-Service -Name $name -DisplayName $title -BinaryPathName "`"$exe`"" -StartupType Automatic `
            -Description 'Lets the Darwin Trading phone app connect to this PC.' | Out-Null
    }
    & sc.exe config $name obj= "NT SERVICE\$name" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Windows could not set the service account (code $LASTEXITCODE)." }
    & sc.exe failure $name reset= 86400 actions= restart/5000/restart/30000/restart/60000 | Out-Null
    if (-not [Diagnostics.EventLog]::SourceExists('DarwinTradingMobileAPI')) {
        New-EventLog -LogName Application -Source 'DarwinTradingMobileAPI'
    }

    # ---- private settings: only Windows, administrators and the service can read them
    if ($db) {
        $cs = New-Object Data.Common.DbConnectionStringBuilder
        $cs['Server'] = 'localhost'; $cs['Port'] = $db.Port; $cs['Database'] = $db.Database
        $cs['User ID'] = $db.User; $cs['Password'] = $db.Password
        $bytes = New-Object byte[] 48
        [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
        $json = [ordered]@{
            Urls              = "http://0.0.0.0:$port"
            ConnectionStrings = @{ Dtsims2 = $cs.ConnectionString }
            Jwt               = [ordered]@{
                Key      = [Convert]::ToBase64String($bytes)
                Issuer   = 'DarwinTradingMobileAPI'
                Audience = 'DarwinTradingMobileApp'
            }
        } | ConvertTo-Json
        New-Item -ItemType File $config -Force | Out-Null
    }
    & icacls.exe $config /inheritance:r /grant:r '*S-1-5-18:F' '*S-1-5-32-544:F' "NT SERVICE\${name}:R" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Windows could not protect the settings file (code $LASTEXITCODE)." }
    if ($db) { [IO.File]::WriteAllText($config, $json) }

    # ---- firewall: the shop network and Tailscale only
    Get-NetFirewallRule -Name $name -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    New-NetFirewallRule -Name $name -DisplayName $title -Direction Inbound -Action Allow -Protocol TCP `
        -LocalPort $port -Program $exe -Profile Any -RemoteAddress LocalSubnet, '100.64.0.0/10' | Out-Null

    Start-Service $name

    # ---- check that it answers and can open the database
    $ok = $false
    foreach ($i in 1..15) {
        try {
            $r = Invoke-RestMethod "http://127.0.0.1:$port/api/diagnostics/database" -TimeoutSec 5
            if ($r.status -eq 'Connected') { $ok = $true; break }
        } catch { }
        Start-Sleep 2
    }
    if (-not $ok) {
        if ($db) { Stop-MobileServer; Remove-Item $config -Force }
        throw 'The server was installed but cannot open the database. Check that MySQL is running and the password is right, then run Remove.cmd and Setup.cmd again.'
    }

    Write-Host ''
    Write-Host 'DONE. The mobile server is on, and it starts by itself with this PC.' -ForegroundColor Green
    Write-Host ''
    Write-Host 'Write these in part 6 of the manual:'
    foreach ($n in Get-NetIPConfiguration | Where-Object { $_.IPv4DefaultGateway -and $_.InterfaceAlias -ne 'Tailscale' }) {
        Write-Host "  Shop Wi-Fi:        http://$($n.IPv4Address[0].IPAddress):$port"
    }
    $ts = Get-NetIPAddress -InterfaceAlias Tailscale -AddressFamily IPv4 -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($ts) { Write-Host "  Outside the shop:  http://$($ts.IPAddress):$port" }
}
catch {
    Write-Host ''
    Write-Host "NOT DONE: $($_.Exception.Message)" -ForegroundColor Red
}
finally {
    try { Stop-Transcript | Out-Null } catch { }
    Write-Host ''
    [void](Read-Host 'Press Enter to close')
}
