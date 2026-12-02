# =====================================================================
# StayHub — розгортання всіх 3 баз з нуля (Windows PowerShell / pwsh)
# Використання (з кореня репозиторію):
#   docker compose up -d
#   .\scripts\deploy.ps1            # схема + процедури + seed
#   .\scripts\deploy.ps1 -RunTests  # + перевірочні запити
# Скрипт можна запускати повторно — дублікатів не буде.
# =====================================================================
param(
    [string]$SaPassword = $(if ($env:MSSQL_SA_PASSWORD) { $env:MSSQL_SA_PASSWORD } else { "StayHub_Dev_Passw0rd!" }),
    [switch]$RunTests
)
$ErrorActionPreference = "Stop"

function Invoke-Sql([string]$File, [switch]$NoAbort) {
    Write-Host ">> sqlcmd $File" -ForegroundColor Cyan
    $sqlArgs = [System.Collections.Generic.List[string]]::new()
    $sqlArgs.AddRange([string[]]@("exec", "stayhub-sqlserver", "/opt/mssql-tools18/bin/sqlcmd",
        "-S", "localhost", "-U", "sa", "-P", $SaPassword, "-C", "-I", "-f", "65001", "-i", "/workspace/$File"))
    if (-not $NoAbort) { $sqlArgs.Add("-b") }   # тести навмисно викликають помилки, тому для них без -b
    & docker $sqlArgs.ToArray()
    if ($LASTEXITCODE -ne 0 -and -not $NoAbort) { throw "Failed: $File" }
}
function Invoke-Mongo([string]$File) {
    Write-Host ">> mongosh $File" -ForegroundColor Green
    docker exec stayhub-mongodb mongosh --quiet "mongodb://localhost:27017" "/workspace/$File"
    if ($LASTEXITCODE -ne 0) { throw "Failed: $File" }
}

# Проєкт №1 — StayHub_Booking
Invoke-Sql "Project1.Booking.Db/00_create_database.sql"
Invoke-Sql "Project1.Booking.Db/schema.sql"
Invoke-Sql "Project1.Booking.Db/procedures.sql"
Invoke-Sql "Project1.Booking.Db/seed.sql"

# Проєкт №2 — StayHub_Catalog
Invoke-Sql "Project2.Catalog.Db/00_create_database.sql"
Invoke-Sql "Project2.Catalog.Db/schema.sql"
Invoke-Sql "Project2.Catalog.Db/seed.sql"

# Проєкт №3 — StayHub_Reviews (MongoDB)
Invoke-Mongo "Project3.Reviews.Mongo/init.js"
Invoke-Mongo "Project3.Reviews.Mongo/seed.js"

if ($RunTests) {
    Invoke-Sql   "Project1.Booking.Db/tests.sql" -NoAbort
    Invoke-Sql   "Project2.Catalog.Db/tests.sql" -NoAbort
    Invoke-Mongo "Project3.Reviews.Mongo/queries.js"
}
Write-Host "Done. 3 databases deployed." -ForegroundColor Yellow
