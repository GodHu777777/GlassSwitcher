param(
    [switch]$RestoreEdgeTabs
)

$ErrorActionPreference = 'SilentlyContinue'

Write-Host 'Uninstalling GlassSwitcher...' -ForegroundColor Yellow

# 1. Stop process
Get-Process -Name 'GlassSwitcher' | Stop-Process -Force
Start-Sleep -Milliseconds 300

# 2. Remove auto-start entries (both HKCU Run and Scheduled Task if present)
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'GlassSwitcher'
Unregister-ScheduledTask -TaskName 'GlassSwitcher' -Confirm:$false

# 3. Optionally restore Windows default Edge tabs in Alt+Tab
if ($RestoreEdgeTabs) {
    Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Name 'MultiTaskingAltTabFilter' -Value 2
}

# 4. Remove install folder
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\GlassSwitcher'
if (Test-Path $installDir) {
    Remove-Item -Path $installDir -Recurse -Force
}

Write-Host 'GlassSwitcher has been completely removed.' -ForegroundColor Green
