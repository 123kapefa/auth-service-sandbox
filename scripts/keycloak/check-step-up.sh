#!/usr/bin/env bash
# Проверка этапа 17.5: строже для отдельного приложения (step-up, ADR 0031) на магазине (samples/shop).
# «Заказы» объявили в коде право orders.cancel с подтверждением recent; пакет проверки токенов отвечает 401 auth.step_up_required,
# когда вход не свежий; повторный вход (prompt=login) снимает требование; админ проекта может усилить уровень до second-factor, но не
# ниже объявленного; второй фактор виден в токене (mfa_at); соседние права и приложение не затронуты; изменение — в журнале.
# Срок «свежего» входа у «Заказов» на время проверки — 1 минута (StepUp__RecentMinutes через SHOP_STEP_UP_MINUTES): токен состарить
# подменой нельзя (он подписан), поэтому проверка ждёт минуту. В конце всё возвращается как было (5 минут, уровень, пользователь).
# Запуск: стенд песочницы поднят (docker compose up -d --build --wait), затем
#   scripts/keycloak/check-step-up.sh
# Сначала поднимает магазин с нуля (samples/shop/setup.sh; SKIP_SETUP=1 — магазин уже поднят, SKIP_BUILD=1 — образы уже собраны).
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
export API="${DEMO_SHOP_API:-http://localhost:8082}"
KC="${KC:-http://localhost:${KEYCLOAK_PORT:-8180}}"
SHOP="${SHOP:-http://localhost:5300}"
REALM=demo-shop
TOKEN_URL="$KC/realms/$REALM/protocol/openid-connect/token"
SHOP_COMPOSE=(docker compose --project-directory "$ROOT" -f "$ROOT/compose.yaml" -f "$ROOT/infra/projects/demo-shop/compose.yaml"
  -f "$ROOT/samples/shop/compose.yaml")
BUYER_PHONE=79995550003   # покупатель магазина: пароль, без второго фактора
OTP_PHONE=79995550077     # покупатель с приложением-аутентификатором (создаётся и удаляется проверкой)
OTP_SECRET=step-up-otp-secret
STEP_UP_MINUTES=1

# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"
cd "$ROOT" || exit 1

if [ -z "${SKIP_SETUP:-}" ]; then
  echo "0. Магазин с нуля: samples/shop/setup.sh"
  samples/shop/setup.sh > "$WORK/setup.log" 2>&1
  check "магазин поднят" "$? $(tail -2 "$WORK/setup.log" | head -1 | cut -d' ' -f1-4)" "0 Готово: магазин — http://localhost:5300"
fi

# Токен мастер-админа живёт минуту, а проверка ждёт дольше: берём новый на каждый вызов.
kc_admin() { curl -s -H "Authorization: Bearer $(master_token)" -H 'Content-Type: application/json' "$@"; }
user_id() { kc_admin "$KC/admin/realms/$REALM/users?username=$1&exact=true" | python3 -c 'import json,sys; u=json.load(sys.stdin); print(u[0]["id"] if u else "")'; }
remove_otp_user() { local id; id=$(user_id "$OTP_PHONE"); [ -z "$id" ] || kc_admin -X DELETE -o /dev/null "$KC/admin/realms/$REALM/users/$id"; }
restore() {
  remove_otp_user
  SHOP_STEP_UP_MINUTES= "${SHOP_COMPOSE[@]}" up -d --no-build --force-recreate shop-orders > /dev/null 2>&1
}
trap 'restore; rm -rf "$WORK"' EXIT

# --- Вход в «Заказы»: Authorization Code + PKCE, клиент orders-web; reauth — prompt=login ----------------------------
# shop_login_page <jar> [prompt] — страница входа; verifier — в $WORK/verifier
shop_login_page() {
  local pair extra=()
  pair=$(python3 -c 'import secrets,hashlib,base64; v=secrets.token_urlsafe(48); print(v, base64.urlsafe_b64encode(hashlib.sha256(v.encode()).digest()).rstrip(b"=").decode())')
  echo "${pair% *}" > "$WORK/verifier"
  [ -n "${2:-}" ] && extra=(--data-urlencode "prompt=$2")
  curl -s -o "$WORK/page.html" -D "$WORK/h" -b "$1" -c "$1" -G "$KC/realms/$REALM/protocol/openid-connect/auth" \
    --data-urlencode client_id=orders-web --data-urlencode response_type=code --data-urlencode scope=openid \
    --data-urlencode "redirect_uri=$SHOP/" --data-urlencode state=check --data-urlencode "code_challenge=${pair#* }" \
    --data-urlencode code_challenge_method=S256 --data-urlencode platform_app=orders ${extra[@]+"${extra[@]}"}
}
# shop_tokens <адрес возврата> — код → access-токен
shop_tokens() {
  local code
  code=$(python3 -c 'import sys; from urllib.parse import urlparse, parse_qs; print(parse_qs(urlparse(sys.argv[1]).query).get("code", [""])[0])' "$1")
  curl -s -H "Origin: $SHOP" -d grant_type=authorization_code -d client_id=orders-web -d "code=$code" \
    --data-urlencode "redirect_uri=$SHOP/" --data-urlencode "code_verifier=$(cat "$WORK/verifier")" "$TOKEN_URL" |
    python3 -c 'import json,sys; print(json.load(sys.stdin).get("access_token", ""))'
}
# shop_login <jar> <логин> [prompt] [секрет приложения-аутентификатора] — вход паролем (и кодом из приложения, если есть секрет); печатает access-токен
shop_login() {
  local jar=$1
  shop_login_page "$jar" "${3:-}"
  curl -s -o "$WORK/page.html" -D "$WORK/h" -b "$jar" -c "$jar" --data-urlencode "username=$2" \
    --data-urlencode "password=$PASSWORD" "$(form_action "$WORK/page.html")"
  if [ "$(kc_page "$WORK/page.html")" = login-otp.ftl ] && [ -n "${4:-}" ]; then
    curl -s -o "$WORK/page.html" -D "$WORK/h" -b "$jar" -c "$jar" --data-urlencode "otp=$(fresh_totp "$4")" "$(form_action "$WORK/page.html")"
  fi
  shop_tokens "$(header "$WORK/h" location)"
}
# call <токен> <метод> <адрес> [тело] — печатает «<код> <JSON ответа>»; заголовки ответа — в $WORK/rh
call() {
  local args=(-s -o "$WORK/r.json" -D "$WORK/rh" -w '%{http_code}' -X "$2")
  [ -n "$1" ] && args+=(-H "Authorization: Bearer $1")
  [ -n "${4:-}" ] && args+=(-H 'Content-Type: application/json' -d "$4")
  printf '%s ' "$(curl "${args[@]}" "$3")"
  cat "$WORK/r.json"
}
get() { python3 -c 'import json,sys; c,_,b=sys.argv[1].partition(" "); r=json.loads(b) if b.strip() else None; print(c, eval(sys.argv[2]))' "$1" "$2"; }
code() { echo "${1%% *}"; }
claims() { python3 -c 'import json,sys,base64; p=sys.argv[1].split(".")[1]; p+="="*(-len(p)%4); c=json.loads(base64.urlsafe_b64decode(p)); print(eval(sys.argv[2]))' "$1" "$2"; }
# wait_orders — «Заказы» отвечают
wait_orders() { for _ in $(seq 40); do [ "$(curl -s -o /dev/null -w '%{http_code}' "$SHOP/health/live")" = 200 ] && return; sleep 1; done; }
# admin <метод> <путь> [тело] — API админки проекта от имени админа; печатает «<код> <JSON ответа>»
admin() {
  local args=(-s -o "$WORK/ar.json" -w '%{http_code}' -b "$ADMIN" -c "$ADMIN" -X "$1")
  [ -n "${3:-}" ] && args+=(-H 'Content-Type: application/json' -d "$3")
  printf '%s ' "$(curl "${args[@]}" "$API$2")"
  cat "$WORK/ar.json"
}
CANCEL=orders.cancel
perm() { get "$1" "[(p['stepUp'], p['stepUpDeclared']) for p in r['result'] if p['name'] == '$CANCEL'][0]"; }
new_order() { get "$(call "$1" POST "$SHOP/api/orders" "{\"item\":\"$2\"}")" 'r["number"]' | cut -d' ' -f2; }

echo "1. Подготовка: права, второй пользователь, срок «свежего» входа $STEP_UP_MINUTES мин"
ADMIN="$WORK/admin"; : > "$ADMIN"
login "$ADMIN" /admin/ 79995550001 > /dev/null
# Прерванный прогон мог оставить усиление админа: «none» снимает его — начинаем с объявленного кодом.
admin PUT "/auth/admin/apps/orders/permissions/$CANCEL/step-up" '{"level":"none"}' > /dev/null
R=$(admin GET /auth/admin/apps/orders/permissions)
check "«Заказы» объявили orders.cancel с уровнем recent (в коде)" "$(perm "$R")" "200 ('recent', 'recent')"
check "остальные права «Заказов» — без подтверждения" \
  "$(get "$R" 'sorted((p["name"], p["stepUp"]) for p in r["result"] if p["stepUp"] != "none")')" "200 [('$CANCEL', 'recent')]"
# Покупателям — право отмены: роль заводится один раз, магазин мог быть поднят до этой проверки.
R=$(admin GET /auth/admin/apps/orders/roles)
if ! get "$R" '"orders.cancel" in [x for role in r["result"] if role["name"] == "customer" for x in role["permissions"]]' | grep -q True; then
  admin PUT /auth/admin/apps/orders/roles/customer '{"description":"Покупатель","permissions":["orders.view","orders.create","orders.cancel"]}' > /dev/null
fi
remove_otp_user
OTP_JSON=$(python3 -c 'import json,sys
print(json.dumps({"username": sys.argv[1], "enabled": True, "email": "step-up-otp@demo-shop.test", "emailVerified": True,
  "attributes": {"phone": ["+" + sys.argv[1]], "active_mode": ["customer"]},
  "credentials": [{"type": "password", "value": sys.argv[2], "temporary": False},
    {"type": "otp", "userLabel": "Проверка", "secretData": json.dumps({"value": sys.argv[3]}),
     "credentialData": json.dumps({"subType": "totp", "digits": 6, "counter": 0, "period": 30, "algorithm": "HmacSHA1"})}]}))' \
  "$OTP_PHONE" "$PASSWORD" "$OTP_SECRET")
check "покупатель с приложением-аутентификатором создан" "$(kc_admin -o /dev/null -w '%{http_code}' -d "$OTP_JSON" "$KC/admin/realms/$REALM/users")" 201
SHOP_STEP_UP_MINUTES=$STEP_UP_MINUTES "${SHOP_COMPOSE[@]}" up -d --no-build --force-recreate shop-orders > /dev/null 2>&1
wait_orders
sleep 3 # «Заказы» объявляют каталог при старте

echo "2. Свежий вход: действие проходит"
BUYER_JAR="$WORK/buyer"; : > "$BUYER_JAR"
T1=$(shop_login "$BUYER_JAR" "$BUYER_PHONE")
AUTH1=$(claims "$T1" 'c["auth_time"]')
check "в токене покупателя — уровень права и нет признака второго фактора" \
  "$(claims "$T1" 'c.get("step_up"), "mfa_at" in c')" "({'$CANCEL': 'recent'}, False)"
N1=$(new_order "$T1" Кофе)
N2=$(new_order "$T1" Чай)
check "заказы покупателя без подтверждения принимаются (orders.create)" "$([ -n "$N1" ] && [ -n "$N2" ] && echo 201)" 201
check "отмена заказа сразу после входа — проходит" "$(get "$(call "$T1" POST "$SHOP/api/orders/$N1/cancel")" 'r["status"]')" "200 отменён"

echo "3. Вход состарился: 401 auth.step_up_required"
while [ $(( $(date +%s) - AUTH1 )) -le $(( STEP_UP_MINUTES * 60 + 1 )) ]; do sleep 2; done
R=$(call "$T1" POST "$SHOP/api/orders/$N2/cancel")
check "вход старше минуты: 401 auth.step_up_required с уровнем и сроком" \
  "$(get "$R" '(r["error"]["messages"][0]["code"], r["error"]["type"], r["error"]["details"])')" \
  "401 ('auth.step_up_required', 'AUTHENTICATION', {'level': 'recent', 'maxAgeSeconds': $((STEP_UP_MINUTES * 60))})"
check "заголовок WWW-Authenticate: insufficient_user_authentication, max_age" \
  "$(header "$WORK/rh" www-authenticate)" "Bearer error=\"insufficient_user_authentication\", error_description=\"step-up required: recent\", max_age=\"$((STEP_UP_MINUTES * 60))\""
check "тот же токен для права без подтверждения (orders.view) работает" "$(code "$(call "$T1" GET "$SHOP/api/orders")")" 200
check "и для orders.create — работает" "$(code "$(call "$T1" POST "$SHOP/api/orders" '{"item":"Сок"}')")" 201
check "заказ после отказа не отменён" "$(get "$(call "$T1" GET "$SHOP/api/orders")" '[o["status"] for o in r if o["number"] == '"$N2"']')" "200 ['принят']"

echo "4. Повторный вход (prompt=login) снимает требование"
T2=$(shop_login "$BUYER_JAR" "$BUYER_PHONE" login)
check "повторный вход обновил auth_time" "$([ "$(claims "$T2" 'c["auth_time"]')" -gt "$AUTH1" ] && echo да)" да
check "отмена после повторного входа — проходит" "$(get "$(call "$T2" POST "$SHOP/api/orders/$N2/cancel")" 'r["status"]')" "200 отменён"

echo "5. Админ проекта усиливает уровень до второго фактора"
R=$(admin PUT "/auth/admin/apps/orders/permissions/$CANCEL/step-up" '{"level":"second-factor"}')
check "админ поднял orders.cancel до second-factor (объявленное — recent)" "$(perm "$R")" "200 ('second-factor', 'recent')"
check "усиление админа в ответе отдельно: stepUpAdmin = second-factor" \
  "$(get "$R" "[p['stepUpAdmin'] for p in r['result'] if p['name'] == '$CANCEL'][0]")" "200 second-factor"
# «Ниже объявленного нельзя» (409 apps.step_up_below_declared) здесь не проверить: объявлено recent, а «none» теперь только снимает
# усиление админа. Отказ проверяют интеграционные тесты (StepUpPermissionsTests: объявлено second-factor, выбрано recent).
check "неизвестный уровень — 400" "$(code "$(admin PUT "/auth/admin/apps/orders/permissions/$CANCEL/step-up" '{"level":"retina"}')")" 400
check "уровень по-прежнему second-factor" "$(perm "$(admin GET /auth/admin/apps/orders/permissions)")" "200 ('second-factor', 'recent')"
check "в журнале аудита — изменение уровня: было recent, стало second-factor" \
  "$(get "$(admin GET '/auth/admin/audit?pageSize=5')" '[(i["action"], i["changes"]["stepUp"]["old"], i["changes"]["stepUp"]["new"], i["changes"]["app"]) for i in r["result"]["items"] if i["action"] == "PermissionStepUpChanged"][0]')" \
  "200 ('PermissionStepUpChanged', 'recent', 'second-factor', 'orders')"
sleep 3 # отметки об изменении доступа сервис держит в памяти до 2 с
check "прежний токен устарел (роль покупателя переиздана): 401 auth.access_changed" \
  "$(get "$(call "$T2" GET "$SHOP/api/orders")" 'r["error"]["messages"][0]["code"]')" "401 auth.access_changed"
T3=$(shop_login "$BUYER_JAR" "$BUYER_PHONE" login)
check "новый токен: уровень second-factor, второго фактора в входе нет" "$(claims "$T3" 'c.get("step_up"), "mfa_at" in c')" "({'$CANCEL': 'second-factor'}, False)"
N3=$(new_order "$T3" Хлеб)
R=$(call "$T3" POST "$SHOP/api/orders/$N3/cancel")
check "свежий вход без второго фактора: 401, уровень second-factor" \
  "$(get "$R" '(r["error"]["messages"][0]["code"], r["error"]["details"]["level"])')" "401 ('auth.step_up_required', 'second-factor')"
check "заголовок содержит acr_values=second-factor" "$([[ "$(header "$WORK/rh" www-authenticate)" == *'acr_values="second-factor"'* ]] && echo да)" да

echo "6. Второй фактор виден в токене"
OTP_JAR="$WORK/otp"; : > "$OTP_JAR"
T4=$(shop_login "$OTP_JAR" "$OTP_PHONE" "" "$OTP_SECRET")
check "вход паролем и кодом из приложения: в токене mfa_at, не раньше auth_time (минус запас)" \
  "$(claims "$T4" '"yes" if c["mfa_at"] >= c["auth_time"] - 300 and c["mfa_at"] <= c["auth_time"] + 60 else c')" yes
N4=$(new_order "$T4" Мёд)
check "отмена со вторым фактором — проходит" "$(get "$(call "$T4" POST "$SHOP/api/orders/$N4/cancel")" 'r["status"]')" "200 отменён"

echo "7. Сервис входа: /auth/login?level=second-factor"
SERVICE_JAR="$WORK/service-buyer"; : > "$SERVICE_JAR"
login "$SERVICE_JAR" /account/ "$BUYER_PHONE" > /dev/null
curl -s -o "$WORK/r.json" -w '%{http_code}' -b "$SERVICE_JAR" -c "$SERVICE_JAR" "$API/auth/login?return_to=/account/&reauth=true&level=second-factor" > "$WORK/lc"
check "у покупателя без второго фактора — 409 auth.second_factor_not_configured, а не круг" \
  "$(cat "$WORK/lc") $(python3 -c 'import json; print(json.load(open("'"$WORK"'/r.json"))["error"]["messages"][0]["code"])')" "409 auth.second_factor_not_configured"
check "recent такому покупателю доступен: переход на повторный вход" \
  "$(curl -s -o /dev/null -w '%{http_code}' -b "$SERVICE_JAR" -c "$SERVICE_JAR" "$API/auth/login?return_to=/account/&level=recent")" 302
check "неизвестный уровень — 400" "$(curl -s -o /dev/null -w '%{http_code}' "$API/auth/login?return_to=/account/&level=retina")" 400
OTP_SERVICE="$WORK/service-otp"; : > "$OTP_SERVICE"
URL=$(login_until_done "$OTP_SERVICE" /account/ "$OTP_PHONE" "$PASSWORD")
if [ "$(kc_page "$WORK/page.html")" = login-otp.ftl ]; then
  curl -s -o "$WORK/page.html" -D "$WORK/h" -b "$OTP_SERVICE" -c "$OTP_SERVICE" --data-urlencode "otp=$(fresh_totp "$OTP_SECRET")" "$(form_action "$WORK/page.html")"
  curl -s -o /dev/null -b "$OTP_SERVICE" -c "$OTP_SERVICE" "$(header "$WORK/h" location)"
fi
LOCATION=$(curl -s -o /dev/null -D - -b "$OTP_SERVICE" -c "$OTP_SERVICE" "$API/auth/login?return_to=/account/&level=second-factor" | grep -i '^location:' | tr -d '\r')
check "у покупателя с приложением-аутентификатором — переход на вход с prompt=login" "$([[ "$LOCATION" == *"prompt=login"* ]] && echo да)" да

echo "8. Возврат: усиление снято, срок 5 минут"
R=$(admin PUT "/auth/admin/apps/orders/permissions/$CANCEL/step-up" '{"level":"recent"}')
check "уровень, равный объявленному, фиксируется за админом: итог recent, stepUpAdmin = recent" \
  "$(perm "$R") $(get "$R" "[p['stepUpAdmin'] for p in r['result'] if p['name'] == '$CANCEL'][0]")" "200 ('recent', 'recent') 200 recent"
check "в журнале — второе изменение: second-factor → recent" \
  "$(get "$(admin GET '/auth/admin/audit?pageSize=5')" '[(i["changes"]["stepUp"]["old"], i["changes"]["stepUp"]["new"]) for i in r["result"]["items"] if i["action"] == "PermissionStepUpChanged"][0]')" \
  "200 ('second-factor', 'recent')"
R=$(admin PUT "/auth/admin/apps/orders/permissions/$CANCEL/step-up" '{"level":"none"}')
check "«none» снимает только усиление админа: итог — объявленное приложением (recent), stepUpAdmin = none" \
  "$(perm "$R") $(get "$R" "[p['stepUpAdmin'] for p in r['result'] if p['name'] == '$CANCEL'][0]")" "200 ('recent', 'recent') 200 none"
# Изменение уровня требует недавнего входа админа (5 минут, как выдача ролей): auth_time подменить нельзя, ждать 5 минут здесь дорого —
# отказ auth.reauthentication_required проверяют интеграционные тесты (StepUpPermissionsTests.Admin_OldLogin_ReauthenticationRequired_NothingSaved).
restore
trap 'rm -rf "$WORK"' EXIT
wait_orders
check "пользователь с приложением-аутентификатором удалён" "$(user_id "$OTP_PHONE" | sed 's/^$/нет/')" нет

summary
