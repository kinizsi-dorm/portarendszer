#Requires -RunAsAdministrator
# Installs the Jantar Access Control service. Run from the release package.
param(
    [string]$Source = (Join-Path $PSScriptRoot '..\app')
)
$ErrorActionPreference = 'Stop'

$AppDir  = 'C:\Program Files\JantarAC'
$DataDir = 'C:\ProgramData\JantarAC'
$Exe     = "$AppDir\JantarAC.Service.exe"
$Edge    = 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'

if (-not (Test-Path -LiteralPath $Source)) {
    throw "Source folder not found: $Source"
}
$svc = Get-Service -Name JantarAC -ErrorAction SilentlyContinue
if ($svc -and $svc.Status -ne 'Stopped') {
    Write-Host 'Service JantarAC already exists, stopping it...'
    Stop-Service -Name JantarAC -Force
    $svc.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
}

Write-Host '1/5 Copying program files...'
New-Item -ItemType Directory -Path $AppDir -Force | Out-Null
Copy-Item -Path (Join-Path $Source '*') -Destination $AppDir -Recurse -Force

Write-Host '2/5 Creating data folders...'
foreach ($d in @('', 'Backup', 'Logs', 'Keys')) {
    New-Item -ItemType Directory -Path (Join-Path $DataDir $d) -Force | Out-Null
}

Write-Host '3/5 Creating the first administrator...'
if ($svc) {
    Write-Host 'Service JantarAC already exists, skipping.'
} else {
    do {
        $user = (Read-Host 'First administrator username').Trim()
    } while ($user -eq '')
    & $Exe init-admin $user
    # Exit code 1: the user exists from an earlier, interrupted installation
    if ($LASTEXITCODE -eq 1) {
        Write-Host "Continuing with the existing user '$user' (password unchanged)."
    } elseif ($LASTEXITCODE -ne 0) {
        throw "init-admin failed (exit code $LASTEXITCODE)."
    }
}

Write-Host '4/5 Registering and starting the service...'
if (-not $svc) {
    # New-Service, not sc.exe create: PowerShell 5.1 splits the quoted path at its space
    New-Service -Name JantarAC -BinaryPathName "`"$Exe`"" -StartupType Automatic -DisplayName 'Jantar Access Control' | Out-Null
}
sc.exe failure JantarAC reset= 86400 actions= restart/60000/restart/60000/restart/60000
if ($LASTEXITCODE -ne 0) { throw "sc failure failed (exit code $LASTEXITCODE)." }
sc.exe start JantarAC
if ($LASTEXITCODE -ne 0) { throw "sc start failed (exit code $LASTEXITCODE)." }

Write-Host '5/5 Creating the desktop shortcut...'
$lnk = Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'KDNP Porta modul.lnk'
$sc = (New-Object -ComObject WScript.Shell).CreateShortcut($lnk)
$sc.TargetPath = $Edge
$sc.Arguments = '--app=http://127.0.0.1:8080'
$sc.IconLocation = "$Edge,0"
$sc.Save()

Write-Host 'Installation finished. Service JantarAC is running.'
