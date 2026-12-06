Set-Location "D:\wamp\www\my-projects\dental-lab\backend"

dotnet tool restore

if ($LASTEXITCODE -ne 0) {
    throw "Tool restore failed."
}

$env:ASPNETCORE_ENVIRONMENT = "Development"

$connectionString = "Host=localhost;Port=5432;Database=dental_lab;Username=postgres;Password=12345"

dotnet ef database update `
    --project src/DentalLab.Infrastructure `
    --startup-project src/DentalLab.Api `
    --context DentalLabDbContext `
    --connection "$connectionString"

if ($LASTEXITCODE -ne 0) {
    Write-Host "Database migration failed." -ForegroundColor Red
}

Write-Host "Database migrations applied successfully." -ForegroundColor Green

# // press enter to exit
Read-Host -Prompt "Press Enter to exit"