#!/usr/bin/env bash
# Лаб. 10: Secrets для ручного розгортання створюються kubectl — значення НЕ потрапляють у YAML репозиторію.
#   export SQL_PASSWORD='<пароль SA>'                  # будь-який складний пароль для SQL Server у кластері
#   export JWT_SECRET='<jwt-secret з Aspire Dashboard → Parameters, Лаб. 09>'
#   ./scripts/k8s-secrets.sh
set -euo pipefail
: "${SQL_PASSWORD:?Set SQL_PASSWORD}"
: "${JWT_SECRET:?Set JWT_SECRET (at least 32 chars)}"
CATALOG_DB="Server=sqlserver,1433;Database=StayHub_CatalogEf;User Id=sa;Password=${SQL_PASSWORD};TrustServerCertificate=True;Encrypt=False"

kubectl create secret generic sqlserver-secrets \
  --from-literal=MSSQL_SA_PASSWORD="$SQL_PASSWORD" --dry-run=client -o yaml | kubectl apply -f -

kubectl create secret generic catalog-secrets \
  --from-literal=ConnectionStrings__CatalogDb="$CATALOG_DB" \
  --from-literal=Jwt__SecretKey="$JWT_SECRET" --dry-run=client -o yaml | kubectl apply -f -

kubectl create secret generic gateway-secrets \
  --from-literal=Jwt__SecretKey="$JWT_SECRET" --dry-run=client -o yaml | kubectl apply -f -

kubectl get secrets sqlserver-secrets catalog-secrets gateway-secrets
