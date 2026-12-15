$ErrorActionPreference = 'Stop'
$baseDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcDir = Join-Path $baseDir 'src'
$outExe = Join-Path $baseDir 'GlassSwitcher.exe'

$fw = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fw 'csc.exe'
$wpf = Join-Path $fw 'WPF'

$sources = Get-ChildItem -Path $srcDir -Filter '*.cs' | ForEach-Object { $_.FullName }

$argsList = @(
    '/nologo',
    '/target:winexe',
    '/optimize+',
    '/unsafe+',
    '/platform:x64',
    "/out:$outExe",
    "/reference:$wpf\PresentationCore.dll",
    "/reference:$wpf\PresentationFramework.dll",
    "/reference:$wpf\WindowsBase.dll",
    "/reference:$wpf\UIAutomationClient.dll",
    "/reference:$wpf\UIAutomationTypes.dll",
    "/reference:$fw\System.Xaml.dll",
    "/reference:$fw\System.Drawing.dll",
    "/reference:$fw\System.Windows.Forms.dll"
) + $sources

& $csc @argsList
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}
Write-Output "Built successfully: $outExe ($((Get-Item $outExe).Length) bytes)"
