#!/usr/bin/env bash
# Проверка этапа 6а: поставка как компонент — deploy/compose.yaml только из образов,
# в боевом режиме. Как у чужого проекта: свой compose-файл подключает deploy/compose.yaml через include: со своим
# env-файлом, перед сервисами — прокси с https (Caddy со своим локальным сертификатом). Keycloak — start за прокси,
# проект — без DEV (sslRequired external, https), сервис — Production с сертификатом DataProtection, не root.
# Создаёт проект теми же скриптами, входит админом, выдаёт ключ сервиса, перезапускает сервис и перевыпускает ключ —
# и всё удаляет (свои тома). Стенд песочницы не трогает. Нужны образы: scripts/package/build-images.sh. Запуск:
#   scripts/keycloak/check-deploy.sh            (KEEP=1 — не удалять установку после проверки)
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
REALM=deploy-shop
ADMIN_PHONE=79995550101
# Снаружи — только через прокси (https); напрямую, на 127.0.0.1, — Keycloak для скриптов техника (мастер-админка).
API="https://localhost:18444"
KC_PUBLIC="https://localhost:18443"
KC="http://localhost:18180"
VERSION=$(sed -n 's#.*<VersionPrefix>\(.*\)</VersionPrefix>.*#\1#p' "$ROOT/Directory.Build.props" | head -1)

# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"

# Файлы установки — рядом с репозиторием (.gitignore): при KEEP=1 по ним установку можно остановить.
DIR="$ROOT/.check-deploy"
rm -rf "$DIR"; mkdir -p "$DIR"
export COMPOSE_PROJECT_NAME=platform-auth-check
export COMPOSE_FILE="$DIR/compose.yaml"
export KEYCLOAK_SERVICE=auth-keycloak KEYCLOAK_ADMIN=admin KEYCLOAK_ADMIN_PASSWORD=check-admin-password KC
SECRET=deploy-shop-bff-secret

# Сертификат DataProtection (PFX в base64) — как в .env.example; в бою — из хранилища секретов.
DP_CERT=$(PFX_PASSWORD=check-pfx "$ROOT/scripts/secrets/new-pfx.sh")

cat > "$DIR/auth.env" <<ENV
AUTH_VERSION=$VERSION
AUTH_KEYCLOAK_URL=$KC_PUBLIC
AUTH_KEYCLOAK_PORT=18180
AUTH_SERVICE_PORT=18080
AUTH_KEYCLOAK_ADMIN=admin
AUTH_KEYCLOAK_ADMIN_PASSWORD=check-admin-password
# Тестовые пароли проверки (Test1234!) есть в настоящих утечках, а проверке интернет не нужен: проверка паролей по утечкам выключена.
AUTH_PWNED_API_URL=off
AUTH_KEYCLOAK_DB_PASSWORD=check-keycloak-db
AUTH_DB_PASSWORD=check-auth-db
AUTH_REALM=$REALM
AUTH_BFF_CLIENT_SECRET=$SECRET
AUTH_KEYCLOAK_METADATA_URL=http://auth-keycloak:8180/realms/$REALM/.well-known/openid-configuration
AUTH_REQUIRE_HTTPS=false
AUTH_ALLOWED_HOSTS=localhost
AUTH_RETURN_ORIGIN=$API
AUTH_DATA_PROTECTION_CERT=$DP_CERT
AUTH_DATA_PROTECTION_CERT_PASSWORD=check-pfx
ENV

# Прокси Keycloak — готовые примеры поставки (deploy/proxy): наружу только realm проекта и /resources, realm master и
# /admin закрыты. Адрес и код проекта подставляются вместо id.shop.example.com и shop. Сервис входа — за своим сайтом Caddy.
{
	printf '{\n\tlocal_certs\n\tskip_install_trust\n}\n'
	sed -e "s#^id.shop.example.com#$KC_PUBLIC#" -e "s#/realms/shop#/realms/$REALM#g" "$ROOT/deploy/proxy/Caddyfile.example"
	printf '%s {\n\treverse_proxy auth-service:8080\n}\n' "$API"
} > "$DIR/Caddyfile"
# То же — на nginx (свой сертификат, как в бою его положит оператор).
mkdir -p "$DIR/nginx-certs"
openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj /CN=localhost -addext "subjectAltName=DNS:localhost" \
  -keyout "$DIR/nginx-certs/tls.key" -out "$DIR/nginx-certs/tls.crt" > "$DIR/openssl.log" 2>&1 \
  || { echo "Сертификат для nginx не создан (openssl с -addext, не LibreSSL macOS: brew install openssl):"; cat "$DIR/openssl.log"; exit 2; }
chmod 644 "$DIR/nginx-certs/tls.key"
sed -e "s#id.shop.example.com#localhost#" -e "s#/realms/shop#/realms/$REALM#g" "$ROOT/deploy/proxy/nginx.conf.example" > "$DIR/nginx.conf"

# Пути абсолютные: скрипты зовут compose с --project-directory корня репозитория.
cat > "$DIR/compose.yaml" <<COMPOSE
include:
  - path: $ROOT/deploy/compose.yaml
    env_file: $DIR/auth.env
services:
  auth-proxy:
    image: caddy:2-alpine
    ports:
      - "127.0.0.1:18443:18443"
      - "127.0.0.1:18444:18444"
    volumes:
      - $DIR/Caddyfile:/etc/caddy/Caddyfile:ro
      - auth_proxy_data:/data
  auth-proxy-nginx:
    image: nginx:1.27-alpine
    ports:
      - "127.0.0.1:18445:443"
    volumes:
      - $DIR/nginx.conf:/etc/nginx/conf.d/default.conf:ro
      - $DIR/nginx-certs:/etc/nginx/certs:ro
    depends_on: [auth-keycloak]
volumes:
  auth_proxy_data:
COMPOSE

dc() { docker compose --project-directory "$ROOT" "$@"; }
cleanup() {
  if [ -n "${KEEP:-}" ]; then
    echo "Установка оставлена: COMPOSE_PROJECT_NAME=$COMPOSE_PROJECT_NAME docker compose -f .check-deploy/compose.yaml down -v"
  else
    dc --profile backup down -v > /dev/null 2>&1
    rm -rf "$DIR"
  fi
  rm -rf "$WORK"
}
trap cleanup EXIT

# У сервиса нет healthcheck в образе: --wait ждёт только запуска контейнера — готовность ждём сами.
ready() { for _ in $(seq 1 60); do [ "$(curl -s -o /dev/null -w '%{http_code}' "$API/health/ready")" = 200 ] && { echo 200; return; }; sleep 1; done; echo нет; }

echo "0. Установка из образов: прокси с https, Keycloak, проект, сервис"
dc --profile backup down -v > /dev/null 2>&1
check "Keycloak из образа поднялся в боевом режиме (start)" \
  "$(dc up -d --wait auth-keycloak auth-proxy auth-proxy-nginx > /dev/null 2>&1 && docker inspect --format '{{join .Config.Cmd " "}}' "$(dc ps -q auth-keycloak)")" start
# Корневой сертификат прокси — curl доверяет ему, как браузер — сертификату компании.
for _ in $(seq 1 30); do dc cp auth-proxy:/data/caddy/pki/authorities/local/root.crt "$DIR/proxy-ca.crt" > /dev/null 2>&1 && break; sleep 1; done
export CURL_CA_BUNDLE="$DIR/proxy-ca.crt"
check "проект создан скриптом (без DEV)" \
  "$(AUTH_KEYCLOAK_URL=$KC_PUBLIC AUTH_BFF_CLIENT_SECRET=$SECRET "$ROOT/scripts/project/create-project.sh" "$REALM" "Проверка поставки" "$API" http://auth-service:8080 2>/dev/null | head -1)" \
  "Проект «Проверка поставки» создан: realm $REALM, клиенты auth-api и auth-bff."
check "Keycloak за прокси по https: issuer — внешний адрес" \
  "$(curl -s "$KC_PUBLIC/realms/$REALM/.well-known/openid-configuration" | python3 -c 'import json,sys; print(json.load(sys.stdin)["issuer"])' 2>&1 | tail -1)" "$KC_PUBLIC/realms/$REALM"
check "проект: https обязателен для внешних адресов, почты нет" \
  "$(curl -s -H "Authorization: Bearer $(master_token)" "$KC/admin/realms/$REALM" | python3 -c 'import json,sys; r=json.load(sys.stdin); print(r["sslRequired"], bool(r.get("smtpServer")))')" "external False"
check "первый админ" "$("$ROOT/scripts/project/add-admin.py" "$REALM" "$ADMIN_PHONE" --password "$PASSWORD" | cut -d' ' -f1-4)" "Админ проекта $REALM: +$ADMIN_PHONE"
# Мастер-админка снаружи закрыта: матрица обходов пути через оба примера прокси; напрямую (контроль) master на месте.
cat "$DIR/proxy-ca.crt" "$DIR/nginx-certs/tls.crt" > "$DIR/proxy-ca-all.crt"
for front in "Caddy|$KC_PUBLIC" "nginx|https://localhost:18445"; do
  if CURL_CA_BUNDLE="$DIR/proxy-ca-all.crt" PUBLIC="${front#*|}" DIRECT="$KC" REALM="$REALM" "$ROOT/scripts/keycloak/check-public-paths.sh" > "$WORK/paths.log" 2>&1; then
    ok "${front%%|*}: снаружи только realm проекта и /resources, master и /admin закрыты ($(tail -1 "$WORK/paths.log"))"
  else
    bad "${front%%|*}: закрытие master"; sed 's/^/    /' "$WORK/paths.log"
  fi
done
# Ограничение частоты в примере nginx: сверх лимита с одного адреса — 429, а ключи (certs) в лимит не входят.
burst() { for _ in $(seq 150); do command curl -s -o /dev/null -w '%{http_code}\n' "$1"; done | sort | uniq -c | awk '{ printf "%s:%s ", $2, $1 }'; }
NGINX="https://localhost:18445/realms/$REALM"
check "nginx: частые запросы к странице входа получают 429" \
  "$(CURL_CA_BUNDLE="$DIR/proxy-ca-all.crt" burst "$NGINX/protocol/openid-connect/auth?client_id=x&response_type=code" | grep -c '429:')" 1
check "nginx: ключи (certs) в лимит не входят" \
  "$(CURL_CA_BUNDLE="$DIR/proxy-ca-all.crt" burst "$NGINX/protocol/openid-connect/certs" | grep -c '429:')" 0
echo "AUTH_REGISTRATION_TOKEN=$(REALM=$REALM "$ROOT/scripts/keycloak/registration-token.sh")" >> "$DIR/auth.env"
check "сервис входа из образа поднялся (мигратор отработал)" "$(dc up -d --wait auth-service > /dev/null 2>&1 && ready)" 200
# Мигратор настроек проектов (до сервиса) — токен мастер-админки сам, по внутреннему адресу Keycloak в боевом режиме.
LATEST=$(ls "$ROOT"/scripts/project/realm-migrations/[0-9][0-9][0-9][0-9]-*.py | wc -l | tr -d ' ')
check "мигратор настроек проектов: проект из шаблона — последняя версия, изменений нет" \
  "$(dc logs --no-log-prefix auth-realm-migrator 2>/dev/null | grep "^$REALM:")" "$REALM: версия $LATEST, изменений нет"
check "образ сервиса — версия из Directory.Build.props" \
  "$(docker inspect --format '{{.Config.Image}}' "$(dc ps -q auth-service)")" "platform-auth-service:$VERSION"
check "сервис — не root" "$(dc exec -T auth-service id -u 2>/dev/null)" 1654
# Метрики (9100 сервис, 9000 Keycloak) — только во внутренней сети: на хост не публикуются и через прокси не доходят.
# Опубликованный порт в «docker compose ps» выглядит как «0.0.0.0:9100->9100/tcp»; неопубликованный — просто «9100/tcp».
PUBLISHED=$(dc ps --format '{{.Service}} {{.Ports}}' 2>/dev/null | grep -c -E -e '->(9100|9000)/')
check "порты метрик не опубликованы на хосте" "$PUBLISHED" 0
check "Prometheus по внутреннему адресу видит метрики сервиса" \
  "$(dc exec -T auth-service bash -c "exec 3<>/dev/tcp/127.0.0.1/9100; printf 'GET /metrics HTTP/1.1\\r\\nHost: x\\r\\nConnection: close\\r\\n\\r\\n' >&3; cat <&3" 2>/dev/null | grep -c '^process_start_time_seconds')" 1

echo "1. Вход и админка (через прокси, https)"
JAR="$WORK/page-jar"; : > "$JAR"
curl -s -o /dev/null -D "$WORK/h" -b "$JAR" -c "$JAR" "$API/auth/login?return_to=/admin/"
curl -s -o "$WORK/page.html" -b "$JAR" -c "$JAR" "$(header "$WORK/h" location)"
check "страница входа — realm проекта, тема platform, по https" \
  "$(kc "$WORK/page.html" 'c["realm"]["name"] + " " + c["url"]["resourcesUrl"].split("/")[-1] + " " + c["realm"]["displayName"] + " " + c["url"]["loginAction"].split(":")[0]')" \
  "$REALM platform Проверка поставки https"
ADMIN="$WORK/admin"; : > "$ADMIN"
check "админ проекта вошёл через сервис из образа" "$(login "$ADMIN" /admin/ "$ADMIN_PHONE")" /admin/
# Файл cookie curl: 4-я колонка — Secure (строки HttpOnly начинаются с «#HttpOnly_», комментарии — с «# »).
check "все cookie (сервиса и Keycloak) — только по https" "$(awk 'NF >= 7 && $1 != "#" { print $4 }' "$ADMIN" | sort -u | tr '\n' ' ' | sed 's/ $//')" TRUE
# __Host- (12.8): браузер принимает такую cookie только с Secure, Path=/ и без Domain — с соседнего поддомена её не подменить.
check "cookie с токенами — с приставкой __Host-, Path=/" \
  "$(awk 'NF >= 7 && $1 != "#" && $6 ~ /(access|refresh)Token$/ { print $6 ":" $3 }' "$ADMIN" | sort | tr '\n' ' ' | sed 's/ $//')" \
  "__Host-accessToken:/ __Host-refreshToken:/"
check "меняющий запрос с cookie без X-Requested-With — 403" \
  "$(command curl -s -o /dev/null -w '%{http_code}' -b "$ADMIN" -X POST "$API/auth/refresh")" 403
check "админка отдаётся" "$(curl -s -o /dev/null -w '%{http_code}' -b "$ADMIN" "$API/admin/services")" 200
# Первичная настройка (ADR 0035): админ создан до запуска сервиса — настройка закрыта (404), а файлы её страницы в боевом образе на месте.
check "первичная настройка закрыта: страница и состояние — 404, файлы страницы в образе — 200" \
  "$(curl -s -o /dev/null -w '%{http_code}' "$API/setup/") $(curl -s -o /dev/null -w '%{http_code}' "$API/auth/first-setup") $(curl -s -o /dev/null -w '%{http_code}' "$API/setup/setup.js")" "404 404 200"
check "«кто я»: админ проекта" \
  "$(curl -s -b "$ADMIN" "$API/auth/admin/me" | python3 -c 'import json,sys; print("services.manage" in json.load(sys.stdin)["result"]["permissions"])')" True

echo "2. Ключ сервиса"
service_token() {
  curl -s -d grant_type=client_credentials -d client_id=service-orders --data-urlencode "client_secret=$1" "$KC_PUBLIC/realms/$REALM/protocol/openid-connect/token" |
    python3 -c 'import json,sys; print(json.load(sys.stdin).get("access_token",""))'
}
R=$(curl -s -b "$ADMIN" -H 'Content-Type: application/json' -d '{"code":"orders","name":"Заказы","permissions":["service.users.read"]}' "$API/auth/admin/services")
ORDERS=$(echo "$R" | python3 -c 'import json,sys; print(json.load(sys.stdin)["result"]["clientSecret"])' 2>/dev/null)
check "ключ выдан" "$([ -n "$ORDERS" ] && echo да || echo "нет: $R")" да
check "сервис по ключу читает админа проекта" \
  "$(curl -s -H "Authorization: Bearer $(service_token "$ORDERS")" "$API/auth/services/users?login=$ADMIN_PHONE" | python3 -c 'import json,sys; print(json.load(sys.stdin)["result"]["phone"])')" "+$ADMIN_PHONE"
check "ключи DataProtection в базе зашифрованы сертификатом" \
  "$(dc exec -T auth-db psql -U auth_service -d auth_service -tAc "SELECT count(*) FILTER (WHERE xml LIKE '%EncryptedData%') || '/' || count(*) FROM auth.data_protection_keys" 2>&1)" "1/1"

echo "3. Перезапуск сервиса: ключи DataProtection — из базы, расшифровка сертификатом"
dc restart auth-service > /dev/null 2>&1
check "сервис снова готов" "$(ready)" 200
R=$(curl -s -b "$ADMIN" -X POST "$API/auth/admin/services/orders/rotate")
ROTATED=$(echo "$R" | python3 -c 'import json,sys; print(json.load(sys.stdin)["result"]["clientSecret"])' 2>/dev/null)
check "ключ перевыпущен (токен управления расшифрован после перезапуска)" "$([ -n "$ROTATED" ] && [ "$ROTATED" != "$ORDERS" ] && echo да || echo "нет: $R")" да
check "старый ключ не принимается, новый — да" \
  "$([ -z "$(service_token "$ORDERS")" ] && echo нет || echo да) $([ -n "$(service_token "$ROTATED")" ] && echo да || echo нет)" "нет да"

echo "4. Резервные копии: auth-backup по расписанию, восстановление в поставке"
# Расписание — каждую минуту: ждём первой копии, а не трёх часов ночи. Проверка здоровья у сервиса отсрочена на сутки (start_period),
# поэтому без --wait.
echo 'AUTH_BACKUP_SCHEDULE=* * * * *' >> "$DIR/auth.env"
check "скрипт копий в чарте совпадает со скриптом Compose" "$(cmp -s "$ROOT/deploy/backup/backup.sh" "$ROOT/deploy/helm/platform-auth/files/backup.sh" && echo да || echo нет)" да
dc --profile backup up -d auth-backup > /dev/null 2>&1
backups_count() { dc exec -T auth-backup sh -c 'ls /backups/*.dump 2> /dev/null | wc -l' 2> /dev/null | tr -d '\r '; }
for _ in $(seq 1 80); do [ "$(backups_count)" -ge 2 ] 2> /dev/null && break; sleep 2; done
check "по расписанию (cron в контейнере) снята копия обеих баз" "$(backups_count)" 2
check "рядом суммы и last-success" "$(dc exec -T auth-backup sh -c 'cd /backups && sha256sum -c *.sha256 | grep -c ": OK"; ls last-success' | tr -d '\r' | tr '\n' ' ')" "2 last-success "
check "права копий — только владелец" "$(dc exec -T auth-backup sh -c 'ls -l /backups/*.dump | cut -c1-10 | sort -u' | tr -d '\r')" "-rw-------"
check "в журнале сервиса копий нет паролей" "$(dc logs auth-backup 2>&1 | grep -c -e check-auth-db -e check-keycloak-db)" 0
check "настроено расписание из AUTH_BACKUP_SCHEDULE" "$(dc exec -T auth-backup cat /etc/crontabs/root | awk '{print $1 $2 $3 $4 $5}')" '*****'
dc --profile backup stop auth-backup > /dev/null 2>&1
mkdir -p "$DIR/backups"
dc cp auth-backup:/backups/. "$DIR/backups" > /dev/null 2>&1
# Состояние после копии: ключ перевыпущен ещё раз — после восстановления должен действовать прежний секрет (на момент копии).
AFTER=$(curl -s -b "$ADMIN" -X POST "$API/auth/admin/services/orders/rotate" | python3 -c 'import json,sys; print(json.load(sys.stdin)["result"]["clientSecret"])' 2>/dev/null)
check "ключ перевыпущен после копии" "$([ -n "$AFTER" ] && [ "$AFTER" != "$ROTATED" ] && echo да || echo нет)" да
AUTH_PROJECT_DIR="$ROOT" "$ROOT/scripts/backup/restore.sh" --deploy --dir "$DIR/backups" --yes > "$WORK/restore.log" 2>&1
check "restore.sh --deploy: базы восстановлены" "$(starts "$(tail -1 "$WORK/restore.log")" "Готово: базы восстановлены из")" "Готово: базы восстановлены из"
check "сервис снова готов" "$(ready)" 200
# Keycloak только что перезапущен, прокси мог держать оборванное соединение к нему: токен ждём до 30 секунд.
RESTORED_TOKEN=""
for _ in $(seq 1 15); do RESTORED_TOKEN=$(service_token "$ROTATED"); [ -n "$RESTORED_TOKEN" ] && break; sleep 2; done
check "после восстановления действует секрет на момент копии, а не последний" \
  "$([ -n "$RESTORED_TOKEN" ] && echo да || echo нет) $([ -z "$(service_token "$AFTER")" ] && echo да || echo нет)" "да да"

summary
