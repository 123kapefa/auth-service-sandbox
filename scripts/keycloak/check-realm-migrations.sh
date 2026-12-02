#!/usr/bin/env bash
# Проверка этапа 11.6 (docs/migrations.md): мигратор настроек проектов (realm). Realm песочницы откатывается к виду
# «создан до этапа 6б» (без кабинета, оформления, смены номера, предложения ключа, настроек входа и капчи, без версии),
# затем — развёртывание: контейнер realm-migrator, как при каждом docker compose up. Он применяет все миграции, realm —
# как из шаблона; повторный запуск ничего не меняет. После проверки realm снова в порядке — дальше check-6b.sh и
# check-10.sh проверяют кабинет и вход на этом, мигрированном, realm.
# Запуск: стенд поднят (docker compose up -d --build --wait), затем
#   scripts/keycloak/check-realm-migrations.sh
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
KC="${KC:-http://localhost:${KEYCLOAK_PORT:-8180}}"
REALM=sandbox
CAPTCHA=https://smartcaptcha.yandexcloud.net
LATEST=$(ls "$ROOT"/scripts/project/realm-migrations/[0-9][0-9][0-9][0-9]-*.py | wc -l | tr -d ' ')

# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"

MASTER=$(master_token)
# kc_get <путь Admin API> <python-выражение над r>
kc_get() { curl -s -H "Authorization: Bearer $MASTER" "$KC/admin/realms/$REALM$1" | python3 -c "import json,sys; r=json.load(sys.stdin); print($2)"; }
kc_put() { curl -s -o /dev/null -w '%{http_code}' -X "$1" -H "Authorization: Bearer $MASTER" -H 'Content-Type: application/json' -d "$3" "$KC/admin/realms/$REALM$2"; }
BFF_ID=$(kc_get "/clients?clientId=sandbox-bff" 'r[0]["id"]')
API_ID=$(kc_get "/clients?clientId=sandbox-api" 'r[0]["id"]')
SA_ID=$(kc_get "/clients/$BFF_ID/service-account-user" 'r["id"]')

# Сценарий сброса пароля realm и его первый шаг (миграция 0003).
reset_flow() {
  local flow
  flow=$(kc_get "" 'r["resetCredentialsFlow"]')
  echo "$flow: $(kc_get "/authentication/flows/${flow// /%20}/executions" 'r[0]["providerId"]')"
}
# Кабинет Keycloak (миграция 0004): включены ли клиенты account и account-console.
account_clients() { echo "$(kc_get "/clients?clientId=account" 'r[0]["enabled"]')/$(kc_get "/clients?clientId=account-console" 'r[0]["enabled"]')"; }
# Всё, что дают миграции 0001 (6б), 0002 (10), 0003 (сброс пароля), 0004 (кабинет Keycloak) 0006 (согласие), 0007 (слушатель событий без логина в логе) и 0008 (право смены номера за человека и разрешение менять логин-номер), — одной строкой.
migrated() {
  echo "почта: $(kc_get /authentication/required-actions/UPDATE_EMAIL 'r["enabled"], r["config"].get("verifyEmail")')" \
    "· возврат: $(kc_get "/clients/$BFF_ID" 'bool(r.get("baseUrl"))')" \
    "· учётка: $(kc_get "/users/$SA_ID/role-mappings/realm" 'sorted(x["name"] for x in r if x["name"].startswith("manage-"))')" \
    "· admin: $(kc_get "/clients/$API_ID/roles/admin/composites" 'sorted(x["name"] for x in r if x["name"] in ("branding.manage", "invitations.manage", "sign-in.manage", "users.phone.change"))')" \
    "· номер: $(kc_get /authentication/required-actions/platform-update-phone 'r["enabled"]')" \
    "· ключ: $(kc_get /authentication/required-actions/platform-passkey-offer 'r["enabled"]')" \
    "· согласие: $(kc_get /authentication/required-actions/platform-consent 'r["enabled"], r["defaultAction"]')" \
    "· слушатели: $(kc_get "" 'r.get("eventsListeners")')" \
    "· логин: $(kc_get "" 'r["editUsernameAllowed"]')" \
    "· капча: $(kc_get "" '"'"$CAPTCHA"'" in r["browserSecurityHeaders"]["contentSecurityPolicy"]')" \
    "· сброс: $(reset_flow)" \
    "· кабинет Keycloak: $(account_clients)"
}
# Снимок realm, который могла тронуть миграция: настройки, действия, роли, клиент входа, состав admin.
snapshot() {
  for path in "" /authentication/required-actions /roles "/clients/$BFF_ID" "/clients/$API_ID/roles/admin/composites" \
      "/users/$SA_ID/role-mappings/realm"; do
    curl -s -H "Authorization: Bearer $MASTER" "$KC/admin/realms/$REALM$path"
  done | sha256sum | cut -d' ' -f1
}
# deploy — развёртывание: контейнер мигратора, как при docker compose up. Печатает его вывод.
deploy() { COMPOSE_IGNORE_ORPHANS=1 docker compose --project-directory "$ROOT" --progress quiet run --rm --no-deps realm-migrator 2>&1; }

TEMPLATE="почта: True true · возврат: True · учётка: ['manage-branding', 'manage-sign-in'] · admin: ['branding.manage', 'invitations.manage', 'sign-in.manage', 'users.phone.change'] · номер: True · ключ: True · согласие: True False · слушатели: ['platform-event-log'] · логин: True · капча: True · сброс: platform reset credentials: platform-reset-choose-user · кабинет Keycloak: False/False"

echo "1. Стенд из шаблона"
check "realm — как из шаблона, версия — последняя" "$(migrated) / $(kc_get "" 'r["attributes"].get("platform.realmVersion")')" "$TEMPLATE / $LATEST"
check "мигратору делать нечего" "$(deploy | sed -n 1p)" "$REALM: версия $LATEST, изменений нет"

echo "2. Realm, созданный до этапа 6б"
# Свои атрибуты проекта (оформление, настройки кодов) мигратор не трогает: метка — чтобы хоть один был.
kc_put PUT "" "$(kc_get "" 'json.dumps({"attributes": {**r["attributes"], "platform.check.realm-migrations": "keep"}})')" > /dev/null
others() { kc_get "" 'json.dumps({k: v for k, v in sorted(r["attributes"].items()) if k != "platform.realmVersion"})'; }
kc_put PUT /authentication/required-actions/UPDATE_EMAIL \
  "$(kc_get /authentication/required-actions/UPDATE_EMAIL 'json.dumps({**r, "enabled": False, "config": {}})')" > /dev/null
for action in platform-update-phone platform-passkey-offer platform-consent; do
  kc_put PUT "/authentication/required-actions/$action" \
    "$(kc_get "/authentication/required-actions/$action" 'json.dumps({**r, "enabled": False})')" > /dev/null
done
kc_put PUT "/clients/$BFF_ID" "$(kc_get "/clients/$BFF_ID" 'json.dumps({**r, "baseUrl": ""})')" > /dev/null
kc_put DELETE "/clients/$API_ID/roles/admin/composites" \
  "[$(kc_get "/clients/$API_ID/roles/branding.manage" 'json.dumps(r)'), $(kc_get "/clients/$API_ID/roles/sign-in.manage" 'json.dumps(r)'), $(kc_get "/clients/$API_ID/roles/invitations.manage" 'json.dumps(r)'), $(kc_get "/clients/$API_ID/roles/users.phone.change" 'json.dumps(r)')]" > /dev/null
kc_put DELETE /roles/manage-branding "" > /dev/null
kc_put DELETE /roles/manage-sign-in "" > /dev/null
CSP_OLD=$(kc_get "" 'r["browserSecurityHeaders"]["contentSecurityPolicy"].replace(" '"$CAPTCHA"'", "")')
kc_put PUT "" "$(kc_get "" 'json.dumps({"browserSecurityHeaders": {**r["browserSecurityHeaders"], "contentSecurityPolicy": "'"$CSP_OLD"'"}, "attributes": {k: v for k, v in r["attributes"].items() if k != "platform.realmVersion"}})')" > /dev/null
# Слушатель событий в лог (миграция 0007) — возвращаем штатный.
kc_put PUT "" '{"eventsListeners": ["jboss-logging"], "editUsernameAllowed": false}' > /dev/null
# Сброс пароля — встроенный сценарий, копию (миграция 0003) удаляем.
kc_put PUT "" '{"resetCredentialsFlow": "reset credentials"}' > /dev/null
kc_put DELETE "/authentication/flows/$(kc_get "/authentication/flows" '[f["id"] for f in r if f["alias"] == "platform reset credentials"][0]')" "" > /dev/null
for client in account account-console; do
  kc_put PUT "/clients/$(kc_get "/clients?clientId=$client" 'r[0]["id"]')" "$(kc_get "/clients?clientId=$client" 'json.dumps({**r[0], "enabled": True})')" > /dev/null
done
OTHERS=$(others)
check "до развёртывания: ничего из 6б и 10" "$(migrated)" \
  "почта: False None · возврат: False · учётка: [] · admin: [] · номер: False · ключ: False · согласие: False False · слушатели: ['jboss-logging'] · логин: False · капча: False · сброс: reset credentials: reset-credentials-choose-user · кабинет Keycloak: True/True"
check "до развёртывания: версии нет" "$(kc_get "" 'r["attributes"].get("platform.realmVersion")') / $("$ROOT/scripts/project/migrate-realms.py" --status "$REALM")" \
  "None / $REALM: версия 0 из $LATEST"

echo "3. Развёртывание: мигратор"
OUT=$(deploy)
check "мигратор применил все миграции по порядку" \
  "$(echo "$OUT" | head -1) / $(echo "$OUT" | sed -n 's/^  \([0-9]*-[a-z0-9-]*\):.*/\1/p' | tr '\n' ' ')" \
  "$REALM: версия 0 → $LATEST / $(cd "$ROOT/scripts/project/realm-migrations" && ls [0-9]*.py | sed 's/\.py$//' | tr '\n' ' ')"
check "realm — как из шаблона, версия — последняя" "$(migrated) / $(kc_get "" 'r["attributes"].get("platform.realmVersion")')" "$TEMPLATE / $LATEST"
check "свои атрибуты проекта — не тронуты" "$(others)" "$OTHERS"
check "CSP — как была, с капчей" "$(kc_get "" 'r["browserSecurityHeaders"]["contentSecurityPolicy"]')" \
  "$(echo "$CSP_OLD" | sed "s#frame-src 'self'#frame-src 'self' $CAPTCHA#")"

echo "4. Повторное развёртывание"
BEFORE=$(snapshot)
check "мигратор: изменений нет" "$(deploy | sed -n 1p)" "$REALM: версия $LATEST, изменений нет"
check "realm не изменился (снимок настроек, действий, ролей, клиентов)" "$(snapshot)" "$BEFORE"

echo "5. Версия новее мигратора (развернули старую версию сервиса)"
version_attr() { kc_put PUT "" "$(kc_get "" 'json.dumps({"attributes": {**r["attributes"], "platform.realmVersion": "'"$1"'"}})')" > /dev/null; }
version_attr $((LATEST + 1))
OUT=$(deploy); CODE=$?
check "мигратор пропускает realm, не падает" "$(echo "$OUT" | head -1; echo "код $CODE")" \
  "$REALM: версия $((LATEST + 1)) новее мигратора ($LATEST) — пропущен (развёрнута старая версия?)
код 0"
version_attr "$LATEST"
kc_put PUT "" "$(kc_get "" 'json.dumps({"attributes": {k: v for k, v in r["attributes"].items() if k != "platform.check.realm-migrations"}})')" > /dev/null

summary
