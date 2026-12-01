#!/usr/bin/env bash
# Проверка примера «Существующий проект» (docs/embedding-guide.md, «Пример: education-platform»): education-platform на сервисе входа —
# realm education, ключи всех сервисов проекта, структура токенов, вход PKCE, вызовы настоящих сервисов, события (профиль по user.created/user.blocked),
# полный вход фронтенда в Chrome; трения — docs/tech/pitfalls.md.
# Запуск: стенд песочницы поднят (docker compose up -d --build --wait), затем
#   scripts/keycloak/check-education-platform.sh
# SKIP_SETUP=1 — realm уже создан (apply.sh уже запускался).
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
export API="${EDUCATION_API:-http://localhost:8083}"
KC="${KC:-http://localhost:${KEYCLOAK_PORT:-8180}}"
REALM=education
ADMIN_PHONE="${ADMIN_PHONE:-79990000001}"

# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"
cd "$ROOT" || exit 1

if [ -z "${SKIP_SETUP:-}" ]; then
  echo "0. Realm и ключи: samples/education/apply.sh"
  samples/education/apply.sh > "$WORK/setup.log" 2>&1
  RC=$?
  check "realm education создан, ключи выданы" "$RC $(grep -o '^Готово. Realm «education»' "$WORK/setup.log" | head -1)" "0 Готово. Realm «education»"
fi

echo "1. Realm и приложения"
MASTER=$(master_token)
check "realm education существует" \
  "$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $MASTER" "$KC/admin/realms/$REALM")" 200
check "клиент education существует" \
  "$(curl -s -H "Authorization: Bearer $MASTER" "$KC/admin/realms/$REALM/clients?clientId=education" |
     python3 -c 'import json,sys; cs=json.load(sys.stdin); print(len(cs) > 0)')" True
check "клиент education-web — публичный PKCE, возврат на localhost:3000 и на nginx проекта (http://localhost)" \
  "$(curl -s -H "Authorization: Bearer $MASTER" "$KC/admin/realms/$REALM/clients?clientId=education-web" |
     python3 -c 'import json,sys; c=json.load(sys.stdin)[0]; u=c.get("redirectUris",[]); print(c["publicClient"], "http://localhost:3000/*" in u, "http://localhost/*" in u)')" "True True True"
check "клиент tags существует" \
  "$(curl -s -H "Authorization: Bearer $MASTER" "$KC/admin/realms/$REALM/clients?clientId=tags" |
     python3 -c 'import json,sys; cs=json.load(sys.stdin); print(len(cs) > 0)')" True
check "клиенты ключей зарегистрированы — по одному на каждый из двенадцати сервисов" \
  "$(curl -s -H "Authorization: Bearer $MASTER" "$KC/admin/realms/$REALM/clients" |
     python3 -c 'import json,sys; cs=[c["clientId"] for c in json.load(sys.stdin) if c["clientId"].startswith("service-")]; print(" ".join(sorted(cs)))')" "service-access service-comment service-content service-file service-material service-notification service-progress service-review service-search service-tag service-telegram service-trainer"

echo "2. Токен ключа tag-service"
TAG_SECRET=$(cat "$ROOT/samples/education/.secrets/tag.key" 2>/dev/null || { echo "✗ нет .secrets/tag.key"; exit 1; })
TAG_TOKEN=$(curl -s -d grant_type=client_credentials -d client_id=service-tag -d "client_secret=$TAG_SECRET" \
  "$KC/realms/$REALM/protocol/openid-connect/token" | python3 -c 'import json,sys; print(json.load(sys.stdin).get("access_token",""))')
check "получен access_token" "$([ -n "$TAG_TOKEN" ] && echo да)" да
[ -z "$TAG_TOKEN" ] && { echo "✗ токен ключа tag-service пуст — проверки claims пропущены"; summary; exit 1; }
check "iss — realm education" \
  "$(python3 -c 'import json,base64,sys; p=sys.argv[1].split(".")[1]; p+="="*(4-len(p)%4); print(json.loads(base64.urlsafe_b64decode(p))["iss"].split("/")[-1])' "$TAG_TOKEN")" education
check "claim client_id = service-tag (сервисный токен, не пользовательский)" \
  "$(python3 -c 'import json,base64,sys; p=sys.argv[1].split(".")[1]; p+="="*(4-len(p)%4); print(json.loads(base64.urlsafe_b64decode(p)).get("client_id",""))' "$TAG_TOKEN")" service-tag
check "claim aud содержит auth-api (доступ к сервису входа проекта)" \
  "$(python3 -c '
import json,base64,sys
p=sys.argv[1].split(".")[1]; p+="="*(4-len(p)%4)
payload=json.loads(base64.urlsafe_b64decode(p))
aud=payload.get("aud"); aud=aud if isinstance(aud,list) else [aud]
print("auth-api" in aud)' "$TAG_TOKEN")" True

check "токен ключа tag-service содержит claim role: platform-service (трение №13 — маппер)" \
  "$(python3 -c '
import json,base64,sys
p=sys.argv[1].split(".")[1]; p+="="*(4-len(p)%4)
payload=json.loads(base64.urlsafe_b64decode(p))
roles=payload.get("role",[])
roles=roles if isinstance(roles,list) else [roles]
print("platform-service" in roles)' "$TAG_TOKEN")" True

echo "3. Токен ключа content-service"
CONTENT_SECRET=$(cat "$ROOT/samples/education/.secrets/content.key" 2>/dev/null || { echo "✗ нет .secrets/content.key"; exit 1; })
CONTENT_TOKEN=$(curl -s -d grant_type=client_credentials -d client_id=service-content -d "client_secret=$CONTENT_SECRET" \
  "$KC/realms/$REALM/protocol/openid-connect/token" | python3 -c 'import json,sys; print(json.load(sys.stdin).get("access_token",""))')
check "получен access_token content-service" "$([ -n "$CONTENT_TOKEN" ] && echo да)" да
[ -z "$CONTENT_TOKEN" ] && { echo "✗ токен ключа content-service пуст — проверки claims пропущены"; summary; exit 1; }
check "токен ключа content-service содержит claim role: platform-service (маппер пережил выдачу ключа)" \
  "$(python3 -c '
import json,base64,sys
p=sys.argv[1].split(".")[1]; p+="="*(4-len(p)%4)
r=json.loads(base64.urlsafe_b64decode(p)).get("role",[])
print("platform-service" in (r if isinstance(r,list) else [r]))' "$CONTENT_TOKEN")" True
check "claim client_id = service-content" \
  "$(python3 -c 'import json,base64,sys; p=sys.argv[1].split(".")[1]; p+="="*(4-len(p)%4); print(json.loads(base64.urlsafe_b64decode(p)).get("client_id",""))' "$CONTENT_TOKEN")" service-content

echo "4. Сервис входа проекта принимает ключи — читает пользователей"
USER_ID=$(curl -s -H "Authorization: Bearer $TAG_TOKEN" "$API/auth/services/users?login=$ADMIN_PHONE" | python3 -c 'import json,sys; print((json.load(sys.stdin).get("result") or {}).get("id",""))' 2>/dev/null)
[ -z "$USER_ID" ] && { echo "✗ пользователь $ADMIN_PHONE не найден — запустите apply.sh без SKIP_SETUP"; summary; exit 1; }
check "service-tag читает пользователя по id — 200" \
  "$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $TAG_TOKEN" "$API/auth/services/users/$USER_ID")" 200
check "service-content читает пользователя по id — 200" \
  "$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $CONTENT_TOKEN" "$API/auth/services/users/$USER_ID")" 200
check "без токена — 401" \
  "$(curl -s -o /dev/null -w '%{http_code}' "$API/auth/services/users/$USER_ID")" 401

echo "5. Пользовательский токен: вход через страницы education, аудитория education"
USER_JAR="$WORK/user"; : > "$USER_JAR"
# PKCE-поток: страница входа → пароль → code → token (education-web, redirect http://localhost:3000)
VERIFIER=$(python3 -c 'import secrets; print(secrets.token_urlsafe(48))')
CHALLENGE=$(python3 -c 'import hashlib,base64,sys; v=sys.argv[1]; print(base64.urlsafe_b64encode(hashlib.sha256(v.encode()).digest()).rstrip(b"=").decode())' "$VERIFIER")
curl -s -o "$WORK/page.html" -b "$USER_JAR" -c "$USER_JAR" -G "$KC/realms/$REALM/protocol/openid-connect/auth" \
  --data-urlencode client_id=education-web --data-urlencode response_type=code --data-urlencode scope=openid \
  --data-urlencode "redirect_uri=http://localhost:3000/" --data-urlencode state=check \
  --data-urlencode "code_challenge=$CHALLENGE" --data-urlencode code_challenge_method=S256 \
  --data-urlencode platform_app=education > /dev/null
curl -s -o "$WORK/page.html" -D "$WORK/h" -b "$USER_JAR" -c "$USER_JAR" \
  --data-urlencode "username=$ADMIN_PHONE" --data-urlencode "password=$PASSWORD" \
  "$(form_action "$WORK/page.html")" > /dev/null
CODE=$(python3 -c 'import sys; from urllib.parse import urlparse, parse_qs; u=sys.argv[1]; print(parse_qs(urlparse(u).query).get("code", [""])[0])' "$(header "$WORK/h" location)" 2>/dev/null)
USER_TOKEN=$(curl -s -d grant_type=authorization_code -d client_id=education-web -d "code=$CODE" \
  --data-urlencode "redirect_uri=http://localhost:3000/" --data-urlencode "code_verifier=$VERIFIER" \
  "$KC/realms/$REALM/protocol/openid-connect/token" | python3 -c 'import json,sys; print(json.load(sys.stdin).get("access_token",""))')
check "access_token пользователя получен (PKCE через education-web)" "$([ -n "$USER_TOKEN" ] && echo да)" да
[ -z "$USER_TOKEN" ] && { echo "✗ токен пользователя пуст — PKCE-поток не прошёл"; summary; exit 1; }
check "aудитория пользовательского токена — education" \
  "$(python3 -c '
import json,base64,sys
p=sys.argv[1].split(".")[1]; p+="="*(4-len(p)%4)
payload=json.loads(base64.urlsafe_b64decode(p))
aud=payload.get("aud"); aud=aud if isinstance(aud,list) else [aud]
print("education" in aud)' "$USER_TOKEN")" True
check "токен приложения education не годится для API сервиса входа (другой адресат) — 401" \
  "$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $USER_TOKEN" "$API/me/")" 401
check "сервисный токен (client_id) — 403 на пользовательском endpoint'е" \
  "$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $TAG_TOKEN" "$API/me/")" 403

echo "6. Изоляция: токены другого realm (sandbox) не проходят"
SANDBOX_API="${SANDBOX_API:-http://localhost:8080}"
SB_JAR="$WORK/sandbox"; : > "$SB_JAR"
API="$SANDBOX_API" login "$SB_JAR" /me/ 1234567890 > /dev/null
SANDBOX_TOKEN=$(awk '$6=="accessToken"{print $7}' "$SB_JAR")
if [ -n "$SANDBOX_TOKEN" ]; then
  check "токен sandbox годится в своём сервисе — 200 (контроль)" \
    "$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $SANDBOX_TOKEN" "$SANDBOX_API/me/")" 200
  check "токен sandbox не принимается сервисом входа education — 401" \
    "$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $SANDBOX_TOKEN" "$API/me/")" 401
else
  echo "  (пропуск: войти в сервис песочницы $SANDBOX_API не удалось — стенд не поднят?)"
fi

echo "7. Настоящие сервисы education-platform принимают наши токены (tag-service :8007, education-service :8001)"
TAG_API="${TAG_API:-http://localhost:8007}"; EDU_API="${EDU_API:-http://localhost:8001}"
post() { curl -s -o /dev/null -w '%{http_code}' -X POST -H 'Content-Type: application/json' -d "$2" ${3:+-H "Authorization: Bearer $3"} "$1"; }
if [ "$(curl -s -o /dev/null -w '%{http_code}' "$TAG_API/health/ready")" = 200 ]; then
  BODY='{"entityType":"Course","entityIds":["11111111-1111-1111-1111-111111111111"]}'
  check "tag-service: внутренний endpoint без токена — 401" "$(post "$TAG_API/internal/search/entity-tags/batch" "$BODY")" 401
  check "tag-service: токен человека (студент) на внутреннем endpoint'е — 403" "$(post "$TAG_API/internal/search/entity-tags/batch" "$BODY" "$USER_TOKEN")" 403
  check "tag-service: токен ключа service-content на внутреннем endpoint'е — 200" "$(post "$TAG_API/internal/search/entity-tags/batch" "$BODY" "$CONTENT_TOKEN")" 200
  [ -n "${SANDBOX_TOKEN:-}" ] && check "tag-service: токен другого realm (sandbox) — 401" "$(post "$TAG_API/internal/search/entity-tags/batch" "$BODY" "$SANDBOX_TOKEN")" 401
  check "tag-service: студент без права courses.manage не создаёт тег — 403" "$(post "$TAG_API/tags" '{"title":"check","kind":"Topic"}' "$USER_TOKEN")" 403
  EDU_BODY='{"ids":["11111111-1111-1111-1111-111111111111"]}'
  check "education-service: внутренний endpoint ключом service-tag — 200" "$(post "$EDU_API/internal/issues/course-bindings" "$EDU_BODY" "$TAG_TOKEN")" 200
  check "education-service: токен человека на внутреннем endpoint'е — 403" "$(post "$EDU_API/internal/issues/course-bindings" "$EDU_BODY" "$USER_TOKEN")" 403
else
  echo "  (пропуск: tag-service не запущен — docker compose -f docker-compose.yml -f docker-compose.keycloak.yml --profile infra --profile app up -d tag-service education-service)"
fi

echo "8. Ключи всех сервисов проекта: токен по ключу, адресат education, роль platform-service"
# Каждому из двенадцати сервисов выдан свой ключ (apply.sh): токен по client_credentials, aud=education (право education:internal.access)
# и role=platform-service (маппер) — иначе вызовы между сервисами и внутренние endpoint'ы отвечают 401/403.
declare -a KEY_TOKENS
for code in tag content access comment file notification progress search telegram review material trainer; do
  secret=$(cat "$ROOT/samples/education/.secrets/$code.key" 2>/dev/null)
  token=$(curl -s -d grant_type=client_credentials -d "client_id=service-$code" -d "client_secret=$secret" \
    "$KC/realms/$REALM/protocol/openid-connect/token" | python3 -c 'import json,sys; print(json.load(sys.stdin).get("access_token",""))')
  KEY_TOKENS+=("$code=$token")
  check "ключ service-$code: токен получен, aud=education, role=platform-service" \
    "$([ -n "$token" ] && python3 -c '
import json,base64,sys
p=sys.argv[1].split(".")[1]; p+="="*(4-len(p)%4)
c=json.loads(base64.urlsafe_b64decode(p))
aud=c.get("aud"); aud=aud if isinstance(aud,list) else [aud]
role=c.get("role",[]); role=role if isinstance(role,list) else [role]
print("education" in aud and "platform-service" in role)' "$token")" True
done
key_token() { local entry; for entry in "${KEY_TOKENS[@]}"; do [ "${entry%%=*}" = "$1" ] && { echo "${entry#*=}"; return; }; done; }

echo "9. Остальные сервисы проекта: без токена — 401, токен человека принят, чужой realm — 401"
# service|порт|защищённый GET-маршрут. Принят — любой ответ, кроме 401 (права на маршрут — дело самого сервиса: 200 или 403).
SERVICES=(
  "progress|8003|/progress/me/gamification" "file|8002|/draft-assets" "comment|8004|/comments/author-feed/"
  "notification|8006|/notifications/preferences" "search|8009|/internal/reindex/materials" "access|8010|/access/plans/"
  "material-processing|8011|/material-processing/admin/ai-settings/" "assignment-review|8012|/assignment-review/admin/ai-settings/"
  "trainer|8013|/trainer/progress"
)
for entry in "${SERVICES[@]}"; do
  IFS='|' read -r name port path <<< "$entry"
  base="http://localhost:$port"
  if [ "$(curl -s -o /dev/null -w '%{http_code}' "$base/health/live")" != 200 ]; then
    echo "  (пропуск: $name не запущен на :$port)"
    continue
  fi
  # search принимает только POST на внутренних маршрутах — без побочных эффектов: проверяем лишь отказ без токена и права
  method=GET; [ "$name" = search ] && method=POST
  code() { curl -s -o /dev/null -w '%{http_code}' -X "$method" ${1:+-H "Authorization: Bearer $1"} "$base$path"; }
  check "$name: без токена — 401" "$(code)" 401
  user_status=$(code "$USER_TOKEN")
  check "$name: токен человека принят (не 401)" "$([ "$user_status" = 200 ] || [ "$user_status" = 204 ] || [ "$user_status" = 403 ] && echo да || echo "код $user_status")" да
  [ -n "${SANDBOX_TOKEN:-}" ] && check "$name: токен другого realm (sandbox) — 401" "$(code "$SANDBOX_TOKEN")" 401
done
if [ "$(curl -s -o /dev/null -w '%{http_code}' "http://localhost:8010/health/ready")" = 200 ]; then
  ACCESS_BODY='{"courseIds":["11111111-1111-1111-1111-111111111111"]}'
  check "access-service: внутренний endpoint ключом service-progress — 200" \
    "$(post "http://localhost:8010/internal/access/plans/by-course-ids" "$ACCESS_BODY" "$(key_token progress)")" 200
  check "access-service: токен человека на внутреннем endpoint'е — 403" \
    "$(post "http://localhost:8010/internal/access/plans/by-course-ids" "$ACCESS_BODY" "$USER_TOKEN")" 403
fi
echo "  (telegram-bot-service не поднимался: сборка требует приватный submodule backend/external/telegram-bot-flow — ключ service-telegram выдан и проверен выше)"

echo "10. События: профиль в progress-service создаётся по user.created и блокируется по user.blocked"
# progress-service подписан на события сервиса входа (подписка education-progress, apply.sh): профиль ProgressUser — таблица progress.progress_users.
EDU_DB="${EDU_DB_CONTAINER:-edu-platform-postgres-1}"
profile_sql() { docker exec "$EDU_DB" psql -U postgres -d education_platform -tA -F'|' -c "$1" 2> /dev/null; }
if [ "$(curl -s -o /dev/null -w '%{http_code}' "http://localhost:8003/health/ready")" = 200 ] && profile_sql 'select 1' > /dev/null; then
  ADMIN_JAR="$WORK/edu-admin"; : > "$ADMIN_JAR"
  login "$ADMIN_JAR" /admin/ "$ADMIN_PHONE" > /dev/null
  admin() { curl -s -b "$ADMIN_JAR" -X "$1" -H 'Content-Type: application/json' ${3:+-d "$3"} "$API$2"; }
  jq_() { python3 -c 'import json,sys; d=json.loads(sys.argv[1]); r=d.get("result"); print(eval(sys.argv[2]))' "$1" "$2" 2> /dev/null; }
  wait_profile() { local i; for ((i = 0; i < ${2:-60}; i++)); do [ "$(profile_sql "select $1 from progress.progress_users where user_id='$NEW_ID'")" = "${3:-}" ] && return 0; sleep 1; done; return 1; }

  check "подписка education-progress есть и включена" \
    "$(jq_ "$(admin GET /auth/admin/subscriptions)" '[s["enabled"] for s in r if s["name"]=="education-progress"]')" "[True]"
  # Без подписи и с чужой подписью приём отказывает: адрес события открыт для анонимных запросов, защищает его только подпись.
  EVENT_BODY='{"id":"check-forged","type":"user.created","occurredAt":"2026-01-01T00:00:00Z","userId":"00000000-0000-0000-0000-00000000dead","data":{}}'
  check "событие без подписи — 401" \
    "$(curl -s -o /dev/null -w '%{http_code}' -X POST -H 'Content-Type: application/json' -d "$EVENT_BODY" http://localhost:8003/auth/events)" 401
  check "событие с чужой подписью — 401" \
    "$(curl -s -o /dev/null -w '%{http_code}' -X POST -H 'Content-Type: application/json' -H "X-Auth-Timestamp: $(date +%s)" -H 'X-Auth-Signature: v1=00' -d "$EVENT_BODY" http://localhost:8003/auth/events)" 401
  check "поддельный пользователь профиль не получил" "$(profile_sql "select count(*) from progress.progress_users where user_id='00000000-0000-0000-0000-00000000dead'")" 0

  LOGIN_NAME="edu$(date +%s)"
  MASTER=$(master_token)
  curl -s -o /dev/null -X POST -H "Authorization: Bearer $MASTER" -H 'Content-Type: application/json' \
    -d "{\"username\":\"$LOGIN_NAME\",\"email\":\"$LOGIN_NAME@education.test\",\"enabled\":true}" "$KC/admin/realms/$REALM/users"
  NEW_ID=$(curl -s -H "Authorization: Bearer $MASTER" "$KC/admin/realms/$REALM/users?username=$LOGIN_NAME&exact=true" | python3 -c 'import json,sys; print(json.load(sys.stdin)[0]["id"])')
  check "пользователь создан в Keycloak (консоль)" "$([ -n "$NEW_ID" ] && echo да)" да
  # user.created приходит опросом журнала Keycloak (до ~5-10 с), затем вебхук → профиль
  check "user.created → профиль появился в progress-service" "$(wait_profile 'count(*)' 90 1 && echo да)" да
  check "профиль получил логин и почту из сервиса входа (по ключу service-progress)" \
    "$(profile_sql "select username || '|' || display_name from progress.progress_users where user_id='$NEW_ID'")" "$LOGIN_NAME|$LOGIN_NAME@education.test"
  check "профиль не заблокирован" "$(profile_sql "select is_blocked from progress.progress_users where user_id='$NEW_ID'")" f

  admin PUT "/auth/admin/users/$NEW_ID/restriction" '{"restricted":true,"reason":"check-education"}' > /dev/null
  check "user.blocked → профиль заблокирован" "$(wait_profile 'is_blocked' 60 t && echo да)" да
  check "время блокировки записано" "$(profile_sql "select blocked_at is not null from progress.progress_users where user_id='$NEW_ID'")" t
  admin PUT "/auth/admin/users/$NEW_ID/restriction" '{"restricted":false}' > /dev/null
  check "user.unblocked → профиль снова обычный" "$(wait_profile 'is_blocked' 60 f && echo да)" да
  check "профиль один, повторов нет" "$(profile_sql "select count(*) from progress.progress_users where user_id='$NEW_ID'")" 1

  # убрать за собой: пользователь и профиль
  curl -s -o /dev/null -X DELETE -H "Authorization: Bearer $MASTER" "$KC/admin/realms/$REALM/users/$NEW_ID"
  profile_sql "delete from progress.progress_users where user_id='$NEW_ID'" > /dev/null
else
  echo "  (пропуск: progress-service или база education-platform недоступны — docker compose ... up -d progress-service postgres, см. apply.sh)"
fi

echo "11. Полный вход фронтенда в настоящем Chrome: страница входа → сервис входа → кабинет → выход"
BROWSER_DIR="$ROOT/scripts/keycloak/education-browser"
CHROME_BIN="${CHROME:-/Applications/Google Chrome.app/Contents/MacOS/Google Chrome}"
FRONT="${FRONT:-http://localhost}"   # nginx проекта: фронтенд и API с одного адреса
if ! command -v bun > /dev/null || [ ! -x "$CHROME_BIN" ]; then
  echo "  (пропуск: нужны bun и Google Chrome; CHROME=<путь> задаёт другой)"
elif [ "$(curl -s -o /dev/null -w '%{http_code}' "$FRONT/login")" != 200 ]; then
  echo "  (пропуск: фронтенд не отвечает на $FRONT/login — docker compose ... --profile frontend up -d nginx frontend)"
else
  (cd "$BROWSER_DIR" && [ -d node_modules ] || bun install --frozen-lockfile > /dev/null 2>&1)
  BROWSER_JSON=$(cd "$BROWSER_DIR" && FRONT="$FRONT" LOGIN="$ADMIN_PHONE" PASSWORD="$PASSWORD" CHROME="$CHROME_BIN" \
    bun check.mjs 2> /dev/null | tail -1)
  bj() { python3 -c 'import json,sys; r=json.loads(sys.argv[1]); print(eval(sys.argv[2]))' "$BROWSER_JSON" "$1" 2> /dev/null; }
  [ -n "$(bj 'r.get("error","")')" ] && echo "  (шаг браузера оборвался: $(bj 'r["error"]'))"
  check "страница входа фронтенда открывается" "$(bj 'r.get("loginPage")')" True
  check "«Войти» ведёт на страницу сервиса входа realm education, PKCE S256, клиент education-web" \
    "$(bj 'r.get("redirectedToAuth") and r.get("pkce")')" True
  check "после телефона — шаг пароля" "$(bj 'r.get("passwordStep")')" True
  check "после пароля браузер в кабинете фронтенда (/home)" "$(bj 'r.get("cabinetUrl")')" /home
  check "сессия NextAuth: пользователь и токен из сервиса входа, без ошибки" "$(bj 'r.get("sessionUser")')" True
  check "в токене сессии aud=education" "$(bj 'r.get("tokenAudience")')" True
  check "sub токена сессии — тот же пользователь, что в сервисе входа проекта" "$(bj 'r.get("tokenSub")')" "$USER_ID"
  check "роль в сессии — platform-participant (роль по умолчанию, имя — как в коде проекта)" "$(bj '",".join(r.get("sessionRoles", []))')" platform-participant
  check "токен из сессии фронтенда принят настоящим сервисом проекта (progress-service) — 200" \
    "$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $(bj 'r.get("accessToken","")')" http://localhost:8003/progress/me/gamification)" 200
  check "кабинет получает данные от сервисов проекта с токеном человека: 10+ ответов 200 и ни одного 401" \
    "$(bj 'r.get("api200", 0) >= 10 and r.get("api401") == 0')" True
  echo "  (не 200 в кабинете: $(bj '"; ".join(r.get("apiOther", []))') — /api/users/me отвечал прежний AuthService проекта, его на этом стенде нет)"
  check "в меню кабинета есть «Выйти»" "$(bj 'r.get("logoutItem")')" True
  check "после «Выйти» — страница входа, сессии NextAuth нет" "$(bj 'r.get("afterLogoutUrl") == "/login" and r.get("sessionGone")')" True
  check "сеанс на сервере входа завершён: новый вход снова просит телефон" "$(bj 'r.get("askedAgain")')" True
fi

summary
