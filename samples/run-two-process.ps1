# Runs the two-process sample: the worker service in the background and the admin app in the
# foreground, sharing one SQLite file. Open http://localhost:5190/novis; press Ctrl+C to stop both.
#
#   pwsh samples/run-two-process.ps1
#
# Works with PowerShell 7 on Windows, macOS, and Linux.

$ErrorActionPreference = 'Stop'
$samples = $PSScriptRoot

dotnet build "$samples/Novis.Samples.Worker" --nologo --verbosity quiet
dotnet build "$samples/Novis.Samples.Admin" --nologo --verbosity quiet
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$env:DOTNET_ENVIRONMENT = 'Development'
$env:ASPNETCORE_ENVIRONMENT = 'Development'

# Run the built apps directly, so stopping the process stops the app.
$worker = Start-Process dotnet -PassThru -NoNewWindow -WorkingDirectory "$samples/Novis.Samples.Worker" `
    -ArgumentList "bin/Debug/net10.0/Novis.Samples.Worker.dll"
try {
    Write-Host "Worker service started (process $($worker.Id)). Admin app: http://localhost:5190/novis"
    Push-Location "$samples/Novis.Samples.Admin"
    dotnet bin/Debug/net10.0/Novis.Samples.Admin.dll --urls http://localhost:5190
}
finally {
    Pop-Location
    if (-not $worker.HasExited) {
        Stop-Process -Id $worker.Id
    }
}
