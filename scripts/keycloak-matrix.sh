#!/usr/bin/env bash
# Лаб. 09, Ч. 3 — перевірка матриці endpoint × роль (таблиці 3.3.1–3.3.3) через Gateway з токенами Keycloak.
# Токени — direct access grant клієнта stayhub.dev-cli (лише для розробки), користувачі — створені Pulumi.
# Використання: KC_PASSWORD='<пароль тестових користувачів>' ./scripts/keycloak-matrix.sh
set -euo pipefail
GW=${GW:-http://localhost:5000}
KC=${KC:-http://localhost:8080}
REALM=${REALM:-DevRealmDrivers}
PASS=${KC_PASSWORD:?Set KC_PASSWORD (stayhub:testUserPassword from Pulumi config)}

token() {
  curl -s -X POST "$KC/realms/$REALM/protocol/openid-connect/token" \
    -d grant_type=password -d client_id=stayhub.dev-cli -d "username=$1" -d "password=$PASS" \
  | python3 -c 'import sys,json; print(json.load(sys.stdin)["access_token"])'
}

declare -A T
for u in alice.admin john.manager bob.user gina.guest; do T[$u]=$(token "$u"); done

# Нове бронювання (Pending) для PUT / approve створює admin; гість — bob.user (власник за email із токена)
NEW_BOOKING() {
  local d; d=$(python3 -c 'import random,datetime as t; s=t.date(2028,1,1)+t.timedelta(days=random.randint(0,1500)); print(s, s+t.timedelta(days=2))')
  curl -s -X POST "$GW/api/bookings" -H "Authorization: Bearer ${T[alice.admin]}" -H 'Content-Type: application/json' \
    -d "{\"guest\":{\"email\":\"bob.user@stayhub.local\",\"fullName\":\"Bob User\",\"country\":\"UA\"},\"checkInDate\":\"${d% *}\",\"checkOutDate\":\"${d#* }\",\"roomIds\":[$(( (RANDOM%2) ? 101 : 102 ))],\"adultsCount\":1}" \
  | python3 -c 'import sys,json; print(json.load(sys.stdin)["id"])'
}

call() { # role method url [body]
  local args=(-s -o /dev/null -w '%{http_code}' -X "$2" "$GW$3" -H "Authorization: Bearer ${T[$1]}" -H 'Content-Type: application/json')
  [[ $# -ge 4 ]] && args+=(-d "$4")
  curl "${args[@]}"
}

printf '%-36s %-18s %6s %8s %6s %6s\n' "Endpoint" "Permission" admin manager user guest
row() { # label permission method url body
  local line; line=$(printf '%-36s %-18s' "$1" "$2")
  for u in alice.admin john.manager bob.user gina.guest; do
    local url=$4 body=${5:-}; [[ $url == *"{booking}"* ]] && url=${url//\{booking\}/$(NEW_BOOKING)}
    if [[ $body == *"{dates}"* ]]; then
      local d; d=$(python3 -c 'import random,datetime as t; s=t.date(2031,1,1)+t.timedelta(days=random.randint(0,3000)); print(s, s+t.timedelta(days=1))')
      body=${body//\{dates\}/\"checkInDate\":\"${d% *}\",\"checkOutDate\":\"${d#* }\"}
    fi
    line+=$(printf ' %6s' "$(call "$u" "$3" "$url" "$body")")
  done
  echo "$line"
}

echo "--- Orders (bookings-api)"
row "GET /api/bookings"                 orders:read    GET    /api/bookings
row "POST /api/bookings"                orders:create  POST   /api/bookings "{\"guest\":{\"email\":\"bob.user@stayhub.local\",\"fullName\":\"Bob User\",\"country\":\"UA\"},{dates},\"roomIds\":[202],\"adultsCount\":1}"
row "PUT /api/bookings/{id}"            orders:update  PUT    "/api/bookings/{booking}" '{"adultsCount":1,"specialRequests":"matrix"}'
row "DELETE /api/bookings/{id}"         orders:delete  DELETE /api/bookings/999999
row "POST /api/bookings/{id}/confirm"   orders:approve POST   "/api/bookings/{booking}/confirm"
echo "--- Products (catalog-api)"
row "GET /api/hotels"                   products:read    GET    /api/hotels
row "POST /api/hotels"                  products:create  POST   /api/hotels '{}'
row "PUT /api/hotels/{id}"              products:update  PUT    /api/hotels/999999 '{}'
row "DELETE /api/hotels/{id}"           products:delete  DELETE /api/hotels/999999
row "POST /api/hotels/{id}/publish"     products:publish POST   /api/hotels/999999/publish
echo "--- Payments (payments-api)"
row "GET /api/payments"                 payments:read    GET  /api/payments
row "POST /api/payments/process"        payments:process POST /api/payments/process '{"bookingId":1,"amount":100}'
row "POST /api/payments/refund"         payments:refund  POST /api/payments/refund '{"paymentId":"00000000-0000-0000-0000-000000000001"}'
echo "403 — доступ заборонено permission-політикою; 2xx / 400 / 404 / 409 — доступ є (далі — бізнес-валідація)."
