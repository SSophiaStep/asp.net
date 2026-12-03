#!/usr/bin/env python3
"""Лаб. 10: секрети для aspirate-output — поза репозиторієм.

aspirate 9 кладе значення згенерованих параметрів-секретів (Jwt__SecretKey, паролі ...) у configMapGenerator як
відкритий текст, а рядки підключення — у secretGenerator (файли .<resource>.secrets, які пише лише `aspirate apply`).
Скрипт:
  1) прибирає з configMapGenerator.literals усі змінні, що посилаються на параметр-секрет або рядок підключення;
  2) для кожного ресурсу пише .<resource>.secrets (gitignored) з цими змінними, обчисленими з Aspire-маніфесту
     (aspirate-output/aspire-manifest.json) і значень параметрів;
  3) додає liveness / readiness probes до Deployment проєктів, Keycloak запускає в dev-режимі;
  4) значення параметрів бере зі змінних оточення (JWT_SECRET, SQL_PASSWORD, ...) або генерує один раз і зберігає
     в aspirate-output/.parameters.secrets (gitignored), щоб повторні запуски давали ті самі паролі.

    python3 scripts/aspirate-secrets.py            # після aspirate generate
    kubectl apply -k aspirate-output
"""
import json, os, re, secrets, string, sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "aspirate-output"
MANIFEST = OUT / "aspire-manifest.json"
PARAMS_FILE = OUT / ".parameters.secrets"
EXPR = re.compile(r"\{([^{}]+)\}")

resources = json.loads(MANIFEST.read_text(encoding="utf-8"))["resources"]

# ---------- параметри-секрети
stored = {}
if PARAMS_FILE.exists():
    for line in PARAMS_FILE.read_text().splitlines():
        if "=" in line:
            k, v = line.split("=", 1)
            stored[k] = v

def generate(spec):
    gen = (spec or {}).get("generate", {})
    length = max(gen.get("minLength", 22), 16)
    alphabet = string.ascii_letters + string.digits
    value = [secrets.choice(string.ascii_lowercase), secrets.choice(string.ascii_uppercase), secrets.choice(string.digits)]
    if gen.get("special", True) is not False and gen.get("minSpecial", 0) > 0:
        value.append(secrets.choice("!#%_-"))
    value += [secrets.choice(alphabet) for _ in range(length - len(value))]
    secrets.SystemRandom().shuffle(value)
    return "".join(value)

params = {}
for name, r in resources.items():
    if r.get("type") != "parameter.v0":
        continue
    inp = r.get("inputs", {}).get("value", {})
    env_name = name.upper().replace("-", "_")
    value = os.environ.get(env_name) or stored.get(name)
    if value is None:
        if not inp.get("default"):
            sys.exit(f"Parameter '{name}' has no default: set environment variable {env_name}")
        value = generate(inp["default"])
    params[name] = {"value": value, "secret": bool(inp.get("secret"))}
PARAMS_FILE.write_text("".join(f"{k}={v['value']}\n" for k, v in params.items()))

# ---------- обчислення виразів маніфесту
def binding(res, bname, prop):
    b = resources[res].get("bindings", {}).get(bname, {})
    port = b.get("targetPort") or b.get("port") or 8080
    if prop == "host": return res
    if prop in ("port", "targetPort"): return str(port)
    if prop == "url": return f"{b.get('scheme', 'http')}://{res}:{port}"
    raise ValueError(f"{res}.bindings.{bname}.{prop}")

def resolve(text):
    def one(m):
        parts = m.group(1).split(".")
        res = parts[0]
        if parts[1] == "value":
            return params[res]["value"]
        if parts[1] == "connectionString":
            return resolve(resources[res]["connectionString"])
        if parts[1] == "bindings":
            return binding(res, parts[2], parts[3])
        raise ValueError(m.group(0))
    return EXPR.sub(one, text)

def is_secret(text):
    for m in EXPR.finditer(text):
        parts = m.group(1).split(".")
        if parts[1] == "connectionString":
            return True
        if parts[1] == "value" and params.get(parts[0], {}).get("secret"):
            return True
    return False

# ---------- обробка aspirate-output/<resource>/kustomization.yaml
changed = 0
for name, r in resources.items():
    kustomization = OUT / name / "kustomization.yaml"
    if not kustomization.exists():
        continue
    secret_env = {k: resolve(v) for k, v in (r.get("env") or {}).items() if is_secret(str(v))}
    if not secret_env:
        continue
    text = kustomization.read_text()
    # 1) прибрати відкриті значення з configMapGenerator.literals
    lines = [l for l in text.splitlines() if not any(re.match(rf"\s+- {re.escape(k)}=", l) for k in secret_env)]
    text = "\n".join(lines) + "\n"
    # 2) secretGenerator → .<name>.secrets
    if "secretGenerator:" not in text:
        text += f"\nsecretGenerator:\n- name: {name}-secrets\n  envs:\n  - .{name}.secrets\n"
    kustomization.write_text(text)
    (OUT / name / f".{name}.secrets").write_text("".join(f"{k}={v}\n" for k, v in secret_env.items()))
    # deployment / statefulset має посилатися на Secret
    for manifest in (OUT / name).glob("*.yaml"):
        body = manifest.read_text()
        m = re.search(rf"\n( +)- configMapRef:\n( +)name: {re.escape(name)}-env\n", body)
        if manifest.name != "kustomization.yaml" and m and f"name: {name}-secrets" not in body:
            item, key = m.group(1), m.group(2)        # відступи як у згенерованому файлі
            body = body.replace(m.group(0), m.group(0) + f"{item}- secretRef:\n{key}name: {name}-secrets\n", 1)
            manifest.write_text(body)
    changed += 1
    print(f"{name}: {len(secret_env)} secret env -> .{name}.secrets")

# ---------- probes для проєктів (/health/live, /health/ready — Лаб. 07) і Keycloak у dev-режимі (HTTP без hostname/TLS)
PROBES = """        livenessProbe:
          httpGet: { path: /health/live, port: http }
          initialDelaySeconds: 10
          periodSeconds: 10
        readinessProbe:
          httpGet: { path: /health/ready, port: http }
          initialDelaySeconds: 10
          periodSeconds: 10
          timeoutSeconds: 6
"""
for name, r in resources.items():
    deployment = OUT / name / "deployment.yaml"
    if r.get("type", "").startswith("project") and deployment.exists():
        body = deployment.read_text()
        if "livenessProbe" not in body:
            deployment.write_text(body.replace("        envFrom:\n", PROBES + "        envFrom:\n", 1))
keycloak = OUT / "keycloak" / "statefulset.yaml"
if keycloak.exists():
    keycloak.write_text(keycloak.read_text().replace("- 'start'\n", "- 'start-dev'\n"))

print(f"Done: {changed} resources; parameter values in {PARAMS_FILE.relative_to(ROOT)} (gitignored)")
