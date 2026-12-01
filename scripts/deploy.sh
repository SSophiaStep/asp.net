#!/usr/bin/env bash
# =====================================================================
# StayHub — розгортання всіх 3 баз з нуля (Linux / macOS / Git Bash)
#   docker compose up -d
#   ./scripts/deploy.sh          # схема + процедури + seed
#   ./scripts/deploy.sh --tests  # + перевірочні запити
# =====================================================================
set -euo pipefail
SA_PASSWORD="${MSSQL_SA_PASSWORD:-StayHub_Dev_Passw0rd!}"

sql()   { echo ">> sqlcmd $1";  docker exec stayhub-sqlserver /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$SA_PASSWORD" -C -b -f 65001 -i "/workspace/$1"; }
sqlt()  { echo ">> sqlcmd $1";  docker exec stayhub-sqlserver /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$SA_PASSWORD" -C -I -f 65001 -i "/workspace/$1"; }  # тести: без -b
mongo() { echo ">> mongosh $1"; docker exec stayhub-mongodb mongosh --quiet "mongodb://localhost:27017" "/workspace/$1"; }

sql Project1.Booking.Db/00_create_database.sql
sql Project1.Booking.Db/schema.sql
sql Project1.Booking.Db/procedures.sql
sql Project1.Booking.Db/seed.sql

sql Project2.Catalog.Db/00_create_database.sql
sql Project2.Catalog.Db/schema.sql
sql Project2.Catalog.Db/seed.sql

mongo Project3.Reviews.Mongo/init.js
mongo Project3.Reviews.Mongo/seed.js

if [[ "${1:-}" == "--tests" ]]; then
  sqlt  Project1.Booking.Db/tests.sql
  sqlt  Project2.Catalog.Db/tests.sql
  mongo Project3.Reviews.Mongo/queries.js
fi
echo "Done. 3 databases deployed."
