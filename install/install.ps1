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

if (Get-Service -Name JantarAC -ErrorAction SilentlyContinue) {
    throw 'Service JantarAC already exists. Use the update procedure instead.'
}
if (-not (Test-Path -LiteralPath $Source)) {
    throw "Source folder not found: $Source"
}

Write-Host '1/5 Copying program files...'
New-Item -ItemType Directory -Path $AppDir -Force | Out-Null
Copy-Item -Path (Join-Path $Source '*') -Destination $AppDir -Recurse -Force

Write-Host '2/5 Creating data folders...'
foreach ($d in @('', 'Backup', 'Logs', 'Keys')) {
    New-Item -ItemType Directory -Path (Join-Path $DataDir $d) -Force | Out-Null
}

Write-Host '3/5 Creating the first administrator...'
do {
    $user = (Read-Host 'First administrator username').Trim()
} while ($user -eq '')
& $Exe init-admin $user
if ($LASTEXITCODE -ne 0) { throw "init-admin failed (exit code $LASTEXITCODE)." }

Write-Host '4/5 Registering and starting the service...'
# \" makes PowerShell 5.1 pass literal quotes to sc.exe (path contains spaces)
sc.exe create JantarAC binPath= "\`"$Exe\`"" start= auto DisplayName= "Jantar Access Control"
if ($LASTEXITCODE -ne 0) { throw "sc create failed (exit code $LASTEXITCODE)." }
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
