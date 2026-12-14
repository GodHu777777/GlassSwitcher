param(
    [string]$Repo = 'GodHu777777/GlassSwitcher',
    [switch]$SkipEdgeTabFix,
    [switch]$NoStartup
)

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

Write-Host ''
Write-Host '  GlassSwitcher Installer (macOS-style Frosted Glass Alt+Tab for Windows)' -ForegroundColor Cyan
Write-Host '  =======================================================================' -ForegroundColor DarkGray

$installDir = Join-Path $env:LOCALAPPDATA 'Programs\GlassSwitcher'
$exePath = Join-Path $installDir 'GlassSwitcher.exe'
$downloadUrl = "https://github.com/$Repo/releases/latest/download/GlassSwitcher.exe"

# 1. Stop any running instance cleanly
$running = Get-Process -Name 'GlassSwitcher' -ErrorAction SilentlyContinue
if ($running) {
    Write-Host '[1/4] Stopping running GlassSwitcher...' -ForegroundColor Yellow
    $running | Stop-Process -Force
    Start-Sleep -Milliseconds 300
} else {
    Write-Host '[1/4] Preparing install directory...' -ForegroundColor Gray
}

New-Item -ItemType Directory -Path $installDir -Force | Out-Null

# 2. Download latest single-file executable from GitHub Releases
Write-Host "[2/4] Downloading latest GlassSwitcher.exe from $Repo..." -ForegroundColor Gray
$tmpExe = "$exePath.tmp"
Invoke-WebRequest -Uri $downloadUrl -OutFile $tmpExe -UseBasicParsing
Move-Item -Path $tmpExe -Destination $exePath -Force

# 3. Disable Windows native Edge tabs cluttering Alt+Tab
if (-not $SkipEdgeTabFix) {
    Write-Host '[3/4] Disabling Microsoft Edge tabs in native Windows Alt+Tab...' -ForegroundColor Gray
    $advPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced'
    New-ItemProperty -Path $advPath -Name 'MultiTaskingAltTabFilter' -Value 3 -PropertyType DWord -Force | Out-Null
} else {
    Write-Host '[3/4] Skipping native Edge Alt+Tab registry tweak.' -ForegroundColor DarkGray
}

# 4. Register auto-start & launch
if (-not $NoStartup) {
    Write-Host '[4/4] Registering startup and launching GlassSwitcher...' -ForegroundColor Gray
    $runPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    Set-ItemProperty -Path $runPath -Name 'GlassSwitcher' -Value "`"$exePath`""
} else {
    Write-Host '[4/4] Launching GlassSwitcher (auto-start disabled)...' -ForegroundColor Gray
}

Start-Process -FilePath $exePath -WorkingDirectory $installDir

Write-Host ''
Write-Host '  Installed & running! Press Alt + Tab to try it now.' -ForegroundColor Green
Write-Host "  Install path : $exePath" -ForegroundColor DarkGray
Write-Host '  Shortcuts    : Alt+Tab (Switch App) | Alt+~ (Switch Windows) | Alt+Q (Close App)' -ForegroundColor DarkGray
Write-Host '  Tray icon    : Right-click the blue icon in the system tray to change theme / size / startup.' -ForegroundColor DarkGray
Write-Host ''
