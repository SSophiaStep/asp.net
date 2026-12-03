#!/usr/bin/env python3
"""Лаб. 10: dev-JWT для перевірки Gateway у кластері без Auth Service.

Токен у форматі Auth Service (Лаб. 09): HS256, issuer stayhub-auth, audience stayhub-api, 15 хв.
Підписується тим самим ключем, що лежить у Secret gateway-secrets / catalog-secrets.

    export JWT_SECRET='<jwt-secret>'
    TOKEN=$(python3 scripts/dev-token.py guest)       # admin | manager | user | guest
    curl -H "Authorization: Bearer $TOKEN" http://localhost:8080/api/products
"""
import base64, hashlib, hmac, json, os, sys, time, uuid

def b64(data: bytes) -> str:
    return base64.urlsafe_b64encode(data).rstrip(b"=").decode()

role = sys.argv[1] if len(sys.argv) > 1 else "guest"
secret = os.environ.get("JWT_SECRET")
if not secret:
    sys.exit("Set JWT_SECRET")
now = int(time.time())
header = {"alg": "HS256", "typ": "JWT"}
payload = {"sub": str(uuid.uuid4()), "username": f"k8s-{role}", "email": f"{role}@stayhub.local", "role": role,
           "iss": "stayhub-auth", "aud": "stayhub-api", "iat": now, "nbf": now, "exp": now + 900}
signing_input = f"{b64(json.dumps(header).encode())}.{b64(json.dumps(payload).encode())}"
signature = hmac.new(secret.encode(), signing_input.encode(), hashlib.sha256).digest()
print(f"{signing_input}.{b64(signature)}")
