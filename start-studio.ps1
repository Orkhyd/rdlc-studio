# Opens RDLC Studio in the browser, on a layout or on the last one used.
#   .\start-studio.ps1 [path\to\layout.rdl]
# Builds the server the first time (needs the .NET SDK, and Node for the page).
param(
    [string]$ReportPath = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $root "server\bin\Release\net8.0\RdlcStudio.Server.exe"

if (-not (Test-Path (Join-Path $root "server\wwwroot\app.js"))) {
    Write-Host "Building the page..." -ForegroundColor Cyan
    Push-Location (Join-Path $root "frontend")
    try {
        npm install --no-audit --no-fund
        npx vite build
    } finally {
        Pop-Location
    }
}
if (-not (Test-Path $exe)) {
    Write-Host "Building the server..." -ForegroundColor Cyan
    dotnet build (Join-Path $root "server") -c Release -v q --nologo
}

$arguments = @()
if ($ReportPath) { $arguments += (Resolve-Path $ReportPath).Path }
& $exe @arguments
