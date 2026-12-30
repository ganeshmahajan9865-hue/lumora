param(
    [switch]$Run,
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$msbuild = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe"

if (-not (Test-Path $msbuild)) {
    throw "MSBuild 4.0 not found at $msbuild"
}

Write-Host "Building Lumora ($Configuration)..." -ForegroundColor Cyan
& $msbuild "$PSScriptRoot\Lumora.csproj" /p:Configuration=$Configuration /t:Build /nologo /v:minimal

if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

$exe = Join-Path $PSScriptRoot "bin\$Configuration\Lumora.exe"
Write-Host "Build succeeded: $exe" -ForegroundColor Green

if ($Run) {
    Start-Process -FilePath $exe
}
