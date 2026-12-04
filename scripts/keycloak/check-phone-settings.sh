#!/usr/bin/env bash
# Проверка поля номера проекта: страна по умолчанию (/auth/admin/phone-settings, плагин platform-phone, атрибут realm
# platform.phone.default-country) и разрешённые страны — это страны кодов (platform.codes.countries). Админ проекта читает и
# меняет настройку; неизвестная страна — отказ; страница входа получает настройки в ответе platform-branding (поле phone) без
# токена; смена номера на номер страны вне стран кодов отклоняется с понятным сообщением; российский вход по номеру и по почте — как раньше.
# Запуск: стенд поднят (Docker: сервис :8080, Keycloak :8180, заглушка телефонии :8190), затем
#   scripts/keycloak/check-phone-settings.sh
# Скрипт заводит своего пользователя, меняет страны кодов и в конце возвращает их и снимает страну по умолчанию.
set -uo pipefail

# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"

KC="${KC:-http://localhost:${KEYCLOAK_PORT:-8180}}"
REALM=sandbox
BRANDING="$KC/realms/$REALM/platform-branding"
PLUGIN="$KC/realms/$REALM/platform-phone/settings"
PERSON=79990000081         # покупатель, который меняет номер
PERSON_EMAIL=phone-settings@sandbox.test
BELARUS=375291234567       # номер страны, которой в кодах по умолчанию нет

# Все запросы к Keycloak — «с нового IP»: прошлые проверки не упрутся в капчу (KC_PROXY_HEADERS стенда).
IP="10.$((RANDOM % 250)).$((RANDOM % 250)).$((RANDOM % 250 + 1))"
curl() { command curl -H "$CSRF_HEADER" -H "X-Forwarded-For: $IP" "$@"; }

# токен мастер-админки живёт минуту — берём новый на каждый вызов
admin_api() { curl -s -H "Authorization: Bearer $(master_token < /dev/null)" -H 'Content-Type: application/json' "$@"; }
user_id() { admin_api "$KC/admin/realms/$REALM/users?username=$1&exact=true" | python3 -c 'import json,sys; u=json.load(sys.stdin); print(u[0]["id"] if u else "")'; }
remove_user() { local id; id=$(user_id "$1"); [ -z "$id" ] || admin_api -X DELETE "$KC/admin/realms/$REALM/users/$id" > /dev/null; }
create_user() {
  python3 -c 'import json,sys
print(json.dumps({"username": sys.argv[1], "enabled": True, "email": sys.argv[2], "emailVerified": True,
  "attributes": {"phone": ["+" + sys.argv[1]], "active_mode": ["customer"]},
  "credentials": [{"type": "password", "value": sys.argv[3], "temporary": False}]}))' "$1" "$2" "$PASSWORD" |
    admin_api -o /dev/null -w '%{http_code}' -d @- "$KC/admin/realms/$REALM/users"
}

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
# page_phone — поле phone из ответа platform-branding (без токена): «страна по умолчанию страны через запятую»
page_phone() {
  curl -s "$BRANDING" | python3 -c 'import json,sys; p=json.load(sys.stdin)["phone"]; print(p["defaultCountry"], ",".join(p["countries"]))'
}
# set_codes_countries <коды через запятую> — страны кодов проекта (атрибут realm platform.codes.countries, как пишет API кодов).
# PUT кодов принимает настройки только целиком, а лимиты стенда выше его пределов, поэтому пишем только страны.
set_codes_countries() {
  python3 -c 'import json,sys; print(json.dumps({"attributes": {"platform.codes.countries": sys.argv[1]}}))' "$1" > "$WORK/countries.json"
  [ "$(put_realm_attributes "$KC/admin/realms/$REALM" "$(master_token)" "$WORK/countries.json")" = 204 ] && echo "200 ok" || echo "не записали"
}
unset_attrs() {
  python3 -c 'import json; print(json.dumps({"attributes": {"platform.phone.default-country": "", "platform.codes.countries": ""}}))' > "$WORK/attrs.json"
  put_realm_attributes "$KC/admin/realms/$REALM" "$(master_token)" "$WORK/attrs.json" > /dev/null
}

PAGE() { echo "$WORK/page.html"; }
# start <jar> — «Сменить номер» из кабинета; печатает шаг страницы (phone, code) или куда вернули
start() {
  local jar=$1 h="$WORK/h"
  local url="$API/auth/login?return_to=/account/&action=update-phone"
  while [ -n "$url" ]; do
    curl -s -o "$(PAGE)" -D "$h" -b "$jar" -c "$jar" "$url"
    url=$(header "$h" location)
  done
  step
}
step() { kc "$(PAGE)" 'get("phoneStep") or get("templateName") or ""'; }
# post <jar> <поле=значение>… — отправить форму страницы; печатает шаг
post() {
  local jar=$1 action args=()
  shift
  action=$(form_action "$(PAGE)")
  for kv in "$@"; do args+=(--data-urlencode "$kv"); done
  curl -s -o "$(PAGE)" -D "$WORK/h" -b "$jar" -c "$jar" "${args[@]}" "$action"
  step
}
error() { feedback "$(PAGE)"; }

require_service
WORK=$(mktemp -d)
ADMIN="$WORK/admin"; : > "$ADMIN"
MANAGER="$WORK/manager"; : > "$MANAGER"
login "$ADMIN" /admin/ 1234567890 > /dev/null
login "$MANAGER" /admin/ 0987654321 > /dev/null
trap 'unset_attrs; remove_user "$PERSON"; rm -rf "$WORK"' EXIT
unset_attrs
remove_user "$PERSON"

echo "1. Плагин и права"
check "плагин без токена — нет" "$(curl -s -o /dev/null -w '%{http_code}' "$PLUGIN")" 401
check "админ проекта читает настройку" "$(api GET /auth/admin/phone-settings) $(field 'r["defaultCountry"]')" "200 ok RU"
check "менеджеру — нет" "$(curl -s -o /dev/null -w '%{http_code}' -b "$MANAGER" "$API/auth/admin/phone-settings")" 403
check "в таблице стран — все четырнадцать" "$(field 'len(r["catalog"])')" 14

echo "2. Разрешённые страны — страны кодов"
check "стенд: страны кодов — только «7»" "$(set_codes_countries 7)" "200 ok"
check "страны поля — Россия и Казахстан (один код набора)" "$(api GET /auth/admin/phone-settings) $(field '",".join(c["code"] for c in r["countries"])')" "200 ok RU,KZ"
check "добавили 375 — добавилась Беларусь" "$(set_codes_countries 7,375) $(api GET /auth/admin/phone-settings > /dev/null; field '",".join(c["code"] for c in r["countries"])')" "200 ok RU,BY,KZ"

echo "3. Страна по умолчанию"
check "выбрали Беларусь" "$(api PUT /auth/admin/phone-settings '{"defaultCountry":"BY"}') $(field 'r["defaultCountry"]')" "200 ok BY"
check "настройка читается" "$(api GET /auth/admin/phone-settings) $(field 'r["defaultCountry"]')" "200 ok BY"
check "неизвестная страна — отказ" "$(api PUT /auth/admin/phone-settings '{"defaultCountry":"XX"}')" "400 value.is.invalid"
check "пусто — отказ" "$(api PUT /auth/admin/phone-settings '{"defaultCountry":""}')" "400 value.is.required"
check "менеджеру менять нельзя" "$(curl -s -o /dev/null -w '%{http_code}' -b "$MANAGER" -X PUT -H 'Content-Type: application/json' -d '{"defaultCountry":"RU"}' "$API/auth/admin/phone-settings")" 403
check "в журнале действий — смена страны" \
  "$(api GET '/auth/admin/audit?pageSize=30' > /dev/null; grep -c 'ProjectPhoneChanged' "$WORK/r.json" | awk '{print ($1>0) ? "yes" : "no"}')" yes

echo "4. Страница входа получает настройки вместе с оформлением"
check "platform-branding без токена: страна и страны" "$(page_phone)" "BY RU,BY,KZ"
check "страна по умолчанию не из списка кодов — берётся первая из списка" \
  "$(set_codes_countries 7 > /dev/null; page_phone)" "RU RU,KZ"
check "страна из списка кодов — снова Беларусь" "$(set_codes_countries 7,375 > /dev/null; page_phone)" "BY RU,BY,KZ"
check "Беларусь убрали и выбрали Казахстан — Казахстан" \
  "$(api PUT /auth/admin/phone-settings '{"defaultCountry":"KZ"}' > /dev/null; set_codes_countries 7 > /dev/null; page_phone)" "KZ RU,KZ"

echo "5. Смена номера: страна вне стран кодов — отказ"
check "покупатель с номером и почтой создан" "$(create_user "$PERSON" "$PERSON_EMAIL")" 201
J="$WORK/jar"; : > "$J"
check "вход по паролю" "$(login "$J" /account/ "$PERSON")" /account/
check "«Сменить номер» — страница нового номера" "$(start "$J")" phone
check "белорусский номер при кодах «7» — отказ с объяснением" "$(post "$J" "phone=+$BELARUS" > /dev/null; error)" \
  "Номера этой страны в проекте не принимаются: на них нельзя отправить код. Введите номер другой страны."
check "страница осталась на вводе номера" "$(step)" phone
check "добавили 375 — тот же номер принят, ушёл код" "$(set_codes_countries 7,375 > /dev/null; post "$J" "phone=+$BELARUS")" code
check "белорусский номер неверной длины — «Введите номер телефона…»" \
  "$(post "$J" "changePhone=" > /dev/null; post "$J" "phone=+375 29 123-45-6" > /dev/null; error)" "Введите номер телефона, например +7 999 000-00-01."
check "«Отмена» — Keycloak возвращает в сервис с отменой действия" \
  "$(post "$J" "cancel-aia=true" > /dev/null; [[ "$(header "$WORK/h" location)" == *"kc_action_status=cancelled"* ]] && echo yes)" yes

echo "6. Российский вход — как раньше"
check "по номеру с 7" "$(: > "$WORK/a"; login "$WORK/a" /me/ "$PERSON")" /me/
check "по номеру с 8" "$(: > "$WORK/b"; login "$WORK/b" /me/ "8${PERSON#7}")" /me/
check "по почте" "$(: > "$WORK/c"; login "$WORK/c" /me/ "$PERSON_EMAIL")" /me/
check "по номеру без кода страны (10 цифр)" "$(: > "$WORK/d"; login "$WORK/d" /me/ "${PERSON#7}")" /me/

summary
