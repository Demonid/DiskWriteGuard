# DiskWriteGuard - Script de compilación (C# 5 / .NET Framework 4.8)
$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$Csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$OutExe = Join-Path $Root "DiskWriteGuard.exe"

if (-not (Test-Path $Csc)) {
    Write-Error "No se encontró el compilador C# en: $Csc"
    exit 1
}

$CoreFiles = Get-ChildItem -Path (Join-Path $Root "src\Core") -Filter "*.cs" -ErrorAction Stop | Select-Object -ExpandProperty FullName
$UiFiles = Get-ChildItem -Path (Join-Path $Root "src\UI") -Filter "*.cs" -ErrorAction Stop | Select-Object -ExpandProperty FullName
$ProgramFile = Join-Path $Root "src\Program.cs"

if (-not (Test-Path $ProgramFile)) {
    Write-Error "No se encontró src\Program.cs"
    exit 1
}

$AllSources = @()
$AllSources += $CoreFiles
$AllSources += $UiFiles
$AllSources += $ProgramFile

Write-Host "Compilando DiskWriteGuard ($($AllSources.Count) archivos)..." -ForegroundColor Cyan

$Args = @(
    "/nologo",
    "/target:winexe",
    "/platform:x64",
    "/optimize+",
    "/codepage:65001",
    "/utf8output",
    "/out:$OutExe",
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.Web.Extensions.dll"
)
$Args += $AllSources

& $Csc @Args
$ExitCode = $LASTEXITCODE

if ($ExitCode -ne 0) {
    Write-Host "ERROR: La compilación falló con código $ExitCode." -ForegroundColor Red
    exit $ExitCode
}

if (-not (Test-Path $OutExe)) {
    Write-Host "ERROR: No se generó $OutExe." -ForegroundColor Red
    exit 1
}

$SizeKb = [Math]::Round((Get-Item $OutExe).Length / 1KB, 1)
Write-Host "OK: Compilado correctamente -> $OutExe ($SizeKb KB)" -ForegroundColor Green
exit 0
