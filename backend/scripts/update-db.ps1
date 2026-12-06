# Applies the EF Core migrations to the local DEVELOPMENT database.
#
# The connection string comes from the configured ConnectionStrings:DentalLab
# (src/DentalLab.Api/appsettings.Local.json or the API's user-secrets), read by the
# design-time factory in the Development environment. This script holds no credentials.
#
# Usage (from any directory):  powershell -File backend/scripts/update-db.ps1   (or pwsh, if installed)
# Never use it for production: deployments run the migration bundle with --connection (D030).

$ErrorActionPreference = 'Stop'

$backendDirectory = Split-Path -Parent $PSScriptRoot
$previousEnvironment = $env:ASPNETCORE_ENVIRONMENT

Push-Location $backendDirectory
try {
    dotnet tool restore
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet tool restore failed (exit code $LASTEXITCODE)."
    }

    $env:ASPNETCORE_ENVIRONMENT = 'Development'

    dotnet ef database update `
        --project src/DentalLab.Infrastructure `
        --startup-project src/DentalLab.Api `
        --context DentalLabDbContext
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet ef database update failed (exit code $LASTEXITCODE)."
    }

    Write-Host 'Database migrations applied successfully.' -ForegroundColor Green
}
finally {
    $env:ASPNETCORE_ENVIRONMENT = $previousEnvironment
    Pop-Location
}

Read-Host -Prompt "Press Enter to exit"