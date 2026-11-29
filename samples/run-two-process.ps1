# Runs the two-process sample: the worker service in the background and the admin app in the
# foreground, sharing one SQLite file. Press Ctrl+C to stop both.
#
#   pwsh samples/run-two-process.ps1                # Blazor Server dashboard: http://localhost:5190/novis
#   pwsh samples/run-two-process.ps1 -WebAssembly   # WebAssembly dashboard:   http://localhost:5191/novis
#
# Works with PowerShell 7 on Windows, macOS, and Linux.

param(
    # Runs the admin app with the WebAssembly dashboard (Novis.Samples.Admin.WebAssembly) instead.
    [switch] $WebAssembly
)

$ErrorActionPreference = 'Stop'
$samples = $PSScriptRoot
$admin = if ($WebAssembly) { 'Novis.Samples.Admin.WebAssembly' } else { 'Novis.Samples.Admin' }
$url = if ($WebAssembly) { 'http://localhost:5191' } else { 'http://localhost:5190' }

dotnet build "$samples/Novis.Samples.Worker" --nologo --verbosity quiet
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet build "$samples/$admin" --nologo --verbosity quiet
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$env:DOTNET_ENVIRONMENT = 'Development'
$env:ASPNETCORE_ENVIRONMENT = 'Development'

# Run the built apps directly, so stopping the process stops the app.
$worker = Start-Process dotnet -PassThru -NoNewWindow -WorkingDirectory "$samples/Novis.Samples.Worker" `
    -ArgumentList "bin/Debug/net10.0/Novis.Samples.Worker.dll"
try {
    Write-Host "Worker service started (process $($worker.Id)). Admin app: $url/novis"
    Push-Location "$samples/$admin"
    dotnet "bin/Debug/net10.0/$admin.dll" --urls $url
}
finally {
    Pop-Location
    if (-not $worker.HasExited) {
        Stop-Process -Id $worker.Id
    }
}
