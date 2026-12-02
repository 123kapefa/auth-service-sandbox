#!/usr/bin/env bash
# Проверка 17.1: второй фактор обязателен для ролей с правами управления. Админ проекта включает настройку
# (PUT /auth/admin/second-factor-settings, право sign-in.manage, по умолчанию выключено); дальше при входе:
#   - человек с ролью admin (права users.roles.manage, roles.manage) без второго фактора упирается в экран «Для вашей роли нужен второй фактор»
#     (действие platform-admin-second-factor): пропустить нельзя; выбрал приложение-аутентификатор — настроил его (стандартная страница Keycloak) и вошёл;
#   - вход по коду на телефон фактором не считается — тот же экран;
#   - с настроенным приложением код из него спрашивают всегда — и при выключенной настройке (штатный условный шаг потока: общий переключатель 2FA
#     проекта «по желанию», настройка 17.1 его не трогает);
#   - только ключ доступа, а вошли паролем — экран настройки (ключ в этом входе не предъявлен);
#   - покупатель и служебная учётка (client_credentials) входят как раньше;
#   - карточка пользователя показывает «обязателен по роли» (secondFactorRequired) только админу и только при включённой настройке; изменение настройки — в журнале;
#   - выключили — админ без фактора входит как раньше.
# Внешний вход (Яндекс ID, Госуслуги) здесь не проверяется: правило то же (фактор провайдера не считается) и покрыто юнит-тестами плагина (AdminSecondFactorRulesTest).
# Запуск: стенд поднят (docker compose up -d --build --wait: сервис :8080, Keycloak :8180, заглушка телефонии :8190, realm версии 9), затем
#   scripts/keycloak/check-admin-second-factor.sh
# Люди — свои пользователи песочницы (номера ниже, пароль $PASSWORD): скрипт заводит и удаляет их сам. В конце настройка выключена (атрибут realm
# platform.mfa.admin-required снят в любом случае, и мастер-админкой — на случай, если сессия админа проекта не позволила).
set -uo pipefail

# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"

KC="${KC:-http://localhost:${KEYCLOAK_PORT:-8180}}"
REALM=sandbox
NO_FACTOR=79990009181      # админ без второго фактора
WITH_TOTP=79990009182      # админ с приложением-аутентификатором
KEY_ONLY=79990009183       # админ только с ключом доступа
BUYER=79990009184          # покупатель
CODE_ADMIN=79990009185     # админ без фактора: входит по коду
TOTP_SECRET=admin-second-factor-secret
BFF_SECRET="${SANDBOX_BFF_CLIENT_SECRET:-development-bff-secret}"
SETTINGS=/auth/admin/second-factor-settings
ENABLE='{"enabled":true}'
DISABLE='{"enabled":false}'

require_service
command -v python3 > /dev/null || { echo "нужен python3"; exit 1; }

MASTER=$(master_token)
admin_api() { command curl -s -H "Authorization: Bearer $MASTER" -H 'Content-Type: application/json' "$@"; }
user_id() { admin_api "$KC/admin/realms/$REALM/users?username=$1&exact=true" | python3 -c 'import json,sys; u=json.load(sys.stdin); print(u[0]["id"] if u else "")'; }
remove_user() { local id; id=$(user_id "$1"); [ -z "$id" ] || admin_api -X DELETE "$KC/admin/realms/$REALM/users/$id" > /dev/null; }
remove_all() { local n; for n in "$NO_FACTOR" "$WITH_TOTP" "$KEY_ONLY" "$BUYER" "$CODE_ADMIN"; do remove_user "$n"; done; }

# create_user <номер> <admin|customer> <totp|passkey|-> — пользователь с паролем и телефоном; роль admin в приложении sandbox-api; второй фактор — по просьбе
create_user() {
  local body code id
  body=$(python3 -c 'import json,sys
phone, secret = sys.argv[1], sys.argv[4]
creds = [{"type": "password", "value": sys.argv[5], "temporary": False}]
if sys.argv[3] == "totp":
    creds.append({"type": "otp", "userLabel": "Проверка", "secretData": json.dumps({"value": secret}),
                  "credentialData": json.dumps({"subType": "totp", "digits": 6, "counter": 0, "period": 30, "algorithm": "HmacSHA1"})})
if sys.argv[3] == "passkey":
    cred = {"aaguid": "00000000-0000-0000-0000-000000000000", "credentialId": "YWRtaW4tZmFjdG9y", "counter": 0,
            "credentialPublicKey": "pQECAyYgASFYIA", "attestationStatementFormat": "none", "transports": []}
    creds.append({"type": "webauthn-passwordless", "userLabel": "Ключ проверки", "secretData": "{}", "credentialData": json.dumps(cred)})
print(json.dumps({"username": phone, "enabled": True, "attributes": {"phone": ["+" + phone], "active_mode": ["customer"]}, "credentials": creds}))' \
    "$1" "$2" "$3" "$TOTP_SECRET" "$PASSWORD")
  code=$(admin_api -o /dev/null -w '%{http_code}' -d "$body" "$KC/admin/realms/$REALM/users")
  if [ "$2" = admin ]; then
    id=$(user_id "$1")
    local client role
    client=$(admin_api "$KC/admin/realms/$REALM/clients?clientId=sandbox-api" | python3 -c 'import json,sys; print(json.load(sys.stdin)[0]["id"])')
    role=$(admin_api "$KC/admin/realms/$REALM/clients/$client/roles/admin")
    admin_api -o /dev/null -X POST -d "[$role]" "$KC/admin/realms/$REALM/users/$id/role-mappings/clients/$client"
  fi
  echo "$code"
}
# credential_types <номер> — типы учётных данных человека через запятую
credential_types() {
  admin_api "$KC/admin/realms/$REALM/users/$(user_id "$1")/credentials" | python3 -c 'import json,sys; print(",".join(sorted(set(c["type"] for c in json.load(sys.stdin)))))'
}
# attribute_off — снять атрибут realm мастер-админкой (надёжно, без сессии админа проекта)
attribute_off() {
  admin_api "$KC/admin/realms/$REALM" | python3 -c '
import json,sys
a = json.load(sys.stdin).get("attributes") or {}
a.pop("platform.mfa.admin-required", None)
print(json.dumps({"attributes": a}))' | admin_api -o /dev/null -X PUT -d @- "$KC/admin/realms/$REALM"
}

ADMIN="$WORK/admin"; : > "$ADMIN"
PAGE="$WORK/page.html"
cleanup() { attribute_off; remove_all; rm -rf "$WORK"; }
trap cleanup EXIT
remove_all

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
# card_required <номер> — secondFactorRequired в карточке человека
card_required() { api GET "/auth/admin/users/$(user_id "$1")" > /dev/null; field 'r["secondFactorRequired"]'; }

# enter <jar> <номер> — вход паролем до первой остановки; печатает, где остановились: ok (вошли, callback сервиса), страницу Keycloak или ошибку.
# Страница остановки — в $PAGE.
enter() {
  local jar=$1 out
  : > "$jar"
  out=$(login_until_done "$jar" /me/ "$2" "$PASSWORD") || { cp "$WORK/page.html" "$PAGE" 2> /dev/null; kc_page "$PAGE"; return; }
  if [[ "$out" == *"required-action?execution="* ]]; then
    curl -s -o "$PAGE" -b "$jar" -c "$jar" "$out"
    kc_page "$PAGE"
    return
  fi
  echo ok
}
# post <jar> <поле=значение>… — отправить форму текущей страницы ($PAGE); ответ — в $PAGE, редирект — в $WORK/location
post() {
  local jar=$1 args=() kv
  shift
  for kv in "$@"; do args+=(--data-urlencode "$kv"); done
  curl -s -o "$PAGE" -D "$WORK/h" -b "$jar" -c "$jar" "${args[@]}" "$(form_action "$PAGE")"
  header "$WORK/h" location > "$WORK/location"
}
# finish <jar> — пройти редирект в сервис; печатает, куда вернул
finish() {
  local url; url=$(cat "$WORK/location")
  [ -n "$url" ] || { echo "осталась страница $(kc_page "$PAGE")"; return; }
  curl -s -o /dev/null -D "$WORK/h" -b "$1" -c "$1" "$url"
  header "$WORK/h" location
}

echo "1. Настройка: по умолчанию выключена, права, журнал"
admin_login() { : > "$ADMIN"; login "$ADMIN" /admin/ 1234567890 > /dev/null; }
admin_login
check "GET: по умолчанию выключено" "$(api GET $SETTINGS; field 'r["enabled"]')" "200 ok
False"
check "PUT без enabled — 400 value.is.required" "$(api PUT $SETTINGS '{}')" "400 value.is.required"
check "создан админ без фактора" "$(create_user "$NO_FACTOR" admin -)" 201
check "создан админ с приложением-аутентификатором" "$(create_user "$WITH_TOTP" admin totp)" 201
check "создан админ только с ключом доступа" "$(create_user "$KEY_ONLY" admin passkey)" 201
check "создан покупатель" "$(create_user "$BUYER" customer -)" 201
check "создан админ для входа по коду" "$(create_user "$CODE_ADMIN" admin -)" 201
JAR="$WORK/jar"
check "выключено: админ без фактора входит, как раньше" "$(enter "$JAR" "$NO_FACTOR")" ok
check "выключено: админу с приложением код из приложения спрашивают (штатный шаг потока, настройка 17.1 ни при чём)" "$(enter "$JAR" "$WITH_TOTP")" login-otp.ftl
check "выключено: «обязателен по роли» в карточке нет" "$(card_required "$NO_FACTOR")" False

echo "2. Включили"
check "PUT enabled=true" "$(api PUT $SETTINGS "$ENABLE"; field 'r["enabled"]')" "200 ok
True"
check "GET: включено" "$(api GET $SETTINGS; field 'r["enabled"]')" "200 ok
True"
check "журнал: изменение настройки записано" \
  "$(api GET '/auth/admin/audit?action=ProjectSecondFactorChanged&pageSize=5' > /dev/null; field 'r["items"][0]["action"]')" ProjectSecondFactorChanged
check "карточка: у админа «обязателен по роли»" "$(card_required "$NO_FACTOR")" True
check "карточка: у покупателя — нет" "$(card_required "$BUYER")" False

echo "3. Админ без второго фактора: экран настройки, пропустить нельзя"
check "пароль верный — вместо входа экран «нужен второй фактор»" "$(enter "$JAR" "$NO_FACTOR")" platform-admin-second-factor.ftl
check "экран: ключи доступа включены в проекте — оба способа" "$(kc "$PAGE" 'c["adminFactorPasskeyAvailable"] + "/" + c["adminFactorHasPasskey"]')" true/false
post "$JAR" skip=true
check "«Не сейчас» (skip) не пропускает: тот же экран, входа нет" "$(kc_page "$PAGE") / $(cat "$WORK/location")" "platform-admin-second-factor.ftl / "
post "$JAR" choice=passkey
check "выбор ключа доступа — страница добавления ключа внутри требования (без «Не сейчас»)" \
  "$(kc_page "$PAGE") $(kc "$PAGE" 'c.get("platformAdminSecondFactor")') $(kc "$PAGE" 'c.get("platformPasskeyOffer") or "-"')" "webauthn-register.ftl true -"
post "$JAR" back=true
check "«Выбрать другой способ» — снова выбор" "$(kc_page "$PAGE")" platform-admin-second-factor.ftl
post "$JAR" choice=totp
check "выбор приложения — стандартная страница настройки (login-config-totp)" "$(kc_page "$PAGE") $(kc "$PAGE" 'c.get("platformAdminSecondFactor")')" "login-config-totp.ftl true"
NEW_SECRET=$(kc "$PAGE" 'c["totp"]["totpSecret"]')
post "$JAR" "totp=$(totp "$NEW_SECRET")" "totpSecret=$NEW_SECRET" "userLabel=Проверка"
check "код из приложения верный — вход завершён" "$(finish "$JAR")" /me/
check "у человека появилось приложение-аутентификатор" "$(credential_types "$NO_FACTOR")" "otp,password"
check "следующий вход: теперь спрашивают код из приложения" "$(enter "$JAR" "$NO_FACTOR")" login-otp.ftl
post "$JAR" "otp=$(fresh_totp "$NEW_SECRET")"
check "верный код — вход" "$(finish "$JAR")" /me/

echo "4. Админ с приложением, ключ доступа, вход по коду"
check "с приложением: после пароля спрашивают код (настройка включена)" "$(enter "$JAR" "$WITH_TOTP")" login-otp.ftl
post "$JAR" "otp=$(totp "$TOTP_SECRET")"
check "верный код — вход, экрана настройки нет" "$(finish "$JAR")" /me/
check "только ключ доступа, вошли паролем — экран настройки (ключ не предъявлен)" "$(enter "$JAR" "$KEY_ONLY")" platform-admin-second-factor.ftl
check "экран знает, что ключ у человека уже есть" "$(kc "$PAGE" 'c["adminFactorHasPasskey"]')" true
: > "$JAR"
CODE_SCREEN=$(code_start_fresh "$JAR" "$CODE_ADMIN")
check "админ без фактора: экран кода открыт" "$([[ "$CODE_SCREEN" == ошибка* ]] && echo "$CODE_SCREEN" || echo ok)" ok
curl -s -o "$PAGE" -D "$WORK/h" -b "$JAR" -c "$JAR" --data-urlencode "code=$(phone_code "$CODE_ADMIN")" "$(form_action "$PAGE")"
# Keycloak показывает требование сразу в ответе на код (или переадресует на него); предложение ключа («Входите без кода») — «Не сейчас».
skip_passkey_offer "$JAR" "$PAGE" "$WORK/h"
LOCATION=$(header "$WORK/h" location)
if [[ "$LOCATION" == *"required-action?execution=platform-admin-second-factor"* ]]; then
  curl -s -o "$PAGE" -b "$JAR" -c "$JAR" "$LOCATION"
fi
check "вход по коду фактором не считается: после кода — экран настройки второго фактора" "$(kc_page "$PAGE")" platform-admin-second-factor.ftl

echo "5. Покупатель и служебная учётка — как раньше"
check "покупатель входит без второго фактора" "$(enter "$JAR" "$BUYER")" ok
check "служебная учётка (client_credentials) получает токен" \
  "$(curl -s -o /dev/null -w '%{http_code}' -d grant_type=client_credentials -d client_id=sandbox-bff -d "client_secret=$BFF_SECRET" "$KC/realms/$REALM/protocol/openid-connect/token")" 200

echo "6. Выключили — всё как раньше"
# Сессия админа проекта (1234567890, без второго фактора) — с шага 1: войти заново при включённой настройке он бы не смог.
check "PUT enabled=false" "$(api PUT $SETTINGS "$DISABLE"; field 'r["enabled"]')" "200 ok
False"
check "карточка: «обязателен по роли» снова нет" "$(card_required "$KEY_ONLY")" False
remove_user "$CODE_ADMIN"
create_user "$CODE_ADMIN" admin - > /dev/null
check "админ без фактора входит, как раньше" "$(enter "$JAR" "$CODE_ADMIN")" ok
check "админу с ключом доступа вход паролем не мешает" "$(enter "$JAR" "$KEY_ONLY")" ok

summary
