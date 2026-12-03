#!/usr/bin/env bash
# Проверка 17.4: привязка внешнего входа (Яндекс ID, Госуслуги) подтверждением кодом — для тех, у кого нет пароля.
#   Внешний сервис нашёл существующий аккаунт (по номеру или подтверждённой почте) → «Привязать?» → у кого пароля нет: код (не пароль)
#   на подтверждённую почту или номер ЭТОГО аккаунта — не на то, что вернул внешний сервис; те же паузы, лимиты по номеру и блокировка
#   после 5 неверных кодов, что у входа по коду; код привязки одноразовый. Верный код — привязка и вход, человеку приходит
#   «к аккаунту привязан внешний вход» (письмо, а без почты — SMS). Подтвердить нечем (почта не подтверждена, номера нет) — привязки нет.
#   У кого пароль есть — экран пароля, как раньше (регрессия), и тоже уведомление.
# Запуск: стенд поднят (docker compose up -d --build --wait: сервис :8080, Keycloak :8180, Mailpit :8025, заглушка провайдеров и телефонии :8190), затем
#   scripts/keycloak/check-link-by-code.sh
# Люди — свои аккаунты песочницы без пароля (скрипт заводит и удаляет их сам); персоны Яндекс ID — в infra/idp-stub/stub.py.
# Повторный запуск — с начала; если прошлый запуск был меньше минуты назад, скрипт ждёт паузу перед повторной отправкой кода (как check-code-login.sh).
set -uo pipefail

# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"

KC="${KC:-http://localhost:${KEYCLOAK_PORT:-8180}}"
STUB="${STUB:-http://localhost:${IDP_STUB_PORT:-8190}}"
MAILPIT="${MAILPIT:-http://localhost:${MAILPIT_UI_PORT:-8025}}"
REALM=sandbox
PHONE_ONLY=79990000121       # без пароля, только телефон (персона nopass)
MAIL_ONLY=linkcode-mail      # без пароля, только подтверждённая почта (персона nopassmail)
MAIL_ONLY_EMAIL=nopass.mail@sandbox.test
NO_CHANNEL=linkcode-nochannel   # без пароля, почта не подтверждена, номера нет (персона nochannel)
NO_CHANNEL_EMAIL=nochannel@sandbox.test
LOCKED=79990000122           # без пароля, только телефон: проверка блокировки (персона locked)
PROFILE_EMAIL=nopass.yandex@sandbox.test   # почта из профиля Яндекса у персоны nopass — код на неё не должен уйти
SUBJECT_CODE='Код для привязки входа'
SUBJECT_LINKED='К аккаунту привязан внешний вход'

require_service
[ "$(curl -s -o /dev/null -w '%{http_code}' "$STUB/health")" = 200 ] || { echo "Заглушка не отвечает на $STUB/health (docker compose up -d idp-stub)"; exit 1; }
[ "$(curl -s -o /dev/null -w '%{http_code}' "$MAILPIT/livez")" = 200 ] || [ "$(curl -s -o /dev/null -w '%{http_code}' "$MAILPIT/api/v1/info")" = 200 ] \
  || { echo "Mailpit не отвечает на $MAILPIT"; exit 1; }
[ -n "$(master_token)" ] || { echo "Нет токена мастер-админки"; exit 1; }

# admin <метод> <путь> [json] — Admin API realm; печатает ответ. Токен — свежий на каждый запрос: проверка идёт минуты (паузы кодов), токен живёт меньше.
admin() {
  curl -s -X "$1" -H "Authorization: Bearer $(master_token)" -H 'Content-Type: application/json' \
    ${3:+--data "$3"} "$KC/admin/realms/$REALM$2"
}
user_id() { admin GET "/users?username=$1&exact=true" | python3 -c 'import json,sys; u=json.load(sys.stdin); print(u[0]["id"] if u else "")'; }
remove_user() { local id; id=$(user_id "$1"); [ -z "$id" ] || admin DELETE "/users/$id" > /dev/null; }
# links <логин> — привязанные внешние входы: «провайдер:id» через пробел
links() {
  admin GET "/users/$(user_id "$1")/federated-identity" |
    python3 -c 'import json,sys; print(" ".join(sorted(l["identityProvider"] + ":" + l["userId"] for l in json.load(sys.stdin))))'
}
unlink() { admin DELETE "/users/$(user_id "$1")/federated-identity/yandex" > /dev/null; }
# create_user <логин> <почта или -> <подтверждена: true|false> <телефон или -> — аккаунт БЕЗ пароля; телефон — атрибут phone
create_user() {
  python3 -c 'import json,sys
u, email, verified, phone = sys.argv[1:5]
body = {"username": u, "enabled": True, "attributes": {"active_mode": ["customer"]}}
if email != "-": body.update({"email": email, "emailVerified": verified == "true"})
if phone != "-": body["attributes"]["phone"] = ["+" + phone]
print(json.dumps(body))' "$1" "$2" "$3" "$4" | admin POST /users @- > /dev/null
}
has_password() {
  admin GET "/users/$(user_id "$1")/credentials" | python3 -c 'import json,sys; print(any(c["type"] == "password" for c in json.load(sys.stdin)))'
}

# --- Письма (Mailpit) ---
# mails <почта> <тема> — сколько писем с темой на адрес
mails() {
  curl -s "$MAILPIT/api/v1/search?query=to:$1" | python3 -c '
import json,sys
print(sum(1 for m in json.load(sys.stdin)["messages"] if m["Subject"] == sys.argv[1]))' "$2"
}
wait_mails() { local i; for i in $(seq 1 15); do [ "$(mails "$1" "$2")" -ge "$3" ] && return 0; sleep 1; done; return 1; }
# mail_text <почта> <тема> — текст (в одну строку) последнего письма с темой
mail_text() {
  curl -s "$MAILPIT/api/v1/search?query=to:$1" | python3 -c '
import json,sys,urllib.request
found = [m for m in json.load(sys.stdin)["messages"] if m["Subject"] == sys.argv[3]]
if found:
    print(" ".join(json.load(urllib.request.urlopen(sys.argv[2] + "/api/v1/message/" + found[0]["ID"]))["Text"].split()))' "$1" "$MAILPIT" "$2"
}
mail_code() { mail_text "$1" "$SUBJECT_CODE" | grep -o '[0-9]\{6\}' | head -1; }
forget_mails() { curl -s -o /dev/null -X DELETE "$MAILPIT/api/v1/search?query=to:$1"; }
# sms_with <номер> <текст> — сколько SMS на номер с этим текстом (заглушка телефонии)
sms_with() {
  curl -s "$PHONE_STUB/messages?to=$1" | python3 -c 'import json,sys; print(sum(1 for m in json.load(sys.stdin) if m["kind"] == "sms" and sys.argv[1] in m.get("text", "")))' "$2"
}

# --- Внешний вход через заглушку (как check-external-login.sh) ---
ext_login() {
  local jar=$1 h="$WORK/h" page="$WORK/page.html" url
  curl -s -o /dev/null -D "$h" -b "$jar" -c "$jar" "$API/auth/login?return_to=/me/"
  curl -s -o "$page" -D "$h" -b "$jar" -c "$jar" "$(header "$h" location)"
  url=$(kc "$page" "next(p['loginUrl'] for p in c['social']['providers'] if p['alias'] == '$2')")
  [ -n "$url" ] || { echo "нет кнопки $2"; return; }
  curl -s -o /dev/null -D "$h" -b "$jar" -c "$jar" "$KC$url"
  curl -s -o "$WORK/stub.html" "$(header "$h" location)"
}
ext_pick() {
  local jar=$1 link
  link=$(grep -o "data-key=\"$2\" href=\"[^\"]*\"" "$WORK/stub.html" | sed 's/.*href="//; s/"$//; s/&amp;/\&/g')
  [ -n "$link" ] || { echo "на странице заглушки нет «$2»"; return; }
  ext_follow "$jar" "$STUB$link"
}
ext_follow() {
  local jar=$1 url=$2 h="$WORK/h" page="$WORK/page.html" i template
  for i in $(seq 1 10); do
    case "$url" in /*) url="$KC$url" ;; esac
    if [[ "$url" == "$API/auth/callback"* ]]; then
      curl -s -o /dev/null -D "$h" -b "$jar" -c "$jar" "$url"
      echo "→ $(header "$h" location)"
      return
    fi
    curl -s -o "$page" -D "$h" -b "$jar" -c "$jar" "$url"
    url=$(header "$h" location)
    if [ -z "$url" ]; then
      template=$(kc_page "$page")
      echo "страница ${template:-без kcContext ($(head -c 120 "$page"))}$(feedback "$page" | sed 's/^./: &/')"
      return
    fi
  done
  echo "слишком много редиректов"
}
submit() {
  local jar=$1 action h="$WORK/h"
  shift
  action=$(form_action "$WORK/page.html")
  curl -s -o "$WORK/page.html" -D "$h" -b "$jar" -c "$jar" "$@" "$action"
  local next; next=$(header "$h" location)
  if [ -z "$next" ]; then echo "страница $(kc_page "$WORK/page.html")$(feedback "$WORK/page.html" | sed 's/^./: &/')"; return; fi
  ext_follow "$jar" "$next"
}
me() { curl -s -b "$1" "$API/me/" | python3 -c "import json,sys; r=json.load(sys.stdin)['result']; print($2)"; }
logout() { status "$1" POST /auth/logout > /dev/null; }
# link_screen <jar> <персона> — Яндекс → «Привязать?» → «Привязать»; печатает шаг (страница Keycloak). Экран — в $WORK/page.html.
# Если от прошлого прогона осталась пауза перед повтором — ждём её и отправляем код заново.
link_screen() {
  local jar=$1 step wait
  ext_login "$jar" yandex > /dev/null
  step=$(ext_pick "$jar" "$2" | cut -d: -f1)
  [ "$step" = "страница login-idp-link-confirm.ftl" ] || { echo "нет «Привязать?»: $step"; return; }
  step=$(submit "$jar" --data-urlencode submitAction=linkAccount)
  if [[ "$(feedback "$WORK/page.html")" == "Код уже отправлен"* ]]; then
    wait=$(feedback "$WORK/page.html" | grep -o 'через [0-9]* с' | head -1 | grep -o '[0-9]*')
    echo "  … пауза перед повтором от прошлого прогона: ждём ${wait} с" >&2
    sleep "$((wait + 1))"
    code_send_again "$jar" > /dev/null
  fi
  echo "${step%%:*}"
}

cleanup() {
  for login in $PHONE_ONLY $MAIL_ONLY $NO_CHANNEL $LOCKED yandex-1130000021 yandex-1130000022 yandex-1130000023 yandex-1130000024; do remove_user "$login"; done
  unlink 79990000001
}
trap 'cleanup; rm -rf "$WORK"' EXIT

echo "0. С начала: аккаунты без пароля и прошлые привязки"
cleanup
create_user "$PHONE_ONLY" - false "$PHONE_ONLY"
create_user "$MAIL_ONLY" "$MAIL_ONLY_EMAIL" true -
create_user "$NO_CHANNEL" "$NO_CHANNEL_EMAIL" false -
create_user "$LOCKED" - false "$LOCKED"
for email in $MAIL_ONLY_EMAIL $PROFILE_EMAIL customer@sandbox.test; do forget_mails "$email"; done
check "аккаунт по номеру — без пароля" "$(has_password "$PHONE_ONLY")" False
check "аккаунт по почте — без пароля" "$(has_password "$MAIL_ONLY")" False
check "у покупателя пароль есть" "$(has_password 79990000001)" True

echo "1. Номер аккаунта без пароля: «Привязать» → код на номер аккаунта"
JAR="$WORK/jar1"; : > "$JAR"
check "после «Привязать» — экран кода, а не пароля" "$(link_screen "$JAR" nopass)" "страница platform-code-login.ftl"
check "это подтверждение привязки, канал — SMS или звонок на номер" "$(kc "$WORK/page.html" 'c["codeLink"] + " " + c["codeChannel"]')" "true SMS"
check "номер на экране скрыт частично" "$(kc "$WORK/page.html" 'c["codeTarget"]')" "+7 *** ***-**-21"
check "код ушёл на номер аккаунта (звонок или SMS)" "$([ "$(phone_count "$PHONE_ONLY")" -ge 1 ] && echo да || echo нет)" да
check "на почту из профиля Яндекса ничего не ушло" "$(mails "$PROFILE_EMAIL" "$SUBJECT_CODE")" 0
check "неверный код отклонён" "$(starts "$(submit "$JAR" --data-urlencode code=0000)" "страница platform-code-login.ftl: Неверный код. Осталось попыток:")" "страница platform-code-login.ftl: Неверный код. Осталось попыток:"
check "после неверного кода привязки нет" "$(links "$PHONE_ONLY")" ""
check "повтор раньше 60 с — второго кода нет" "$(starts "$(code_send_again "$JAR")" "Код уже отправлен")" "Код уже отправлен"
CODE=$(phone_code "$PHONE_ONLY")
NOTICES=$(sms_with "$PHONE_ONLY" "привязан вход через Яндекс ID")
check "верный код → вход (привязка выполнена)" "$(submit "$JAR" --data-urlencode "code=$CODE")" "→ /me/"
check "/me/: это аккаунт по номеру" "$(me "$JAR" 'r["phone"]')" "+$PHONE_ONLY"
check "привязка yandex:<id> на аккаунте" "$(links "$PHONE_ONLY")" "yandex:1130000021"
check "второго аккаунта yandex-<id> не заведено" "$(user_id yandex-1130000021)" ""
check "в «способах входа» появился Яндекс ID" "$(curl -s -b "$JAR" "$API/me/sign-in-methods" | python3 -c 'import json,sys; print(json.load(sys.stdin)["result"]["linkedProviders"])')" "['yandex']"
check "почты у аккаунта нет — уведомление пришло SMS на номер" "$(( $(sms_with "$PHONE_ONLY" "привязан вход через Яндекс ID") - NOTICES ))" 1
check "пароль так и не появился" "$(has_password "$PHONE_ONLY")" False
logout "$JAR"
ext_login "$JAR" yandex > /dev/null
check "следующий вход через Яндекс — сразу, без кода" "$(ext_pick "$JAR" nopass)" "→ /me/"
logout "$JAR"

echo "2. Код привязки одноразовый и не годится как код входа"
unlink "$PHONE_ONLY"
check "привязку сняли" "$(links "$PHONE_ONLY")" ""
JAR="$WORK/jar2"; : > "$JAR"
check "снова «Привязать» → экран кода" "$(link_screen "$JAR" nopass)" "страница platform-code-login.ftl"
check "прошлый (уже использованный) код не подтверждает привязку" "$(starts "$(submit "$JAR" --data-urlencode "code=$CODE")" "страница platform-code-login.ftl")" "страница platform-code-login.ftl"
check "привязки нет" "$(links "$PHONE_ONLY")" ""
JAR_LOGIN="$WORK/jar2b"; : > "$JAR_LOGIN"
check "код привязки не открывает вход по коду на этот номер" "$(code_start "$JAR_LOGIN" "+$PHONE_ONLY" > /dev/null; starts "$(code_submit "$JAR_LOGIN" 0000)" "keycloak: Неверный код")" "keycloak: Неверный код"

echo "3. Подтверждённая почта аккаунта без пароля: код письмом"
JAR="$WORK/jar3"; : > "$JAR"
check "после «Привязать» — экран кода" "$(link_screen "$JAR" nopassmail)" "страница platform-code-login.ftl"
check "это подтверждение привязки, канал — письмо" "$(kc "$WORK/page.html" 'c["codeLink"] + " " + c["codeChannel"] + " " + c["codeDelivery"]')" "true EMAIL EMAIL"
check "адрес на экране скрыт частично" "$(kc "$WORK/page.html" 'c["codeTarget"]')" "n***@sandbox.test"
check "письмо с кодом привязки пришло на почту аккаунта" "$(wait_mails "$MAIL_ONLY_EMAIL" "$SUBJECT_CODE" 1 && echo да || echo нет)" да
check "в письме — про привязку входа, не про вход" "$(mail_text "$MAIL_ONLY_EMAIL" "$SUBJECT_CODE" | grep -c 'привязываете')" 1
check "верный код из письма → вход (привязка выполнена)" "$(submit "$JAR" --data-urlencode "code=$(mail_code "$MAIL_ONLY_EMAIL")")" "→ /me/"
check "привязка yandex:<id>" "$(links "$MAIL_ONLY")" "yandex:1130000022"
check "письмо «привязан внешний вход» пришло на почту аккаунта" "$(wait_mails "$MAIL_ONLY_EMAIL" "$SUBJECT_LINKED" 1 && echo да || echo нет)" да
check "в письме — какой вход и проект" "$(mail_text "$MAIL_ONLY_EMAIL" "$SUBJECT_LINKED" | grep -c 'привязан вход через Яндекс ID')" 1
logout "$JAR"

echo "4. Подтвердить нечем: почта не подтверждена и номера нет"
JAR="$WORK/jar4"; : > "$JAR"
ext_login "$JAR" yandex > /dev/null
check "«Привязать?»" "$(ext_pick "$JAR" nochannel | cut -d: -f1)" "страница login-idp-link-confirm.ftl"
check "«Привязать» → понятный отказ, без кода" "$(submit "$JAR" --data-urlencode submitAction=linkAccount | cut -d: -f1)" "страница error.ftl"
check "сообщение: нет почты или номера для кода" "$(starts "$(feedback "$WORK/page.html")" "Привязать вход не получится: у аккаунта нет подтверждённой почты или номера")" "Привязать вход не получится: у аккаунта нет подтверждённой почты или номера"
check "письмо на непроверенную почту не ушло" "$(mails "$NO_CHANNEL_EMAIL" "$SUBJECT_CODE")" 0
check "привязки нет" "$(links "$NO_CHANNEL")" ""

echo "5. Пять неверных кодов — блокировка, верный код после неё не принимается"
JAR="$WORK/jar5"; : > "$JAR"
check "экран кода" "$(link_screen "$JAR" locked)" "страница platform-code-login.ftl"
RESULT=""
for i in 1 2 3 4 5 6; do
  RESULT=$(submit "$JAR" --data-urlencode code=0000)
  [[ "$RESULT" == *"Слишком много неверных попыток"* ]] && break
done
check "блокировка после неверных кодов" "$(starts "$RESULT" "страница platform-code-login.ftl: Слишком много неверных попыток")" "страница platform-code-login.ftl: Слишком много неверных попыток"
check "даже верный код не привязывает" "$(starts "$(submit "$JAR" --data-urlencode "code=$(phone_code "$LOCKED")")" "страница platform-code-login.ftl: Слишком много неверных попыток")" "страница platform-code-login.ftl: Слишком много неверных попыток"
check "привязки нет" "$(links "$LOCKED")" ""

echo "6. У кого пароль есть — экран пароля, как раньше"
JAR="$WORK/jar6"; : > "$JAR"
ext_login "$JAR" yandex > /dev/null
check "«Привязать?»" "$(ext_pick "$JAR" existing | cut -d: -f1)" "страница login-idp-link-confirm.ftl"
check "«Привязать» → пароль (не код)" "$(submit "$JAR" --data-urlencode submitAction=linkAccount | cut -d: -f1)" "страница login.ftl"
check "форма — только пароль (логин известен)" "$(kc "$WORK/page.html" 'c.get("usernameHidden")')" True
check "неверный пароль — не привязали" "$(submit "$JAR" --data-urlencode password=wrong | cut -d: -f1)" "страница login.ftl"
check "верный пароль → /me/" "$(submit "$JAR" --data-urlencode "password=$PASSWORD")" "→ /me/"
check "привязка yandex на покупателе" "$(links 79990000001)" "yandex:1130000002"
check "и здесь — письмо «привязан внешний вход»" "$(wait_mails customer@sandbox.test "$SUBJECT_LINKED" 1 && echo да || echo нет)" да
logout "$JAR"

summary
