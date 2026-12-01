#!/usr/bin/env bash
# Проверка 15.1: согласие на обработку персональных данных. Админ проекта включает согласие в настройках (/auth/admin/consent-settings),
# человек при входе видит экран согласия (действие platform-consent), соглашается — запись видна в карточке и в журнале входов;
# при новой версии экран возвращается; отказ не продолжает вход (access_denied) и согласие не записывает.
# Запуск: стенд поднят (Docker: сервис :8080, Keycloak :8180, плагин с действием platform-consent, realm версии 6), затем
#   scripts/keycloak/check-consent.sh
# Человек — пользователь песочницы с номером PERSON (по умолчанию 79990000001, пароль $PASSWORD). Скрипт в конце выключает согласие и стирает
# записи согласия у этого человека.
set -uo pipefail

# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"

PERSON="${PERSON:-79990000001}"
KC="${KC:-http://localhost:${KEYCLOAK_PORT:-8180}}"
REALM="${REALM:-sandbox}"
DOC_URL="https://example.com/privacy-policy"

require_service
ADMIN="$WORK/admin"; : > "$ADMIN"
login "$ADMIN" /admin/ 1234567890 > /dev/null

# api <метод> <путь> [тело] — печатает «<код> <код ошибки или ok>»; ответ — в $WORK/r.json
api() {
  local args=(-s -o "$WORK/r.json" -w '%{http_code}' -b "$ADMIN" -X "$1" -H 'Content-Type: application/json')
  [ -n "${3:-}" ] && args+=(--data-raw "$3")
  curl "${args[@]}" "$API$2"
  printf ' '
  python3 -c '
import json,sys
try: d=json.load(open(sys.argv[1]))
except Exception: print("—"); sys.exit()
print(d["error"]["messages"][0]["code"] if d.get("error") else "ok")' "$WORK/r.json"
}
field() { python3 -c "import json,sys; r=json.load(open('$WORK/r.json'))['result']; print($1)"; }

# Пользователь и его записи согласия — мастер-админкой Keycloak.
MASTER=$(master_token)
person_id() {
  curl -s -H "Authorization: Bearer $MASTER" "$KC/admin/realms/$REALM/users?username=$PERSON&exact=true" |
    python3 -c 'import json,sys; r=json.load(sys.stdin); print(r[0]["id"] if r else "")'
}
clear_person_consent() {
  local id; id=$(person_id)
  [ -n "$id" ] || return 0
  curl -s -H "Authorization: Bearer $MASTER" "$KC/admin/realms/$REALM/users/$id" |
    python3 -c '
import json,sys
u=json.load(sys.stdin)
u["attributes"]={k:v for k,v in u.get("attributes",{}).items() if not k.startswith("platform.consent.")}
print(json.dumps(u))' |
    curl -s -o /dev/null -X PUT -H "Authorization: Bearer $MASTER" -H 'Content-Type: application/json' -d @- "$KC/admin/realms/$REALM/users/$id"
}
cleanup() {
  api PUT /auth/admin/consent-settings '{"enabled":false}' > /dev/null
  clear_person_consent
  rm -rf "$WORK"
}
trap cleanup EXIT
clear_person_consent
api PUT /auth/admin/consent-settings '{"enabled":false}' > /dev/null

# enter <jar> <логин> — вход паролем до первой остановки; печатает «consent» (экран согласия), «ok» (вошёл) или ошибку
enter() {
  local jar=$1 out
  : > "$jar"
  out=$(login_until_done "$jar" /me/ "$2" "$PASSWORD") || { echo "$out"; return; }
  # Успешный пароль: либо сразу callback сервиса, либо переход на обязательное действие — открываем его страницу.
  if [[ "$out" == *"required-action?execution=platform-consent"* ]]; then
    curl -s -o "$WORK/page.html" -b "$jar" -c "$jar" "$out"
    [ "$(kc_page "$WORK/page.html")" = platform-consent.ftl ] && echo consent || echo "другая страница: $(kc_page "$WORK/page.html")"
    return
  fi
  echo ok
}
# answer <jar> accept|decline — ответ на экран согласия; печатает, куда вернул Keycloak
answer() {
  local jar=$1 h="$WORK/h"
  curl -s -o "$WORK/page.html" -D "$h" -b "$jar" -c "$jar" --data-urlencode "$2=" "$(form_action "$WORK/page.html")"
  header "$h" location
}

echo "1. Настройки: по умолчанию выключено, проверка значений"
check "по умолчанию — выключено" "$(api GET /auth/admin/consent-settings) $(field 'r["enabled"]')" "200 ok False"
check "включить без версии и ссылки — отказ" "$(api PUT /auth/admin/consent-settings '{"enabled":true}')" "400 value.is.required"
BODY='{"enabled":true,"version":"v1","url":"http://example.com/p"}'
check "ссылка не https — отказ" "$(api PUT /auth/admin/consent-settings "$BODY")" "400 invalid.format"
check "javascript:-ссылка — отказ" "$(api PUT /auth/admin/consent-settings '{"enabled":true,"version":"v1","url":"javascript:alert(1)"}')" "400 invalid.format"

echo "2. Согласие выключено: вход как раньше"
check "вход без экрана согласия" "$(enter "$WORK/j0" "$PERSON")" ok

echo "3. Включить: первый вход показывает экран"
BODY='{"enabled":true,"version":"v1","url":"'$DOC_URL'","text":"Текст проверки"}'
check "включено" "$(api PUT /auth/admin/consent-settings "$BODY")" "200 ok"
check "настройки читаются" "$(api GET /auth/admin/consent-settings) $(field 'r["version"]') $(field 'r["enabled"]')" "200 ok v1 True"
PID=$(person_id)
check "в карточке согласия ещё нет" "$(api GET "/auth/admin/users/$PID") $(field 'r.get("consent")')" "200 ok None"
J1="$WORK/j1"
check "новый вход — экран согласия" "$(enter "$J1" "$PERSON")" consent
check "на экране — версия и ссылка проекта" \
  "$(kc "$WORK/page.html" 'c.get("consentVersion", "") + " " + c.get("consentUrl", "")')" "v1 $DOC_URL"

echo "4. Согласие: запись в карточке и в журнале"
LOC=$(answer "$J1" accept)
check "после «Согласен» — возврат в сервис" "$([[ "$LOC" == *"/auth/callback"* ]] && echo yes)" yes
check "версия, способ входа и актуальность в карточке" \
  "$(api GET "/auth/admin/users/$PID") $(field 'r["consent"]["version"]') $(field 'r["consent"]["channel"]') $(field 'r["consent"]["outdated"]')" "200 ok v1 password False"
check "журнал входов: согласие подписано" \
  "$(api GET "/auth/admin/login-events?userId=$PID&pageSize=50"; python3 -c "
import json; r=json.load(open('$WORK/r.json'))['result']
print(any(i.get('description')=='Согласие на обработку данных (версия v1)' for i in r['items']))")" "200 ok
True"
check "повторный вход той же версии — без экрана" "$(enter "$WORK/j2" "$PERSON")" ok

echo "5. Новая версия: экран возвращается"
BODY='{"enabled":true,"version":"v2","url":"'$DOC_URL'"}'
check "версия изменена" "$(api PUT /auth/admin/consent-settings "$BODY")" "200 ok"
check "в карточке — согласие не актуально" "$(api GET "/auth/admin/users/$PID") $(field 'r["consent"]["outdated"]')" "200 ok True"
J3="$WORK/j3"
check "вход — снова экран согласия" "$(enter "$J3" "$PERSON")" consent

# Параметр kc_action в ссылке входа не должен обходить согласие (ссылку собирает тот, кто входит).
JK="$WORK/jk"; : > "$JK"
curl -s -o /dev/null -D "$WORK/h-kc" -b "$JK" -c "$JK" "$API/auth/login?return_to=/me/"
KCURL="$(header "$WORK/h-kc" location)&kc_action=UPDATE_PROFILE"
curl -s -o "$WORK/page-kc.html" -D "$WORK/h-kc" -b "$JK" -c "$JK" "$KCURL"
curl -s -o "$WORK/page-kc.html" -D "$WORK/h-kc" -b "$JK" -c "$JK" --data-urlencode "username=$PERSON" --data-urlencode "password=$PASSWORD" "$(form_action "$WORK/page-kc.html")"
NEXT="$(header "$WORK/h-kc" location)"
[ -n "$NEXT" ] && curl -s -o "$WORK/page-kc.html" -b "$JK" -c "$JK" "$NEXT"
check "kc_action в ссылке входа не обходит согласие" "$(kc_page "$WORK/page-kc.html")" platform-consent.ftl

echo "6. Отказ: вход не продолжается, согласие не записано"
LOC=$(answer "$J3" decline)
check "отказ — возврат с ошибкой access_denied" "$([[ "$LOC" == *"error=access_denied"* ]] && echo yes)" yes
check "версия в карточке прежняя (v1)" "$(api GET "/auth/admin/users/$PID") $(field 'r["consent"]["version"]')" "200 ok v1"
check "журнал входов: отказ подписан" \
  "$(api GET "/auth/admin/login-events?userId=$PID&pageSize=50"; python3 -c "
import json; r=json.load(open('$WORK/r.json'))['result']
print(any(i.get('description')=='Отказ от согласия' for i in r['items']))")" "200 ok
True"
check "после отказа вход всё ещё требует согласия" "$(enter "$WORK/j4" "$PERSON")" consent

echo "7. Журнал настроек: без текста и ссылки"
check "аудит: смена настроек записана" \
  "$(api GET '/auth/admin/audit?pageSize=20' > /dev/null; grep -c 'Согласие: настройки изменены' "$WORK/r.json" | awk '{print ($1>0) ? "yes" : "no"}')" yes
check "аудит: текста документа в журнале нет" "$(grep -c 'Текст проверки' "$WORK/r.json")" 0

summary
