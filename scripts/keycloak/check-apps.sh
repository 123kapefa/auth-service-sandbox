#!/usr/bin/env bash
# Проверка 16.1.2 (ADR 0036): приложения проекта из админки — создать, сменить адреса возврата, список — без доступа к серверу.
# Что проверяется на настоящем Keycloak с плагином platform-apps: создали приложение — в него можно войти (PKCE, токен для приложения),
# роли и права настраиваются через сервис; создавать может только админ проекта и только со свежим входом (step-up: без него 401, после
# повторного входа — работает); опасные адреса, зарезервированные и повторные коды отклоняются; изменения — в журнале. В конце
# созданное удаляется, срок свежего входа возвращается к пяти минутам.
# Срок «свежего» входа на время проверки — 2 минуты (StepUp__RecentMinutes через AUTH_STEP_UP_MINUTES): токен состарить подменой нельзя,
# поэтому проверка ждёт; запас в две минуты — чтобы медленный стенд не состарил вход посреди проверок. Перед разделом про свежий вход админ входит заново.
# Запуск: стенд поднят (docker compose up -d --build --wait), затем
#   scripts/keycloak/check-apps.sh
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
KC="${KC:-http://localhost:${KEYCLOAK_PORT:-8180}}"
REALM=sandbox
APP=chk-apps
APP_PLUGIN="$KC/realms/$REALM/platform-apps"
RETURN=http://localhost:5999
STEP_UP_MINUTES=2
ADMIN_PHONE=1234567890
MANAGER_PHONE=0987654321

# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"
cd "$ROOT" || exit 1

MASTER=$(master_token)
# kc_admin <curl-аргументы> — Admin API мастер-админкой (токен живёт минуту, а проверка ждёт дольше — берём новый на каждый вызов)
kc_admin() { curl -s -H "Authorization: Bearer $(master_token)" -H 'Content-Type: application/json' "$@"; }
# api <jar> <метод> <путь> [тело] — печатает «<код> <код ошибки или result>»
api() {
  curl -s -o "$WORK/r.json" -w '%{http_code}' -b "$1" -X "$2" -H 'Content-Type: application/json' ${4:+-d "$4"} "$API$3"
  printf ' '
  python3 -c '
import json,sys
try: d=json.load(open(sys.argv[1]))
except Exception: print("—"); sys.exit()
print(d["error"]["messages"][0]["code"] if d.get("error") else json.dumps(d["result"], ensure_ascii=False, sort_keys=True))' "$WORK/r.json"
}
# jq_py <python-выражение над r> — разбор $WORK/r.json
jq_py() { python3 -c "import json; r=json.load(open('$WORK/r.json')); print($1)"; }
# kc_client <clientId> <python-выражение над c> — клиент realm из Admin API (пусто — клиента нет)
kc_client() {
  kc_admin "$KC/admin/realms/$REALM/clients?clientId=$1" | python3 -c "
import json,sys
l=json.load(sys.stdin)
c=l[0] if l else None
print($2 if c else '')"
}

remove_app() {
  local id
  for client in "$APP" "$APP-web"; do
    id=$(kc_client "$client" 'c["id"]')
    [ -z "$id" ] || kc_admin -X DELETE -o /dev/null "$KC/admin/realms/$REALM/clients/$id"
  done
  id=$(kc_admin "$KC/admin/realms/$REALM/client-scopes" | python3 -c "
import json,sys
print(next((s['id'] for s in json.load(sys.stdin) if s['name']=='$APP-contract'), ''))")
  [ -z "$id" ] || kc_admin -X DELETE -o /dev/null "$KC/admin/realms/$REALM/client-scopes/$id"
}
restore() {
  remove_app
  AUTH_STEP_UP_MINUTES= docker compose --project-directory "$ROOT" up -d --no-build --force-recreate --wait auth-service > /dev/null 2>&1
  rm -rf "$WORK"
}
trap restore EXIT
remove_app # хвосты прошлого прогона

# Срок свежего входа — две минуты на время проверки.
AUTH_STEP_UP_MINUTES=$STEP_UP_MINUTES docker compose --project-directory "$ROOT" up -d --no-build --force-recreate --wait auth-service > /dev/null 2>&1
require_service

ADMIN="$WORK/admin"; : > "$ADMIN"
MANAGER="$WORK/manager"; : > "$MANAGER"
ANON="$WORK/anon"; : > "$ANON"
login "$ADMIN" /admin/ "$ADMIN_PHONE" > /dev/null
login "$MANAGER" /admin/ "$MANAGER_PHONE" > /dev/null

echo "1. Устройство прав"
check "в «кто я» у админа проекта — право apps.manage" \
  "$(curl -s -b "$ADMIN" "$API/auth/admin/me" | python3 -c 'import json,sys; print("apps.manage" in json.load(sys.stdin)["result"]["permissions"])')" True
check "право требует свежего входа: у роли apps.manage атрибут stepUp=recent" \
  "$(kc_admin "$KC/admin/realms/$REALM/clients?clientId=sandbox-api" | python3 -c 'import json,sys; print(json.load(sys.stdin)[0]["id"])' \
    | xargs -I{} curl -s -H "Authorization: Bearer $(master_token)" "$KC/admin/realms/$REALM/clients/{}/roles/apps.manage" \
    | python3 -c 'import json,sys; print(json.load(sys.stdin)["attributes"].get("stepUp"))')" "['recent']"
check "у служебной учётки сервиса — роль manage-apps, а не общие права на клиентов и realm" \
  "$(kc_admin "$KC/admin/realms/$REALM/users?username=service-account-sandbox-bff&exact=true" \
    | python3 -c 'import json,sys; print(json.load(sys.stdin)[0]["id"])' \
    | xargs -I{} curl -s -H "Authorization: Bearer $(master_token)" "$KC/admin/realms/$REALM/users/{}/role-mappings" \
    | python3 -c 'import json,sys; r=json.load(sys.stdin); m=[x["name"] for x in r["clientMappings"]["realm-management"]["mappings"]]; print("manage-apps" in [x["name"] for x in r.get("realmMappings",[])], "manage-clients" in m, "manage-realm" in m)')" \
  "True False False"
check "плагин: без токена — 401" "$(curl -s -o /dev/null -w '%{http_code}' "$APP_PLUGIN/apps")" 401
check "плагин: токеном мастер-админки (другой realm) — 401" \
  "$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $MASTER" "$APP_PLUGIN/apps")" 401
check "менеджеру — нет (список)" "$(api "$MANAGER" GET /auth/admin/apps | cut -d' ' -f1)" 403
check "менеджеру — нет (создать)" "$(api "$MANAGER" POST /auth/admin/apps '{"code":"chk-manager","name":"X"}' | cut -d' ' -f1)" 403
check "менеджеру — нет (адреса)" "$(api "$MANAGER" PUT /auth/admin/apps/sandbox-api/web '{"webUrls":["https://a.example.com"]}' | cut -d' ' -f1)" 403
check "без входа — 401" "$(api "$ANON" GET /auth/admin/apps | cut -d' ' -f1)" 401

echo "2. Создать приложение"
CREATE="{\"code\":\"$APP\",\"name\":\"Проверка приложений\",\"defaultRole\":\"employee\",\"webUrls\":[\"https://$APP.example.com\",\"$RETURN\"]}"
check "создано: код, название, роль, адреса" \
  "$(api "$ADMIN" POST /auth/admin/apps "$CREATE" | python3 -c 'import sys,json; c,r=sys.stdin.read().split(" ",1); r=json.loads(r); print(c, r["code"], r["name"], r["defaultRole"], sorted(r["webUrls"]))')" \
  "200 $APP Проверка приложений employee ['http://localhost:5999', 'https://$APP.example.com']"
check "в списке приложений есть" "$(api "$ADMIN" GET /auth/admin/apps | python3 -c 'import sys,json; c,r=sys.stdin.read().split(" ",1); print(c, [a["code"] for a in json.loads(r)].count("'"$APP"'"))')" "200 1"
check "в Keycloak: клиент приложения без входа напрямую (bearer-only), с ролями access-denied и employee" \
  "$(kc_client "$APP" 'c["bearerOnly"]') $(kc_admin "$KC/admin/realms/$REALM/clients/$(kc_client "$APP" 'c["id"]')/roles" | python3 -c 'import json,sys; print(sorted(r["name"] for r in json.load(sys.stdin)))')" \
  "True ['access-denied', 'employee']"
check "в Keycloak: клиент входа с PKCE S256, только публичный, адреса возврата — как заданы" \
  "$(kc_client "$APP-web" '(c["publicClient"], c["attributes"].get("pkce.code.challenge.method"), sorted(c["redirectUris"]))')" \
  "(True, 'S256', ['$RETURN/*', 'https://$APP.example.com/*'])"
check "в Keycloak: область токена приложения с четырьмя обработчиками" \
  "$(kc_admin "$KC/admin/realms/$REALM/client-scopes" | python3 -c "
import json,sys
s=next((x for x in json.load(sys.stdin) if x['name']=='$APP-contract'), None)
print(len(s['protocolMappers']) if s else 'нет области')")" 4
check "роль по умолчанию выдаётся каждому вошедшему (в составе роли по умолчанию realm)" \
  "$(kc_admin "$KC/admin/realms/$REALM/roles/default-roles-$REALM/composites" | python3 -c 'import json,sys; print(any(r["name"]=="employee" and r.get("clientRole") for r in json.load(sys.stdin)))')" True

echo "3. В новое приложение можно войти, роли и права настраиваются через сервис"
# Authorization Code + PKCE на клиенте входа нового приложения (как делает приложение проекта), вход паролем.
PAIR=$(python3 -c 'import secrets,hashlib,base64; v=secrets.token_urlsafe(48); print(v, base64.urlsafe_b64encode(hashlib.sha256(v.encode()).digest()).rstrip(b"=").decode())')
VERIFIER=${PAIR% *}
JAR="$WORK/app"; : > "$JAR"
curl -s -o "$WORK/page.html" -D "$WORK/h" -b "$JAR" -c "$JAR" -G "$KC/realms/$REALM/protocol/openid-connect/auth" \
  --data-urlencode "client_id=$APP-web" --data-urlencode response_type=code --data-urlencode scope=openid \
  --data-urlencode "redirect_uri=$RETURN/" --data-urlencode state=check --data-urlencode "code_challenge=${PAIR#* }" \
  --data-urlencode code_challenge_method=S256 --data-urlencode "platform_app=$APP"
curl -s -o "$WORK/page.html" -D "$WORK/h" -b "$JAR" -c "$JAR" --data-urlencode "username=$ADMIN_PHONE" --data-urlencode "password=$PASSWORD" "$(form_action "$WORK/page.html")"
BACK=$(header "$WORK/h" location)
CODE=$(python3 -c 'import sys; from urllib.parse import urlparse, parse_qs; print(parse_qs(urlparse(sys.argv[1]).query).get("code", [""])[0])' "$BACK")
check "вход прошёл, вернули на адрес приложения" "$(starts "$BACK" "$RETURN/")" "$RETURN/"
TOKEN=$(curl -s -H "Origin: $RETURN" -d grant_type=authorization_code -d "client_id=$APP-web" -d "code=$CODE" \
  --data-urlencode "redirect_uri=$RETURN/" --data-urlencode "code_verifier=$VERIFIER" "$KC/realms/$REALM/protocol/openid-connect/token" \
  | python3 -c 'import json,sys; print(json.load(sys.stdin).get("access_token", ""))')
check "токен выдан для приложения (аудитория — его код)" \
  "$(python3 -c 'import sys,json,base64; p=sys.argv[1].split(".")[1]; p+="="*(-len(p)%4); a=json.loads(base64.urlsafe_b64decode(p)).get("aud"); print(sys.argv[2] in (a if isinstance(a,list) else [a]))' "$TOKEN" "$APP" 2>&1)" True
check "каталог приложения виден в админке: роль employee (access-denied — служебная, в каталоге не показывается)" \
  "$(api "$ADMIN" GET "/auth/admin/apps/$APP/roles" | python3 -c 'import sys,json; c,r=sys.stdin.read().split(" ",1); print(c, sorted(x["name"] for x in json.loads(r)))')" \
  "200 ['employee']"
check "своя роль создаётся через сервис (права сервиса на роли нового приложения)" \
  "$(api "$ADMIN" POST "/auth/admin/apps/$APP/roles" '{"name":"chief","description":"Старший","permissions":[]}' | cut -d' ' -f1)" 200
check "сервис не вышел за пределы: чужое приложение (realm-management) ему недоступно" \
  "$(curl -s -o /dev/null -w '%{http_code}' -b "$ADMIN" "$API/auth/admin/apps/realm-management/roles")" 404

echo "4. Сменить адреса возврата"
check "адреса заменены целиком" \
  "$(api "$ADMIN" PUT "/auth/admin/apps/$APP/web" "{\"webUrls\":[\"https://new.$APP.example.com\"]}" | python3 -c 'import sys,json; c,r=sys.stdin.read().split(" ",1); print(c, json.loads(r)["webUrls"])')" \
  "200 ['https://new.$APP.example.com']"
check "в Keycloak — новые адреса возврата и источники (CORS), старых нет" \
  "$(kc_client "$APP-web" '(sorted(c["redirectUris"]), sorted(c["webOrigins"]))')" \
  "(['https://new.$APP.example.com/*'], ['https://new.$APP.example.com'])"
check "старый адрес больше не принимается для входа" \
  "$(curl -s -o /dev/null -w '%{http_code}' -G "$KC/realms/$REALM/protocol/openid-connect/auth" --data-urlencode "client_id=$APP-web" --data-urlencode response_type=code --data-urlencode "redirect_uri=$RETURN/" --data-urlencode scope=openid --data-urlencode "code_challenge=${PAIR#* }" --data-urlencode code_challenge_method=S256)" 400

echo "5. Опасное и повторное отклоняется, ничего не создаётся"
bad_create() { api "$ADMIN" POST /auth/admin/apps "{\"code\":\"$1\",\"name\":\"X\",\"webUrls\":$2}"; }
check "повтор кода — 409" "$(api "$ADMIN" POST /auth/admin/apps "$CREATE" | cut -d' ' -f1-2)" "409 projectApps.exists"
check "занятое имя чужого клиента (auth-api) — 400, зарезервировано" "$(api "$ADMIN" POST /auth/admin/apps '{"code":"auth-api","name":"X"}' | cut -d' ' -f1-2)" "400 projectApps.invalid"
check "зарезервированный код account — 400" "$(api "$ADMIN" POST /auth/admin/apps '{"code":"account","name":"X"}' | cut -d' ' -f1-2)" "400 projectApps.invalid"
check "код с суффиксом -web — 400" "$(api "$ADMIN" POST /auth/admin/apps '{"code":"shop-web","name":"X"}' | cut -d' ' -f1-2)" "400 projectApps.invalid"
check "заглавные в коде — 400 до плагина" "$(api "$ADMIN" POST /auth/admin/apps '{"code":"Shop","name":"X"}' | cut -d' ' -f1-2)" "400 invalid.format"
check "адрес по http не на localhost — 400" "$(bad_create chk-bad '["http://evil.example.com"]' | cut -d' ' -f1-2)" "400 projectApps.invalid"
check "адрес с подстановкой * — 400" "$(bad_create chk-bad '["https://*.example.com"]' | cut -d' ' -f1-2)" "400 projectApps.invalid"
check "адрес с путём — 400" "$(bad_create chk-bad '["https://example.com/app"]' | cut -d' ' -f1-2)" "400 projectApps.invalid"
check "адрес с логином — 400" "$(bad_create chk-bad '["https://user@example.com"]' | cut -d' ' -f1-2)" "400 projectApps.invalid"
check "шесть адресов — 400" "$(bad_create chk-bad '["https://a.io","https://b.io","https://c.io","https://d.io","https://e.io","https://f.io"]' | cut -d' ' -f1-2)" "400 projectApps.too_many_urls"
check "смена адресов: пустой список — 400" "$(api "$ADMIN" PUT "/auth/admin/apps/$APP/web" '{"webUrls":[]}' | cut -d' ' -f1-2)" "400 value.is.required"
check "смена адресов: опасный адрес — 400, прежние остались" \
  "$(api "$ADMIN" PUT "/auth/admin/apps/$APP/web" '{"webUrls":["http://evil.example.com"]}' | cut -d' ' -f1-2) $(kc_client "$APP-web" 'sorted(c["redirectUris"])')" \
  "400 projectApps.invalid ['https://new.$APP.example.com/*']"
check "смена адресов у несуществующего приложения — 404" "$(api "$ADMIN" PUT /auth/admin/apps/ghost-app/web '{"webUrls":["https://a.example.com"]}' | cut -d' ' -f1)" 404
check "после отказов не осталось недосозданного: нет клиентов chk-bad" "$(kc_client chk-bad 'c["id"]')|$(kc_client chk-bad-web 'c["id"]')" "|"

echo "6. Журнал"
check "создание и смена адресов — в журнале (кто, код приложения, адреса)" \
  "$(curl -s -b "$ADMIN" "$API/auth/admin/audit?pageSize=50" | python3 -c '
import json,sys
items=json.load(sys.stdin)["result"]["items"]
mine=[i for i in items if i["objectName"]=="'"$APP"'"]
actions=sorted(set(i["action"] for i in mine))
created=next(i for i in mine if i["action"]=="ProjectAppCreated")
print(actions, bool(created["actorId"]), "https://'"$APP"'.example.com" in json.dumps(created["changes"]))')" \
  "['ProjectAppCreated', 'ProjectAppWebChanged'] True True"
check "в записях журнала по приложению нет ничего секретного: ни секретов, ни токенов" \
  "$(curl -s -b "$ADMIN" "$API/auth/admin/audit?pageSize=50" | python3 -c '
import json,sys
mine=[i for i in json.load(sys.stdin)["result"]["items"] if i["objectName"]=="'"$APP"'"]
t=json.dumps(mine).lower()
print(len(mine) > 0 and ("secret" in t or "bearer" in t or "token" in t))')" False

echo "7. Свежий вход (step-up): без него 401, после повторного входа работает"
# Свежий вход прямо сейчас: срок считается от него.
login "$ADMIN" "/admin/&reauth=true" "$ADMIN_PHONE" > /dev/null
AUTH1=$(date +%s)
check "свежий вход — создание и смена адресов работают" "$(api "$ADMIN" PUT "/auth/admin/apps/$APP/web" "{\"webUrls\":[\"https://fresh.$APP.example.com\"]}" | cut -d' ' -f1)" 200
echo "  … ждём, пока вход перестанет быть свежим ($STEP_UP_MINUTES мин)"
while [ $(( $(date +%s) - AUTH1 )) -le $(( STEP_UP_MINUTES * 60 + 2 )) ]; do sleep 2; done
check "вход состарился — 401 auth.step_up_required" "$(api "$ADMIN" PUT "/auth/admin/apps/$APP/web" "{\"webUrls\":[\"https://stale.$APP.example.com\"]}" | cut -d' ' -f1-2)" "401 auth.step_up_required"
check "и список тоже (право одно на всё)" "$(api "$ADMIN" GET /auth/admin/apps | cut -d' ' -f1-2)" "401 auth.step_up_required"
check "ничего не изменилось" "$(kc_client "$APP-web" 'sorted(c["redirectUris"])')" "['https://fresh.$APP.example.com/*']"
login "$ADMIN" "/admin/&reauth=true" "$ADMIN_PHONE" > /dev/null
check "после повторного входа — работает" "$(api "$ADMIN" PUT "/auth/admin/apps/$APP/web" "{\"webUrls\":[\"https://again.$APP.example.com\"]}" | cut -d' ' -f1)" 200

summary
