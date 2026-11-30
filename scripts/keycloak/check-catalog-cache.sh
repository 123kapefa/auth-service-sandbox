#!/usr/bin/env bash
# Проверка этапа 13.7 (docs/load-testing.md, ADR 0021): кэш каталога приложений.
#  1. Обращений к Admin API Keycloak на одну проверку доступа для сервиса (/auth/services/users/{id}/access) стало 3 вместо 8: каталог (UUID клиента,
#     роли и права, состав роли) берётся из кэша, пользователь и его роли — каждый раз из Keycloak.
#  2. Изменение каталога через сервис видно сразу, без ожидания срока кэша: право добавили в роль — следующая же проверка его видит (и список ролей в админке тоже);
#     убрали — не видит. Чередуем много раз подряд: при нескольких репликах запросы попадают на разные, и каждая должна увидеть изменение (сброс идёт через Redis).
#     В кластере kind ключи сервисов не настроены (нет разрешения на регистрацию): там проверяется только список ролей в админке — он читает тот же кэш.
# Нужны: стенд, разрешение на регистрацию ключей (scripts/keycloak/registration-token.sh --write-env). Метрики сервиса (порт 9100) — для части 1; нет
# доступа (кластер) — часть 1 пропускается.
# Запуск: scripts/keycloak/check-catalog-cache.sh
set -uo pipefail

# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"

KC="${KC:-http://localhost:${KEYCLOAK_PORT:-8180}}"
TOKEN_URL="$KC/realms/sandbox/protocol/openid-connect/token"
METRICS="${METRICS:-http://127.0.0.1:${AUTH_METRICS_PORT:-9100}}"
CODE=cache-check
PERMISSION=cache.check
APP=sandbox-api

admin_call() {
  local args=(-s -o "$WORK/r.json" -w '%{http_code}' -b "$1" -c "$1" -X "$2")
  [ -n "${4:-}" ] && args+=(-H 'Content-Type: application/json' -d "$4")
  printf '%s ' "$(curl "${args[@]}" "$API$3")"
  python3 -c '
import json,sys
t=open(sys.argv[1]).read().strip(); d=json.loads(t) if t else {}
print(json.dumps(d["result"], ensure_ascii=False) if d.get("result") is not None else (d.get("error") or {}).get("messages", [{}])[0].get("code", ""))' "$WORK/r.json"
}
admin_counter() { # сумма запросов сервиса к Admin API Keycloak (метрика сервиса)
  command curl -s "$METRICS/metrics" | awk '/^auth_keycloak_requests_total\{outcome="[0-9a-z]+",target="admin"\}/ { s += $NF } END { printf "%d\n", s }'
}
cache_counter() { command curl -s "$METRICS/metrics" | awk -v r="$1" '$0 ~ "^auth_catalog_cache_total\\{result=\"" r "\"\\}" { printf "%d\n", $NF }'; }

require_service
ADMIN="$WORK/admin"; : > "$ADMIN"
cleanup() {
  local jar="$WORK/cleanup"; : > "$jar"
  if [ "$(login "$jar" /me/ 1234567890)" = /me/ ]; then
    # Роль customer — как была; право и ключ — удалить.
    if [ -n "${ORIGINAL:-}" ]; then admin_call "$jar" PUT "/auth/admin/apps/$APP/roles/customer" "$ORIGINAL" > /dev/null; fi
    admin_call "$jar" DELETE "/auth/admin/apps/$APP/permissions/$PERMISSION" > /dev/null
    admin_call "$jar" DELETE "/auth/admin/services/$CODE" > /dev/null
  fi
  rm -rf "$WORK"
}
trap cleanup EXIT

echo "1. Подготовка: ключ сервиса и покупатель"
check "админ проекта вошёл" "$(login "$ADMIN" /me/ 1234567890)" /me/
admin_call "$ADMIN" DELETE "/auth/admin/services/$CODE" > /dev/null
BODY="{\"code\":\"$CODE\",\"name\":\"Проверка кэша каталога\",\"permissions\":[\"service.access.check\"]}"
R=$(admin_call "$ADMIN" POST /auth/admin/services "$BODY")
SERVICE_TOKEN=""
if [ "$(echo "$R" | cut -d' ' -f1)" = 200 ]; then
  ok "ключ выдан"
  SECRET=$(python3 -c 'import json,sys; print(json.loads(sys.argv[1].split(" ",1)[1])["clientSecret"])' "$R")
  SERVICE_TOKEN=$(command curl -s -d grant_type=client_credentials -d "client_id=service-$CODE" --data-urlencode "client_secret=$SECRET" "$TOKEN_URL" | python3 -c 'import json,sys; print(json.load(sys.stdin)["access_token"])')
else
  echo "    ключи сервисов не настроены ($R): проверка доступа для сервисов пропущена, остаётся список ролей в админке"
fi
USER_ID=$(admin_call "$ADMIN" GET "/auth/admin/users?search=79990000001" | python3 -c 'import json,sys; print(json.loads(sys.stdin.read().split(" ",1)[1])["items"][0]["id"])')
# allowed <право> — разрешено ли покупателю право сейчас (True/False)
allowed() {
  command curl -s -H "Authorization: Bearer $SERVICE_TOKEN" "$API/auth/services/users/$USER_ID/access?permission=$1&app=$APP" |
    python3 -c 'import json,sys; print(json.load(sys.stdin)["result"]["allowed"])' 2> /dev/null
}
[ -z "$SERVICE_TOKEN" ] || check "проверка доступа работает: profile.view у покупателя есть" "$(allowed profile.view)" True
# listed <право> — есть ли право в составе роли customer по списку ролей админки (читает тот же кэш каталога)
listed() {
  admin_call "$ADMIN" GET "/auth/admin/apps/$APP/roles" |
    python3 -c 'import json,sys; roles=json.loads(sys.stdin.read().split(" ",1)[1]); print(any(r["name"]=="customer" and "'$1'" in r["permissions"] for r in roles))'
}

echo "2. Обращений к Keycloak на одну проверку доступа"
if [ -n "$SERVICE_TOKEN" ] && [ "$(command curl -s -o /dev/null -w '%{http_code}' "$METRICS/metrics")" = 200 ]; then
  for _ in $(seq 5); do allowed profile.view > /dev/null; done # прогрев кэша
  BEFORE=$(admin_counter); HITS_BEFORE=$(cache_counter hit); N=100
  for _ in $(seq $N); do allowed profile.view > /dev/null; done
  PER_CHECK=$(python3 -c 'import sys; print(round((int(sys.argv[1]) - int(sys.argv[2])) / int(sys.argv[3]), 2))' "$(admin_counter)" "$BEFORE" $N)
  echo "    на одну проверку: $PER_CHECK обращений к Admin API (было 8)"
  check "не больше 3 обращений на проверку (пользователь и две выборки его ролей)" "$(python3 -c 'import sys; print("да" if float(sys.argv[1]) <= 3.2 else "нет")' "$PER_CHECK")" да
  check "каталог берётся из кэша (попаданий больше, чем проверок × 2)" "$(python3 -c 'import sys; print("да" if int(sys.argv[1]) - int(sys.argv[2]) >= 2 * int(sys.argv[3]) else "нет")' "$(cache_counter hit)" "$HITS_BEFORE" $N)" да
else
  echo "    метрики сервиса или ключ сервиса недоступны (кластер): часть пропущена"
fi

echo "3. Изменение каталога через сервис видно сразу"
ROLES=$(admin_call "$ADMIN" GET "/auth/admin/apps/$APP/roles")
ORIGINAL=$(python3 -c '
import json,sys
roles=json.loads(sys.argv[1].split(" ",1)[1])
customer=[r for r in roles if r["name"]=="customer"][0]
print(json.dumps({"description": customer.get("description"), "permissions": customer["permissions"]}, ensure_ascii=False))' "$ROLES")
[ -n "$ORIGINAL" ] || { echo "Нет роли customer в $APP — проверять нечего"; exit 1; }
WITH=$(python3 -c 'import json,sys; o=json.loads(sys.argv[1]); o["permissions"]=sorted(set(o["permissions"])|{"'$PERMISSION'"}); print(json.dumps(o, ensure_ascii=False))' "$ORIGINAL")
admin_call "$ADMIN" POST "/auth/admin/apps/$APP/permissions" "{\"name\":\"$PERMISSION\"}" > /dev/null
check "новое право в роли customer не выдано" "$(listed "$PERMISSION")" False
SEEN=""; SEEN_ACCESS=""
for round in 1 2 3 4 5 6 7 8 9 10; do
  admin_call "$ADMIN" PUT "/auth/admin/apps/$APP/roles/customer" "$WITH" > /dev/null
  a=$(listed "$PERMISSION")                                            # сразу после записи, без ожидания
  [ -z "$SERVICE_TOKEN" ] || a_access=$(allowed "$PERMISSION")
  admin_call "$ADMIN" PUT "/auth/admin/apps/$APP/roles/customer" "$ORIGINAL" > /dev/null
  b=$(listed "$PERMISSION")
  [ -z "$SERVICE_TOKEN" ] || b_access=$(allowed "$PERMISSION")
  SEEN="$SEEN$a/$b "
  [ -z "$SERVICE_TOKEN" ] || SEEN_ACCESS="$SEEN_ACCESS${a_access:-}/${b_access:-} "
done
EXPECTED=$(printf 'True/False %.0s' $(seq 10))
check "список ролей, 10 раз подряд: добавили право — сразу видно, убрали — сразу не видно" "$SEEN" "$EXPECTED"
[ -z "$SERVICE_TOKEN" ] || check "проверка доступа для сервисов, 10 раз подряд: то же" "$SEEN_ACCESS" "$EXPECTED"

summary
