#Requires -RunAsAdministrator
# Removes the Jantar Access Control service and program files.
$ErrorActionPreference = 'Stop'

$AppDir = 'C:\Program Files\JantarAC'
$lnk = Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'KDNP Porta modul.lnk'

$svc = Get-Service -Name JantarAC -ErrorAction SilentlyContinue
if ($svc) {
    if ($svc.Status -ne 'Stopped') {
        Write-Host 'Stopping service...'
        Stop-Service -Name JantarAC -Force
        $svc.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
    }
    Write-Host 'Deleting service...'
    sc.exe delete JantarAC
    if ($LASTEXITCODE -ne 0) { throw "sc delete failed (exit code $LASTEXITCODE)." }
} else {
    Write-Host 'Service JantarAC not found, skipping.'
}

Write-Host 'Removing program files and shortcut...'
if (Test-Path -LiteralPath $AppDir) { Remove-Item -LiteralPath $AppDir -Recurse -Force }
if (Test-Path -LiteralPath $lnk) { Remove-Item -LiteralPath $lnk -Force }

Write-Host 'Done. C:\ProgramData\JantarAC (database, backups, logs, keys) was left untouched.'
