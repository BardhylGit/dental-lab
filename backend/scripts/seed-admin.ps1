$ErrorActionPreference = "Stop"

$backendPath = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $backendPath "src/DentalLab.Api/DentalLab.Api.csproj"

$previousEnvironment = $env:ASPNETCORE_ENVIRONMENT

try {
    $env:ASPNETCORE_ENVIRONMENT = "Development"

    $env:Bootstrap__AdminUserName = "admin"

    $securePassword = Read-Host "Enter admin password" -AsSecureString

    $env:Bootstrap__AdminPassword = (
        New-Object System.Net.NetworkCredential("", $securePassword)
    ).Password

    dotnet run --project $projectPath --no-launch-profile -- bootstrap-admin

    if ($LASTEXITCODE -ne 0) {
        Read-Host --prompt "Press any key to exit..." -ForegroundColor Yellow
        throw "Administrator bootstrap failed."
    }

    Write-Host "Administrator created successfully." -ForegroundColor Green
}
finally {
    Remove-Item Env:Bootstrap__AdminUserName -ErrorAction SilentlyContinue
    Remove-Item Env:Bootstrap__AdminPassword -ErrorAction SilentlyContinue

    $env:ASPNETCORE_ENVIRONMENT = $previousEnvironment
}

Read-Host --prompt "Press any key to exit..." -ForegroundColor Yellow
