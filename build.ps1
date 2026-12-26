param(
    [ValidateSet("Auto", "Roslyn", "NetFx")]
    [string]$Compiler = "Auto"
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$DistDir = Join-Path $Root "dist"
$OutExe = Join-Path $DistDir "NV-DP-Link-Doctor.exe"

if (-not (Test-Path $DistDir)) {
    New-Item -ItemType Directory -Path $DistDir -Force | Out-Null
}

function Find-Csc([string]$mode) {
    $roslynCandidates = @(
        Get-ChildItem "C:\Program Files*\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\Roslyn\csc.exe" -ErrorAction SilentlyContinue |
            Sort-Object FullName -Descending | Select-Object -ExpandProperty FullName
    )
    $netfxCandidates = @(
        Get-ChildItem "C:\Windows\Microsoft.NET\Framework64\v4*\csc.exe" -ErrorAction SilentlyContinue |
            Sort-Object FullName -Descending | Select-Object -ExpandProperty FullName
    )

    if ($mode -eq "Roslyn") {
        if ($roslynCandidates.Count -gt 0) { return $roslynCandidates[0] }
        throw "Roslyn csc.exe not found."
    }
    if ($mode -eq "NetFx") {
        if ($netfxCandidates.Count -gt 0) { return $netfxCandidates[0] }
        throw ".NET Framework 4.x x64 csc.exe not found."
    }
    if ($roslynCandidates.Count -gt 0) { return $roslynCandidates[0] }
    if ($netfxCandidates.Count -gt 0) { return $netfxCandidates[0] }
    throw "No compatible C# compiler found."
}

$csc = Find-Csc $Compiler
$sources = Get-ChildItem -Path (Join-Path $Root "src") -Filter "*.cs" -Recurse | Sort-Object FullName | Select-Object -ExpandProperty FullName

if ($sources.Count -eq 0) {
    throw "No source files found under src\."
}

Write-Host "Compiler: $csc" -ForegroundColor Cyan
Write-Host "Sources : $($sources.Count) files" -ForegroundColor Cyan

$cscArgs = @(
    "/nologo",
    "/target:winexe",
    "/platform:x64",
    "/optimize+",
    "/langversion:5",
    "/out:$OutExe",
    "/r:System.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll"
) + $sources

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE"
}

$item = Get-Item $OutExe
Write-Host "Built successfully: $($item.FullName) ($($item.Length) bytes)" -ForegroundColor Green
