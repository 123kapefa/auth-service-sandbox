#!/usr/bin/env bash
# Существующий проект: education-platform (docs/embedding-guide.md, раздел «Пример: education-platform») —
# подключить их сервисы к нашему сервису входа. Создаёт realm «education», добавляет приложение «Education» и
# «Теги» (только права ключей), выдаёт ключи всем двенадцати сервисам проекта (service-tag, service-content и т. д.), выводит env-переменные
# для docker-compose.keycloak.yml в archforge-testbed/education-platform.
# Запуск: стенд песочницы поднят (docker compose up -d --build --wait), затем
#   samples/education/apply.sh
# Повторный запуск — без ошибок: сделанное пропускается, ключи выдаются заново.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
export API="${EDUCATION_API:-http://localhost:8083}"
KC="${KC:-http://localhost:${KEYCLOAK_PORT:-8180}}"
REALM=education
ADMIN_PHONE="${ADMIN_PHONE:-79990000001}"
ADMIN_EMAIL="${ADMIN_EMAIL:-admin@education.test}"
PROJECT=(docker compose --project-directory "$ROOT" -f "$ROOT/compose.yaml" -f "$ROOT/infra/projects/education/compose.yaml")

# shellcheck source=../../scripts/keycloak/lib.sh
source "$ROOT/scripts/keycloak/lib.sh"
cd "$ROOT"

admin_api() {
  local args=(-s -o "$WORK/r.json" -w '%{http_code}' -b "$JAR" -c "$JAR" -X "$1")
  [ -n "${3:-}" ] && args+=(-H 'Content-Type: application/json' -d "$3")
  printf '%s ' "$(curl "${args[@]}" "$API$2")"
  cat "$WORK/r.json"; echo
}
expect() { case "$1" in "$2"*) ;; *) echo "✗ $3: $1" >&2; exit 1 ;; esac; }

echo "1. Проект «Education Platform» и его сервис входа"
MASTER=$(master_token)
if [ "$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $MASTER" "$KC/admin/realms/$REALM")" != 200 ]; then
  DEV=1 AUTH_BFF_CLIENT_SECRET=education-bff-secret scripts/project/create-project.sh "$REALM" "Education Platform" "$API" \
    http://auth-service-education:8080 | head -1
fi
scripts/project/add-admin.py "$REALM" "$ADMIN_PHONE" --email "$ADMIN_EMAIL" --password "$PASSWORD" | cut -d' ' -f1-4
# Приложение «Education» — основной клиент; education-web — PKCE для Next.js фронтенда.
# Роли — те, что знает код проекта (PlatformRoles: platform-participant … platform-owner); права ролей остаются в его коде (RolePermissions).
# Роль по умолчанию — platform-participant: с другим именем (например student) код проекта не даст человеку ни одного права (403 на всё).
scripts/project/add-app.py "$REALM" education "Education" --default-role platform-participant \
  --web http://localhost:3000 --web http://localhost | cut -d: -f1
# «Теги» — приложение без входа людей: только права для ключа tag-service.
scripts/project/add-app.py "$REALM" tags "Теги" | cut -d: -f1
# Ключи выдаёт сервис входа проекта — ему нужен регистрационный токен.
EDUCATION_REGISTRATION_TOKEN=$(REALM=$REALM scripts/keycloak/registration-token.sh) \
  "${PROJECT[@]}" up -d --force-recreate --wait auth-service-education > /dev/null 2>&1
for _ in $(seq 30); do [ "$(curl -s -o /dev/null -w '%{http_code}' "$API/health/ready")" = 200 ] && break; sleep 2; done
echo "Сервис входа проекта: $API"

echo "2. Ключи сервисов"
JAR="$WORK/admin"; : > "$JAR"
expect "$(login "$JAR" /admin/ "$ADMIN_PHONE")" /admin/ "вход админа проекта"

# Остальные роли проекта — именами (их права — в коде проекта): назначаются людям в админке «Пользователи» → «Роли».
for role in platform-author platform-editor platform-moderator platform-admin platform-owner; do
  # тело — в переменной: внутри "$(...)" старый bash (macOS 3.2) режет такую строку по запятой
  role_body="{\"name\":\"$role\",\"description\":\"$role\",\"permissions\":[]}"
  expect "$(admin_api POST /auth/admin/apps/education/roles "$role_body" | sed 's/^409.*/200 уже есть/')" 200 "роль $role"
done

# Сервисы education-platform проверяют aud=education. Адресат приложения попадает в токен ключа, только если у ключа есть
# право в этом приложении (трение №2/№17) — заводим служебное право и выдаём его ключам.
expect "$(admin_api POST /auth/admin/apps/education/permissions '{"name":"internal.access","description":"Вызовы между сервисами"}' | sed 's/^409.*/200 уже есть/')" 200 "право education:internal.access"

issue_key() {
  admin_api DELETE "/auth/admin/services/$1" > /dev/null
  local r
  r=$(admin_api POST /auth/admin/services "{\"code\":\"$1\",\"name\":\"$2\",\"permissions\":$3}")
  expect "$r" 200 "ключ $1"
  python3 -c 'import json,sys; print(json.loads(sys.argv[1].split(" ",1)[1])["result"]["clientSecret"])' "$r"
}
# Секреты — файлами (для check-education-platform.sh и для docker-compose.keycloak.yml через .env).
SECRETS="$ROOT/samples/education/.secrets"
mkdir -p "$SECRETS"
save_secret() { printf '%s' "$2" > "$SECRETS/$1.key"; chmod 644 "$SECRETS/$1.key"; }
# Каждому сервису проекта — свой ключ (отзывается отдельно): читает пользователей, объявляет права/роли и ходит к другим сервисам
# проекта (education:internal.access). Код ключа → сервис: tag — tag-service, content — education-service (EducationContentService).
KEYS=(
  "tag|TagService" "content|EducationContentService" "access|AccessService" "comment|CommentService" "file|FileService"
  "notification|NotificationService" "progress|ProgressService" "search|SearchService" "telegram|TelegramBotService"
  "review|AssignmentReviewService" "material|MaterialProcessingService" "trainer|TrainerService"
)
for entry in "${KEYS[@]}"; do
  code="${entry%%|*}"
  save_secret "$code" "$(issue_key "$code" "${entry#*|}" '["service.users.read","service.catalog.declare","education:internal.access"]')"
done
echo "ключи service-<код>: ${KEYS[*]%%|*} — service.users.read, service.catalog.declare, education:internal.access"
echo "секреты — samples/education/.secrets"

echo "2а. Подписка на события: progress-service создаёт и блокирует профиль по user.created / user.blocked"
# Подписка — адрес progress-service на этой машине (в Docker — host.docker.internal), ключ подписи (whsec_…) показывается один раз:
# сохраняем в .secrets/events.key, progress-service берёт его из .env (EVENTS_SIGNING_SECRET). Повторный запуск — подписка пересоздаётся.
PROGRESS_PORT="${PROGRESS_HOST_PORT:-8003}"
EVENTS_URL="http://host.docker.internal:$PROGRESS_PORT/auth/events"
OLD_SUBS=$(admin_api GET /auth/admin/subscriptions | cut -d' ' -f2- | python3 -c 'import json,sys; print(" ".join(s["id"] for s in json.load(sys.stdin)["result"] if s["name"]=="education-progress"))')
for old in $OLD_SUBS; do admin_api DELETE "/auth/admin/subscriptions/$old" > /dev/null; done
r=$(admin_api POST /auth/admin/subscriptions "{\"name\":\"education-progress\",\"url\":\"$EVENTS_URL\",\"eventTypes\":[\"user.created\",\"user.blocked\",\"user.unblocked\"]}")
expect "$r" 200 "подписка education-progress"
EVENTS_SECRET=$(python3 -c 'import json,sys; print(json.loads(sys.argv[1].split(" ",1)[1])["result"]["secret"])' "$r")
save_secret events "$EVENTS_SECRET"
echo "подписка education-progress → $EVENTS_URL (user.created, user.blocked, user.unblocked); ключ подписи — samples/education/.secrets/events.key"

echo "3. Маппер platform-service: образование-platform ищет роль в токене ключа (трение №13)"
# education-platform проверяет RequireAnyRole("platform-service") во всех internal/-endpoint'ах.
# Наш токен ключа роли не содержит — добавляем hardcoded mapper к каждому ключу напрямую в Keycloak.
# Маппер привязан к клиенту Keycloak: ключ, выданный заново из админки, придёт без него (внутренние endpoint'ы — 403).
# Лечение — повторный запуск apply.sh; check-education-platform.sh ловит это проверкой role в токенах обоих ключей.
add_service_role_mapper() {
  local client_id="service-$1"
  local kc_id
  kc_id=$(curl -s -H "Authorization: Bearer $MASTER" "$KC/admin/realms/$REALM/clients?clientId=$client_id" |
    python3 -c 'import json,sys; cs=json.load(sys.stdin); print(cs[0]["id"] if cs else "")' 2>/dev/null)
  [ -z "$kc_id" ] && { echo "  ключ $client_id не найден в Keycloak — пропускаем"; return; }
  # Идемпотентно: проверяем, не добавлен ли уже маппер
  local existing
  existing=$(curl -s -H "Authorization: Bearer $MASTER" "$KC/admin/realms/$REALM/clients/$kc_id/protocol-mappers/models" |
    python3 -c 'import json,sys; print(any(m["name"]=="platform-service-role" for m in json.load(sys.stdin)))' 2>/dev/null)
  if [ "$existing" = "True" ]; then
    echo "  $client_id — маппер уже есть"
    return
  fi
  # oidc-hardcoded-claim-mapper — пишет произвольный claim прямо в токен (в отличие от oidc-hardcoded-role-mapper,
  # который пишет в realm_access.roles, а не в flat claim «role»). Без multivalued — одна строка.
  curl -s -o /dev/null -w '%{http_code}' -X POST \
    -H "Authorization: Bearer $MASTER" -H 'Content-Type: application/json' \
    "$KC/admin/realms/$REALM/clients/$kc_id/protocol-mappers/models" \
    -d '{
      "name":"platform-service-role",
      "protocol":"openid-connect",
      "protocolMapper":"oidc-hardcoded-claim-mapper",
      "consentRequired":false,
      "config":{
        "claim.name":"role",
        "claim.value":"platform-service",
        "jsonType.label":"String",
        "access.token.claim":"true",
        "id.token.claim":"false",
        "userinfo.token.claim":"false",
        "introspection.token.claim":"true"
      }
    }' | python3 -c 'import sys; code=sys.stdin.read().strip(); print(f"  {sys.argv[1]} — маппер добавлен ({code})")' "$client_id"
}
MASTER=$(master_token)
for entry in "${KEYS[@]}"; do add_service_role_mapper "${entry%%|*}"; done

# EDUCATION_ENV_FILE=<путь к .env проекта> — записать эти переменные в него (заменить или дописать); иначе скопировать вручную.
ENV_VARS=$(cat <<ENV2
KEYCLOAK_PUBLIC=http://localhost:8180
KEYCLOAK_INTERNAL=http://host.docker.internal:8180
$(for entry in "${KEYS[@]}"; do code="${entry%%|*}"; echo "SERVICE_KEY_$(echo "$code" | tr a-z A-Z)=$(cat "$SECRETS/$code.key")"; done)
EVENTS_SIGNING_SECRET=$EVENTS_SECRET
ENV2
)
if [ -n "${EDUCATION_ENV_FILE:-}" ]; then
  while IFS='=' read -r name value; do
    if grep -q "^$name=" "$EDUCATION_ENV_FILE"; then
      python3 - "$EDUCATION_ENV_FILE" "$name" "$value" <<'PY'
import sys
path, name, value = sys.argv[1:]
lines = open(path, encoding="utf-8").read().split("\n")
open(path, "w", encoding="utf-8").write("\n".join(f"{name}={value}" if l.startswith(name + "=") else l for l in lines))
PY
    else
      # Файл без перевода строки в конце: иначе переменная приклеится к последней строке.
      [ -s "$EDUCATION_ENV_FILE" ] && [ -n "$(tail -c1 "$EDUCATION_ENV_FILE")" ] && echo >> "$EDUCATION_ENV_FILE"
      echo "$name=$value" >> "$EDUCATION_ENV_FILE"
    fi
  done <<< "$ENV_VARS"
  echo "переменные записаны в $EDUCATION_ENV_FILE"
fi

cat <<ENV

# --- Добавьте в archforge-testbed/education-platform/.env ---
KEYCLOAK_PUBLIC=http://localhost:8180
KEYCLOAK_INTERNAL=http://host.docker.internal:8180
$(for entry in "${KEYS[@]}"; do code="${entry%%|*}"; echo "SERVICE_KEY_$(echo "$code" | tr a-z A-Z)=$(cat "$SECRETS/$code.key")"; done)
EVENTS_SIGNING_SECRET=$EVENTS_SECRET
# ------------------------------------------------------------
ENV

cat <<INFO
Готово. Realm «education» на http://localhost:8180, сервис входа проекта — http://localhost:8083.
Дальше в education-platform (сервисы, которым нужны внешние сборки или ключи, не поднимутся — docs/tech/pitfalls.md):
  DC="docker compose -f docker-compose.yml -f docker-compose.keycloak.yml --profile infra --profile app --profile frontend"
  \$DC build <сервис>-service <сервис>-service-migrations   # по одному: параллельная сборка всех падает на снимках Docker
  \$DC up -d --no-build tag-service education-service access-service comment-service file-service notification-service \\
    progress-service search-service assignment-review-service material-processing-service trainer-service typesense minio nginx frontend
INFO
