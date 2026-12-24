# Stops the app, removes its sign-in entry and deletes %LOCALAPPDATA%\WinQuickControls.
$ErrorActionPreference = 'Stop'

$dir = Join-Path $env:LOCALAPPDATA 'WinQuickControls'

Get-Process WinQuickControls -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'WinQuickControls' -ErrorAction SilentlyContinue
if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }

Write-Host 'WinQuickControls removed.'
