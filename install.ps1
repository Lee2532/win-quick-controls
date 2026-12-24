# Builds the app, copies it to %LOCALAPPDATA%\WinQuickControls, registers it to start at sign-in
# (current user only, no admin rights needed) and starts it.
#   -NoAutoStart : do not register it to start at sign-in
param([switch]$NoAutoStart)
$ErrorActionPreference = 'Stop'

& (Join-Path $PSScriptRoot 'build.ps1')

$dir = Join-Path $env:LOCALAPPDATA 'WinQuickControls'
$exe = Join-Path $dir 'WinQuickControls.exe'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

# The running copy locks the exe, so stop it before replacing the file.
Get-Process WinQuickControls -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

New-Item -ItemType Directory -Force $dir | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'bin\WinQuickControls.exe') $exe -Force

if ($NoAutoStart) {
    Remove-ItemProperty $runKey -Name 'WinQuickControls' -ErrorAction SilentlyContinue
} else {
    Set-ItemProperty $runKey -Name 'WinQuickControls' -Value "`"$exe`""
}

# Start it through Explorer rather than directly, so it is not a child of this console.
# A terminal, IDE or automation tool that ends its whole process tree on exit would otherwise take the app with it.
Start-Process explorer.exe -ArgumentList "`"$exe`""
Write-Host "Installed to $dir and started. Look for the sun icon in the notification area."
