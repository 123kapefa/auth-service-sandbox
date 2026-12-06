#!/usr/bin/env bash
# Проверка 16.1.1 (ADR 0035): первичная настройка и защита владельца на настоящем стенде. Проект остаётся без админов (роль admin у прежних админов временно
# снимается), сервис перезапускается и печатает одноразовый код — скрипт читает его из журнала, как оператор, и идёт по экрану так, как пойдёт человек:
#   1. настройка открыта: страница /setup/, состояние, вход ведёт на настройку;  2. отказы: неверный код, неверная форма;
#   3. верный код создаёт первого админа: роль, метка владельца, пароль, подтверждённая почта, второй фактор включён для проекта;
#   4. настройка закрыта навсегда: страница, состояние, повтор, вход идёт к Keycloak;
#   5. владелец входит паролем и настраивает приложение-аутентификатор (второй фактор обязателен, пропустить нельзя);
#   6. защита в действии: другой админ не может заблокировать владельца, сбросить пароль, снять роль, получить отказ при снятии защиты скриптом owner.py — и может после;
#      владелец блокирует другого админа и не удаляет себя запросом;  7. код и пароль не попали в журнал сервиса дважды;  8. админ, созданный скриптом после старта, закрывает настройку.
# Запуск: стенд поднят (docker compose up -d --build --wait), затем
#   scripts/keycloak/check-first-setup.sh
# Скрипт перезапускает сервис, временно снимает роль admin у прежних админов песочницы и в конце всё возвращает (и удаляет своих людей); идти должен последним среди проверок
# своей группы: он на время останавливает проект без админа.
set -uo pipefail

# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
KC="${KC:-http://localhost:${KEYCLOAK_PORT:-8180}}"
REALM=sandbox
CLIENT=sandbox-api
OWNER_EMAIL="owner-$$@setup.test"
SECOND=79990009411            # второй админ: пароль и приложение-аутентификатор заведены сразу (как у check-admin-second-factor)
SECOND_SECRET=first-setup-second-admin-secret
OWNER_PASSWORD="Correct-Horse-Battery-9"
dc() { (cd "$ROOT" && docker compose "$@"); }

require_service
command -v python3 > /dev/null || { echo "нужен python3"; exit 1; }

# Токен мастер-админки живёт минуту: токен — на каждый запрос.
admin_api() { command curl -s -H "Authorization: Bearer $(master_token)" -H 'Content-Type: application/json' "$@"; }
admin_json() { admin_api "$KC/admin/realms/$REALM$1" | python3 -c "import json,sys; d=json.load(sys.stdin); print($2)"; }
client_uuid() { admin_json "/clients?clientId=$CLIENT" 'd[0]["id"]'; }
user_id() { admin_api "$KC/admin/realms/$REALM/users?username=$1&exact=true" | python3 -c 'import json,sys; u=json.load(sys.stdin); print(u[0]["id"] if u else "")'; }
remove_user() { local id; id=$(user_id "$1"); [ -z "$id" ] || admin_api -o /dev/null -X DELETE "$KC/admin/realms/$REALM/users/$id"; }

HOLDERS="$WORK/holders"            # прежние админы: id по строке
attribute_off() {
  admin_api "$KC/admin/realms/$REALM" | python3 -c '
import json,sys
a = json.load(sys.stdin).get("attributes") or {}
a.pop("platform.mfa.admin-required", None)
print(json.dumps({"attributes": a}))' | admin_api -o /dev/null -X PUT -d @- "$KC/admin/realms/$REALM"
}
# role_all <POST|DELETE> — роль admin у прежних админов: вернуть или снять
role_all() {
  local id client role
  client=$(client_uuid); role=$(admin_api "$KC/admin/realms/$REALM/clients/$client/roles/admin")
  # Не «while read < файл»: docker compose exec -T внутри master_token читает стандартный ввод и съел бы остаток списка (роль сменилась бы только у первого).
  for id in $(cat "$HOLDERS"); do
    admin_api -o /dev/null -X "$1" -d "[$role]" "$KC/admin/realms/$REALM/users/$id/role-mappings/clients/$client"
  done
}
cleanup() {
  remove_user "$OWNER_EMAIL"; remove_user "$SECOND"
  [ -s "$HOLDERS" ] && role_all POST
  attribute_off
  dc up -d --force-recreate --no-deps --wait auth-service > /dev/null 2>&1   # админ есть — настройка закрывается, как на обычной установке
  rm -rf "$WORK"
}
trap cleanup EXIT

PAGE="$WORK/page.html"
OWNER_JAR="$WORK/owner"; SECOND_JAR="$WORK/second"; : > "$OWNER_JAR"; : > "$SECOND_JAR"

# code_of <файл журнала> — одноразовый код: поле Code структурной записи (в JSON-журнале кириллица экранирована, поэтому по полю, а не по тексту)
code_of() { grep -o '"Code":"[A-HJ-NP-Z2-9-]*"' "$1" | tail -1 | cut -d'"' -f4; }
# restart_service — перезапуск (новый запуск выпускает новый код); ждёт здоровья
restart_service() { dc up -d --force-recreate --no-deps --wait auth-service > /dev/null 2>&1; }
# wait_code <секунд> — ждёт строку с кодом в журнале сервиса (Keycloak может отвечать позже сервиса)
wait_code() {
  local i
  for i in $(seq "$1"); do
    dc logs --no-log-prefix auth-service 2> /dev/null > "$WORK/log.txt"
    [ -n "$(code_of "$WORK/log.txt")" ] && return 0
    sleep 1
  done
  return 1
}
# http <метод> <путь> [тело] — «<код> <код ошибки или ok>»; ответ — в $WORK/r.json; без cookie
http() {
  local args=(-s -o "$WORK/r.json" -w '%{http_code}' -X "$1" -H 'Content-Type: application/json')
  [ -n "${3:-}" ] && args+=(--data-raw "$3")
  curl "${args[@]}" "$API$2"; printf ' '; error_code
}
# setup_body <код> <почта> <пароль> [protectOwner] — JSON запроса; собирается python: в bash 3.2 (macOS) фигурные скобки внутри $(…) раскрываются и ломают тело
setup_body() {
  python3 -c '
import json,sys
a = sys.argv[1:]
body = {"code": a[0], "email": a[1], "password": a[2]}
if len(a) > 3:
    body["protectOwner"] = a[3] == "true"
print(json.dumps(body))' "$@"
}
error_code() {
  python3 -c '
import json,sys
try: d=json.load(open(sys.argv[1]))
except Exception: print("—"); sys.exit()
print(d["error"]["messages"][0]["code"] if d.get("error") else "ok")' "$WORK/r.json"
}
# as <jar> <метод> <путь> [тело] — то же с cookie человека
as() {
  local jar=$1; shift
  local args=(-s -o "$WORK/r.json" -w '%{http_code}' -b "$jar" -X "$1" -H 'Content-Type: application/json')
  [ -n "${3:-}" ] && args+=(--data-raw "$3")
  curl "${args[@]}" "$API$2"; printf ' '; error_code
}
field() { python3 -c "import json,sys; r=json.load(open('$WORK/r.json'))['result']; print($1)"; }
status_of() { curl -s -o /dev/null -w '%{http_code}' "$@"; }
location_of() { curl -s -o /dev/null -D - "$@" | grep -i '^location:' | tr -d '\r' | cut -d' ' -f2; }

# enter/post/finish — как в check-admin-second-factor.sh: вход паролем до остановки, отправка формы страницы, переход в сервис
enter() {
  local jar=$1 out
  : > "$jar"
  out=$(login_until_done "$jar" /admin/ "$2" "$3") || { cp "$WORK/page.html" "$PAGE" 2> /dev/null; kc_page "$PAGE"; return; }
  if [[ "$out" == *"required-action?execution="* ]]; then
    curl -s -o "$PAGE" -b "$jar" -c "$jar" "$out"
    kc_page "$PAGE"
    return
  fi
  curl -s -o /dev/null -b "$jar" -c "$jar" "$out"
  echo ok
}
post() {
  local jar=$1 args=() kv
  shift
  for kv in "$@"; do args+=(--data-urlencode "$kv"); done
  curl -s -o "$PAGE" -D "$WORK/h" -b "$jar" -c "$jar" "${args[@]}" "$(form_action "$PAGE")"
  header "$WORK/h" location > "$WORK/location"
}
finish() {
  local url; url=$(cat "$WORK/location")
  [ -n "$url" ] || { echo "осталась страница $(kc_page "$PAGE")"; return; }
  curl -s -o /dev/null -D "$WORK/h" -b "$1" -c "$1" "$url"
  header "$WORK/h" location
}

echo "0. Подготовка: проект без админов, сервис перезапущен"
admin_json "/clients/$(client_uuid)/roles/admin/users?first=0&max=100" '"\n".join(u["id"] for u in d)' > "$HOLDERS"
check "прежние админы найдены" "$([ -s "$HOLDERS" ] && echo да)" да
role_all DELETE
attribute_off
restart_service
check "код выпущен и напечатан в журнале" "$(wait_code 60 && echo да)" да
CODE=$(code_of "$WORK/log.txt")
check "код — 26 знаков по 5 через дефис, без путаемых символов" "$(echo "$CODE" | grep -c -E '^([A-HJ-NP-Z2-9]{5}-){5}[A-HJ-NP-Z2-9]$')" 1

echo "1. Настройка открыта"
check "GET /auth/first-setup — открыта" "$(http GET /auth/first-setup; field 'r["open"]')" "200 ok
True"
check "страница /setup/ — 200, с заголовком, строгая CSP, без кэша" \
  "$(curl -s -D "$WORK/h" -o "$PAGE" "$API/setup/" -w '%{http_code}') $(grep -q 'Первичная настройка' "$PAGE" && echo 1) $(header "$WORK/h" content-security-policy | grep -c "script-src 'self'") $(header "$WORK/h" cache-control)" "200 1 1 no-store"
check "скрипт и стили страницы отдаются" "$(status_of "$API/setup/setup.js") $(status_of "$API/setup/setup.css")" "200 200"
check "/auth/login ведёт на настройку, а не к Keycloak" "$(location_of "$API/auth/login?return_to=/admin/")" /setup/

echo "2. Отказы"
check "неверный код — 403, тот же ответ каждый раз" "$(http POST /auth/first-setup "$(setup_body AAAAA-AAAAA-AAAAA-AAAAA-AAAAA-A "$OWNER_EMAIL" "$OWNER_PASSWORD")")" "403 first_setup.code_rejected"
check "неверная форма (почта, короткий пароль) — 400, попытка не тратится" \
  "$(http POST /auth/first-setup "$(setup_body "$CODE" не-почта short)")" "400 invalid.format"
check "после отказов настройка по-прежнему открыта" "$(status_of "$API/auth/first-setup")" 200

echo "3. Верный код создаёт первого админа"
# код вводят руками: регистр, пробелы и дефисы не важны
TYPED=$(echo "$CODE" | tr 'A-Z' 'a-z' | tr '-' ' ')
check "создан: 200, логин — почта строчными" \
  "$(http POST /auth/first-setup "$(setup_body "$TYPED" "$(echo "$OWNER_EMAIL" | tr 'a-z' 'A-Z')" "$OWNER_PASSWORD" true)"; field 'r["login"] + " " + str(r["ownerProtected"])')" "200 ok
$OWNER_EMAIL True"
OWNER_ID=$(user_id "$OWNER_EMAIL")
check "человек создан в Keycloak" "$([ -n "$OWNER_ID" ] && echo да)" да
admin_api "$KC/admin/realms/$REALM/users/$OWNER_ID" > "$WORK/owner.json"
check "метка владельца, режим admin, почта подтверждена" \
  "$(python3 -c 'import json; u=json.load(open("'"$WORK/owner.json"'")); a=u["attributes"]; print(a.get("platform.owner"), a.get("active_mode"), u["emailVerified"], u["enabled"], u.get("requiredActions"))')" "['protected'] ['admin'] True True []"
check "пароль задан" "$(admin_json "/users/$OWNER_ID/credentials" '",".join(c["type"] for c in d)')" password
check "роль admin в приложении сервиса входа" "$(admin_json "/users/$OWNER_ID/role-mappings/clients/$(client_uuid)" '",".join(r["name"] for r in d)')" admin
check "второй фактор для админов включён в проекте" "$(admin_json '' 'd["attributes"].get("platform.mfa.admin-required")')" true

echo "4. Настройка закрыта навсегда"
check "страница и состояние — 404" "$(status_of "$API/setup/") $(status_of "$API/auth/first-setup")" "404 404"
check "повтор того же кода — 404, второго админа нет" \
  "$(http POST /auth/first-setup "$(setup_body "$CODE" "second-$$@setup.test" "$OWNER_PASSWORD")") $([ -z "$(user_id "second-$$@setup.test")" ] && echo нет)" "404 first_setup.closed нет"
check "вход идёт к Keycloak" "$(location_of "$API/auth/login?return_to=/admin/" | grep -c '/realms/sandbox/')" 1
check "в журнале сервиса нет пароля" "$(dc logs --no-log-prefix auth-service 2> /dev/null | grep -c -F "$OWNER_PASSWORD")" 0
check "в журнале сервиса код — только в строке запуска" "$(dc logs --no-log-prefix auth-service 2> /dev/null | grep -c -F "$CODE")" 1

echo "5. Владелец входит: второй фактор обязателен"
check "пароль верный — вместо входа экран «нужен второй фактор»" "$(enter "$OWNER_JAR" "$OWNER_EMAIL" "$OWNER_PASSWORD")" platform-admin-second-factor.ftl
post "$OWNER_JAR" skip=true
check "«Не сейчас» не пропускает" "$(kc_page "$PAGE") / $(cat "$WORK/location")" "platform-admin-second-factor.ftl / "
post "$OWNER_JAR" choice=totp
check "выбор приложения — страница настройки" "$(kc_page "$PAGE")" login-config-totp.ftl
OWNER_SECRET=$(kc "$PAGE" 'c["totp"]["totpSecret"]')
post "$OWNER_JAR" "totp=$(totp "$OWNER_SECRET")" "totpSecret=$OWNER_SECRET" "userLabel=Проверка"
check "код из приложения верный — вход завершён" "$(finish "$OWNER_JAR")" /admin/
check "владелец в админке: список людей" "$(as "$OWNER_JAR" GET /auth/admin/users)" "200 ok"

echo "6. Защита владельца в действии"
# второй админ: пароль и приложение-аутентификатор заведены сразу, роль admin
SECOND_BODY=$(python3 -c 'import json,sys
print(json.dumps({"username": sys.argv[1], "enabled": True, "attributes": {"phone": ["+" + sys.argv[1]], "active_mode": ["admin"]}, "credentials": [
  {"type": "password", "value": sys.argv[3], "temporary": False},
  {"type": "otp", "userLabel": "Проверка", "secretData": json.dumps({"value": sys.argv[2]}),
   "credentialData": json.dumps({"subType": "totp", "digits": 6, "counter": 0, "period": 30, "algorithm": "HmacSHA1"})}]}))' "$SECOND" "$SECOND_SECRET" "$PASSWORD")
check "второй админ заведён" "$(admin_api -o /dev/null -w '%{http_code}' -d "$SECOND_BODY" "$KC/admin/realms/$REALM/users")" 201
SECOND_ID=$(user_id "$SECOND")
CLIENT_ID=$(client_uuid); ROLE=$(admin_api "$KC/admin/realms/$REALM/clients/$CLIENT_ID/roles/admin")
admin_api -o /dev/null -X POST -d "[$ROLE]" "$KC/admin/realms/$REALM/users/$SECOND_ID/role-mappings/clients/$CLIENT_ID"
check "второй админ входит: пароль и код из приложения" "$(enter "$SECOND_JAR" "$SECOND" "$PASSWORD")" login-otp.ftl
post "$SECOND_JAR" "otp=$(fresh_totp "$SECOND_SECRET")"
check "вход завершён" "$(finish "$SECOND_JAR")" /admin/
U="/auth/admin/users/$OWNER_ID"
check "второй админ видит владельца (карточка)" "$(as "$SECOND_JAR" GET "$U")" "200 ok"
check "не может заблокировать владельца" "$(as "$SECOND_JAR" PUT "$U/restriction" '{"restricted":true,"reason":"проверка"}')" "403 users.owner_protected"
check "не может закрыть ему доступ к приложению" "$(as "$SECOND_JAR" PUT "$U/apps/sandbox-bff/access" '{"hasAccess":false}')" "403 users.owner_protected"
check "не может сбросить пароль и убрать второй фактор" "$(as "$SECOND_JAR" POST "$U/password-reset") $(as "$SECOND_JAR" DELETE "$U/two-factor")" "403 users.owner_protected 403 users.owner_protected"
check "не может завершить его сессии" "$(as "$SECOND_JAR" POST "$U/logout")" "403 users.owner_protected"
check "не может снять с него роль админа проекта" "$(as "$SECOND_JAR" PUT "/auth/admin/apps/$CLIENT/users/$OWNER_ID/roles" '{"roles":[]}')" "403 users.owner_protected"
check "владелец остался активным и с ролью" "$(admin_json "/users/$OWNER_ID" 'd["enabled"]') $(admin_json "/users/$OWNER_ID/role-mappings/clients/$CLIENT_ID" '",".join(r["name"] for r in d)')" "True admin"
check "владелец блокирует второго админа — можно" "$(as "$OWNER_JAR" PUT "/auth/admin/users/$SECOND_ID/restriction" '{"restricted":true,"reason":"проверка"}' | cut -d' ' -f1)" 200
check "и разблокирует" "$(as "$OWNER_JAR" PUT "/auth/admin/users/$SECOND_ID/restriction" '{"restricted":false}' | cut -d' ' -f1)" 200
check "владелец не удаляет себя запросом" "$(as "$OWNER_JAR" POST /me/account-deletion '{"confirmed":true}')" "409 account_deletion.owner_protected"

echo "7. owner.py: снять, передать, поставить"
OWNER="python3 $ROOT/scripts/project/owner.py $REALM --client $CLIENT"
check "статус: владелец защищён" "$($OWNER --status | head -1 | grep -c "$OWNER_EMAIL")" 1
check "защиту нельзя поставить не админу" "$($OWNER --protect 79990000001 2>&1 | grep -c 'не админ проекта')" 1
check "снять защиту с владельца" "$($OWNER --unprotect "$OWNER_EMAIL" | grep -c 'Защита снята')" 1
# блокировка завершила сессии второго админа (так и задумано): входит заново
check "второй админ входит заново: пароль и код из приложения" "$(enter "$SECOND_JAR" "$SECOND" "$PASSWORD")" login-otp.ftl
post "$SECOND_JAR" "otp=$(fresh_totp "$SECOND_SECRET")"
check "вход завершён" "$(finish "$SECOND_JAR")" /admin/
check "теперь второй админ может заблокировать владельца" "$(as "$SECOND_JAR" PUT "$U/restriction" '{"restricted":true,"reason":"проверка"}' | cut -d' ' -f1)" 200
check "и разблокировать" "$(as "$SECOND_JAR" PUT "$U/restriction" '{"restricted":false}' | cut -d' ' -f1)" 200
check "передать владение второму админу" "$($OWNER --transfer-to "$SECOND" | grep -c 'Владение передано')" 1
check "защищён второй админ, владелец — нет" "$($OWNER --status | head -1 | grep -c "$SECOND") $($OWNER --status | head -1 | grep -c "$OWNER_EMAIL")" "1 0"
# второй админ блокировал владельца (защиты не было) — сессии владельца завершены: входит заново
check "владелец входит заново: пароль и код из приложения" "$(enter "$OWNER_JAR" "$OWNER_EMAIL" "$OWNER_PASSWORD")" login-otp.ftl
post "$OWNER_JAR" "otp=$(fresh_totp "$OWNER_SECRET")"
check "вход завершён" "$(finish "$OWNER_JAR")" /admin/
check "владелец не может заблокировать нового защищённого" "$(as "$OWNER_JAR" PUT "/auth/admin/users/$SECOND_ID/restriction" '{"restricted":true,"reason":"проверка"}')" "403 users.owner_protected"

echo "8. Админ создан скриптом после старта: настройка закрывается сама"
# возвращаем прежних админов и перезапускаем без защищённых: проект снова без «своих» админов, но прежние админы вернулись
remove_user "$OWNER_EMAIL"; remove_user "$SECOND"
role_all DELETE
restart_service
wait_code 60
dc logs --no-log-prefix auth-service 2> /dev/null > "$WORK/log2.txt"
CODE2=$(code_of "$WORK/log2.txt")
check "проект без админов — снова выпущен код (новый запуск)" "$([ -n "$CODE2" ] && [ "$CODE2" != "$CODE" ] && echo да)" да
check "старый код больше не подходит" "$(http POST /auth/first-setup "$(setup_body "$CODE" "x-$$@setup.test" "$OWNER_PASSWORD")")" "403 first_setup.code_rejected"
# запасной путь (add-admin.py знает только auth-api, в песочнице приложение — sandbox-api): админ с ролью напрямую, без экрана
SCRIPTED_ID=$(admin_api -s -D - -o /dev/null -d "$(python3 -c 'import json; print(json.dumps({"username": "79990009412", "enabled": True, "attributes": {"phone": ["+79990009412"], "active_mode": ["admin"]}}))')" "$KC/admin/realms/$REALM/users" | grep -i '^location:' | tr -d '\r' | sed 's#.*/##')
admin_api -o /dev/null -X POST -d "[$ROLE]" "$KC/admin/realms/$REALM/users/$SCRIPTED_ID/role-mappings/clients/$CLIENT_ID"
check "пока код лежал в журнале, админа создали скриптом — вход идёт к Keycloak" "$(location_of "$API/auth/login?return_to=/admin/" | grep -c '/realms/sandbox/')" 1
check "страница и состояние закрыты, код больше не принимается" "$(status_of "$API/setup/") $(status_of "$API/auth/first-setup") $(http POST /auth/first-setup "$(setup_body "$CODE2" "y-$$@setup.test" "$OWNER_PASSWORD")")" "404 404 404 first_setup.closed"
remove_user 79990009412

summary
