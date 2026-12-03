#!/usr/bin/env bash
# Проверка 17.3: проверка пароля по базам утечек (k-анонимность, Have I Been Pwned). Политика паролей realm platformPwned (плагин code-login) проверяет
# пароль там, где он ставится или меняется; наружу уходят только 5 символов SHA-1. На стенде вместо интернета — заглушка pwned-stub
# (infra/pwned-stub): пароль «Passw0rd-leaked-for-tests!» в ней «утёк», остальные — нет.
#   1. настройка проекта в админке (GET/PUT /auth/admin/pwned-password-settings): включена по умолчанию, сервис проверки доступен;
#   2. смена пароля на странице Keycloak (действие из кабинета): утёкший отклоняется с понятным сообщением, пароль остаётся прежним, обычный принимается;
#   3. «Забыли пароль» (ссылка из письма) и Admin API Keycloak: утёкший пароль не ставится;
#   4. наружу ушли только префиксы из 5 символов (журнал запросов заглушки), с заголовком Add-Padding; метрика platform_pwned_checks_total растёт;
#   5. вход по уже существующему утёкшему паролю не блокируется (пароль проверяется, а не ставится): политику выключаем, ставим, включаем, входим;
#   6. заглушка недоступна — пароль принимается, в журнале плагина предупреждение с кратким кодом причины (без адреса и пароля), метрика result=error растёт;
#      минуту после сбоя сервис не вызывается: следующие пароли принимаются сразу, а предупреждение не повторяется (раз за паузу);
#   7. настройка выключена в админке — утёкший пароль принимается; изменение — в журнале действий;
#   8. пароль, его SHA-1 и хвост хеша не попали в журналы Keycloak, заглушки и сервиса.
# Запуск: стенд поднят (docker compose up -d --build --wait: сервис :8080, Keycloak :8180, Mailpit :8025, pwned-stub), затем
#   scripts/keycloak/check-pwned-password.sh
# Скрипт заводит своего пользователя и удаляет его; останавливает pwned-stub на время шага 6 и запускает снова; в конце настройка включена, как была.
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"

KC="${KC:-http://localhost:${KEYCLOAK_PORT:-8180}}"
MAILPIT="${MAILPIT:-http://localhost:${MAILPIT_UI_PORT:-8025}}"
REALM=sandbox
PHONE=79990000097
EMAIL=pwned-check@sandbox.test
LEAKED='Passw0rd-leaked-for-tests!'
CLEAN_PASSWORD="Fresh-clean-$(date +%s)-pass!"  # свой на каждый прогон: заглушка и кэш плагина не знают его префикса
OTHER_CLEAN='Another-clean-pass-5520!'
MESSAGE='Этот пароль найден в известных утечках — выберите другой.'
dc() { docker compose --project-directory "$ROOT" "$@"; }

require_service
dc ps --services --status running | grep -qx pwned-stub || { echo "Не запущен pwned-stub (docker compose up -d pwned-stub)"; exit 1; }

# Токен мастер-админки живёт минуту, скрипт дольше: токен — на каждый запрос.
admin_api() { command curl -s -H "Authorization: Bearer $(master_token)" -H 'Content-Type: application/json' "$@"; }
user_id() { admin_api "$KC/admin/realms/$REALM/users?username=$PHONE&exact=true" | python3 -c 'import json,sys; u=json.load(sys.stdin); print(u[0]["id"] if u else "")'; }
remove_user() { local id; id=$(user_id); [ -z "$id" ] || admin_api -X DELETE "$KC/admin/realms/$REALM/users/$id" > /dev/null; }

ADMIN="$WORK/admin"; : > "$ADMIN"
login "$ADMIN" /admin/ 1234567890 > /dev/null
# pwned <метод> [тело] — настройка проекта; печатает «<код> enabled=<..> available=<..>»
pwned() {
  local args=(-s -o "$WORK/r.json" -w '%{http_code}' -b "$ADMIN" -X "$1" -H 'Content-Type: application/json')
  [ -n "${2:-}" ] && args+=(--data-raw "$2")
  curl "${args[@]}" "$API/auth/admin/pwned-password-settings"
  python3 -c '
import json,sys
try:
    r = json.load(open(sys.argv[1]))["result"]
    print(" enabled=%s available=%s" % (r["enabled"], r["available"]))
except Exception:
    print(" —")' "$WORK/r.json"
}
cleanup() {
  dc start pwned-stub > /dev/null 2>&1
  pwned PUT '{"enabled":true}' > /dev/null
  remove_user
  rm -rf "$WORK"
}
trap cleanup EXIT

# Адрес сервиса проверки у плагина — заглушка стенда: иначе проверять нечего.
KC_ENV=$(dc exec -T keycloak printenv KC_SPI_PASSWORD_POLICY__PLATFORM_PWNED__API_URL 2>/dev/null | tr -d '\r')
[[ "$KC_ENV" == http*://pwned-stub:* ]] || { echo "Keycloak не смотрит на pwned-stub (KC_SPI_PASSWORD_POLICY__PLATFORM_PWNED__API_URL=$KC_ENV)"; exit 1; }

# kc_metrics — метрики Keycloak (в образе нет curl: порт 9000 через bash /dev/tcp)
kc_metrics() {
  dc exec -T keycloak bash -c "exec 3<>/dev/tcp/127.0.0.1/9000; printf 'GET /metrics HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n' >&3; cat <&3"
}
# pwned_count <result> — значение platform_pwned_checks_total проекта по итогу проверки
pwned_count() {
  kc_metrics | grep "^platform_pwned_checks_total{.*realm=\"$REALM\"" | grep "result=\"$1\"" | sed 's/.* //' | head -1 | cut -d. -f1
}
# audit_count — сколько записей «настройка проверки паролей изменена» в журнале действий (последние 100)
audit_count() { curl -s -b "$ADMIN" "$API/auth/admin/audit?pageSize=100" | python3 -c 'import sys; print(sys.stdin.read().count("ProjectPwnedPasswordsChanged"))'; }
# requests_log — что спрашивали у заглушки (JSON)
requests_log() { dc exec -T pwned-stub python -c 'import urllib.request; print(urllib.request.urlopen("http://127.0.0.1:8191/requests").read().decode())'; }

# aia / aia_submit — действие из кабинета на страницах Keycloak (как в check-account.sh)
aia() {
  local h="$WORK/h" url
  curl -s -o /dev/null -D "$h" -b "$1" -c "$1" "$API/auth/login?return_to=/account/?action=$2&action=$2"
  url=$(header "$h" location)
  for _ in 1 2 3 4 5; do
    curl -s -o "$WORK/page.html" -D "$h" -b "$1" -c "$1" "$url"
    url=$(header "$h" location)
    [[ "$url" == "$KC"/* ]] || break
  done
  kc_page "$WORK/page.html"
}
aia_submit() {
  local jar=$1 h="$WORK/h" url
  shift
  curl -s -o "$WORK/page.html" -D "$h" -b "$jar" -c "$jar" "$@" "$(form_action "$WORK/page.html")"
  url=$(header "$h" location)
  [ -n "$url" ] || { echo "keycloak: $(feedback "$WORK/page.html")"; return; }
  curl -s -o /dev/null -D "$h" -b "$jar" -c "$jar" "$url"
  header "$h" location
}
# change_password <jar> <текущий пароль> <новый> — вход, страница смены пароля из кабинета, отправка нового пароля; печатает итог (как aia_submit)
change_password() {
  : > "$1"
  login "$1" /account/ "$PHONE" "$2" > /dev/null
  aia "$1" update-password > /dev/null
  aia_submit "$1" --data-urlencode "password-new=$3" --data-urlencode "password-confirm=$3"
}
# set_password <пароль> — пароль человека через Admin API (минуя страницы); печатает HTTP-код
set_password() {
  local body
  body=$(python3 -c 'import json,sys; print(json.dumps({"type": "password", "value": sys.argv[1], "temporary": False}))' "$1")
  admin_api -o /dev/null -w '%{http_code}' -X PUT -d "$body" "$KC/admin/realms/$REALM/users/$(user_id)/reset-password"
}
# password_created — когда создан пароль человека (Keycloak: createdDate), чтобы увидеть, что отказ его не менял
password_created() {
  admin_api "$KC/admin/realms/$REALM/users/$(user_id)/credentials" | python3 -c 'import json,sys; print(next(c["createdDate"] for c in json.load(sys.stdin) if c["type"] == "password"))'
}
mail_link() {
  local link
  for _ in 1 2 3 4 5 6 7 8 9 10; do
    link=$(curl -s "$MAILPIT/api/v1/search?query=to:$1" | python3 -c '
import json,sys,re,html,urllib.request
messages = json.load(sys.stdin)["messages"]
if messages:
    body = json.load(urllib.request.urlopen(sys.argv[1] + "/api/v1/message/" + messages[0]["ID"]))
    links = [html.unescape(l) for l in re.findall(r"href=\"([^\"]+)\"", body["HTML"] or "") if "action-token" in l]
    print(links[0] if links else "")' "$MAILPIT")
    [ -n "$link" ] && { echo "$link"; return; }
    sleep 1
  done
}
# reset_open <jar> <ссылка из письма> — страница смены пароля по ссылке «Забыли пароль»
reset_open() {
  local h="$WORK/h"
  curl -s -o /dev/null -D "$h" -b "$1" -c "$1" "$2"
  curl -s -o "$WORK/page.html" -b "$1" -c "$1" "$(header "$h" location)"
  kc_page "$WORK/page.html"
}
# reset_request <jar> <логин> — «Забыли пароль?» со страницы входа
reset_request() {
  local jar=$1 h="$WORK/h" page="$WORK/page.html" url
  curl -s -o /dev/null -D "$h" -b "$jar" -c "$jar" "$API/auth/login?return_to=/me/"
  curl -s -o "$page" -b "$jar" -c "$jar" "$(header "$h" location)"
  url=$(kc "$page" 'c["url"]["loginResetCredentialsUrl"] if c["realm"]["resetPasswordAllowed"] else ""')
  curl -s -o "$page" -b "$jar" -c "$jar" "$KC$url"
  curl -s -o "$page" -b "$jar" -c "$jar" --data-urlencode "username=$2" "$(form_action "$page")"
}

echo "0. Подготовка"
remove_user
curl -s -X DELETE "$MAILPIT/api/v1/search?query=to:$EMAIL" > /dev/null
USER_JSON=$(python3 -c 'import json,sys; print(json.dumps({"username": sys.argv[1], "enabled": True, "email": sys.argv[2], "emailVerified": True,
  "attributes": {"phone": ["+" + sys.argv[1]]}, "credentials": [{"type": "password", "value": sys.argv[3], "temporary": False}]}))' "$PHONE" "$EMAIL" "$PASSWORD")
check "пользователь проверки заведён (пароль $PASSWORD — не утёкший)" "$(admin_api -o /dev/null -w '%{http_code}' -d "$USER_JSON" "$KC/admin/realms/$REALM/users")" 201
check "политика паролей realm содержит platformPwned" \
  "$(admin_api "$KC/admin/realms/$REALM" | python3 -c 'import json,sys; print("platformPwned(on)" in json.load(sys.stdin)["passwordPolicy"])')" True
check "Test1234! и пароли проверки скриптов заглушка не считает утёкшими" \
  "$(for p in 'Test1234!' 'Changed1234!' 'Legacy-7!' 'Other1234!'; do
       h=$(python3 -c 'import hashlib,sys; print(hashlib.sha1(sys.argv[1].encode()).hexdigest().upper())' "$p")
       dc exec -T pwned-stub python -c 'import sys,urllib.request; print(urllib.request.urlopen(urllib.request.Request("http://127.0.0.1:8191/range/" + sys.argv[1][:5], headers={"Add-Padding": "true"})).read().decode())' "$h" | grep -c "${h:5}"
     done | tr '\n' ' ')" "0 0 0 0 "

echo "1. Настройка проекта"
check "по умолчанию включена, сервис проверки доступен" "$(pwned GET)" "200 enabled=True available=True"
check "без права sign-in.manage — отказ" "$(command curl -s -o /dev/null -w '%{http_code}' -H "$CSRF_HEADER" "$API/auth/admin/pwned-password-settings")" 401

echo "2. Смена пароля на странице Keycloak (действие из кабинета)"
JAR="$WORK/jar"; : > "$JAR"
check "вход пользователя проверки" "$(login "$JAR" /account/ "$PHONE")" /account/
check "страница смены пароля — тема platform" "$(aia "$JAR" update-password)" login-update-password.ftl
CREATED=$(password_created)
check "утёкший пароль — отказ с понятным сообщением" \
  "$(aia_submit "$JAR" --data-urlencode "password-new=$LEAKED" --data-urlencode "password-confirm=$LEAKED")" "keycloak: $MESSAGE"
check "остались на странице смены пароля" "$(kc_page "$WORK/page.html")" login-update-password.ftl
check "пароль прежний: отказ его не менял" "$(password_created)" "$CREATED"
check "обычный пароль принят — возврат с action_status=success" \
  "$(aia_submit "$JAR" --data-urlencode "password-new=$CLEAN_PASSWORD" --data-urlencode "password-confirm=$CLEAN_PASSWORD")" \
  "/account/?action=update-password&action_status=success"
check "новый пароль подходит" "$(login "$WORK/new1" /account/ "$PHONE" "$CLEAN_PASSWORD")" /account/
check "прежний пароль ($PASSWORD) больше не подходит — значит, до этого он и действовал" "$(login "$WORK/old1" /account/ "$PHONE" | cut -c1-9)" "keycloak:"
check "утёкший пароль не подходит для входа" "$(login "$WORK/leaked1" /account/ "$PHONE" "$LEAKED" | cut -c1-9)" "keycloak:"

echo "3. «Забыли пароль» и Admin API"
reset_request "$WORK/forgot" "$PHONE"
LINK=$(mail_link "$EMAIL")
check "письмо со ссылкой пришло" "$([ -n "$LINK" ] && echo да || echo нет)" да
check "ссылка ведёт на страницу смены пароля" "$(reset_open "$WORK/forgot" "$LINK")" login-update-password.ftl
check "утёкший пароль при сбросе — отказ с тем же сообщением" \
  "$(aia_submit "$WORK/forgot" --data-urlencode "password-new=$LEAKED" --data-urlencode "password-confirm=$LEAKED")" "keycloak: $MESSAGE"
check "обычный пароль при сбросе принят" \
  "$(aia_submit "$WORK/forgot" --data-urlencode "password-new=$OTHER_CLEAN" --data-urlencode "password-confirm=$OTHER_CLEAN" | cut -c1-4)" "/me/"
ID=$(user_id)
RESET_JSON=$(python3 -c 'import json,sys; print(json.dumps({"type": "password", "value": sys.argv[1], "temporary": False}))' "$LEAKED")
check "Admin API Keycloak: утёкший пароль не ставится (400)" \
  "$(admin_api -o "$WORK/admin.json" -w '%{http_code}' -X PUT -d "$RESET_JSON" "$KC/admin/realms/$REALM/users/$ID/reset-password") $(grep -c 'invalidPasswordPwnedMessage\|найден в известных утечках' "$WORK/admin.json")" "400 1"
check "пароль после отказов — $OTHER_CLEAN (вход работает)" "$(login "$WORK/new2" /account/ "$PHONE" "$OTHER_CLEAN")" /account/

echo "4. Наружу уходят только 5 символов хеша"
CLEAN_PREFIX=$(python3 -c 'import hashlib,sys; print(hashlib.sha1(sys.argv[1].encode()).hexdigest().upper()[:5])' "$CLEAN_PASSWORD")
REQUESTS=$(requests_log)
echo "  (префикс нового пароля — $CLEAN_PREFIX; запросов к заглушке: $(echo "$REQUESTS" | python3 -c 'import json,sys; print(len(json.load(sys.stdin)))'))"
check "в журнале запросов заглушки — только префиксы из 5 hex-символов, и все с Add-Padding" \
  "$(echo "$REQUESTS" | python3 -c '
import json,re,sys
r = json.load(sys.stdin)
print(len(r) > 0, all(re.fullmatch("[0-9A-F]{5}", x["prefix"]) for x in r), all(x["padding"] for x in r))')" "True True True"
check "Keycloak спрашивал заглушку про префикс принятого пароля" "$(echo "$REQUESTS" | grep -c "\"$CLEAN_PREFIX\"")" 1
check "метрика: проверено утёкших и чистых — есть" \
  "$([ "$(pwned_count checked_pwned)" -ge 2 ] && [ "$(pwned_count checked_clean)" -ge 2 ] && echo да || echo нет)" да

echo "5. Вход по уже существующему утёкшему паролю не блокируется"
check "политика выключена" "$(pwned PUT '{"enabled":false}')" "200 enabled=False available=True"
check "утёкший пароль ставится (политики нет)" "$(change_password "$WORK/j5" "$OTHER_CLEAN" "$LEAKED")" "/account/?action=update-password&action_status=success"
check "политика включена снова" "$(pwned PUT '{"enabled":true}')" "200 enabled=True available=True"
check "вход с этим паролем — работает: пароль проверяется, а не ставится" "$(login "$WORK/leaked2" /account/ "$PHONE" "$LEAKED")" /account/
check "а новая смена на утёкший по-прежнему отклоняется" \
  "$(aia "$WORK/leaked2" update-password > /dev/null; aia_submit "$WORK/leaked2" --data-urlencode "password-new=$LEAKED" --data-urlencode "password-confirm=$LEAKED")" "keycloak: $MESSAGE"
check "вход со старым утёкшим паролем не просит сменить его" "$(login "$WORK/leaked3" /me/ "$PHONE" "$LEAKED")" /me/

echo "6. Сервис проверки недоступен — пароль принимается"
check "пароль человека — обычный" "$(set_password "$CLEAN_PASSWORD")" 204
UNSEEN="Unseen-$(date +%s)-pass-4417!"
ERRORS_BEFORE=$(pwned_count error)
dc stop pwned-stub > /dev/null 2>&1
check "pwned-stub остановлен" "$(dc ps --services --status running | grep -cx pwned-stub)" 0
check "пароль, которого кэш не знает, принят (чужой сбой не блокирует людей)" \
  "$(change_password "$WORK/j6" "$CLEAN_PASSWORD" "$UNSEEN")" "/account/?action=update-password&action_status=success"
check "вход с ним работает" "$(login "$WORK/unseen" /account/ "$PHONE" "$UNSEEN")" /account/
WARN_RE='Проверка паролей по базам утечек недоступна \((timeout|io_error|http_[0-9a-z]+|redirect|bad_response)\)'
WARNINGS=$(dc logs --no-log-prefix keycloak 2>&1 | grep -c -E "$WARN_RE")
check "в журнале плагина — предупреждение с кратким кодом причины" "$([ "$WARNINGS" -gt 0 ] && echo да || echo нет)" да
check "в предупреждении нет адреса сервиса и пароля" \
  "$(dc logs --no-log-prefix keycloak 2>&1 | grep -E "$WARN_RE" | grep -c -F -e pwned-stub -e "$UNSEEN" -e "$CLEAN_PASSWORD")" 0
UNSEEN_2="Unseen-2-$(date +%s)-pass-8830!"
check "в паузе после сбоя следующий пароль принят сразу (сервис не вызывается)" \
  "$(change_password "$WORK/j6c" "$UNSEEN" "$UNSEEN_2")" "/account/?action=update-password&action_status=success"
check "и предупреждение не повторилось (раз за паузу, а не на каждую проверку)" \
  "$(dc logs --no-log-prefix keycloak 2>&1 | grep -c -E "$WARN_RE")" "$WARNINGS"
check "метрика result=error выросла" "$([ "$(pwned_count error)" -gt "$ERRORS_BEFORE" ] && echo да || echo нет)" да
check "кэш на 10 минут: утёкший префикс, уже проверенный, отклоняется и пока заглушка недоступна" \
  "$(change_password "$WORK/j6b" "$UNSEEN_2" "$LEAKED")" "keycloak: $MESSAGE"
dc start pwned-stub > /dev/null 2>&1
for _ in $(seq 1 30); do dc ps pwned-stub --format '{{.Health}}' 2>/dev/null | grep -q healthy && break; sleep 1; done
check "заглушка снова отвечает — проверка снова идёт к ней" "$(dc ps pwned-stub --format '{{.Health}}')" healthy

echo "7. Настройка выключена в админке"
JOURNAL_BEFORE=$(audit_count)
check "пароль человека — обычный" "$(set_password "$CLEAN_PASSWORD")" 204
check "выключаем" "$(pwned PUT '{"enabled":false}')" "200 enabled=False available=True"
check "утёкший пароль принят" "$(change_password "$WORK/j7" "$CLEAN_PASSWORD" "$LEAKED" )" "/account/?action=update-password&action_status=success"
check "включаем — политика realm вернулась, остальные правила на месте" \
  "$(pwned PUT '{"enabled":true}' > /dev/null; admin_api "$KC/admin/realms/$REALM" | python3 -c 'import json,sys; print(json.load(sys.stdin)["passwordPolicy"])')" \
  "length(8) and maxLength(128) and notUsername and platformPwned(on)"
check "повторное включение ничего не меняет" "$(pwned PUT '{"enabled":true}')" "200 enabled=True available=True"
check "тело без enabled — 400" "$(pwned PUT '{}' | cut -c1-3)" 400
check "изменения настройки — в журнале действий (выключили и включили: две записи)" "$(( $(audit_count) - JOURNAL_BEFORE ))" 2

echo "8. Пароль и хеш — не в журналах"
FULL_HASH=$(python3 -c 'import hashlib,sys; print(hashlib.sha1(sys.argv[1].encode()).hexdigest().upper())' "$LEAKED")
LOGS=$(dc logs --no-log-prefix keycloak pwned-stub auth-service 2>&1)
check "пароль не в журналах" "$(echo "$LOGS" | grep -c -F "$LEAKED")" 0
check "чистые пароли не в журналах" "$(echo "$LOGS" | grep -c -F -e "$CLEAN_PASSWORD" -e "$OTHER_CLEAN")" 0
check "полный SHA-1 и его хвост не в журналах" "$(echo "$LOGS" | grep -ci -e "$FULL_HASH" -e "${FULL_HASH:5}")" 0

summary
